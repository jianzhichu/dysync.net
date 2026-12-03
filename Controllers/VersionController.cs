using dy.net.model.dto;
using dy.net.service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace dy.net.Controllers;
[Authorize]
[ApiController]
[Route("api/version")]
public class VersionController : ControllerBase
{
    private readonly ImageUpdateService updates;
    public VersionController(ImageUpdateService updates) { this.updates = updates; }
    [HttpGet("channel-update")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ChannelUpdate(CancellationToken token, bool force = false) => ApiResult.Success(await updates.CheckAsync(token, force));

    [HttpGet("releases")]
    public async Task<IActionResult> Releases(CancellationToken token)
    {
        try
        {
            var catalog = await updates.GetCatalogAsync(token);
            return ApiResult.Success(catalog.Images.Select(image => new { image.Tag, image.BuiltAt, image.PushedAt }));
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        { return ApiResult.Fail(ImageUpdateService.DescribeFailure(ex)); }
    }

    [HttpGet("update-capability")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> UpdateCapability([FromServices] ContainerUpdateService updater, CancellationToken token) => ApiResult.Success(new { enabled = await updater.IsAvailableAsync(token) });

    [HttpPost("update")]
    public async Task<IActionResult> Update([FromServices] ContainerUpdateService updater, CancellationToken token)
    {
        if (!await updater.IsAvailableAsync(token)) return ApiResult.Fail("更新服务未启动或不可用");
        var check = await updates.CheckAsync(token, force: true);
        if (!check.CanCompare || !check.HasUpdate) return ApiResult.Fail("未检测到可用的新版本，请稍后重试");
        try
        {
            await updater.RequestAsync(token);
            return ApiResult.Success(new { message = "更新请求已提交，服务重启期间请稍候，完成后刷新页面" });
        }
        catch (InvalidOperationException ex) { return ApiResult.Fail(ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException)
        {
            Serilog.Log.Warning("容器更新请求未能确认成功：{ErrorType}", ex.GetType().Name);
            return ApiResult.Fail("无法确认更新请求是否成功，请稍后检查版本或查看更新服务日志", data: new { mayHaveStarted = true });
        }
    }
}
