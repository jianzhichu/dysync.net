using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.storage;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using MediaStorageType = dy.net.model.dto.StorageType;

namespace dy.net.service
{
    /// <summary>
    /// Rebuilds an online work into a new generation; old media remains a backup.
    /// </summary>
    public class VideoRedownloadWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;

        public VideoRedownloadWorker(IServiceScopeFactory scopeFactory) => _scopeFactory = scopeFactory;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                    var waitingTaskIds = await db.Queryable<VideoDownloadTask>()
                        .Where(x => x.Status == VideoTaskStatus.WaitingForStorage || x.Status == VideoTaskStatus.Paused || x.Status == VideoTaskStatus.Cancelled || x.Status == VideoTaskStatus.Cleaning || x.Status == VideoTaskStatus.Cleaned)
                        .Select(x => x.Id).ToListAsync();
                    var pendingJobs = await db.Queryable<DouyinReDownload>()
                        .Where(x => x.Status == 0).OrderBy(x => x.CreateTime).ToListAsync();
                    var job = pendingJobs.FirstOrDefault(x => string.IsNullOrWhiteSpace(x.TaskId)
                        || !waitingTaskIds.Contains(x.TaskId));
                    if (job == null)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                        continue;
                    }
                    await ProcessAsync(scope.ServiceProvider, job, stoppingToken);
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "安全重新下载后台任务异常");
                    await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
                }
            }
        }

        private static async Task ProcessAsync(IServiceProvider services, DouyinReDownload job, CancellationToken cancellationToken)
        {
            var db = services.GetRequiredService<ISqlSugarClient>();
            var tasks = services.GetRequiredService<VideoTaskService>();
            if (!string.IsNullOrWhiteSpace(job.TaskId))
            {
                var parent = await db.Queryable<VideoDownloadTask>().InSingleAsync(job.TaskId);
                if (parent?.Status is VideoTaskStatus.Paused or VideoTaskStatus.Cancelled) return;
                if (parent?.Status is VideoTaskStatus.WaitingForStorage or VideoTaskStatus.WaitingForSource)
                {
                    if (parent.Status == VideoTaskStatus.WaitingForStorage) return;
                }
                try
                {
                    await tasks.EnsureTaskStorageAvailableAsync(job.TaskId);
                }
                catch (InvalidOperationException ex)
                {
                    if (!string.IsNullOrWhiteSpace(job.TaskItemId))
                    {
                        var blockedItem = await db.Queryable<VideoDownloadTaskItem>().InSingleAsync(job.TaskItemId);
                        if (blockedItem != null)
                        {
                            blockedItem.Stage = VideoTaskItemStage.WaitingForStorage;
                            blockedItem.ErrorType = VideoTaskErrorType.StorageUnavailable;
                            blockedItem.ErrorMessage = ex.Message;
                            blockedItem.UpdatedAt = DateTime.Now;
                            await db.Updateable(blockedItem).ExecuteCommandAsync();
                        }
                    }
                    await tasks.BlockTaskForStorageAsync(job.TaskId, ex.Message);
                    await tasks.RefreshCountsAsync(job.TaskId);
                    return;
                }
            }
            var video = !string.IsNullOrWhiteSpace(job.VideoRecordId)
                ? await db.Queryable<DouyinVideo>().InSingleAsync(job.VideoRecordId)
                : await db.Queryable<DouyinVideo>().Where(x => x.AwemeId == job.ViedoId).FirstAsync();
            if (video == null)
            {
                await FinishAsync(db, job, false, "原视频记录不存在");
                if (!string.IsNullOrWhiteSpace(job.TaskItemId))
                    await tasks.MarkFailedAsync(job.TaskItemId, new InvalidOperationException("原视频记录不存在"), VideoTaskErrorType.SourceUnavailable);
                await CompleteTaskWhenIdleAsync(db, tasks, job.TaskId);
                return;
            }
            if (!string.IsNullOrWhiteSpace(job.TaskItemId))
            {
                var tracked = await db.Queryable<VideoDownloadTaskItem>().InSingleAsync(job.TaskItemId);
                var access = tracked?.Stage == VideoTaskItemStage.WaitingForSource
                    ? await tasks.TryAcquireSourceAsync(video.CookieId, tracked.Id)
                    : await tasks.GetSourceAccessAsync(video.CookieId);
                if (!access.Allowed)
                {
                    await tasks.WaitItemForSourceAsync(job.TaskItemId, video.CookieId, access.Message);
                    return;
                }
                if (tracked?.Stage == VideoTaskItemStage.WaitingForSource)
                {
                    tracked.Stage = VideoTaskItemStage.Pending;
                    tracked.ErrorMessage = null;
                    tracked.ErrorType = VideoTaskErrorType.None;
                    tracked.UpdatedAt = DateTime.Now;
                    await db.Updateable(tracked).ExecuteCommandAsync();
                }
            }
            if (!string.IsNullOrWhiteSpace(job.TaskId)) await tasks.StartTaskAsync(job.TaskId);
            if (!string.IsNullOrWhiteSpace(job.TaskItemId))
                await tasks.SetItemStageAsync(job.TaskItemId, VideoTaskItemStage.Downloading, job.SavePath);
            job.VideoRecordId = video.Id;
            job.Attempts++;
            job.UpdateTime = DateTime.UtcNow;
            if (await db.Updateable(job).UpdateColumns(x => new { x.VideoRecordId, x.Attempts, x.UpdateTime })
                .Where(x => x.Id == job.Id && x.Status == 0).ExecuteCommandAsync() != 1) return;
            try
            {
                var replacement = await services.GetRequiredService<WorkReplacementService>().ReplaceAsync(job, cancellationToken);
                await tasks.RecordSourceSuccessAsync(video.CookieId);
                await FinishAsync(db, job, true, null);
                if (!string.IsNullOrWhiteSpace(job.TaskItemId))
                    await tasks.MarkSucceededAsync(job.TaskItemId, replacement.FileSize, replacement.Id);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (OperationCanceledException ex)
            {
                var parent = string.IsNullOrWhiteSpace(job.TaskId) ? null
                    : await db.Queryable<VideoDownloadTask>().InSingleAsync(job.TaskId);
                if (parent?.Status is VideoTaskStatus.Paused or VideoTaskStatus.Cancelled) return;
                // HttpClient also throws cancellation for timeouts; those are real failures,
                // not a pause request, and must not silently loop forever.
                await FinishAsync(db, job, false, "来源请求超时或已中断，未替换，原版本已保留。");
                if (!string.IsNullOrWhiteSpace(job.TaskItemId))
                    await tasks.MarkFailedAsync(job.TaskItemId,
                        new TimeoutException("来源请求超时或已中断，未替换，原版本已保留。", ex), VideoTaskErrorType.SourceUnavailable);
            }
            catch (ReplacementDownloadException ex)
            {
                var disposition = SourceFailureDisposition.Continue;
                if (!string.IsNullOrWhiteSpace(job.TaskItemId))
                    disposition = await tasks.MarkDownloadFailedAsync(job.TaskItemId, video.CookieId, ex.Result);
                if (disposition == SourceFailureDisposition.Continue)
                    await FinishAsync(db, job, false, "未替换，原版本已保留：" + ex.Message);
            }
            catch (Exception ex)
            {
                var committed = await db.Queryable<DouyinReDownload>().InSingleAsync(job.Id);
                if (committed?.Status == 1)
                {
                    Serilog.Log.Warning(ex, "作品已提交，任务计数将在恢复时更新：{VideoId}", video.Id);
                    await CompleteTaskWhenIdleAsync(db, tasks, job.TaskId);
                    return;
                }
                Serilog.Log.Warning(ex, "作品重新替换失败，原记录和原文件保留：{VideoId}", video.Id);
                await FinishAsync(db, job, false, "未替换，原版本已保留：" + ex.Message);
                if (!string.IsNullOrWhiteSpace(job.TaskItemId))
                    await tasks.MarkFailedAsync(job.TaskItemId,
                        new IOException("未替换，原版本已保留：" + ex.Message, ex),
                        ex is MediaStorageException ? VideoTaskErrorType.StorageUnavailable : VideoTaskErrorType.SourceUnavailable);
            }
            await CompleteTaskWhenIdleAsync(db, tasks, job.TaskId);
        }

        private static async Task CompleteTaskWhenIdleAsync(ISqlSugarClient db, VideoTaskService tasks, string taskId)
        {
            if (string.IsNullOrWhiteSpace(taskId)) return;
            var task = await db.Queryable<VideoDownloadTask>().InSingleAsync(taskId);
            if (task?.Status is VideoTaskStatus.Cancelled or VideoTaskStatus.Paused) return;
            var pending = await db.Queryable<DouyinReDownload>().Where(x => x.TaskId == taskId && x.Status == 0).CountAsync();
            if (pending == 0) await tasks.CompleteTaskAsync(taskId);
        }

        private static async Task FinishAsync(ISqlSugarClient db, DouyinReDownload job, bool success, string error)
        {
            job.Status = success ? 1 : 2;
            job.ErrorMessage = error;
            job.UpdateTime = DateTime.UtcNow;
            if (success) job.DownTime = DateTime.UtcNow;
            await db.Updateable(job).ExecuteCommandAsync();
        }
    }
}
