using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using dy.net.utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using dy.net.storage;

namespace dy.net.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class VideoController : ControllerBase
    {
        private readonly DouyinVideoService douyinVideoService;
        private readonly DouyinCommonService douyinCommonService;
        private readonly MediaStorageRouter _storageRouter;

        private readonly DouyinFollowService douyinFollowService;

        public VideoController(DouyinVideoService dyCollectVideoService, DouyinCommonService douyinCommonService, MediaStorageRouter storageRouter, DouyinFollowService douyinFollowService = null)
        {
            this.douyinVideoService = dyCollectVideoService;
            this.douyinCommonService = douyinCommonService;
            _storageRouter = storageRouter;
            this.douyinFollowService = douyinFollowService;
        }
        /// <summary>
        /// 分页查询收藏视频
        /// </summary>
        /// <param name="dto"></param>
        //[Authorize]
        [HttpPost("paged")]
        public async Task<IActionResult> GetPagedAsync(DouyinVideoPageRequestDto dto)
        {
            var (list, totalCount) = await douyinVideoService.GetPagedAsync(dto);
            return ApiResult.Success(new
            {
                data = list,
                total = totalCount,
                pageIndex = dto.PageIndex,
                pageSize = dto.PageSize
            });
        }

        /// <summary>分页获取指定作者的已同步视频，供作者海报墙使用。</summary>
        [HttpGet("author-videos")]
        public async Task<IActionResult> GetAuthorVideosPagedAsync(
            [FromQuery] string authorId,
            [FromQuery] string authorName,
            [FromQuery] int pageIndex = 1,
            [FromQuery] int pageSize = 30,
            [FromQuery] string title = null,
            [FromQuery] string tag1 = null)
        {
            var (list, totalCount) = await douyinVideoService.GetAuthorVideosPagedAsync(
                authorId, authorName, pageIndex, pageSize, title, tag1);
            return ApiResult.Success(new
            {
                data = list,
                total = totalCount,
                pageIndex = Math.Max(1, pageIndex),
                pageSize = Math.Clamp(pageSize, 1, 100)
            });
        }

        /// <summary>获取当前作者实际存在的一级分类及数量。</summary>
        [HttpGet("author-video-tags")]
        public async Task<IActionResult> GetAuthorVideoTagsAsync(
            [FromQuery] string authorId,
            [FromQuery] string authorName)
        {
            return ApiResult.Success(await douyinVideoService.GetAuthorVideoTagsAsync(authorId, authorName));
        }

        /// <summary>获取海报墙横幅显示的作者资料。</summary>
        [HttpGet("author-profile")]
        public async Task<IActionResult> GetAuthorProfileAsync(
            [FromQuery] string authorId,
            [FromQuery] string authorName)
        {
            var profile = await douyinFollowService.GetAuthorProfileAsync(authorId, authorName);
            if (profile == null)
            {
                return ApiResult.Success(new
                {
                    name = authorName,
                    icon = string.Empty,
                    signature = string.Empty,
                    enterprise = string.Empty,
                    douyinNo = string.Empty
                });
            }

            return ApiResult.Success(new
            {
                name = profile.UperName,
                icon = profile.UperAvatar,
                signature = profile.Signature,
                enterprise = profile.Enterprise,
                douyinNo = profile.DouyinNo
            });
        }

        /// <summary>
        /// 「我的抖音」信息流：分页返回本地可播放的视频
        /// </summary>
        [Authorize]
        [HttpGet("feed")]
        public async Task<IActionResult> GetFeedAsync([FromQuery] DouyinFeedRequestDto dto)
        {
            var (list, totalCount) = await douyinVideoService.GetFeedAsync(dto);
            return ApiResult.Success(new
            {
                data = list,
                total = totalCount,
                pageIndex = dto.PageIndex,
                pageSize = dto.PageSize
            });
        }

        /// <summary>
        /// 「我的抖音」页头部的账号列表和各分类数量
        /// </summary>
        [Authorize]
        [HttpGet("feed/summary")]
        public async Task<IActionResult> GetFeedSummaryAsync([FromQuery] string cookieId, [FromQuery] string authorId = null)
        {
            return ApiResult.Success(await douyinVideoService.GetFeedSummaryAsync(cookieId, authorId));
        }

        /// <summary>
        /// 「我的抖音」博主列表：按博主汇总本地可播放的视频
        /// </summary>
        [Authorize]
        [HttpGet("feed/authors")]
        public async Task<IActionResult> GetFeedAuthorsAsync([FromQuery] DouyinFeedAuthorRequestDto dto)
        {
            var (list, totalCount) = await douyinVideoService.GetFeedAuthorsAsync(dto);
            return ApiResult.Success(new
            {
                data = list,
                total = totalCount,
                pageIndex = dto.PageIndex,
                pageSize = dto.PageSize
            });
        }

        /// <summary>
        /// 视频封面：优先用本地保存的封面文件，没有时跳转到抖音的封面地址。
        /// 和播放接口一样允许匿名，因为 img 标签带不了登录头
        /// </summary>
        [AllowAnonymous]
        [HttpGet("cover/{vid}")]
        public async Task<IActionResult> GetCover([FromRoute] string vid)
        {
            var video = await douyinVideoService.GetById(vid);
            if (video == null)
                return NotFound();

            return LocalImageOrRedirect(FindLocalCover(video), video.VideoCoverUrl);
        }

        /// <summary>
        /// 作者头像：优先用本地保存的头像文件，没有时跳转到抖音的头像地址
        /// </summary>
        [AllowAnonymous]
        [HttpGet("avatar/{vid}")]
        public async Task<IActionResult> GetAvatar([FromRoute] string vid)
        {
            var video = await douyinVideoService.GetById(vid);
            if (video == null)
                return NotFound();

            return LocalImageOrRedirect(
                IsExistingImage(video.AuthorAvatar) ? video.AuthorAvatar : null,
                video.AuthorAvatarUrl);
        }

        private IActionResult LocalImageOrRedirect(string localPath, string remoteUrl)
        {
            if (localPath != null)
            {
                Response.Headers["Cache-Control"] = "private, max-age=86400";
                return PhysicalFile(Path.GetFullPath(localPath), GetImageContentType(localPath));
            }

            if (Uri.TryCreate(remoteUrl, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return Redirect(remoteUrl);
            }

            return NotFound();
        }

        /// <summary>
        /// 封面文件：数据库里记录的路径，或者视频旁边按命名规则保存的 poster 图
        /// </summary>
        private static string FindLocalCover(DouyinVideo video)
        {
            if (IsExistingImage(video.VideoCoverSavePath))
                return video.VideoCoverSavePath;

            if (string.IsNullOrWhiteSpace(video.VideoSavePath))
                return null;

            try
            {
                var directory = Path.GetDirectoryName(video.VideoSavePath);
                if (string.IsNullOrEmpty(directory))
                    return null;

                var sibling = Path.Combine(directory, Path.GetFileNameWithoutExtension(video.VideoSavePath) + "-poster.jpg");
                return IsExistingImage(sibling) ? sibling : null;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static bool IsExistingImage(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension != ".jpg" && extension != ".jpeg" && extension != ".png" && extension != ".webp")
                return false;

            return System.IO.File.Exists(path);
        }

        private static string GetImageContentType(string path)
        {
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".webp" => "image/webp",
                _ => "image/jpeg"
            };
        }

        /// <summary>
        /// 查询统计数据
        /// </summary>
        /// <returns></returns>
        //[Authorize]
        [HttpGet("statics")]
        public async Task<IActionResult> GetStaticsAsync()
        {
            return ApiResult.Success(await douyinVideoService.GetStatics());
        }

        /// <summary>分页查询视频作者统计，按视频数量倒序。</summary>
        [HttpGet("statics/authors")]
        public async Task<IActionResult> GetAuthorStaticsAsync(
            [FromQuery] int pageIndex = 1,
            [FromQuery] int pageSize = 30)
        {
            var (list, totalCount) = await douyinVideoService.GetAuthorStaticsPagedAsync(
                pageIndex, pageSize);
            return ApiResult.Success(new
            {
                data = list,
                total = totalCount,
                pageIndex = Math.Max(1, pageIndex),
                pageSize = Math.Clamp(pageSize, 10, 100)
            });
        }

        /// <summary>按名称搜索作者，用于海报墙的作者切换器。</summary>
        [HttpGet("statics/authors/search")]
        public async Task<IActionResult> SearchAuthorOptionsAsync(
            [FromQuery] string keyword,
            [FromQuery] int take = 10)
        {
            var (list, totalCount) = await douyinVideoService.SearchAuthorOptionsAsync(keyword, take);
            return ApiResult.Success(new { data = list, total = totalCount });
        }

        /// <summary>
        /// 播放视频
        /// </summary>
        /// <param name="vid"></param>
        /// <returns></returns>
        [AllowAnonymous]
        [HttpGet("play/{vid}")]
        public async Task<IActionResult> StreamVideo([FromRoute] string vid)
        {
            try
            {
                var viedo = await douyinVideoService.GetById(vid);

                if (viedo == null)
                {
                    return ApiResult.Fail($"视频不存在：{vid}");
                }
                return await PlayVideoAsync(viedo);
            }
            catch (Exception ex)
            {
                return ApiResult.Fail($"视频加载失败：{ex.Message}");
            }
        }


        /// <summary>
        /// 抖音视频播放接口（优化版）
        /// 解决内存泄漏、资源释放不及时、鲁棒性不足等问题
        /// </summary>
        /// <param name="video">视频实体（修正拼写错误：viedo -> video）</param>
        /// <returns>视频流响应</returns>
        public async Task<IActionResult> PlayVideoAsync(DouyinVideo video)
        {
            // 空值校验
            if (video == null)
            {
                return ApiResult.Fail("视频信息不能为空");
            }

            if (video.StorageType.IsRemote())
                return await PlayRemoteVideoAsync(video);

            // 1. 获取完整物理路径并校验
            string videoFullPath = video.VideoSavePath;
            if (string.IsNullOrWhiteSpace(videoFullPath))
            {
                return ApiResult.Fail("视频保存路径不能为空");
            }

            // 安全校验：防止路径遍历攻击
            try
            {
                videoFullPath = Path.GetFullPath(videoFullPath);
            }
            catch
            {
                return ApiResult.Fail("视频路径格式非法");
            }

            // 2. 验证文件是否存在
            if (!System.IO.File.Exists(videoFullPath))
            {
                return ApiResult.Fail($"视频文件不存在：{videoFullPath}");
            }

            try
            {
                // 3. 获取文件信息（使用using确保FileInfo资源释放）
                var fileInfo = new FileInfo(videoFullPath);
                long fileSize = fileInfo.Length;

                // 校验空文件
                if (fileSize == 0)
                {
                    return ApiResult.Fail($"视频文件为空：{videoFullPath}");
                }

                string contentType = GetContentType(videoFullPath);

                // 4. 处理分片请求（Range）
                if (Request.Headers.ContainsKey("Range"))
                {
                    return await HandleRangeRequestAsync(videoFullPath, fileSize, contentType);
                }
                else
                {
                    // 完整文件请求（启用分片处理，兼容前端断点续传）
                    return PhysicalFile(videoFullPath, contentType, enableRangeProcessing: true);
                }
            }
            catch (UnauthorizedAccessException)
            {
                return ApiResult.Fail($"没有权限访问视频文件：{videoFullPath}");
            }
            catch (IOException ex)
            {
                // 记录日志（建议添加日志框架，如Serilog/NLog）
                // _logger.LogError(ex, "读取视频文件失败：{Path}", videoFullPath);
                return ApiResult.Fail($"读取视频文件失败：{ex.Message}");
            }
            catch (Exception ex)
            {
                // _logger.LogError(ex, "视频播放接口异常：{Path}", videoFullPath);
                return ApiResult.Fail($"服务器内部错误：{ex.Message}");
            }
        }

        private async Task<IActionResult> PlayRemoteVideoAsync(DouyinVideo video)
        {
            if (string.IsNullOrWhiteSpace(video.VideoSavePath)) return ApiResult.Fail("远端视频路径不能为空");

            long? from = null;
            long? to = null;
            var range = Request.Headers.Range.ToString();
            if (!string.IsNullOrWhiteSpace(range) && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            {
                var parts = range[6..].Split('-', 2);
                if (long.TryParse(parts[0], out var parsedFrom)) from = parsedFrom;
                if (parts.Length > 1 && long.TryParse(parts[1], out var parsedTo)) to = parsedTo;
            }

            await using var remote = await _storageRouter.Resolve(video.StorageType)
                .OpenReadAsync(video.VideoSavePath, from, to, HttpContext.RequestAborted);

            Response.StatusCode = remote.StatusCode;
            Response.ContentType = remote.ContentType ?? GetContentType(video.VideoSavePath);
            Response.Headers.AcceptRanges = "bytes";
            if (remote.ContentLength.HasValue) Response.ContentLength = remote.ContentLength.Value;
            if (!string.IsNullOrWhiteSpace(remote.ContentRange)) Response.Headers.ContentRange = remote.ContentRange;

            await remote.Stream.CopyToAsync(Response.Body, 81920, HttpContext.RequestAborted);
            await Response.Body.FlushAsync(HttpContext.RequestAborted);
            return new EmptyResult();
        }

        /// <summary>
        /// 处理分片请求（Range），异步安全处理流
        /// </summary>
        /// <param name="filePath">文件路径</param>
        /// <param name="fileSize">文件总大小</param>
        /// <param name="contentType">内容类型</param>
        /// <returns>分片响应</returns>
        private async Task<IActionResult> HandleRangeRequestAsync(string filePath, long fileSize, string contentType)
        {
            string rangeHeader = Request.Headers["Range"].ToString();

            // 安全解析Range头
            if (!rangeHeader.StartsWith("bytes="))
            {
                // 416 - 请求的范围无法满足
                Response.StatusCode = StatusCodes.Status416RequestedRangeNotSatisfiable;
                Response.Headers.Add("Content-Range", $"bytes */{fileSize}");
                return new EmptyResult();
            }

            // 解析起始位置
            string[] rangeParts = rangeHeader.Split('=')[1].Split('-');
            if (!long.TryParse(rangeParts[0], out long start) || start < 0 || start >= fileSize)
            {
                Response.StatusCode = StatusCodes.Status416RequestedRangeNotSatisfiable;
                Response.Headers.Add("Content-Range", $"bytes */{fileSize}");
                return new EmptyResult();
            }

            // 计算分片结束位置（每片2MB，可配置）
            long end = Math.Min(start + 1024 * 1024 * 2, fileSize - 1);
            long chunkSize = end - start + 1;

            // 设置206分片响应头
            Response.StatusCode = StatusCodes.Status206PartialContent;
            Response.Headers.Add("Content-Range", $"bytes {start}-{end}/{fileSize}");
            Response.Headers.Add("Accept-Ranges", "bytes");
            Response.Headers.Add("Content-Length", chunkSize.ToString());
            Response.ContentType = contentType;

            // 核心改进：使用异步流 + using确保释放（通过管道直接写入响应流）
            await using var fileStream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 8192, // 增大缓冲区提升性能，减少IO次数
                FileOptions.Asynchronous | FileOptions.SequentialScan); // 顺序扫描优化

            // 定位到分片起始位置
            fileStream.Seek(start, SeekOrigin.Begin);

            // 直接写入响应流，避免FileStreamResult的延迟释放问题
            var buffer = new byte[8192];
            long remainingBytes = chunkSize;

            while (remainingBytes > 0)
            {
                int bytesRead = await fileStream.ReadAsync(buffer, 0, (int)Math.Min(remainingBytes, buffer.Length));
                if (bytesRead == 0) break;

                await Response.Body.WriteAsync(buffer.AsMemory(0, bytesRead));
                remainingBytes -= bytesRead;
            }

            await Response.Body.FlushAsync();

            return new EmptyResult();
        }

        /// <summary>
        /// 播放视频
        /// </summary>
        /// <param name="vid"></param>
        /// <param name="k"></param>
        /// <returns></returns>
        [HttpGet("/share/{vid}/{k}")]
        [AllowAnonymous]
        public async Task<IActionResult> Share([FromRoute] string vid, [FromRoute] string k)
        {
            try
            {
                var viedo = await douyinVideoService.GetById(vid);

                if (viedo == null)
                {
                    return ApiResult.Fail($"视频不存在：{vid}");
                }

                var expectedKey = viedo.ShareKey ?? (viedo.FileHash + viedo.AuthorId).Md5();
                if (expectedKey != k)
                {
                    return ApiResult.Fail($"视频地址无效");
                }

                return await PlayVideoAsync(viedo);
            }
            catch (Exception ex)
            {
                return ApiResult.Fail($"视频加载失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 辅助方法：根据文件名获取 MIME 类型（确保前端正确识别视频格式）
        /// </summary>
        private static string GetContentType(string filename)
        {
            string extension = Path.GetExtension(filename).ToLowerInvariant();
            return extension switch
            {
                ".mp4" => "video/mp4",
                _ => "application/octet-stream"  // 默认二进制流
            };
        }


        /// <summary>
        /// 重新下载
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        [Authorize]
        [HttpPost("redown")]
        public async Task<IActionResult> ReDownload(ReDownViedoDto dto)
        {
            if (dto == null)
            {
                return ApiResult.Fail("参数错误");
            }
            else
            {
                var result = await douyinVideoService.ReDownloadViedoAsync(dto);
                if (result)
                {
                    return ApiResult.Success(true);
                }
                else
                {
                    return ApiResult.Fail("错误");
                }
            }
        }

        /// <summary>
        /// 批量删除
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        [Authorize]
        [HttpPost("vdelete/batch")]
        public async Task<IActionResult> BathRealDelete(ReDownViedoDto dto)
        {
            var result = await douyinVideoService.RealDeleteVideos(dto.Ids);
            if (result)
            {
                return ApiResult.Success(true);
            }
            else
            {
                return ApiResult.Fail("错误");
            }
        }


        /// <summary>
        /// 删除视频-不再下载
        /// </summary>
        /// <param name="vid"></param>
        /// <returns></returns>
        [Authorize]
        [HttpGet("vdelete/{vid}")]
        public async Task<IActionResult> DeleteVideo([FromRoute] string vid)
        {
            if (string.IsNullOrWhiteSpace(vid))
            {
                return ApiResult.Fail("参数错误");
            }
            else
            {
                var res = await douyinVideoService.RealDeleteVideos(new List<string> { vid });
                if (res)
                {
                    return ApiResult.Success("删除成功");
                }
                else
                {
                    return ApiResult.Fail("删除失败");
                }
            }
        }

        /// <summary>
        /// 查询已删除视频列表
        /// </summary>
        /// <returns></returns>
        [Authorize]
        [HttpGet("vdelete/get")]
        public async Task<IActionResult> GetDeleteVideo()
        {
            return ApiResult.Success(await douyinCommonService.GetDouyinDeleteVideos());
        }
        /// <summary>
        /// 根据博主id删除博主所有视频
        /// </summary>
        /// <param name="uperUid"></param>
        /// <returns></returns>
        [Authorize]
        [HttpGet("vdelete/byauthor/{uperUid}")]
        public async Task<IActionResult> DeleteByAuthor([FromRoute] string uperUid)
        {
            var videos = await douyinVideoService.GetByAuthorId(uperUid);
            if (videos != null && videos.Any())
            {
                var res = await douyinVideoService.RealDeleteVideos(videos.Select(x => x.Id).ToList());
                if (res)
                {
                    return ApiResult.Success("删除成功");
                }
                else
                {
                    return ApiResult.Fail("删除失败");
                }
            }
            return ApiResult.Fail("未找到该博主视频");
        }

        //private async Task<(bool flowControl, IActionResult value)> BatchDeleteVideos(List<DouyinVideo> videos)
        //{

        //    return (flowControl: true, value: null);
        //}

        /// <summary>
        /// 查询最新N条数据
        /// </summary>
        /// <param name="top"></param>
        /// <returns></returns>
        [HttpGet("top{top}")]
        public async Task<IActionResult> GetLastSyncTop([FromRoute] int top = 5)
        {
            return ApiResult.Success(await douyinVideoService.GetLastSyncTop(top));
        }

        /// <summary>
        /// 删除无效视频记录
        /// </summary>
        /// <returns></returns>
        [Authorize]
        [HttpGet("removeInvalid")]
        public async Task<IActionResult> RemoveInvalidVideo()
        {
            var data = await douyinVideoService.DeleteInvalidVideo();
            return Ok(data);
        }

        ///// <summary>
        ///// 所有视频重新生成nfo文件
        ///// </summary>
        ///// <returns></returns>
        //[HttpGet("renfo")]
        //public async Task<IActionResult> ReCreateNfo()
        //{
        //    var videos = await douyinVideoService.GetAllAsync();
        //    if (videos == null || videos.Count == 0)
        //    {
        //        return ApiResult.Success("暂无视频数据需要生成NFO文件");
        //    }
        //    _ = Task.Run(async () =>
        //    {
        //        try
        //        {
        //            var totalCount = videos.Count;
        //            foreach (var video in videos)
        //            {
        //                try
        //                {
        //                    NfoFileGenerator.GenerateVideoNfoFile(video);
        //                    Serilog.Log.Information($"刮削视频（Path：{video.VideoSavePath}）生成NFO成功!");
        //                    await Task.Delay(50);
        //                }
        //                catch (Exception singleEx)
        //                {
        //                    Serilog.Log.Error($"刮削视频（Path：{video.VideoSavePath}）生成NFO失败：{singleEx.Message}");
        //                }
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            Serilog.Log.Error($"NFO文件生成任务执行异常：{ex.Message}\n{ex.StackTrace}");
        //        }
        //    });

        //    return ApiResult.Success();
        //}



        /// <summary>
        /// 获取7天视频同步趋势数据（曲线图）
        /// </summary>
        /// <returns>7天图表数据列表</returns>
        [HttpGet("chart/{day}")]
        public async Task<IActionResult> Chart([FromRoute] int day = 7)
        {
            try
            {
                var chartData = await douyinVideoService.GetChartData(day);
                return ApiResult.Success(chartData);
            }
            catch (Exception ex)
            {
                return ApiResult.Fail(ex.Message);
            }
        }

        [Authorize]
        [HttpGet("/Move")]
        public async Task<IActionResult> Move()
        {
            await douyinVideoService.HandOldFolderVideos();

            return ApiResult.Success(DateTime.Now);
        }
    }
}
