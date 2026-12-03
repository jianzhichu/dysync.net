using dy.net.model.dto;
using dy.net.service;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace dy.net.Controllers;

[Authorize]
[ApiController]
[Route("api/authors")]
public sealed class AuthorsController : ControllerBase
{
    [HttpGet("suggestions")]
    public async Task<IActionResult> Suggestions([FromServices] AuthorSuggestionService authors,
        string keyword = "", string source = "videos", string accountId = null, int take = 10)
    {
        if (source is not ("videos" or "audio" or "follows")) return ApiResult.Fail("不支持的作者数据源");
        return ApiResult.Success(await authors.SearchAsync(keyword, source, accountId, take));
    }
}
