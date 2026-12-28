using ClockSnowFlake;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;
using dy.net.service;
using dy.net.utils;
using Newtonsoft.Json;
using Quartz;
using Serilog;

namespace dy.net.job
{
    /// <summary>
    /// 抖音数据同步任务基类
    /// 所有具体的抖音同步任务（如收藏、关注、作品等）都应继承此类
    /// 提供了通用的同步逻辑，如Cookie处理、视频下载、数据存储等
    /// </summary>
    [DisallowConcurrentExecution] // 禁止并发执行，确保同一时间只有一个实例在运行
    public abstract class DouyinBasicSyncJob : IJob, IDisposable
    {
        #region 受保护字段

        /// <summary>
        /// 抖音Cookie服务，用于获取和管理用户Cookie
        /// </summary>
        protected readonly DouyinCookieService douyinCookieService;
        /// <summary>
        /// 抖音HTTP客户端服务，用于发送HTTP请求
        /// </summary>
        protected readonly DouyinHttpClientService douyinHttpClientService;
        /// <summary>
        /// 抖音视频服务，用于视频信息的数据库操作
        /// </summary>
        protected readonly DouyinVideoService douyinVideoService;
        /// <summary>
        /// 抖音通用服务，用于获取应用配置等
        /// </summary>
        protected readonly DouyinCommonService douyinCommonService;
        /// <summary>
        /// 抖音关注列表
        /// </summary>
        private readonly DouyinFollowService douyinFollowService;
        /// <summary>
        /// 图文合成视频
        /// </summary>
        private readonly DouyinMergeVideoService douyinMergeVideoService;
        /// <summary>
        /// 收藏夹、短剧、合集
        /// </summary>
        private readonly DouyinCollectCateService douyinCollectCateService;
        /// <summary>
        /// 随机数生成器，用于生成随机延迟，模拟人类操作
        /// </summary>
        protected readonly Random _random = new Random();
        /// <summary>
        /// 每页请求的视频数量.不可修改
        /// </summary>
        protected string count = "18";
        private bool disposedValue;
        private bool pageHadDownloadFailures;
        private CategoryScanBudget categoryScanBudget;
        private bool customScanCompleted;
        private readonly Dictionary<string, DouyinVideo> pendingReplacements = new();
        private LibrarySetting librarySettingCache;

        #endregion

        #region 私有字段

        // 类级别静态字段：映射视频类型与同步完成状态判断逻辑（复用+易维护）
        //private static readonly Dictionary<VideoTypeEnum, Func<DouyinCookie, bool>> _syncStatusCheckMap = new()
        //{
        //    [VideoTypeEnum.dy_favorite] = cookie => cookie.FavHasSyncd == 1,
        //    [VideoTypeEnum.dy_collects] = cookie => cookie.CollHasSyncd == 1,
        //    [VideoTypeEnum.dy_follows] = cookie => cookie.UperSyncd == 1,
        //    [VideoTypeEnum.ImageVideo] = cookie => cookie.UperSyncd == 1
        //                                          && cookie.CollHasSyncd == 1
        //                                          && cookie.FavHasSyncd == 1
        //};

        #endregion

        #region 抽象属性

        /// <summary>
        /// 同步类型
        /// </summary>
        protected abstract VideoTypeEnum VideoType { get; }

        #endregion

        #region 构造函数

        /// <summary>
        /// 初始化 <see cref="DouyinBasicSyncJob"/> 类的新实例
        /// </summary>
        /// <param name="douyinCookieService">抖音Cookie服务</param>
        /// <param name="douyinHttpClientService">抖音HTTP客户端服务</param>
        /// <param name="douyinVideoService">抖音视频服务</param>
        /// <param name="douyinCommonService">抖音通用服务</param>
        /// <param name="douyinFollowService">抖音关注的</param>
        /// <param name="douyinMergeVideoService">视频合成</param>
        /// <param name="douyinCollectCateService"></param>
        protected DouyinBasicSyncJob(
            DouyinCookieService douyinCookieService,
            DouyinHttpClientService douyinHttpClientService,
            DouyinVideoService douyinVideoService,
            DouyinCommonService douyinCommonService,
            DouyinFollowService douyinFollowService,
            DouyinMergeVideoService douyinMergeVideoService,
            DouyinCollectCateService douyinCollectCateService)
        {
            this.douyinCookieService = douyinCookieService ?? throw new ArgumentNullException(nameof(douyinCookieService));
            this.douyinHttpClientService = douyinHttpClientService ?? throw new ArgumentNullException(nameof(douyinHttpClientService));
            this.douyinVideoService = douyinVideoService ?? throw new ArgumentNullException(nameof(douyinVideoService));
            this.douyinCommonService = douyinCommonService ?? throw new ArgumentNullException(nameof(douyinCommonService));
            this.douyinFollowService = douyinFollowService;
            this.douyinMergeVideoService = douyinMergeVideoService;
            this.douyinCollectCateService = douyinCollectCateService;
        }

        #endregion

        #region 公共方法

        /// <summary>
        /// 执行任务的主入口点
        /// 由Quartz调度器调用，负责协调整个同步流程
        /// </summary>
        /// <param name="context">作业执行上下文</param>
        /// <returns>一个表示异步操作的任务</returns>
        public async Task Execute(IJobExecutionContext context)
        {
            Log.Information("【job】进入执行：{JobName}", context.JobDetail.Description ?? context.JobDetail.Key.ToString());

            // 在处理Cookie之前执行的预处理
            await BeforeProcessCookies();

            // 统一下载根开启后先校对目录：不存在或不可写直接报错并跳过，不静默回退写到别处
            var librarySetting = GetLibrarySetting();
            if (librarySetting.UnifiedRootEnabled && LibraryStorage.IsUnifiedApplicable(VideoType))
            {
                if (!LibraryFileOps.ValidateWritable(librarySetting.UnifiedRootPath, out var rootError))
                {
                    Log.Error("统一下载根不可用，已跳过本次同步：{Message}", rootError);
                    return;
                }
            }

            // 获取所有有效的Cookie
            var cookies = await GetSyncCookies();
            if (cookies == null || !cookies.Any())
            {
                Log.Information($"[{VideoType.GetDesc()}]-Cookie无效或同步开关未开启或对应类型的存储路径未设置，请检查...");
                return;
            }
            Log.Information($"[{VideoType.GetDesc()}]共发现{cookies.Count}个有效Cookie，同步开始...");

            // 遍历每个有效的Cookie，执行同步
            foreach (var cookie in cookies)
            {
                // Quartz only serializes instances of the same JobKey. Different
                // sync jobs must also share a gate before reading video/progress state.
                using var accountLease = await AccountSyncCoordinator.AcquireAsync(new[] { cookie.Id }, context.CancellationToken);
                // Cookie progress may have changed while this task was waiting.
                var current = (await GetSyncCookies()).FirstOrDefault(x => x.Id == cookie.Id);
                if (current == null) continue;
                await ProcessSyncUserCookie(current, douyinCommonService.GetConfig(), context.CancellationToken);
            }
        }

        #endregion

        #region 受保护方法

        /// <summary>
        /// 在处理Cookie之前执行的预处理操作-AOP
        /// </summary>
        /// <returns>一个表示异步操作的任务</returns>
        protected virtual Task BeforeProcessCookies() => Task.CompletedTask;

        /// <summary>
        /// 获取所有有效的Cookie
        /// 子类必须实现此方法，根据具体任务类型筛选有效的Cookie
        /// </summary>
        /// <returns>有效的Cookie列表</returns>
        protected virtual async Task<List<DouyinCookie>> GetSyncCookies()
        {
            return await douyinCookieService.GetOpendCookiesAsync(x => !string.IsNullOrWhiteSpace(x.SavePath));
        }

        /// <summary>
        /// 根据Cookie和游标获取视频数据
        /// 子类必须实现此方法，调用具体的API接口获取视频列表
        /// </summary>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="cursor">分页游标，用于获取下一页数据</param>
        /// <param name="followed">关注的人</param>
        /// <param name="cate">自定义收藏夹、合集、短剧</param>
        /// <returns>视频信息对象，包含视频列表和分页信息</returns>
        protected abstract Task<DouyinVideoInfoResponse> FetchVideoData(DouyinCookie cookie, string cursor, DouyinFollowed followed, DouyinCollectCate cate);


        /// <summary>
        /// 获取下一页数据的游标
        /// </summary>
        /// <param name="data">当前获取到的视频数据</param>
        /// <returns>下一页数据的游标</returns>
        private static string GetNextCursor(DouyinVideoInfoResponse data)
        {
            return data?.Cursor ?? (data?.MaxCursor ?? "0");
        }


        /// <summary>
        /// 创建视频保存文件夹
        /// </summary>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="item">视频信息</param>
        /// <param name="followed">关注用户</param>
        /// <param name="cate"></param>
        /// <param name="config">应用配置</param>
        /// <returns>创建的视频保存文件夹路径</returns>
        /// <summary>读取库管理设置，同一个任务实例内只查一次库。</summary>
        protected LibrarySetting GetLibrarySetting()
        {
            return librarySettingCache ??= douyinCommonService.GetLibrarySetting();
        }

        /// <summary>
        /// 按文件夹命名模板生成作品目录名；默认模板 {title} 与原有目录命名一致。
        /// </summary>
        protected string ResolveVideoFolderName(Aweme item, string displayAuthor, string remark, AppConfig config, LibrarySetting setting)
        {
            var fallback = DouyinFileNameHelper.SanitizeLinuxFileName(item?.Desc, item?.AwemeId, true);
            var resolution = string.Empty;
            try
            {
                var bitrate = item?.Video?.BitRate?.FirstOrDefault();
                if (bitrate?.PlayAddr != null)
                {
                    resolution = $"{bitrate.PlayAddr.Width}×{bitrate.PlayAddr.Height}";
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "读取分辨率失败，文件夹模板的 {resolution} 将为空");
            }

            var template = setting?.FolderNameTemplate;
            if (string.IsNullOrWhiteSpace(template))
            {
                return fallback;
            }

            var rendered = LibraryTemplate.RenderFolder(
                template,
                item?.Desc,
                displayAuthor,
                remark,
                item?.AwemeId,
                LibraryStorage.FromAwemeTimestamp(item?.CreateTime ?? 0),
                resolution,
                fallback);
            return string.IsNullOrWhiteSpace(rendered) ? fallback : rendered;
        }

