using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.storage;
using dy.net.utils;
using Newtonsoft.Json;
using SqlSugar;
using StorageType = dy.net.model.dto.StorageType;

namespace dy.net.service;

/// <summary>Stages a new generation and commits its pointer. Original media is retained as a backup.</summary>
public class WorkReplacementService
{
    private readonly ISqlSugarClient _db;
    private readonly DouyinMigrationSourceResolver _resolver;
    private readonly WorkReplacementMediaService _media;
    private readonly MediaStorageRouter _storage;
    private readonly DouyinCommonService _common;
    private readonly VideoTaskService _tasks;
    private readonly DouyinVideoStatisticsService _statistics;

    public WorkReplacementService(ISqlSugarClient db, DouyinMigrationSourceResolver resolver,
        WorkReplacementMediaService media, MediaStorageRouter storage, DouyinCommonService common, VideoTaskService tasks = null, DouyinVideoStatisticsService statistics = null)
    {
        _db = db; _resolver = resolver; _media = media; _storage = storage; _common = common; _tasks = tasks; _statistics = statistics;
    }

    public virtual async Task<DouyinVideo> ReplaceAsync(DouyinReDownload job, CancellationToken token)
    {
        var current = await _db.Queryable<DouyinVideo>().InSingleAsync(job.VideoRecordId);
        if (current == null) throw new InvalidOperationException("原作品记录不存在，未执行替换。");
        var original = string.IsNullOrWhiteSpace(job.OriginalVideoJson) ? current
            : JsonConvert.DeserializeObject<DouyinVideo>(job.OriginalVideoJson);
        if (original == null || original.Id != current.Id) throw new InvalidOperationException("替换快照无效。");
        var prepared = string.IsNullOrWhiteSpace(job.ReplacementJson) ? null
            : JsonConvert.DeserializeObject<PreparedWorkReplacement>(job.ReplacementJson);
        // The database pointer is the commit marker, including a crash after commit but before task completion.
        if (prepared != null && current.VideoSavePath == prepared.VideoPath) return current;
        EnsureUnchanged(original, current);
        await EnsureTaskActiveAsync(job, token);
        job.OriginalVideoJson ??= JsonConvert.SerializeObject(original);
        job.ReplacementConfigJson ??= JsonConvert.SerializeObject(_common.GetConfig() ?? new AppConfig());
        if (await _db.Updateable(job).UpdateColumns(x => new { x.OriginalVideoJson, x.ReplacementConfigJson })
            .Where(x => x.Id == job.Id && x.Status == 0).ExecuteCommandAsync() != 1)
            throw new OperationCanceledException("替换任务已结束。");
        var config = JsonConvert.DeserializeObject<AppConfig>(job.ReplacementConfigJson) ?? new AppConfig();
        var cookie = await _db.Queryable<DouyinCookie>().InSingleAsync(current.CookieId);
        var work = await _resolver.ResolveWorkAsync(original, cookie, token);
        if (work == null || work.AwemeId != original.AwemeId)
            throw new InvalidOperationException("未找到可访问的原作品（可能已下架、移出来源列表或无权限），未替换，原版本已保留。");
        if (!string.IsNullOrWhiteSpace(original.AuthorId) && !string.IsNullOrWhiteSpace(cookie.MyUserId))
        {
            var followed = await _db.Queryable<DouyinFollowed>().FirstAsync(x => x.UperId == original.AuthorId && x.mySelfId == cookie.MyUserId);
            if (followed?.DownloadOriginalQuality == true) config.VideoQuality = 0;
        }
        // Validate the whole source before making any media request or touching storage.
        var sources = WorkReplacementMediaService.BuildSources(work, config);
        if (original.IsMergeVideo == 0 && !original.OnlyImgOrOnlyMp3 && sources.All(x => x.IsImage))
            throw new InvalidOperationException("线上仅返回静态图片，不能覆盖现有视频或 Live，原版本已保留。");
        var directory = Path.Combine(Path.GetTempPath(), "dysync-replacement", job.Id);
        try
        {
            prepared = await _media.PrepareAsync(work, cookie, config, directory, token);
            await SetStageAsync(job, VideoTaskItemStage.Verifying, null);
            var storage = _storage.Resolve(original.StorageType);
            prepared.VideoPath = VersionPath(original, job.Id, "video.mp4");
            prepared.StoredArtifacts = new List<string> { prepared.VideoPath };
            prepared.StoredArtifacts.AddRange(prepared.LocalArtifacts.Select((file, index) =>
                VersionPath(original, job.Id, $"attachment-{index:D4}" + Path.GetExtension(file))));
            // Persist intended paths before uploading so a stopped attempt remains attributable.
            job.ReplacementJson = JsonConvert.SerializeObject(prepared);
            job.UpdateTime = DateTime.UtcNow;
            if (await _db.Updateable(job).UpdateColumns(x => new { x.ReplacementJson, x.UpdateTime })
                .Where(x => x.Id == job.Id && x.Status == 0).ExecuteCommandAsync() != 1)
                throw new OperationCanceledException("替换任务已结束。");
            var localFiles = new[] { prepared.LocalVideoPath }.Concat(prepared.LocalArtifacts).ToList();
            for (int index = 0; index < localFiles.Count; index++)
            {
                await EnsureTaskActiveAsync(job, token);
                await StoreAndVerifyAsync(storage, localFiles[index], prepared.StoredArtifacts[index], token);
            }
            await EnsureTaskActiveAsync(job, token);
            await SetStageAsync(job, VideoTaskItemStage.Committing, prepared.VideoPath);
            var result = JsonConvert.DeserializeObject<DouyinVideo>(JsonConvert.SerializeObject(original));
            result.VideoSavePath = prepared.VideoPath;
            result.FileSize = prepared.FileSize;
            result.FileHash = prepared.FileHash;
            result.ShareKey = original.ShareKey ?? (original.FileHash + original.AuthorId).Md5();
            result.Resolution = prepared.Resolution;
            result.VideoUrl = prepared.VideoUrl;
            result.IsMergeVideo = prepared.IsMergeVideo;
            result.OnlyImgOrOnlyMp3 = false;
            result.DynamicVideos = JsonConvert.SerializeObject(prepared.StoredArtifacts.Skip(1)
                .Select(path => new DouyinMergeVideoDto { Path = path }).ToList());
            result.SyncTime = DateTime.Now;
            // Keep title, author, cover and category identity stable. Old main/attachments remain backups.
            await CommitAsync(job, original, result, token);
            return result;
        }
        catch
        {
            await CleanupUncommittedAsync(prepared, original.StorageType);
            throw;
        }
        finally
        {
            // Only scratch data belongs here. Never clean the original path, even on cancellation.
            try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static string VersionPath(DouyinVideo video, string jobId, string name)
    {
        if (string.IsNullOrWhiteSpace(video.VideoSavePath) || !Guid.TryParseExact(jobId, "N", out _))
            throw new InvalidOperationException("原作品路径或替换任务标识无效。");
        var parent = video.StorageType == StorageType.Local ? Path.GetDirectoryName(Path.GetFullPath(video.VideoSavePath))
            : StoragePath.DirectoryName(video.VideoSavePath);
        if (Path.GetFileName(parent)?.StartsWith(".replacement-", StringComparison.Ordinal) == true)
            parent = video.StorageType == StorageType.Local ? Path.GetDirectoryName(parent) : StoragePath.DirectoryName(parent);
        // A sibling generation avoids progressively nesting directories on repeated replacements.
        var version = ".replacement-" + jobId;
        return video.StorageType == StorageType.Local ? Path.Combine(parent, version, name)
            : StoragePath.CombineRemote(parent, version, name);
    }

    public static void EnsureUnchanged(DouyinVideo original, DouyinVideo current)
    {
        if (original.Id != current.Id || original.VideoSavePath != current.VideoSavePath
            || original.StorageType != current.StorageType || original.FileHash != current.FileHash
            || original.SyncTime != current.SyncTime || original.DynamicVideos != current.DynamicVideos
            || original.AuthorId != current.AuthorId || original.ShareKey != current.ShareKey)
            throw new InvalidOperationException("原作品已被其他操作修改，未覆盖，请重新发起替换。");
    }

    private async Task EnsureTaskActiveAsync(DouyinReDownload job, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(job.TaskId)) return;
        var parent = await _db.Queryable<VideoDownloadTask>().InSingleAsync(job.TaskId);
        if (parent == null || parent.Status is VideoTaskStatus.Cancelled or VideoTaskStatus.Paused
            or VideoTaskStatus.Cleaning or VideoTaskStatus.Cleaned)
            throw new OperationCanceledException("替换任务已停止，原版本已保留。");
        var pending = await _db.Queryable<DouyinReDownload>().InSingleAsync(job.Id);
        if (pending?.Status != 0) throw new OperationCanceledException("替换任务已结束。");
        if (_tasks != null) await _tasks.EnsureTaskStorageAvailableAsync(job.TaskId);
    }

    private async Task CommitAsync(DouyinReDownload job, DouyinVideo original, DouyinVideo replacement, CancellationToken token)
    {
        var transaction = await _db.Ado.UseTranAsync(async () =>
        {
            await EnsureTaskActiveAsync(job, token);
            var current = await _db.Queryable<DouyinVideo>().InSingleAsync(original.Id);
            if (current == null) throw new InvalidOperationException("原作品记录已删除，未提交替换。");
            EnsureUnchanged(original, current);
            var count = await _db.Updateable(replacement)
                .UpdateColumns(x => new { x.VideoSavePath, x.FileSize, x.FileHash, x.ShareKey, x.Resolution,
                    x.VideoUrl, x.IsMergeVideo, x.OnlyImgOrOnlyMp3, x.DynamicVideos, x.SyncTime })
                .Where(x => x.Id == original.Id && x.VideoSavePath == original.VideoSavePath
                    && x.FileHash == original.FileHash && x.SyncTime == original.SyncTime && x.StorageType == original.StorageType)
                .ExecuteCommandAsync();
            if (count != 1) throw new InvalidOperationException("原作品在提交期间发生变化，未覆盖。");
            if (_statistics != null) await _statistics.ApplyChangesAsync(new[] { original }, new[] { replacement });
            job.Status = 1;
            job.ErrorMessage = null;
            job.DownTime = job.UpdateTime = DateTime.UtcNow;
            await _db.Updateable(job).ExecuteCommandAsync();
            if (!string.IsNullOrWhiteSpace(job.TaskItemId))
                await _db.Updateable<VideoDownloadTaskItem>().SetColumns(x => new VideoDownloadTaskItem
                {
                    Stage = VideoTaskItemStage.Succeeded, ErrorType = VideoTaskErrorType.None,
                    ErrorMessage = null, ActualLength = replacement.FileSize, VideoId = replacement.Id,
                    TargetPath = replacement.VideoSavePath, UpdatedAt = DateTime.Now, CompletedAt = DateTime.Now,
                    WarningMessage = "旧版本文件已保留为备份。"
                }).Where(x => x.Id == job.TaskItemId).ExecuteCommandAsync();
            if (_tasks != null && !string.IsNullOrWhiteSpace(job.TaskId)
                && !await _db.Queryable<DouyinReDownload>().Where(x => x.TaskId == job.TaskId && x.Status == 0).AnyAsync())
                await _tasks.CompleteTaskAsync(job.TaskId);
        });
        if (!transaction.IsSuccess) throw new IOException("替换提交失败，原版本已保留。", transaction.ErrorException);
    }

    private Task<int> SetStageAsync(DouyinReDownload job, VideoTaskItemStage stage, string path) =>
        string.IsNullOrWhiteSpace(job.TaskItemId) ? Task.FromResult(0)
            : _db.Updateable<VideoDownloadTaskItem>().SetColumns(x => new VideoDownloadTaskItem
            { Stage = stage, TargetPath = path ?? job.SavePath, UpdatedAt = DateTime.Now })
                .Where(x => x.Id == job.TaskItemId && x.Stage != VideoTaskItemStage.Cancelled
                    && x.Stage != VideoTaskItemStage.Succeeded && x.Stage != VideoTaskItemStage.SucceededWithWarnings).ExecuteCommandAsync();

    private static async Task StoreAndVerifyAsync(IMediaStorage storage, string local, string target, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var operationToken = timeout.Token;
        try
        {
            await using var input = File.OpenRead(local);
            using var hasher = System.Security.Cryptography.SHA256.Create();
            var expectedHash = await hasher.ComputeHashAsync(input, operationToken);
            var expectedLength = input.Length;
            input.Position = 0;
            await storage.WriteAsync(target, input, expectedLength, cancellationToken: operationToken);
            var length = await storage.GetLengthAsync(target, operationToken);
            if (length != expectedLength) throw new IOException("新版本写入长度与已校验文件不一致。");
            await using var read = await storage.OpenReadAsync(target, cancellationToken: operationToken);
            var actualHash = await hasher.ComputeHashAsync(read.Stream, operationToken);
            if (!expectedHash.SequenceEqual(actualHash)) throw new IOException("新版本写入后校验不一致。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new MediaStorageException("新版本写入或回读校验超时，原版本已保留。"); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { throw new MediaStorageException("新版本写入或校验失败，原版本已保留。", ex); }
    }

    private async Task CleanupUncommittedAsync(PreparedWorkReplacement prepared, StorageType type)
    {
        if (prepared == null) return;
        foreach (var path in prepared.StoredArtifacts)
        {
            try
            {
                // A database error must result in retaining files, never guessing that they are unused.
                if (await _db.Queryable<DouyinVideo>().Where(x => x.StorageType == type
                    && (x.VideoSavePath == path || x.VideoCoverSavePath == path || x.DynamicVideos.Contains(path))).AnyAsync()) continue;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await _storage.Resolve(type).DeleteAsync(path, timeout.Token);
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "未提交的新版本清理未完成，路径已保留在替换任务清单：{Path}", path); }
        }
    }
}
