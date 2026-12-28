using dy.net.model.dto;
using dy.net.service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace dy.net.Controllers;

/// <summary>
/// 视频库管理：只看不改的体检与预览，以及需要用户确认后才执行的整理、改名、清理。
/// </summary>
[Authorize]
[ApiController]
[Route("api/library")]
public sealed class LibraryController : ControllerBase
{
    private readonly LibraryService library;

    public LibraryController(LibraryService library)
    {
        this.library = library;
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
            return ApiResult.Success(await library.ApplyAuthorRenameAsync(request));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    /// <summary>
    /// 生成存储结构或文件名的调整清单，只读，不改文件与数据库。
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
    /// 执行调整清单：搬目录、改文件名、同步数据库路径并写操作日志。
    /// </summary>
    [HttpPost("apply")]
    public async Task<IActionResult> Apply([FromBody] LibraryPlanRequest request)
    {
        try
        {
            return ApiResult.Success(await library.ApplyPlanAsync(request));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    /// <summary>
    /// 按批次号回滚一次结构整理。
    /// </summary>
    [HttpPost("rollback")]
    public async Task<IActionResult> Rollback([FromBody] LibraryRollbackRequest request)
    {
        try
        {
            return ApiResult.Success(await library.RollbackAsync(request?.BatchId));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }

    /// <summary>
    /// 扫描重复：同一作品 ID 多条记录，以及不同作品但文件内容完全一致（SHA-256）。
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
            return ApiResult.Success(await library.CleanDuplicatesAsync(request));
        }
        catch (ArgumentException ex)
        {
            return ApiResult.Fail<object>(ex.Message);
        }
    }
}