        protected virtual string CreateSaveFolder(DouyinCookie cookie, Aweme item, AppConfig config, DouyinFollowed followed, DouyinCollectCate cate)
        {
            var subFolder = DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId, true);
            var folder = Path.Combine(GetStorageBasePath(cookie, config), subFolder);
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }
            else
            {
                //说明文件夹存在，检查里面有没有文件，如果已经有视频文件了，说明视频标题相同，那么应该重新创建文件夹,+id

                folder = Path.Combine(GetStorageBasePath(cookie, config), subFolder + "_" + item.AwemeId);
            }
            return folder;

        }

        protected string GetStorageBasePath(DouyinCookie cookie, AppConfig config)
        {
            var path = ResolveStorageBasePath(cookie, config);
            try
            {
                // 保存路径来自账号配置，下载前统一规范化并校验授权目录。
                return UserPathGuard.ValidateDirectory(path, "同步保存路径", mustExist: false);
            }
            catch (UserPathException ex)
            {
                Log.Error("同步保存路径不可用，已跳过本次下载：{Path}，{Reason}", path, ex.Message);
                throw;
            }
        }

        private string ResolveStorageBasePath(DouyinCookie cookie, AppConfig config)
        {
            var activeIndex = GetActiveStorageRootIndex(config);
            if (activeIndex <= 0)
            {
                return VideoType switch
                {
                    VideoTypeEnum.dy_favorite => cookie.FavSavePath,
                    VideoTypeEnum.dy_follows => cookie.UpSavePath,
                    VideoTypeEnum.dy_mix => string.IsNullOrWhiteSpace(cookie.MixPath) ? cookie.SavePath : cookie.MixPath,
                    VideoTypeEnum.dy_series => string.IsNullOrWhiteSpace(cookie.SeriesPath) ? cookie.SavePath : cookie.SeriesPath,
                    _ => cookie.SavePath
                };
            }

            var roots = ParseStorageExpansionRoots(config.StorageExpansionRoots);
            var rootIndex = activeIndex - 1;
            if (rootIndex < 0 || rootIndex >= roots.Count)
                return GetPrimaryStorageBasePath(cookie);

            var typeFolder = VideoType switch
            {
                VideoTypeEnum.dy_favorite => "favorite",
                VideoTypeEnum.dy_follows => "followed",
                VideoTypeEnum.dy_mix => "mix",
                VideoTypeEnum.dy_series => "series",
                VideoTypeEnum.dy_custom_collect => "custom-collect",
                _ => "collect"
            };
            return Path.Combine(roots[rootIndex], typeFolder, cookie.Id);
        }

        private string GetPrimaryStorageBasePath(DouyinCookie cookie) => VideoType switch
        {
            VideoTypeEnum.dy_favorite => cookie.FavSavePath,
            VideoTypeEnum.dy_follows => cookie.UpSavePath,
            VideoTypeEnum.dy_mix => string.IsNullOrWhiteSpace(cookie.MixPath) ? cookie.SavePath : cookie.MixPath,
            VideoTypeEnum.dy_series => string.IsNullOrWhiteSpace(cookie.SeriesPath) ? cookie.SavePath : cookie.SeriesPath,
            _ => cookie.SavePath
        };

        private static List<string> ParseStorageExpansionRoots(string json)
        {
            List<string> roots;
            try
            {
                roots = (JsonConvert.DeserializeObject<List<string>>(json ?? "[]") ?? new List<string>())
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }

            if (UserPathGuard.IsFnos)
            {
                // 扩展存储根目录也来自用户输入，飞牛环境下必须位于授权目录内。
                return UserPathGuard.FilterStorageExpansionRoots(roots);
            }

            return roots
                .Select(x =>
                {
                    try { return Path.GetFullPath(x); }
                    catch { return null; }
                })
                .Where(x => x != null)
                .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                .ToList();
        }

        private async Task<bool> EnsureStorageCapacityAsync(DouyinCookie cookie, AppConfig config)
        {
            var roots = ParseStorageExpansionRoots(config.StorageExpansionRoots);
            if (roots.Count == 0)
                return true;

            var thresholdBytes = Math.Max(0, config.StorageMinFreeSpaceGb) * 1024L * 1024L * 1024L;
            var currentIndex = Math.Clamp(GetActiveStorageRootIndex(config), 0, roots.Count);
            var currentPath = currentIndex == 0 ? GetPrimaryStorageBasePath(cookie) : GetStorageBasePath(cookie, config);
            var currentExpansionRoot = currentIndex == 0 ? null : roots[currentIndex - 1];
            if (HasRequiredStorageSpace(currentPath, thresholdBytes, currentExpansionRoot))
                return true;

            var rootCountIncludingPrimary = roots.Count + 1;
            for (var offset = 1; offset < rootCountIncludingPrimary; offset++)
            {
                var index = (currentIndex + offset) % rootCountIncludingPrimary;
                var expansionRoot = index == 0 ? null : roots[index - 1];
                var candidatePath = index == 0
                    ? GetPrimaryStorageBasePath(cookie)
                    : GetExpansionStorageBasePath(cookie, expansionRoot);
                if (!HasRequiredStorageSpace(candidatePath, thresholdBytes, expansionRoot))
                    continue;

                SetActiveStorageRootIndex(config, index);
                await douyinCommonService.UpdateStorageRootIndexAsync(VideoType, index);
                Log.Information("[{VideoType}]存储剩余容量低于{ThresholdGb}GB，自动切换到扩展根目录{RootIndex}: {StoragePath}", VideoType.GetDesc(), config.StorageMinFreeSpaceGb, index, candidatePath);
                return true;
            }

            Log.Information("[{VideoType}]所有存储目录剩余容量均低于阈值{ThresholdGb}GB，跳过本次下载", VideoType.GetDesc(), config.StorageMinFreeSpaceGb);
            return false;
        }

        private string GetExpansionStorageBasePath(DouyinCookie cookie, string root)
        {
            var typeFolder = VideoType switch
            {
                VideoTypeEnum.dy_favorite => "favorite",
                VideoTypeEnum.dy_follows => "followed",
                VideoTypeEnum.dy_mix => "mix",
                VideoTypeEnum.dy_series => "series",
                VideoTypeEnum.dy_custom_collect => "custom-collect",
                _ => "collect"
            };
            return Path.Combine(root, typeFolder, cookie.Id);
        }

        private int GetActiveStorageRootIndex(AppConfig config) => VideoType switch
        {
            VideoTypeEnum.dy_favorite => config.ActiveFavoriteStorageRootIndex,
            VideoTypeEnum.dy_follows => config.ActiveFollowedStorageRootIndex,
            VideoTypeEnum.dy_mix => config.ActiveMixStorageRootIndex,
            VideoTypeEnum.dy_series => config.ActiveSeriesStorageRootIndex,
            _ => config.ActiveCollectStorageRootIndex
        };

        private void SetActiveStorageRootIndex(AppConfig config, int index)
        {
            switch (VideoType)
            {
                case VideoTypeEnum.dy_favorite: config.ActiveFavoriteStorageRootIndex = index; break;
                case VideoTypeEnum.dy_follows: config.ActiveFollowedStorageRootIndex = index; break;
                case VideoTypeEnum.dy_mix: config.ActiveMixStorageRootIndex = index; break;
                case VideoTypeEnum.dy_series: config.ActiveSeriesStorageRootIndex = index; break;
                default: config.ActiveCollectStorageRootIndex = index; break;
            }
        }

        private static bool HasRequiredStorageSpace(string path, long thresholdBytes, string requiredRoot = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                if (!string.IsNullOrWhiteSpace(requiredRoot) && !Directory.Exists(requiredRoot))
                    return false;
                Directory.CreateDirectory(path);
                if (!DouyinFileUtils.HasDirectoryReadWritePermission(path))
                    return false;

                var fullPath = Path.GetFullPath(path);
                var drives = DriveInfo.GetDrives()
                    .Where(x => x.IsReady && IsSameOrChildPath(Path.GetFullPath(x.Name), fullPath))
                    .OrderByDescending(x => x.Name.Length)
                    .ToList();
                var drive = drives.FirstOrDefault() ?? new DriveInfo(Path.GetPathRoot(fullPath)!);
                return drive.IsReady && drive.AvailableFreeSpace > thresholdBytes;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsSameOrChildPath(string root, string path)
        {
            var relative = Path.GetRelativePath(root, path);
            return relative == "." || (!Path.IsPathRooted(relative)
                && relative != ".."
                && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        }

        /// <summary>
        /// 获取视频文件名,默认就用id作文件名
        /// </summary>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="item">视频信息</param>
        /// <param name="config">配置信息</param>
        /// <param name="cate"></param>
        /// <returns>生成的视频文件名</returns>
        protected virtual string GetVideoFileName(DouyinCookie cookie, Aweme item, AppConfig config, DouyinCollectCate cate)
        {
            if ((VideoType == VideoTypeEnum.dy_series || VideoType == VideoTypeEnum.dy_mix) && item.MixInfo?.Statis?.CurrentEpisode != null)
            {
                // 第一步：将 CurrentEpisode 转换为整数（兼容字符串/数字类型）
                if (int.TryParse(item.MixInfo.Statis.CurrentEpisode.ToString(), out int episodeNum))
                {
                    // 第二步：格式化数字，确保 1-9 补 0，10+ 保持原样
                    string episodeStr = episodeNum.ToString("D2");
                    return $"S01E{episodeStr}.mp4";
                }
                // 容错：如果转换失败，使用原始值（避免程序报错）
                return $"S01E{item.MixInfo.Statis.CurrentEpisode}.mp4";
            }
            else
            {
                string Format = "mp4";
                string FileHash = "";
                string Height = "";
                string Width = "";

                if (item.Video != null && item.Video.BitRate != null)
                {
                    var bitrate = item.Video.BitRate.FirstOrDefault();
                    Format = bitrate.Format;
                    FileHash = bitrate.PlayAddr.FileHash;
                    Height = bitrate.PlayAddr.Height.ToString();
                    Width = bitrate.PlayAddr.Width.ToString();
                }
                else
                {
                    //图片合成视频，参数要自己写。
                    var image = item.Images?.FirstOrDefault();
                    if (image != null)
                    {
                        FileHash = IdGener.GetGuid().ToLower().Replace("-", "");//使用随机值，避免重复
                        Height = image.Height.ToString();
                        Width = image.Width.ToString();
                    }
                }


                string fileName;
                //if (config?.UperUseViedoTitle ?? false)//优先
                //{
                //    var sampleName = DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId);
                //    var (existingName, _) = douyinVideoService.GetUperLastViedoFileName(item.Author.Uid, sampleName);
                //    fileName = string.IsNullOrWhiteSpace(existingName) ? $"{sampleName}.{Format}" : $"{existingName}.{Format}";
                //}
                //else
                //{

                if (!string.IsNullOrWhiteSpace(config.FullFollowedTitleTemplate))
                {
                    var fullName = VideoTitleGenerator.Generate(config.FullFollowedTitleTemplate, new VideoTitleDataTemplate
                    {
                        FileHash = FileHash,
                        Id = item.AwemeId,
                        ReleaseTime = DateTimeUtil.Convert10BitTimestamp(item.CreateTime),
                        Resolution = $"{Width}×{Height}",
                        VideoTitle = DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId),
                        Author = item.Author.Nickname,
                        Remark = douyinCommonService.GetFollowRemark(item.Author?.Uid) ?? string.Empty
                    }, separator: config.FollowedTitleSeparator);

                    fileName = $"{fullName}.{Format}";
                }
                else
                {
                    fileName = $"{item.AwemeId}.{Format}";
                }
                //}
                return fileName;
            }
        }
        /// <summary>
        /// 获取作者头像保存的基础路径
        /// 子类必须实现此方法，指定头像的存储位置
        /// </summary>
        /// <param name="cookie">用户Cookie</param>
        /// <returns>作者头像保存的基础路径</returns>
        protected abstract string GetAuthorAvatarBasePath(DouyinCookie cookie);

        /// <summary>
        /// 处理同步完成后的操作
        /// </summary>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="syncCount">本次同步成功的视频数量</param>
        /// <param name="followed"></param>
        /// <param name="cate"></param>
        /// <returns>一个表示异步操作的任务</returns>
        protected async Task HandleSyncCompletion(DouyinCookie cookie, int syncCount, DouyinFollowed followed = null, DouyinCollectCate cate = null)
        {
            var tag = cate?.Name ?? followed?.UperName ?? string.Empty;
            tag = !string.IsNullOrWhiteSpace(tag) ? $"-[{tag}]" : tag;

            if (VideoType != VideoTypeEnum.dy_custom_collect || cookie.UseCollectFolder)
            {
                Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]{tag},本次成功同步{syncCount}条视频");
            }

            if (cate != null)
            {
                //更新合集短剧完结状态
                await douyinCollectCateService.UpdateCate2EndStatus(cate);
            }
        }

        /// <summary>
        /// 处理单个用户Cookie的同步逻辑
        /// 负责循环获取视频数据、处理视频、保存视频信息等
        /// </summary>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="config">应用配置</param>
        /// <param name="cancellationToken">任务取消令牌</param>
        /// <returns>一个表示异步操作的任务</returns>
        protected async Task ProcessSyncUserCookie(DouyinCookie cookie, AppConfig config, CancellationToken cancellationToken)
        {
            categoryScanBudget = new CategoryScanBudget(config.BatchCount);
            customScanCompleted = false;
            try
            {
                switch (VideoType)
                {
                    case VideoTypeEnum.dy_follows:
                        if (cookie.DownFollowd)
                        {
                            Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]开始同步...");
                            //查询关注列表开启了同步的关注
                            var followElapsed = System.Diagnostics.Stopwatch.StartNew();
                            Log.Information("[{UserName}][关注]正在查询已开启作品同步且 SecUid 有效的博主", cookie.UserName);
                            var follows = await douyinFollowService.GetSyncFollows(cookie.MyUserId);
                            Log.Information("[{UserName}][关注]查询完成，待同步博主 {Count} 个，耗时 {ElapsedMs} ms", cookie.UserName, follows?.Count ?? 0, followElapsed.ElapsedMilliseconds);
                            if (follows != null && follows.Any())
                            {
                                for (var index = 0; index < follows.Count; index++)
                                {
                                    var followed = follows[index];
                                    var authorElapsed = System.Diagnostics.Stopwatch.StartNew();
                                    Log.Information("[{UserName}][关注][{AuthorName}]开始处理博主 {Index}/{Total}，全量同步 {FullSync}",
                                        cookie.UserName, followed.UperName, index + 1, follows.Count, followed.FullSync);
                                    int syncCount = 0; // 本次同步成功的视频数量
                                    string cursor = "0";
                                    bool hasMore = true;
                                    (syncCount, cursor, hasMore) = await GetAndSaveViedos(cookie, config, syncCount, cursor, hasMore, followed, cancellationToken: cancellationToken);
                                    await HandleSyncCompletion(cookie, syncCount, followed);
                                    Log.Information("[{UserName}][关注][{AuthorName}]博主处理结束 {Index}/{Total}，耗时 {ElapsedMs} ms",
                                        cookie.UserName, followed.UperName, index + 1, follows.Count, authorElapsed.ElapsedMilliseconds);

                                    if (index < follows.Count - 1)
                                    {
                                        Log.Information("[{UserName}][关注]等待请求间隔后处理下一位博主", cookie.UserName);
                                        await DelayBetweenRequestsAsync(cancellationToken);
                                    }
                                }
                            }
                            else
                            {
                                Log.Information("[{UserName}][关注]没有符合条件的博主，请检查博主作品同步开关及 SecUid", cookie.UserName);
                            }
                            Log.Information("[{UserName}][关注]本轮账号同步结束，耗时 {ElapsedMs} ms", cookie.UserName, followElapsed.ElapsedMilliseconds);
                        }
                        else
                        {
                            Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]同步未开启");
                        }
                        break;
                    case VideoTypeEnum.dy_favorite:
                        if (cookie.DownFavorite)
                        {
                            Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]开始同步...");
                            int syncCount = await SyncFavoriteCollectVideos(cookie, config, cancellationToken);
                            await HandleSyncCompletion(cookie, syncCount);
                        }
                        else
                        {
                            Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]同步未开启");
                        }
                        break;
                    case VideoTypeEnum.dy_collects:
                        if (cookie.DownCollect || cookie.UseCollectFolder)
                        {
                            var customCompleted = true;
                            if (cookie.UseCollectFolder)
                            {
                                using var custom = new DouyinCollectCustomSyncJob(douyinCookieService, douyinHttpClientService, douyinVideoService,
                                    douyinCommonService, douyinFollowService, douyinMergeVideoService, douyinCollectCateService);
                                // Already inside the per-account gate; do not enter it a second time.
                                await custom.ProcessSyncUserCookie(cookie, config, cancellationToken);
                                customCompleted = custom.customScanCompleted;
                                if (!customCompleted && cookie.DownCollect)
                                {
                                    // Default records can be promoted when failed categories recover.
                                    Log.Information("[{UserName}][默认收藏夹]自定义收藏夹尚未完成，保留断点下轮重试；本轮继续同步默认收藏，分类恢复后按收藏夹规则归档", cookie.UserName);
                                }
                            }
                            if (!cookie.DownCollect) break;
                            int syncCount = await SyncFavoriteCollectVideos(cookie, config, cancellationToken);
                            await HandleSyncCompletion(cookie, syncCount);
                            if (cookie.UseCollectFolder && customCompleted)
                                await douyinCollectCateService.ResetReadyForDefaultAsync(cookie.Id);
                        }
                        else
                        {
                            Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]同步未开启");
                        }
                        break;

                    case VideoTypeEnum.dy_mix:
                        if (cookie.DownMix)
                        {
                            await SyncCustomListVideos(cookie, config, cancellationToken);
                        }
                        else
                        {
                            Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]同步未开启");
                        }
                        break;
                    case VideoTypeEnum.dy_series:
                        if (cookie.DownSeries)
                            await SyncCustomListVideos(cookie, config, cancellationToken);
                        else
                        {
                            Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]同步未开启");
                        }
                        break;
                    case VideoTypeEnum.dy_custom_collect:
                        if (cookie.UseCollectFolder)
                            await SyncCustomListVideos(cookie, config, cancellationToken);
                        else
                        {
                            Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]同步未开启");
                        }
                        break;
                    case VideoTypeEnum.ImageVideo:
                    default:
                        break;
                }


            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"[{cookie.UserName}][{VideoType.GetDesc()}]同步出错!!!,{ex.StackTrace}");
            }
        }

        /// <summary>
        /// 收藏和点赞按两条边界处理：每次从第一页追到上次边界以发现新增内容；
        /// 未开启“仅新视频”时，再从已保存的历史游标继续补齐旧视频。
        /// </summary>
        private async Task<int> SyncFavoriteCollectVideos(DouyinCookie cookie, AppConfig config, CancellationToken cancellationToken)
        {
            var isFavorite = VideoType == VideoTypeEnum.dy_favorite;
            var cursor = isFavorite ? cookie.FavoritePageCursor : cookie.CollectPageCursor;
            var boundary = isFavorite ? cookie.FavoriteBoundaryAwemeId : cookie.CollectBoundaryAwemeId;
            var backfillCompleted = isFavorite ? cookie.FavoriteBackfillCompleted : cookie.CollectBackfillCompleted;
            var syncCount = 0;
            var firstPageNextCursor = string.Empty;
            var candidateBoundary = string.Empty;
            var reachedBoundary = false;
            var firstPage = true;

            // 增量检查永远从最新页开始；只扫到上次确认的边界，不重扫完整历史。
            var headCursor = "0";
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var data = await FetchVideoData(cookie, headCursor, null, null);
                if (data?.AwemeList == null || data.AwemeList.Count == 0)
                {
                    reachedBoundary = true;
                    break;
                }

                var nextCursor = GetNextCursor(data);
                var hasNextPage = data.HasMore == 1 && !string.IsNullOrWhiteSpace(nextCursor) && nextCursor != headCursor;
                if (firstPage)
                {
                    firstPageNextCursor = hasNextPage ? nextCursor : string.Empty;
                    candidateBoundary = data.AwemeList.LastOrDefault()?.AwemeId;
                }

                var boundaryIndex = string.IsNullOrWhiteSpace(boundary)
                    ? -1
                    : data.AwemeList.FindIndex(x => x.AwemeId == boundary);
                var pageItems = boundaryIndex >= 0
                    ? data.AwemeList.Take(boundaryIndex).ToList()
                    : data.AwemeList;

                if (pageItems.Count > 0)
                {
                    var pageData = new DouyinVideoInfoResponse
                    {
                        AwemeList = pageItems,
                        StatusCode = data.StatusCode
                    };
                    var (videos, pageSyncCount) = await ProcessVideoList(syncCount, cookie, pageData, config, completePage: true);
                    if (videos.Count > 0 && await SaveVideos(cookie, videos) == 0)
                    {
                        Log.Debug("[{UserName}][{VideoType}]视频信息保存失败，本页游标保持不变", cookie.UserName, VideoType.GetDesc());
                        return syncCount;
                    }
                    syncCount += pageSyncCount;
                }

                if (boundaryIndex >= 0)
                {
                    reachedBoundary = true;
                    break;
                }

                // 首次同步没有旧边界：以第一页末尾建立边界，避免“仅新视频”首次扫完整个历史。
                if (firstPage && string.IsNullOrWhiteSpace(boundary))
                {
                    reachedBoundary = true;
                    break;
                }

                if (!hasNextPage)
                {
                    reachedBoundary = true;
                    break;
                }

                if (syncCount >= Math.Max(1, config.BatchCount))
                    break;

                firstPage = false;
                headCursor = nextCursor;
                await DelayBetweenRequestsAsync(cancellationToken, 2, 9);
            }

            if (reachedBoundary)
            {
                if (!string.IsNullOrWhiteSpace(candidateBoundary))
                    boundary = candidateBoundary;

                // 建立历史补齐起点：第一页之后。已完成状态下不再重新扫描旧历史。
                if (string.IsNullOrWhiteSpace(cursor) && !backfillCompleted)
                    cursor = firstPageNextCursor;

                await SaveFavoriteCollectProgress(cookie, cursor, boundary, backfillCompleted, isFavorite);
            }

            if (config.OnlySyncNew || backfillCompleted || syncCount >= Math.Max(1, config.BatchCount) || string.IsNullOrWhiteSpace(cursor))
                return syncCount;

            // 历史补齐从上次完整处理的页之后继续。游标只在整页保存成功后推进。
            while (!string.IsNullOrWhiteSpace(cursor))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var requestCursor = cursor;
                var data = await FetchVideoData(cookie, requestCursor, null, null);
                if (data?.AwemeList == null || data.AwemeList.Count == 0)
                {
                    cursor = string.Empty;
                    backfillCompleted = true;
                    await SaveFavoriteCollectProgress(cookie, cursor, boundary, backfillCompleted, isFavorite);
                    break;
                }

                var (videos, pageSyncCount) = await ProcessVideoList(syncCount, cookie, data, config, completePage: true);
                if (videos.Count > 0 && await SaveVideos(cookie, videos) == 0)
                {
                    Log.Debug("[{UserName}][{VideoType}]视频信息保存失败，本页游标保持不变", cookie.UserName, VideoType.GetDesc());
                    break;
                }
                syncCount += pageSyncCount;

                var nextCursor = GetNextCursor(data);
                var hasNextPage = data.HasMore == 1 && !string.IsNullOrWhiteSpace(nextCursor) && nextCursor != requestCursor;
                if (!hasNextPage)
                {
                    if (data.HasMore == 1 && nextCursor == requestCursor)
                        Log.Debug("[{UserName}][{VideoType}]接口返回了重复游标 {Cursor}，停止本轮历史补齐", cookie.UserName, VideoType.GetDesc(), requestCursor);

                    cursor = string.Empty;
                    backfillCompleted = true;
                }
                else
                {
                    cursor = nextCursor;
                }

                await SaveFavoriteCollectProgress(cookie, cursor, boundary, backfillCompleted, isFavorite);
                if (backfillCompleted || syncCount >= Math.Max(1, config.BatchCount))
                    break;

                await DelayBetweenRequestsAsync(cancellationToken, 2, 9);
            }

            return syncCount;
        }

        private Task<bool> SaveFavoriteCollectProgress(DouyinCookie cookie, string cursor, string boundary, bool backfillCompleted, bool isFavorite)
        {
            if (isFavorite)
            {
                cookie.FavoritePageCursor = cursor;
                cookie.FavoriteBoundaryAwemeId = boundary;
                cookie.FavoriteBackfillCompleted = backfillCompleted;
                return douyinCookieService.UpdateFavoriteSyncProgress(cookie.Id, cursor, boundary, backfillCompleted);
            }

            cookie.CollectPageCursor = cursor;
            cookie.CollectBoundaryAwemeId = boundary;
            cookie.CollectBackfillCompleted = backfillCompleted;
            return douyinCookieService.UpdateCollectSyncProgress(cookie.Id, cursor, boundary, backfillCompleted);
        }
        /// <summary>
        /// 同步下载自定义收藏夹、合集、短剧
        /// </summary>
        /// <param name="cookie"></param>
        /// <param name="config"></param>
        /// <param name="cancellationToken"></param>
        /// <returns></returns>
        private async Task SyncCustomListVideos(DouyinCookie cookie, AppConfig config, CancellationToken cancellationToken)
        {
            var cates = await douyinCollectCateService.GetSyncCates(cookie.Id, VideoType);
            var budget = categoryScanBudget ??= new CategoryScanBudget(config.BatchCount);
            customScanCompleted = true;
            var hadFailures = false;
            foreach (var cate in cates.OrderBy(x => x.SyncLastScannedAt ?? DateTime.MinValue).ThenBy(x => x.Id))
            {
                if (VideoType == VideoTypeEnum.dy_custom_collect && cookie.DownCollect && cate.SyncReadyForDefault) continue;
                if (!budget.Available) { customScanCompleted = false; break; }
                var syncCount = 0;
                var categoryComplete = false;
                try
                {
                    syncCount = await CategoryIncrementalSync.RunAsync(cate, budget,
                        cursor => FetchVideoData(cookie, cursor, null, cate),
                        async data =>
                        {
                            var (videos, count) = await ProcessVideoList(0, cookie, data, config, cate: cate, completePage: true);
                            var saved = videos.Count == 0 || await SaveVideos(cookie, videos) == videos.Count;
                            if (saved)
                            {
                                var queued = await douyinVideoService.QueueAutomaticAudioExportsAsync(cate, data.AwemeList.Select(x => x.AwemeId));
                                if (queued > 0) Log.Information("[{CategoryName}]自动创建 {Count} 个音频导出任务，保留原视频", cate.Name, queued);
                            }
                            var success = saved && !pageHadDownloadFailures;
                            if (!success)
                            {
                                hadFailures = true;
                                Log.Information("[{UserName}][{Type}][{CategoryName}]本页处理失败，保留断点：入库成功 {Saved}，存在下载失败 {DownloadFailed}",
                                    cookie.UserName, VideoType.GetDesc(), cate.Name, saved, pageHadDownloadFailures);
                            }
                            return new CategoryIncrementalSync.PageResult(success, saved ? count : 0);
                        },
                        () => douyinCollectCateService.SaveSyncProgressAsync(cate), GetNextCursor,
                        () => DelayBetweenRequestsAsync(cancellationToken, 2, 9), cancellationToken,
                        complete => categoryComplete = complete);
                    await HandleSyncCompletion(cookie, syncCount, null, cate);
                    if (VideoType == VideoTypeEnum.dy_custom_collect && categoryComplete)
                        await douyinCollectCateService.MarkReadyForDefaultAsync(cate.Id);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    hadFailures = true;
                    Log.Information("[{UserName}][{Type}][{CategoryName}]分类同步暂停并保留断点，分类ID {CategoryId}，头部游标 {HeadCursor}，历史游标 {HistoryCursor}，原因 {Reason}",
                        cookie.UserName, VideoType.GetDesc(), cate.Name, cate.Id, cate.SyncHeadCursor, cate.SyncHistoryCursor, ex.Message);
                    Log.Warning(ex, "分类同步暂停并保留断点 {CategoryId} {CategoryName}", cate.Id, cate.Name);
                }
                customScanCompleted &= categoryComplete;
                // Only update fairness metadata here, never persist an uncommitted progress transition.
                await douyinCollectCateService.TouchSyncScanAsync(cate.Id);
            }
            var status = hadFailures ? "部分分类处理失败，未完成部分下轮重试"
                : customScanCompleted ? "已完成本轮扫描"
                : budget.LimitReason is string reason ? $"{reason}，未完成部分下轮续扫"
                : "仍有分类未完成，下轮继续扫描";
            Log.Information("[{UserName}][{Type}]本轮分类扫描结束：累计扫描 {Pages} 页，下载 {Downloads} 条；{Status}", cookie.UserName, VideoType.GetDesc(), budget.Pages, budget.Downloads, status);
        }
        private async Task<(int syncCount, string cursor, bool hasMore)> GetAndSaveViedos(DouyinCookie cookie, AppConfig config, int syncCount, string cursor, bool hasMore, DouyinFollowed followed = null, DouyinCollectCate cate = null, CancellationToken cancellationToken = default)
        {
            // 循环获取视频数据
            while (hasMore)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // 获取视频数据
                var pageElapsed = System.Diagnostics.Stopwatch.StartNew();
                if (VideoType == VideoTypeEnum.dy_follows)
                    Log.Information("[{UserName}][关注][{AuthorName}]正在请求作品列表，RequestCursor={Cursor}", cookie.UserName, followed?.UperName, cursor);
                var data = await FetchVideoData(cookie, cursor, followed, cate);
                if (VideoType == VideoTypeEnum.dy_follows)
                {
                    if (data == null)
                        Log.Information("[{UserName}][关注][{AuthorName}]作品列表请求返回，耗时 {ElapsedMs} ms，接口响应为空",
                            cookie.UserName, followed?.UperName, pageElapsed.ElapsedMilliseconds);
                    else
                        Log.Information("[{UserName}][关注][{AuthorName}]作品列表请求返回，耗时 {ElapsedMs} ms，StatusCode={StatusCode}，VideoCount={VideoCount}，HasMore={HasMore}，Cursor={Cursor}，MaxCursor={MaxCursor}",
                            cookie.UserName, followed?.UperName, pageElapsed.ElapsedMilliseconds, data.StatusCode, data.AwemeList?.Count, data.HasMore, data.Cursor, data.MaxCursor);
                }
                if (data == null || data.AwemeList == null || !data.AwemeList.Any())
                {
                    Serilog.Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]-[{followed?.UperName ?? cate?.Name}] 没有发布新的视频");
                    break;
                }

                if (data.StatusCode == 0 && cookie.StatusMsg != "正常")
                {
                    cookie.StatusCode = data.StatusCode;
                    cookie.StatusMsg = "正常";
                    await douyinCookieService.UpdateAsync(cookie);
                }
                // 获取下一页游标
                cursor = GetNextCursor(data);

                // 默认只获取关注博主的最新一页，只有显式开启 FullSync 才继续翻页。
                hasMore = ShouldContinueSync(data, followed, config);

                // 处理视频列表
                if (VideoType == VideoTypeEnum.dy_follows)
                    Log.Information("[{UserName}][关注][{AuthorName}]开始处理本页视频（去重、文件检查及下载）", cookie.UserName, followed?.UperName);
                (List<DouyinVideo> videos, int syncCountx) = await ProcessVideoList(syncCount, cookie, data, config, followed, cate);
                if (videos != null && videos.Any())
                {
                    // 保存视频信息到数据库
                    await SaveVideos(cookie, videos);
                    videos.Clear();
                }

                syncCount += syncCountx;
                if (VideoType == VideoTypeEnum.dy_follows)
                    Log.Information("[{UserName}][关注][{AuthorName}]本页处理结束，累计下载 {Count} 条，本页耗时 {ElapsedMs} ms", cookie.UserName, followed?.UperName, syncCount, pageElapsed.ElapsedMilliseconds);

                if (IsSyncLimitReached(cookie, config, syncCount, cate, followed))
                {
                    break;
                }
                if (hasMore)
                {
                    await DelayBetweenRequestsAsync(cancellationToken, 2, 9);
                }
            }

            return (syncCount, cursor, hasMore);
        }

        private bool ShouldContinueSync(DouyinVideoInfoResponse data, DouyinFollowed followed, AppConfig config)
        {
            if (data?.HasMore != 1)
            {
                return false;
            }

            if (VideoType == VideoTypeEnum.dy_follows)
            {
                return followed?.FullSync == true;
            }

            if (VideoType == VideoTypeEnum.dy_collects || VideoType == VideoTypeEnum.dy_favorite)
            {
                return !config.OnlySyncNew;
            }

            return true;
        }

        private Task DelayBetweenRequestsAsync(CancellationToken cancellationToken, int minSeconds = 1, int maxSeconds = 3)
        {
            return Task.Delay(TimeSpan.FromSeconds(_random.Next(minSeconds, maxSeconds + 1)), cancellationToken);
        }


        /// <summary>
        /// 检查是否达到同步批次上限且满足状态条件，需要终止循环
        /// </summary>
        /// <param name="cookie">抖音Cookie</param>
        /// <param name="config">同步配置</param>
        /// <param name="syncCount">已同步数量</param>
        /// <param name="cate"></param>
        /// <param name="followed"></param>
        /// <returns>是否需要终止循环</returns>
        private bool IsSyncLimitReached(DouyinCookie cookie, AppConfig config, int syncCount, DouyinCollectCate cate, DouyinFollowed followed)
        {
            if (cate != null && cate.CateType != VideoTypeEnum.dy_custom_collect)
            {
                if (syncCount >= 30)
                {
                    Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]:本次同步数量{syncCount}，等下次任务继续同步");
                    return true;
                }

            }
            else
            {
                if (syncCount >= config.BatchCount)
                {
                    Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]:本次同步数量{syncCount}，已达配置上限{config.BatchCount}，等下次任务继续同步");
                    return true;
                }

            }
            if (VideoType == VideoTypeEnum.dy_collects || VideoType == VideoTypeEnum.dy_favorite)
                return config.OnlySyncNew;

            return VideoType == VideoTypeEnum.dy_follows && !followed.FullSync;

            //// 获取当前视频类型对应的状态判断逻辑
            //if (!_syncStatusCheckMap.TryGetValue(VideoType, out var isSyncCompleted))
            //{
            //    //Log.Information($"[{VideoType.GetVideoTypeDesc()}]无匹配的同步状态判断规则，不终止循环");
            //    return false;
            //}

            //// 状态满足则记录日志并返回「终止循环」
            //if (isSyncCompleted.Invoke(cookie))
            //{
            //    Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]本次同步达到上限{config.BatchCount}，停止同步!!!");
            //    return true;
            //}

        }
        /// <summary>
        /// 遍历视频列表，分别处理每个视频和图片集
        /// </summary>
        /// <param name="syncCount1"></param>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="data">视频信息对象</param>
        /// <param name="config">应用配置</param>
        /// <param name="followed">关注的</param>
        /// <param name="cate">收藏夹、合集、短剧</param>
        /// <returns>处理后的视频实体列表</returns>
        protected async Task<(List<DouyinVideo> videos, int currentCount)> ProcessVideoList(int syncCount1, DouyinCookie cookie, DouyinVideoInfoResponse data, AppConfig config, DouyinFollowed followed = null, DouyinCollectCate cate = null, bool completePage = false)
        {
            pageHadDownloadFailures = false;
            int syncCount = 0;
            var videos = new List<DouyinVideo>();
            var awemeIds = data.AwemeList
                .Select(x => x.AwemeId)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct()
                .ToList();
            var authorIds = data.AwemeList
                .Select(x => x.AuthorUserId.ToString())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct()
                .ToList();

            // 每页批量预取，避免在 HDD 上为每条视频发起多次 SQLite 随机查询。
            var deletedAwemeIds = await douyinCommonService.GetDeletedVideoIds(awemeIds, cookie.Id, VideoType);
            var existingVideos = (await douyinVideoService.GetByAwemeIds(awemeIds))
                .GroupBy(x => x.AwemeId)
                .ToDictionary(x => x.Key, x => x.First());
            var followedByAuthorId = (await douyinFollowService.GetByUperIds(authorIds, cookie.MyUserId))
                .GroupBy(x => x.UperId)
                .ToDictionary(x => x.Key, x => x.First());

            foreach (var item in data.AwemeList.GroupBy(x => x.AwemeId).Select(x => x.First()))
            {
                //if (item.AwemeId != "7321309610927770930")
                //{
                //    continue;
                //}
                //if (!item.Desc.Contains("抖音各种隐藏功能，每个都好用到离谱#抖音#隐藏功能"))
                //{
                //    continue;
                //}

                //判断视频是否是强制删除且不再下载的视频
                if (deletedAwemeIds.Contains(item.AwemeId))
                {
                    //Log.Information($"[{VideoType.GetVideoTypeDesc()}]-视频-{item.AwemeId}-[{item.Desc}]已被标记为强制删除，跳过下载");
                    continue;
                }

                // 查询数据库中是否已存在该视频（通过 AwemeId 唯一标识）
                existingVideos.TryGetValue(item.AwemeId, out var exitVideo);

                // Record-only skips must not touch the filesystem. Promotion is an explicit storage change.
                if (exitVideo != null && config.SkipFileExistenceCheck
                    && !(cookie.UseCollectFolder && VideoType == VideoTypeEnum.dy_custom_collect && exitVideo.ViedoType == VideoTypeEnum.dy_collects))
                    continue;
                var existingFileExists = exitVideo != null
                    && !string.IsNullOrWhiteSpace(exitVideo.VideoSavePath)
                    && File.Exists(exitVideo.VideoSavePath);

                bool Goon = AutoDistinct(config, exitVideo, cookie, existingFileExists);
                if (!Goon)
                {
                    continue;
                }

                if (!await EnsureStorageCapacityAsync(cookie, config))
                { pageHadDownloadFailures = true; continue; }

                if (exitVideo != null && !existingFileExists && (exitVideo.OnlyImgOrOnlyMp3 || (exitVideo.VideoUrl == "/" && exitVideo.IsMergeVideo == 1)))
                    continue;
                if (exitVideo != null) pendingReplacements.TryAdd(item.AwemeId, exitVideo);
                followedByAuthorId.TryGetValue(item.AuthorUserId.ToString(), out var uper);
                var itemFollowed = followed;
                if (uper != null && uper.FullSync)
                {
                    itemFollowed ??= uper;
                }
                // 处理单个视频
                var video = await ProcessSingleVideo(cookie, item, config, itemFollowed, cate, exitVideo);
                if (video != null)
                {
                    videos.Add(video);
                    existingVideos[item.AwemeId] = video;
                    syncCount++;

                    if (!completePage && syncCount + syncCount1 >= config.BatchCount)
                    {
                        return (videos, syncCount);
                    }
                }
                else
                {
                    //处理多个视频-组合的图文视频--类似动图。
                    List<DouyinMergeVideoDto> dynamicVideoUrls = new List<DouyinMergeVideoDto>();
                    // 当需要下载动态视频时，获取其他URL
                    if (config.DownDynamicVideo && item.Images != null && item.Images.Count > 0)
                    {
                        foreach (var img in item.Images)
                        {
                            if (img.DynamicVideo?.BitRate?.Count > 0)
                            {
                                foreach (var btv in img.DynamicVideo.BitRate)
                                {
                                    var targetUrl = btv.PlayAddr?.UrlList?.FirstOrDefault(x => x.StartsWith("https://www.douyin.com/aweme/v1/play"));
                                    if (targetUrl != null)
                                    {
                                        var height = btv.PlayAddr?.Height ?? 1920;
                                        var width = btv.PlayAddr?.Width ?? 1080;
                                        DouyinMergeVideoDto info = new DouyinMergeVideoDto
                                        {
                                            Path = targetUrl,
                                            Height = height,
                                            Width = width
                                        };
                                        dynamicVideoUrls.Add(info);
                                    }
                                }
                            }
                        }
                    }

                    // 处理核心逻辑
                    if (dynamicVideoUrls.Count > 0)
                    {
                        // 处理动态视频
                        var dynamicVideo = await ProcessDynamicVideo(dynamicVideoUrls, cookie, item, config, itemFollowed, cate, exitVideo);
                        if (dynamicVideo != null)
                        {
                            if (!string.IsNullOrEmpty(dynamicVideo.DynamicVideos))
                            {
                                var dynamicVideos = JsonConvert.DeserializeObject<List<DouyinMergeVideoDto>>(dynamicVideo.DynamicVideos);
                                Log.Information($"{GetDownloadLogPrefix(cookie, item, cate)}-动态视频[{item.Desc}]，下载成功 ,共{dynamicVideos?.Count}个视频...");
                                if (dynamicVideos != null && dynamicVideos.Count > 0)
                                {

                                    var savePath = DouyinFileNameHelper.RemoveNumberSuffix(dynamicVideo.VideoSavePath);

                                    //音频文件下载地址
                                    var mp3Url = item?.Music?.PlayUrl?.UrlList?.FirstOrDefault();


                                    var (mp4Path, mp3Path) = await douyinMergeVideoService.MergeMultipleVideosAsync(dynamicVideos, mp3Url, savePath, cookie.Cookies);
                                    if (!string.IsNullOrWhiteSpace(mp4Path))
                                    {
                                        if (File.Exists(mp4Path))
                                        {
                                            dynamicVideo.VideoSavePath = mp4Path;
                                            if (!config.KeepDynamicVideo)
                                            {
                                                if (File.Exists(mp3Path))
                                                {
                                                    File.Delete(mp3Path);
                                                }
                                                //不保留原视频-删除
                                                foreach (var opath in dynamicVideos)
                                                {
                                                    if (File.Exists(opath.Path))
                                                        File.Delete(opath.Path);
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            //动态视频生成nfo
                            if (!string.IsNullOrWhiteSpace(dynamicVideo.DynamicVideos))
                            {
                                var kept = JsonConvert.DeserializeObject<List<DouyinMergeVideoDto>>(dynamicVideo.DynamicVideos);
                                var merged = !kept.Any(x => WorkFileInventory.PathComparer.Equals(x.Path, dynamicVideo.VideoSavePath)) && File.Exists(dynamicVideo.VideoSavePath);
                                if (!config.KeepDynamicVideo && merged) { dynamicVideo.DynamicVideos = null; dynamicVideo.SavedFiles = null; }
                                else dynamicVideo.SavedFiles = JsonConvert.SerializeObject(kept.Select(x => x.Path).Where(File.Exists));
                            }
                            WorkFileInventory.Refresh(dynamicVideo);
                            if (cate != null && (VideoType == VideoTypeEnum.dy_mix || VideoType == VideoTypeEnum.dy_series))
                            {
                                NfoFileGenerator.GenerateVideoNfoFile(config.CloseNfo, dynamicVideo, cate.Name);
                            }
                            else
                            {
                                NfoFileGenerator.GenerateVideoNfoFile(config.CloseNfo, dynamicVideo);
                            }
                            videos.Add(dynamicVideo);
                            existingVideos[item.AwemeId] = dynamicVideo;
                            syncCount++;
                            if (!completePage && syncCount + syncCount1 >= config.BatchCount)
                            {
                                return (videos, syncCount);
                            }
                        }
                        else
                        {
                            Log.Information($"{GetDownloadLogPrefix(cookie, item, cate)}-动态视频[{item.Desc}]，下载失败...");
                        }
                    }
                    else
                    {
                        // 处理图文视频逻辑
                        if (config.DownImageVideo || config.DownMp3 || config.DownImage)
                        {
                            var mergevideo = await ProcessImageSetAndMergeToVideo(cookie, item, config, itemFollowed, cate, exitVideo);
                            if (mergevideo != null)
                            {
                                videos.Add(mergevideo);
                                existingVideos[item.AwemeId] = mergevideo;
                                syncCount++;
                                if (!completePage && syncCount + syncCount1 >= config.BatchCount)
                                {
                                    return (videos, syncCount);
                                }
                            }
                        }
                    }
                }
                var graphicIntentionallyDisabled = item.Images?.Count > 0 && !config.DownImageVideo && !config.DownImage && !config.DownMp3 && !config.DownDynamicVideo;
                if (!graphicIntentionallyDisabled && !videos.Any(x => x.AwemeId == item.AwemeId))
                {
                    pageHadDownloadFailures = true;
                    Log.Information("[{UserName}][{Type}][{CategoryName}]视频未能完成处理，视频ID {AwemeId}，标题 {Title}，保留当前页等待重试",
                        cookie.UserName, VideoType.GetDesc(), cate?.Name, item.AwemeId, item.Desc);
                }
            }
            return (videos, syncCount);
        }

        private bool AutoDistinct(AppConfig config, DouyinVideo exitVideo, DouyinCookie cookie, bool existingFileExists)
            => VideoDuplicatePolicy.ShouldDownload(config, exitVideo, cookie, VideoType, existingFileExists);
        private static void DeleteOldVideo(
     DouyinVideo video)
        {
            if (video == null ||
                string.IsNullOrWhiteSpace(
                    video.VideoSavePath))
            {
                return;
            }

            string videoPath;
            try
            {
                videoPath = UserPathGuard.ValidateFile(video.VideoSavePath, "视频保存路径", mustExist: false);
            }
            catch (UserPathException ex)
            {
                Log.Warning("跳过不安全的旧视频文件删除：{Reason}", ex.Message);
                return;
            }

            if (File.Exists(videoPath))
            {
                File.Delete(videoPath);
            }

            // 删除当前剧集自己的 NFO
            string episodeNfo =
                Path.ChangeExtension(videoPath, ".nfo");

            if (File.Exists(episodeNfo))
            {
                File.Delete(episodeNfo);
            }

            /*
             * 合集和短剧的 poster.jpg、tvshow.nfo、
             * .actors 是目录共享文件，不能在删除一集时删除。
             */
            if (video.ViedoType != VideoTypeEnum.dy_mix &&
                video.ViedoType != VideoTypeEnum.dy_series)
            {
                if (!string.IsNullOrWhiteSpace(
                        video.VideoCoverSavePath) &&
                    File.Exists(video.VideoCoverSavePath))
                {
                    try
                    {
                        File.Delete(UserPathGuard.ValidateFile(
                            video.VideoCoverSavePath, "封面路径", mustExist: false));
                    }
                    catch (UserPathException ex)
                    {
                        Log.Warning("跳过不安全的封面文件删除：{Reason}", ex.Message);
                    }
                }
            }

            string directory =
                Path.GetDirectoryName(videoPath);

            // 只能删除真正的空目录，绝对不能递归删除
            if (!string.IsNullOrWhiteSpace(directory) &&
                Directory.Exists(directory) &&
                !Directory
                    .EnumerateFileSystemEntries(directory)
                    .Any())
            {
                Directory.Delete(
                    directory,
                    recursive: false
                );
            }
        }

        protected string ResolveVideoFileNameCollision(string saveFolder, string fileName, string awemeId, DouyinVideo existingVideo = null)
        {
            var nameWithoutExtension = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            var candidateFileName = fileName;
            var index = 1;

            while (File.Exists(Path.Combine(saveFolder, candidateFileName)))
            {
                var candidatePath = Path.GetFullPath(Path.Combine(saveFolder, candidateFileName));
                var isSameVideo = existingVideo != null
                    && string.Equals(existingVideo.AwemeId, awemeId, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(existingVideo.VideoSavePath)
                    && string.Equals(
                        Path.GetFullPath(existingVideo.VideoSavePath),
                        candidatePath,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

                if (isSameVideo)
                    return candidateFileName;

                if (index > 3)
                {
                    var uniqueFileName = $"{nameWithoutExtension}_{awemeId}_{Guid.NewGuid():N}{extension}";
                    if (File.Exists(Path.Combine(saveFolder, uniqueFileName)))
                        throw new IOException($"无法为视频 {awemeId} 生成唯一文件名");
                    return uniqueFileName;
                }

                var suffix = index == 1 ? $"_{awemeId}" : $"_{awemeId}_{index}";
                candidateFileName = $"{nameWithoutExtension}{suffix}{extension}";
                index++;
            }

            return candidateFileName;
        }

        /// <summary>
        /// 处理单个视频--正常的收藏喜欢关注的 视频
        /// 负责下载视频、封面、头像，生成NFO文件，创建视频实体等
        /// </summary>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="item">视频信息</param>
        /// <param name="config">应用配置</param>
        /// <param name="followed">关注</param>
        /// <param name="cate"></param>
        /// <returns>处理后的视频实体，如果处理失败则为null</returns>
        protected async Task<DouyinVideo> ProcessSingleVideo(DouyinCookie cookie, Aweme item, AppConfig config, DouyinFollowed followed = null, DouyinCollectCate cate = null, DouyinVideo existingVideo = null)
        {
            // 检查视频数据是否有效
            if (!IsAwemeValid(item)) return null;
            // 获取视频最佳下载地址
            var v = GetBestMatchedVideoUrl(item, config);

            if (v == null)
            {
                Serilog.Log.Error($"[{cookie.UserName}][{VideoType.GetDesc()}][{item.Desc}]未获取到下载地址");
                return null;
            }

            string videoUrl = null;
            var targetQuality = followed?.DownloadOriginalQuality == true ? 0 : config?.VideoQuality ?? 0;

            // 1. 若配置为原画优先(0)，优先拼装官方 302 无水印发布原画直链 (方案 A)
            if (targetQuality == 0)
            {
                var uri = item.Video?.PlayAddr?.Uri ?? v?.PlayAddr?.Uri ?? item.Video?.BitRate?.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x?.PlayAddr?.Uri))?.PlayAddr?.Uri;
                if (!string.IsNullOrWhiteSpace(uri))
                {
                    videoUrl = $"https://www.iesdouyin.com/aweme/v1/play/?video_id={uri}&ratio=default&watermark=0&source=PackSourceEnum_PUBLISH";
                    Log.Debug($"{item.Desc},原画={videoUrl}");
                }
            }

            // 2. 若未走 302 或未获取到 uri，使用按画质和编码档位精准筛选出的直链 (方案 B)
            if (string.IsNullOrWhiteSpace(videoUrl))
            {
                videoUrl = v.PlayAddr?.UrlList?.Where(x => !string.IsNullOrEmpty(x))?.FirstOrDefault();
            }

            if (string.IsNullOrWhiteSpace(videoUrl))
            {
                Serilog.Log.Error($"[{cookie.UserName}][{VideoType.GetDesc()}]未获取到下载地址");
                return null;
            }
            // 创建保存文件夹
            var saveFolder = CreateSaveFolder(cookie, item, config, followed, cate);
            // 获取视频文件名
            var fileName = ResolveVideoFileNameCollision(saveFolder, GetVideoFileName(cookie, item, config, cate), item.AwemeId, existingVideo);
            // 拼接视频保存路径
            var savePath = Path.Combine(saveFolder, fileName);
            var savePath2 = Path.Combine(saveFolder, DateTime.Now.Ticks + ".mp4");

            // 如果文件已存在，跳过
            if (File.Exists(savePath))
            {
                //Log.Information($"[{VideoType.GetVideoTypeDesc()}]-视频[{DouyinFileNameHelper.SanitizePath(item.Desc)}]已存在，跳过下载.");
                return null;
            }

            Log.Information($"{GetDownloadLogPrefix(cookie, item, cate)}-视频[{DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId)}]开始下载...");
            // 随机延迟
            await Task.Delay(_random.Next(1, 4) * 1000);

            // 下载视频
            var (Success, _) = await douyinHttpClientService.DownloadAsync(videoUrl, savePath, cookie.Cookies);
            if (!Success)
            {
                Log.Error($"{GetDownloadLogPrefix(cookie, item, cate)}-视频[{DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId)}]下载失败!!!");

                (bool flowControl, DouyinVideo value) = await SwitchOtherUrlAddressDown(cookie, item, videoUrl, savePath);
                if (!flowControl)
                {
                    return value;
                }
            }
            else
            {
                Log.Information($"{GetDownloadLogPrefix(cookie, item, cate)}-视频[{DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId)}]下载完成.");
            }
            // 下载视频封面
            var coverSavePath = await DownVideoCover(item, savePath, cookie, cate, config);
            // 下载作者头像
            var avatarSavePath = await DownAuthorAvatar(cookie, item, config);

            // 创建视频实体
            return await CreateVideoEntity(config, cookie, item, v, savePath, coverSavePath, avatarSavePath, null, cate);
        }

        private static VideoBitRate GetBestMatchedVideoUrl(Aweme item, AppConfig config)
        {
            if (item?.Video?.BitRate == null || !item.Video.BitRate.Any())
                return null;

            var preferredH265 = config?.VideoEncoder == 265;
            var targetQuality = config?.VideoQuality ?? 0; // 0=原画, 1080=1080P超清, 720=720P高清

            var validStreams = item.Video.BitRate
                .Where(v => v != null && v.PlayAddr?.UrlList?.Any(url => !string.IsNullOrWhiteSpace(url)) == true)
                .ToList();

            if (!validStreams.Any()) return null;

            VideoBitRate MatchStream(bool useH265, int quality)
            {
                var query = validStreams.Where(v => v.IsH265 == (useH265 ? 1 : 0));

                if (quality == 1080)
                {
                    var hit = query.Where(v => v.QualityType == 2 || v.PlayAddr.Height >= 1080 || v.PlayAddr.Width >= 1080)
                                   .OrderByDescending(v => v.BitRateValue)
                                   .FirstOrDefault();
                    if (hit != null) return hit;
                }
                else if (quality == 720)
                {
                    var hit = query.Where(v => v.QualityType == 1 ||
                                               ((v.PlayAddr.Height >= 720 && v.PlayAddr.Height < 1080) ||
                                                (v.PlayAddr.Width >= 720 && v.PlayAddr.Width < 1080)))
                                   .OrderByDescending(v => v.BitRateValue)
                                   .FirstOrDefault();
                    if (hit != null) return hit;
                }

                // 原画或该档位未指定时：返回该编码下码率最高项
                return query.OrderByDescending(v => v.BitRateValue).FirstOrDefault();
            }

            // 优先按用户所选编码和画质匹配，若拿不到（例如无265），严格保证自动回退到264
            return MatchStream(preferredH265, targetQuality)
                ?? MatchStream(!preferredH265, targetQuality)
                ?? validStreams.OrderByDescending(v => v.BitRateValue).FirstOrDefault();
        }

        /// <summary>
        /// 动态视频处理
        /// </summary>
        /// <param name="dynamicUrls"></param>
        /// <param name="cookie"></param>
        /// <param name="item"></param>
        /// <param name="config"></param>
        /// <param name="followed"></param>
        /// <param name="cate"></param>
        /// <returns></returns>
        protected async Task<DouyinVideo> ProcessDynamicVideo(List<DouyinMergeVideoDto> dynamicUrls, DouyinCookie cookie, Aweme item, AppConfig config, DouyinFollowed followed = null, DouyinCollectCate cate = null, DouyinVideo existingVideo = null)
        {
            // 创建保存文件夹
            var saveFolder = CreateSaveFolder(cookie, item, config, followed, cate);
            // 获取视频文件名
            //var fileName = DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId) + ".mp4";

            var desiredFileName = VideoType == VideoTypeEnum.dy_mix || VideoType == VideoTypeEnum.dy_series
                ? $"{item.AwemeId}.mp4"
                : $"{Path.GetFileNameWithoutExtension(GetVideoFileName(cookie, item, config, cate))}.mp4";
            var fileName = ResolveVideoFileNameCollision(saveFolder, desiredFileName, item.AwemeId, existingVideo);
            // 拼接视频保存路径
            var savePath = Path.Combine(saveFolder, fileName);

            Log.Information($"{GetDownloadLogPrefix(cookie, item, cate)}-动态视频[{DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId)}]开始下载...");
            // 随机延迟
            int i = 1;

            List<DouyinMergeVideoDto> dynamicSavePaths = new List<DouyinMergeVideoDto>();
            foreach (var dynamicUrl in dynamicUrls)
            {
                // 下载动态视频
                var dynamicSavePath = savePath.Replace(".mp4", $"_00{i}.mp4");
                DouyinMergeVideoDto v = new DouyinMergeVideoDto() { Height = dynamicUrl.Height, Width = dynamicUrl.Width, Path = dynamicSavePath };

                i++;
                // 如果文件已存在，跳过
                if (File.Exists(dynamicSavePath))
                {
                    //Log.Information($"[{VideoType.GetVideoTypeDesc()}]-视频[{DouyinFileNameHelper.SanitizePath(item.Desc)}]已存在，跳过下载.");
                    dynamicSavePaths.Add(v);
                    continue;
                }
                var (Success, ActualSavePath) = await douyinHttpClientService.DownloadAsync(dynamicUrl.Path, dynamicSavePath, cookie.Cookies);
                if (!Success)
                {
                    Log.Error($"{GetDownloadLogPrefix(cookie, item, cate)}-动态视频[{dynamicSavePath}]-00{i},下载失败!!!");
                }
                else
                {
                    dynamicSavePaths.Add(v);
                    Log.Information($"{GetDownloadLogPrefix(cookie, item, cate)}-动态视频[{dynamicSavePath}]-00{i},下载完成.");
                }
                await Task.Delay(_random.Next(2, 10) * 1000);
            }


            // 下载视频封面
            var coverSavePath = await DownVideoCover(item, savePath, cookie, cate, config);
            // 下载作者头像
            var avatarSavePath = await DownAuthorAvatar(cookie, item, config);

            // 创建视频实体
            var virtualBitRate = new VideoBitRate
            {
                PlayAddr = new PlayAddr
                {
                    Width = item?.Images?.FirstOrDefault()?.Width ?? 0,
                    Height = item?.Images?.FirstOrDefault()?.Height ?? 0,
                    DataSize = DouyinFileUtils.GetTotalFileSize(dynamicSavePaths.Select(x => x.Path).ToList())  // 合成视频的文件大小
                }
            };
            return await CreateVideoEntity(config, cookie, item, virtualBitRate, dynamicSavePaths.FirstOrDefault()?.Path, coverSavePath, avatarSavePath, dynamicSavePaths, cate);
        }


        /// <summary>
        /// 寻找其他视频地址下载...
        /// </summary>
        /// <param name="cookie"></param>
        /// <param name="item"></param>
        /// <param name="videoUrl"></param>
        /// <param name="savePath"></param>
        /// <returns></returns>
        private async Task<(bool flowControl, DouyinVideo value)> SwitchOtherUrlAddressDown(DouyinCookie cookie, Aweme item, string videoUrl, string savePath)
        {
            Log.Information($"[ {VideoType.GetDesc()} ][ {item?.Author?.Nickname ?? ""} ]-视频[{DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId)}],正在尝试切换其他地址再次重新下载...");
            var otherUrls = new List<string>();

            foreach (var bit in item.Video.BitRate)
            {
                if (bit == null)
                {
                    continue;
                }
                var payUrls = bit.PlayAddr;

                if (payUrls == null || payUrls.UrlList == null || payUrls.UrlList.Count == 0)
                {
                    continue;
                }

                foreach (var payurl in payUrls.UrlList)
                {
                    if (payurl == videoUrl)//   排除最开始下载失败的视频地址
                        continue;
                    otherUrls.Add(payurl);
                }
            }

            if (otherUrls.Count > 0)
            {
                //Log.Information($"[{VideoType.GetVideoTypeDesc()}]-额外找到{otherUrls.Count}个视频地址，即将再次开始下载...");
                var (Success, ActualSavePath) = await douyinHttpClientService.DownloadAsync(videoUrl, savePath, cookie.Cookies, otherUrls);
                if (Success)
                {
                    Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]-尝试多个地址后，下载成功,{savePath}");
                }
                else
                {
                    Log.Error($"[{cookie.UserName}][{VideoType.GetDesc()}]-尝试多个地址后，依旧下载失败,{item.Desc}");
                    return (flowControl: false, value: null);
                }
            }
            else
            {
                Log.Error($"[{cookie.UserName}][{VideoType.GetDesc()}]-没有找到额外可以尝试下载链接了," + item.Desc);
                return (flowControl: false, value: null);
            }

            return (flowControl: true, value: null);
        }

        /// <summary>
        /// 负责下载图片、合成视频、处理封面和头像等
        /// </summary>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="item">视频信息（包含图片集）</param>
        /// <param name="config">应用配置</param>
        /// <param name="followed">应用配置</param>
        /// <param name="cate"></param>
        /// <returns>合成后的视频实体，如果处理失败则为null</returns>
        protected async Task<DouyinVideo> ProcessImageSetAndMergeToVideo(DouyinCookie cookie, Aweme item, AppConfig config, DouyinFollowed followed, DouyinCollectCate cate, DouyinVideo existingVideo = null)
        {
            try
            {
                // 提取图片URL列表
                List<DouyinMergeVideoDto> imageUrls = item.Images?
                .Where(img => img.UrlList != null && img.UrlList.Any())
                .Select(img => new DouyinMergeVideoDto { Path = img.UrlList.FirstOrDefault(), Height = img.Height, Width = img.Width })
                .Where(img => !string.IsNullOrWhiteSpace(img.Path))
                .ToList();

                // 如果没有图片，返回null
                if (imageUrls == null || !imageUrls.Any())
                {
                    return null;
                }

                // 创建图片保存文件夹
                var fileNamefolder = string.Empty;

                fileNamefolder = CreateSaveFolder(cookie, item, config, followed, cate);

                if (!Directory.Exists(fileNamefolder)) Directory.CreateDirectory(fileNamefolder);

                var fileName = ResolveVideoFileNameCollision(fileNamefolder, GetVideoFileName(cookie, item, config, cate), item.AwemeId, existingVideo);
                // 合成视频的保存路径
                var savePath = Path.Combine(fileNamefolder, fileName);

                // 如果文件已存在，返回null
                if (File.Exists(savePath))
                {
                    FileInfo fileInfo = new FileInfo(savePath);
                    if (fileInfo.Length > 0)
                        return null;
                }

                // 获取音乐URL
                var mp3Url = item.Music?.PlayUrl?.UrlList?.FirstOrDefault();
                var firstImage = item.Images.FirstOrDefault();
                int height = firstImage.Height;
                int width = firstImage.Width;

                // 准备合成视频的请求参数
                var reqParams = new MediaMergeRequest
                {
                    ImageDurationPerSecond = 3, // 每张图片显示的时长（秒）
                    OutputFormat = "mp4", // 输出视频格式
                    VideoFps = 30, // 视频帧率
                    AudioUrls = string.IsNullOrWhiteSpace(mp3Url) ? new List<string>() : new List<string> { mp3Url }, // 音频URL列表
                    ImageUrls = imageUrls, // 图片URL列表
                    VideoWidth = width > 0 ? width : 1080, // 视频宽度
                    VideoHeight = height > 0 ? height : 1920, // 视频高度
                };


                // 执行图片合成视频操作
                var savedFiles = new List<string>();
                var mergeResult = await douyinMergeVideoService.MergeToVideo(cookie.Cookies, AppContext.BaseDirectory, reqParams, savePath, fileNamefolder, config.DownImageVideo, config.DownImage, config.DownMp3, savedFiles);
                if (!mergeResult)
                {
                    Log.Error($"[{cookie.UserName}][{VideoType.GetDesc()}]-图文视频-[{DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId)}]合成失败!!!");
                    return null;
                }

                // 获取不带扩展名的完整路径
                //string fullPathWithoutExtension = Path.Combine(Path.GetDirectoryName(savePath),Path.GetFileNameWithoutExtension(savePath) );
                if (config.DownImageVideo)
                {
                    // 检查合成后的视频文件是否有效
                    if (!File.Exists(savePath) || new FileInfo(savePath).Length <= 0)
                    {
                        Log.Error($"[{cookie.UserName}][{VideoType.GetDesc()}]-图文视频-[{DouyinFileNameHelper.SanitizeLinuxFileName(item.Desc, item.AwemeId)}]合成失败!!!");
                        // 清理无效的文件和文件夹
                        if (Directory.Exists(fileNamefolder))
                        {
                            if (File.Exists(savePath))
                            {
                                File.Delete(savePath);
                            }

                            string episodeNfo =
                                Path.ChangeExtension(savePath, ".nfo");

                            if (File.Exists(episodeNfo))
                            {
                                File.Delete(episodeNfo);
                            }

                            /*
                             * fileNamefolder 对合集和短剧而言是共享目录，
                             * 无论如何都不能递归删除。
                             */
                            if (Directory.Exists(fileNamefolder) &&
                                !Directory
                                    .EnumerateFileSystemEntries(fileNamefolder)
                                    .Any())
                            {
                                Directory.Delete(
                                    fileNamefolder,
                                    recursive: false
                                );
                            }
                            Log.Error($"[{cookie.UserName}][{VideoType.GetDesc()}]-图文视频-删除合成失败的视频文件和目录...");
                        }
                        return null;
                    }
                }

                var coverUrl = cate is not null && cate.CateType != VideoTypeEnum.dy_custom_collect
              ? (item.MixInfo?.CoverUrl?.UrlList?.FirstOrDefault() ?? imageUrls.FirstOrDefault()?.Path ?? item.Music?.CoverHd?.UrlList?.FirstOrDefault())
              : imageUrls.FirstOrDefault()?.Path;

                // 下载作者头像
                var avatarSavePath = await DownAuthorAvatar(cookie, item, config);

                // 为合成的视频创建一个“虚拟”的BitRate对象，以便复用CreateVideoEntity方法
                var virtualBitRate = new VideoBitRate
                {
                    PlayAddr = new PlayAddr
                    {
                        Width = reqParams.VideoWidth,
                        Height = reqParams.VideoHeight,
                        DataSize = string.IsNullOrWhiteSpace(savePath) || !File.Exists(savePath) ? 0 : new FileInfo(savePath).Length // 合成视频的文件大小
                    }
                };
                // 下载视频封面（使用第一张图片作为封面）
                string coverSavePath = await DownVideoCover(coverUrl, savePath, cookie, config);

                // 创建视频实体
                var videoEntity = await CreateVideoEntity(config,
                    cookie, item, virtualBitRate, string.IsNullOrWhiteSpace(savePath) ? coverSavePath : savePath, coverSavePath, avatarSavePath, null, cate);

                // 特殊处理合成视频的字段
                videoEntity.FileHash = string.Empty; // 合成视频没有原始文件哈希
                videoEntity.VideoUrl = "/"; // 合成视频没有原始URL
                videoEntity.ViedoType = VideoType;
                videoEntity.OnlyImgOrOnlyMp3 = !config.DownImageVideo;
                videoEntity.SavedFiles = JsonConvert.SerializeObject(savedFiles);
                videoEntity.IsMergeVideo = 1;// 标记为图片合成视频


                WorkFileInventory.Refresh(videoEntity);
                return videoEntity;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"[{cookie.UserName}][{VideoType.GetDesc()}]-图片视频同步-处理图片集并合成视频时出错");
                return null;
            }
        }

        /// <summary>
        /// 保存视频信息到数据库
        /// 批量插入视频实体列表到数据库中
        /// </summary>
        /// <param name="cookie"></param>
        /// <param name="videos">要保存的视频实体列表</param>
        /// <returns>保存成功的视频数量</returns>
        private string GetDownloadLogPrefix(DouyinCookie cookie, Aweme item, DouyinCollectCate cate)
        {
            var category = VideoType == VideoTypeEnum.dy_custom_collect && cate != null
                ? $"[收藏夹：{cate.Name}]" : string.Empty;
            return $"[{cookie.UserName}][{VideoType.GetDesc()}]{category}[作者：{item?.Author?.Nickname ?? ""}]";
        }

        protected async Task<int> SaveVideos(DouyinCookie cookie, List<DouyinVideo> videos)
        {
            if (!videos.Any()) return 0;
            try
            {
                if (!await douyinVideoService.BatchInsertOrUpdate(videos)) return 0;
                foreach (var saved in videos)
                {
                    if (!pendingReplacements.Remove(saved.AwemeId, out var previous)) continue;
                    if (string.IsNullOrWhiteSpace(previous.VideoSavePath) || string.IsNullOrWhiteSpace(saved.VideoSavePath)) continue;
                    var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    if (string.Equals(Path.GetFullPath(previous.VideoSavePath), Path.GetFullPath(saved.VideoSavePath), comparison)) continue;
                    try
                    {
                        if (string.Equals(previous.VideoCoverSavePath, saved.VideoCoverSavePath, comparison)) previous.VideoCoverSavePath = null;
                        DeleteOldVideo(previous);
                    }
                    catch (Exception ex) { Log.Warning(ex, "新视频入库成功，清理旧文件失败 {AwemeId}", saved.AwemeId); }
                }
                return videos.Count;
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"[{cookie.UserName}][{VideoType.GetDesc()}]-批量保存视频到数据库失败");
                // 清理保存失败的视频文件
                await CleanupFailedVideos(cookie, videos);
                return 0;
            }
        }

        /// <summary>
        /// 下载视频封面
        /// 从视频信息中提取封面URL并下载到指定文件夹
        /// </summary>
        /// <param name="item">视频信息</param>
        /// <param name="savePath">视频保存路径</param>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="cate"></param>
        /// <returns>一个表示异步操作的任务</returns>
        protected async Task<string> DownVideoCover(Aweme item, string savePath, DouyinCookie cookie, DouyinCollectCate cate, AppConfig config)
        {
            if (config.CloseNfo) return string.Empty;
            // 定义封面URL变量
            string coverUrl;

            // 按照优先级获取封面URL
            if (cate is not null)
            {
                // cate不为空时：优先MixInfo封面 → 其次Music高清封面 → 最后Video封面
                coverUrl = item.MixInfo?.CoverUrl?.UrlList?.FirstOrDefault()
                           ?? item.Video.Cover.UrlList?.LastOrDefault()
                           ?? item.Music?.CoverHd?.UrlList?.FirstOrDefault();
            }
            else
            {
                // cate为空时：只取Video封面
                coverUrl = item.Video?.Cover?.UrlList?.FirstOrDefault();
                if (string.IsNullOrWhiteSpace(coverUrl))
                {
                    coverUrl = item.Images?.FirstOrDefault()?.DynamicVideo?.Cover?.UrlList?.FirstOrDefault();
                }
            }
            // 调用下载封面的方法
            return await DownVideoCover(coverUrl, savePath, cookie, config);
        }

        /// <summary>
        /// 下载作者头像
        /// 从视频信息中提取作者头像URL并下载到指定文件夹
        /// </summary>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="item">视频信息</param>
        /// <returns>一个元组，包含头像保存路径和头像URL</returns>
        private static readonly SemaphoreSlim AvatarDownloadLock = new(1, 1);

        protected async Task<string> DownAuthorAvatar(DouyinCookie cookie, Aweme item, AppConfig config)
        {
            if (config.CloseNfo) return string.Empty;
            if (item.Author == null) return string.Empty;
            // 优先获取高清头像
            var avatarUrl = item.Author.AvatarLarger?.UrlList?.FirstOrDefault() ?? item.Author.AvatarThumb?.UrlList?.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(avatarUrl)) return string.Empty;

            // 拼接头像保存路径
            var legacyPath = Path.Combine(GetAuthorAvatarBasePath(cookie), $"{item.Author.Uid}.jpg");
            var root = new[] { cookie.SavePath, cookie.FavSavePath, cookie.UpSavePath, cookie.MixPath, cookie.SeriesPath }
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            var avatarSavePath = UserPathGuard.ValidateFile(Path.Combine(root ?? GetAuthorAvatarBasePath(cookie), ".avatars", $"{item.Author.Uid}.jpg"), "共享头像", mustExist: false);
            await AvatarDownloadLock.WaitAsync();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(avatarSavePath));
                if (!File.Exists(avatarSavePath) || new FileInfo(avatarSavePath).Length == 0)
                {
                    if (File.Exists(avatarSavePath)) File.Delete(avatarSavePath);
                    if (File.Exists(legacyPath) && new FileInfo(legacyPath).Length > 0)
                        ActorArtwork.EnsureLocalImage(legacyPath, avatarSavePath);
                    else
                        await douyinHttpClientService.DownloadAsync(avatarUrl, avatarSavePath, cookie.Cookies);
                }
            }
            finally { AvatarDownloadLock.Release(); }
            return avatarSavePath;
        }

        #endregion

        #region 私有方法

        /// <summary>
        /// 检查视频数据是否有效
        /// 验证视频信息是否包含必要的字段
        /// </summary>
        /// <param name="item">视频信息</param>
        /// <returns>如果视频数据有效，则为true；否则为false</returns>
        private static bool IsAwemeValid(Aweme item) => item != null && item.Video != null && item.Video.BitRate != null;

        /// <summary>
        /// 获取视频标签
        /// 从视频信息中提取三个级别的标签
        /// </summary>
        /// <param name="item">视频信息</param>
        /// <returns>一个元组，包含三个级别的视频标签</returns>
        protected (string tag1, string tag2, string tag3) GetVideoTags(Aweme item)
        {
            var tags = item.VideoTags;
            return (
                tags?.FirstOrDefault(x => x.Level == 1)?.TagName,
                tags?.FirstOrDefault(x => x.Level == 2)?.TagName,
                tags?.FirstOrDefault(x => x.Level == 3)?.TagName
            );
        }


        /// <summary>
        /// 清理保存失败的视频文件
        /// 当数据库保存失败时，删除已下载的视频文件和文件夹
        /// </summary>
        /// <param name="cookie"></param>
        /// <param name="videos">保存失败的视频实体列表</param>
        /// <returns>一个表示异步操作的任务</returns>
        private async Task CleanupFailedVideos(DouyinCookie cookie, List<DouyinVideo> videos)
        {
            Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]-数据库保存失败，开始清理本次下载的视频目录...");

            foreach (var video in videos)
            {
                // 异步删除文件和文件夹，避免阻塞主线程
                await Task.Run(() =>
                {
                    try
                    {
                        var safePath = UserPathGuard.ValidateFile(video.VideoSavePath, "视频保存路径", mustExist: false);
                        if (File.Exists(safePath))
                        {
                            File.Delete(safePath);
                        }
                        string directory = Path.GetDirectoryName(safePath);
                        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory) && Directory.GetFileSystemEntries(directory).Length == 0)
                        {
                            Directory.Delete(directory);
                        }
                        Log.Information($"[{cookie.UserName}][{VideoType.GetDesc()}]-清理失败视频文件成功: {video.VideoSavePath}!!!");

                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, $"[{cookie.UserName}][{VideoType.GetDesc()}]-清理失败视频文件出错: {video.VideoSavePath}!!!");
                    }
                });
            }
        }

        /// <summary>
        /// 下载视频封面（重载）
        /// 根据指定的封面URL下载封面图片，并复制为fanart.jpg
        /// </summary>
        /// <param name="coverUrl">封面图片URL</param>
        /// <param name="savePath">封面保存文件夹</param>
        /// <param name="cookie">用户Cookie</param>
        /// <returns>一个表示异步操作的任务</returns>
        private async Task<string> DownVideoCover(string coverUrl, string savePath, DouyinCookie cookie, AppConfig config)
        {
            if (config.CloseNfo) return string.Empty;
            if (string.IsNullOrWhiteSpace(coverUrl)) return string.Empty;
            if (string.IsNullOrWhiteSpace(savePath)) return string.Empty;

            string directoryPath = Path.GetDirectoryName(savePath); // 获取文件所在目录，
            string newFileName = "poster.jpg";
            if (VideoType != VideoTypeEnum.dy_mix && VideoType != VideoTypeEnum.dy_series)
            {
                string fileNameWithoutExt = Path.GetFileNameWithoutExtension(savePath); // 获取无后缀的原文件名，
                newFileName = $"{fileNameWithoutExt}-poster.jpg"; // 拼接新文件名，
            }

            var coverSavePath = Path.Combine(directoryPath, newFileName);


            // 如果封面文件不存在，则下载
            if (!File.Exists(coverSavePath))
            {
                await douyinHttpClientService.DownloadAsync(coverUrl, coverSavePath, cookie.Cookies);
            }
            return coverSavePath;
        }

        /// <summary>
        /// 创建视频实体
        /// 根据视频信息、下载路径等创建DouyinVideo实体对象
        /// </summary>
        /// <param name="config">配置</param>
        /// <param name="cookie">用户Cookie</param>
        /// <param name="item">视频信息</param>
        /// <param name="bitRate">视频码率信息</param>
        /// <param name="savePath">视频保存路径</param>
        /// <param name="coverSavePath">海报保存路径</param>
        /// <param name="avatorPath"></param>
        /// <param name="dynamicVideos">动态视频</param>
        /// <param name="cate">短剧、合集、自定义收藏夹</param>
        /// <returns>创建的视频实体对象</returns>
        private async Task<DouyinVideo> CreateVideoEntity(AppConfig config,
            DouyinCookie cookie, Aweme item, VideoBitRate bitRate, string savePath, string coverSavePath, string avatorPath, List<DouyinMergeVideoDto> dynamicVideos = null, DouyinCollectCate cate = null)
        {
            // 获取视频标签
            var (tag1, tag2, tag3) = GetVideoTags(item);
            var video = new DouyinVideo
            {
                ViedoType = VideoType,
                AwemeId = item.AwemeId,
                Author = item.Author?.Nickname,
                AuthorId = item.Author?.Uid,
                AuthorAvatar = avatorPath,
                AuthorAvatarUrl = item.Author.AvatarLarger?.UrlList?.FirstOrDefault() ?? item.Author.AvatarThumb?.UrlList?.FirstOrDefault(),
                CreateTime = DateTimeUtil.Convert10BitTimestamp(item.CreateTime),
                VideoTitle = string.IsNullOrWhiteSpace(item.Desc) ? $"{item.Author?.Nickname}-{item.CreateTime}" : item.Desc,
                //VideoTitleSimplify = VideoType == VideoTypeEnum.dy_follows? GetVideoSimplifyTitle(item):string.Empty,
                Id = IdGener.GetLong().ToString(),
                Resolution = $"{bitRate.PlayAddr.Width}×{bitRate.PlayAddr.Height}",
                FileSize = 0, // Filled from the actual saved files below, never API DataSize.
                FileHash = bitRate.PlayAddr.FileHash,
                Tag1 = tag1,
                Tag2 = tag2,
                Tag3 = tag3,
                VideoUrl = bitRate.PlayAddr.UrlList?.FirstOrDefault(),
                VideoCoverUrl = item.Video.Cover.UrlList?.FirstOrDefault(),
                VideoSavePath = savePath,
                VideoCoverSavePath = coverSavePath,
                SyncTime = DateTime.Now,
                DyUserId = item.AuthorUserId == 0 ? item.Author?.Uid : item.AuthorUserId.ToString(),
                CookieId = cookie.Id,
                OnlyImgOrOnlyMp3 = (!File.Exists(savePath)) && !config.DownImageVideo && (config.DownImage || config.DownMp3),
                CateId = cate?.Id,
                CateXId = cate?.XId,
            };
            if (cate != null && cate.CateType != VideoTypeEnum.dy_custom_collect)
            {
                video.VideoTitle = (string.IsNullOrWhiteSpace(item.Desc) ? cate.Name : $"[{cate.Name}]" + "_" + item.Desc) + "_" + item.MixInfo.Statis.CurrentEpisode;
            }
            if (dynamicVideos != null && dynamicVideos.Count > 0)
            {
                video.DynamicVideos = JsonConvert.SerializeObject(dynamicVideos);
            }
            else
            {
                if (cate != null && (VideoType == VideoTypeEnum.dy_mix || VideoType == VideoTypeEnum.dy_series))
                {
                    NfoFileGenerator.GenerateVideoNfoFile(config.CloseNfo, video, cate.Name);
                }
                else
                {
                    NfoFileGenerator.GenerateVideoNfoFile(config.CloseNfo, video);
                }
            }

            if (!File.Exists(savePath)) video.OnlyImgOrOnlyMp3 = !config.DownImageVideo;
            WorkFileInventory.Refresh(video);
            return video;
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                    // TODO: 释放托管状态(托管对象)
                }

                // TODO: 释放未托管的资源(未托管的对象)并重写终结器
                // TODO: 将大型字段设置为 null
                disposedValue = true;
            }
        }

        // // TODO: 仅当“Dispose(bool disposing)”拥有用于释放未托管资源的代码时才替代终结器
        // ~DouyinBasicSyncJob()
        // {
        //     // 不要更改此代码。请将清理代码放入“Dispose(bool disposing)”方法中
        //     Dispose(disposing: false);
        // }

        public void Dispose()
        {
            // 不要更改此代码。请将清理代码放入“Dispose(bool disposing)”方法中
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        #endregion


    }
}
