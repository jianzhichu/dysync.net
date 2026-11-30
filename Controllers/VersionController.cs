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
}
