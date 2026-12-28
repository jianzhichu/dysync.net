using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using dy.net.utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Quartz;

namespace dy.net.Controllers;

/// <summary>
/// 视频管理：只看不改的概览、体检与预览，以及需要用户确认后才执行的整理、改名、清理、恢复。
/// 下载与命名设置在系统配置（存储位置 / 命名规则）维护，这里只读取摘要。
/// </summary>
[Authorize]
[ApiController]
[Route("api/library")]
public sealed class LibraryController : ControllerBase
{
    private readonly LibraryService library;
    private readonly LibraryTaskRunner tasks;
    private readonly ISchedulerFactory schedulerFactory;

    public LibraryController(LibraryService library, LibraryTaskRunner tasks, ISchedulerFactory schedulerFactory)
    {
        this.library = library;
        this.tasks = tasks;
        this.schedulerFactory = schedulerFactory;
    }

    /// <summary>
    /// 整理、清理、改名等会改动文件与记录的操作执行前，自动等待同步类定时任务结束（最长 30 分钟）。
    /// 调度器不可用时直接继续，不阻断操作。
    /// </summary>
    private async Task WaitForSyncJobsAsync()
    {
        try
        {
            var scheduler = await schedulerFactory.GetScheduler();
            if (scheduler == null)
            {
                return;
            }

            var waited = 0;
            while ((await scheduler.GetCurrentlyExecutingJobs()).Count > 0 && waited < 1800)
            {
                await Task.Delay(2000);
                waited += 2;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[库管理] 等待同步任务结束失败，直接继续");
        }
    }

    [HttpGet("overview")]
    public async Task<IActionResult> Overview()
    {
        return ApiResult.Success(await library.GetOverviewAsync());
    }

    [HttpGet("author-renames")]
    public async Task<IActionResult> AuthorRenames()
    {
        return ApiResult.Success(await library.GetAuthorRenamesAsync());
    }

    /// <summary>
    /// 应用作者改名：回写作品记录与关注列表的作者名，并把该作者的目录按新名字整理。
    /// </summary>
    [HttpPost("author-renames/apply")]
    public async Task<IActionResult> ApplyAuthorRename([FromBody] LibraryAuthorApplyRequest request)
    {
        try
        {
            await WaitForSyncJobsAsync();
            return ApiResult.Success(await library.ApplyAuthorRenameAsync(request));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    /// <summary>
    /// 生成整理迁移清单（作者改名、文件夹改名、文件改名、目录结构变更），只读，不改文件与数据库。
    /// </summary>
    [HttpPost("plan")]
    public async Task<IActionResult> Plan([FromBody] LibraryPlanRequest request)
    {
        try
        {
            return ApiResult.Success(await library.BuildPlanAsync(request));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    /// <summary>
    /// 执行整理清单：搬目录、改文件名、同步数据库路径并写操作日志。
    /// </summary>
    [HttpPost("apply")]
    public async Task<IActionResult> Apply([FromBody] LibraryPlanRequest request)
    {
        try
        {
            await WaitForSyncJobsAsync();
            return ApiResult.Success(await library.ApplyPlanAsync(request));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    /// <summary>
    /// 按批次号回滚一次整理迁移。
    /// </summary>
    [HttpPost("rollback")]
    public async Task<IActionResult> Rollback([FromBody] LibraryRollbackRequest request)
    {
        try
        {
            await WaitForSyncJobsAsync();
            return ApiResult.Success(await library.RollbackAsync(request?.BatchId));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    /// <summary>
    /// 同步扫描重复：同一作品 ID 多条记录，以及不同作品但文件内容完全一致（SHA-256）。
    /// </summary>
    [HttpPost("duplicates/scan")]
    public async Task<IActionResult> ScanDuplicates()
    {
        return ApiResult.Success(await library.ScanDuplicatesAsync());
    }

    /// <summary>
    /// 清理重复：把选中删除的作品目录移入回收目录，删除记录并登记抑制，避免重新下载。
    /// </summary>
    [HttpPost("duplicates/clean")]
    public async Task<IActionResult> CleanDuplicates([FromBody] LibraryCleanRequest request)
    {
        try
        {
            await WaitForSyncJobsAsync();
            return ApiResult.Success(await library.CleanDuplicatesAsync(request));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    #region 视频库设置（系统配置页读写同一套接口）

    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings()
    {
        return ApiResult.Success(await library.GetSettingAsync());
    }

    [HttpPost("settings")]
    public async Task<IActionResult> SaveSettings([FromBody] LibrarySettingDto request)
    {
        try
        {
            return ApiResult.Success(await library.SaveSettingAsync(request));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    [HttpPost("settings/guide-done")]
    public async Task<IActionResult> CompleteGuide()
    {
        return ApiResult.Success(await library.CompleteGuideAsync());
    }

    /// <summary>播放器偏好：自动播下一条、静音、倍速，单项保存，不影响存储与命名设置</summary>
    [HttpPost("playback")]
    public async Task<IActionResult> SavePlayback([FromBody] LibraryPlaybackRequest request)
    {
        try
        {
            return ApiResult.Success(await library.SavePlaybackAsync(request));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    #endregion

    #region 缺失文件与视频列表

    [HttpGet("missing/scan")]
    public async Task<IActionResult> ScanMissing()
    {
        return ApiResult.Success(await library.ScanMissingAsync());
    }

    [HttpPost("videos/query")]
    public async Task<IActionResult> QueryVideos([FromBody] LibraryVideoQueryRequest request)
    {
        return ApiResult.Success(await library.QueryVideosAsync(request));
    }

    #endregion

    #region 回收站

    [HttpGet("recycle")]
    public async Task<IActionResult> GetRecycle([FromQuery] string batchId = null, [FromQuery] bool includeRestored = false)
    {
        return ApiResult.Success(await library.GetRecycleAsync(batchId, includeRestored));
    }

    [HttpPost("recycle/restore")]
    public async Task<IActionResult> Restore([FromBody] LibraryRecycleRestoreRequest request)
    {
        try
        {
            await WaitForSyncJobsAsync();
            return ApiResult.Success(await library.RestoreAsync(request));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    [HttpPost("recycle/auto-match")]
    public async Task<IActionResult> AutoMatchRestore()
    {
        await WaitForSyncJobsAsync();
        return ApiResult.Success(await library.AutoMatchRestoreAsync());
    }

    #endregion

    #region 关注备注名

    [HttpGet("follow-remarks")]
    public async Task<IActionResult> GetFollowRemarks([FromQuery] string mySelfId = null)
    {
        return ApiResult.Success(await library.GetFollowRemarksAsync(mySelfId));
    }

    [HttpPost("follow-remarks/set")]
    public async Task<IActionResult> SetFollowRemark([FromBody] FollowRemarkSetRequest request)
    {
        try
        {
            var count = await library.SetFollowRemarkAsync(request);
            return ApiResult.Success(new FollowRemarkSetResponse { Saved = true, VideoCount = count });
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    #endregion

    #region 后台任务

    [HttpPost("tasks/migrate")]
    public async Task<IActionResult> StartMigrate()
    {
        try
        {
            var setting = await library.GetSettingEntityAsync();
            if (!setting.UnifiedRootEnabled)
            {
                throw new ArgumentException("尚未启用统一下载根，请先在“系统配置 > 存储位置”里启用并保存");
            }

            if (!LibraryFileOps.ValidateWritable(setting.UnifiedRootPath, out var error))
            {
                throw new ArgumentException(error);
            }

            var task = await tasks.StartAsync("migrate", "历史文件迁移", async (service, progress, control) =>
            {
                await WaitForSyncJobsAsync();
                return await service.MigrateUnifiedAsync(progress, control);
            });
            return ApiResult.Success(task);
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    [HttpPost("tasks/scan-duplicates")]
    public async Task<IActionResult> StartScanDuplicates([FromBody] LibraryTaskStartRequest request = null)
    {
        var includePerceptual = request?.IncludePerceptual ?? false;
        var title = includePerceptual ? "重复扫描（含画面相似判定）" : "重复扫描（作品 ID + 文件哈希）";
        var task = await tasks.StartAsync("duplicate_scan", title,
            async (service, progress, control) =>
            {
                var result = await service.ScanDuplicatesCoreAsync(includePerceptual, progress, control);
                return Newtonsoft.Json.JsonConvert.SerializeObject(result);
            });
        return ApiResult.Success(task);
    }

    [HttpPost("tasks/clean-missing")]
    public async Task<IActionResult> StartCleanMissing([FromBody] LibraryCleanMissingRequest request)
    {
        try
        {
            var scan = await library.ScanMissingAsync();
            if (scan.Blocked)
            {
                throw new ArgumentException(scan.BlockReason);
            }

            var title = "缺失记录清理";
            var task = await tasks.StartAsync("clean_missing", title, async (service, progress, control) =>
            {
                await WaitForSyncJobsAsync();
                return await service.CleanMissingAsync(request, progress, control);
            });
            return ApiResult.Success(task);
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    [HttpPost("tasks/batch-delete")]
    public async Task<IActionResult> StartBatchDelete([FromBody] LibraryBatchDeleteRequest request)
    {
        try
        {
            var ids = request?.VideoIds ?? new List<string>();
            if (ids.Count == 0)
            {
                throw new ArgumentException("没有选择要删除的作品");
            }

            var task = await tasks.StartAsync("batch_delete", "批量删除作品", async (service, progress, control) =>
            {
                await WaitForSyncJobsAsync();
                return await service.BatchDeleteAsync(ids, progress, control);
            });
            return ApiResult.Success(task);
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    [HttpPost("tasks/health-check")]
    public async Task<IActionResult> StartHealthCheck()
    {
        var task = await tasks.StartAsync("health_check", "视频体检", (service, progress, control) => service.HealthCheckAsync(progress, control));
        return ApiResult.Success(task);
    }

    [HttpGet("tasks/unacked")]
    public async Task<IActionResult> UnackedTasks()
    {
        return ApiResult.Success(await tasks.GetUnackedFinishedAsync());
    }

    [HttpGet("tasks/{id}")]
    public async Task<IActionResult> GetTask(string id)
    {
        var task = await tasks.GetAsync(id);
        if (task == null)
        {
            return ApiResult.Fail<object>("任务不存在");
        }

        return ApiResult.Success(task);
    }

    [HttpGet("tasks")]
    public async Task<IActionResult> RecentTasks([FromQuery] int take = 10)
    {
        return ApiResult.Success(await tasks.GetRecentAsync(take));
    }

    [HttpPost("tasks/{id}/ack")]
    public async Task<IActionResult> AckTask(string id)
    {
        await tasks.AckAsync(id);
        return ApiResult.Success(true);
    }

    [HttpPost("tasks/{id}/pause")]
    public async Task<IActionResult> PauseTask(string id)
    {
        var ok = await tasks.PauseAsync(id);
        return ok ? ApiResult.Success(true) : ApiResult.Fail<object>("任务已结束，无法暂停");
    }

    [HttpPost("tasks/{id}/resume")]
    public async Task<IActionResult> ResumeTask(string id)
    {
        var ok = await tasks.ResumeAsync(id);
        return ok ? ApiResult.Success(true) : ApiResult.Fail<object>("任务已结束，无法继续");
    }

    [HttpPost("tasks/{id}/stop")]
    public async Task<IActionResult> StopTask(string id)
    {
        var ok = await tasks.StopAsync(id);
        return ok ? ApiResult.Success(true) : ApiResult.Fail<object>("任务已结束，无法停止");
    }

    #endregion
}
