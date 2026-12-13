using ClockSnowFlake;
using dy.net.extension;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using dy.net.utils;
using jzc.http.lib;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;

namespace dy.net.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class ConfigController : ControllerBase
    {
        [AllowAnonymous]
        [HttpGet("storage/audit")]
        public async Task<IActionResult> AuditStorage([FromServices] StorageAuditService audit,
            [FromQuery] string root = null, [FromQuery] int sampleLimit = 20, CancellationToken cancellationToken = default)
        {
            try { return ApiResult.Success(await audit.AuditAsync(root, sampleLimit, cancellationToken)); }
            catch (ArgumentException ex) { return ApiResult.Fail(ex.Message); }
            catch (InvalidOperationException ex) { return ApiResult.Fail(ex.Message); }
        }

        [HttpPost("storage/repair")]
        public async Task<IActionResult> RepairStorage([FromServices] StorageRepairService repair)
        {
            try { return ApiResult.Success(await repair.StartAsync()); }
            catch (InvalidOperationException ex) { return ApiResult.Fail(ex.Message); }
        }

        [HttpGet("storage/repair")]
        public async Task<IActionResult> GetStorageRepair([FromServices] StorageRepairService repair)
            => ApiResult.Success(await repair.GetAsync());

        [HttpPost("storage/repair/confirm")]
        public async Task<IActionResult> ConfirmStorageRepair([FromServices] StorageRepairService repair, [FromBody] StorageRepairConfirmation confirmation)
        {
            try { return ApiResult.Success(await repair.ConfirmAsync(confirmation)); }
            catch (InvalidOperationException ex) { return ApiResult.Fail(ex.Message); }
        }

        [HttpGet("storage/repair/logs")]
        public async Task<IActionResult> GetStorageRepairLogs([FromServices] StorageRepairService repair,
            [FromQuery] int pageIndex = 1, [FromQuery] int pageSize = 20,
            [FromQuery] string action = null, [FromQuery] string keyword = null, [FromQuery] bool unreferencedOnly = false)
            => ApiResult.Success(await repair.LogsAsync(pageIndex, pageSize, action, keyword, unreferencedOnly));
        private readonly DouyinCookieService dyCookieService;

        private readonly DouyinCommonService commonService;
        private readonly DouyinQuartzJobService quartzJobService;
        private readonly DouyinFollowService douyinFollowService;
        private readonly DouyinCookieService douyinCookieService;
        private readonly DouyinHttpClientService httpClientService;
        private readonly DatabaseMigrationService databaseMigrationService;
        private readonly DatabaseMigrationJobService databaseMigrationJobService;
        private readonly ApplicationRestartService applicationRestartService;
        private readonly DouyinQrLoginService qrLoginService;



        public ConfigController(
            DouyinCookieService dyCookieService,
            DouyinCommonService commonService,
            DouyinQuartzJobService quartzJobService,
            DouyinFollowService douyinFollowService,
            DouyinCookieService douyinCookieService,
            DouyinHttpClientService httpClientService,
            DatabaseMigrationService databaseMigrationService,
            DatabaseMigrationJobService databaseMigrationJobService,
            ApplicationRestartService applicationRestartService,
            DouyinQrLoginService qrLoginService)
        {
            this.qrLoginService = qrLoginService;
            this.dyCookieService = dyCookieService;
            this.commonService = commonService;
            this.quartzJobService = quartzJobService;
            this.douyinFollowService = douyinFollowService;
            this.douyinCookieService = douyinCookieService;
            this.httpClientService = httpClientService;
            this.databaseMigrationService = databaseMigrationService;
            this.databaseMigrationJobService = databaseMigrationJobService;
            this.applicationRestartService = applicationRestartService;
        }

        /// <summary>当前持久化数据库状态。连接字符串不会返回前端。</summary>
        [HttpGet("database/status")]
        public IActionResult GetDatabaseStatus()
        {
            return ApiResult.Success(databaseMigrationService.GetStatus());
        }

        /// <summary>首次登录时确认继续使用 SQLite，并持久化用户选择。</summary>
        [HttpPost("database/select-sqlite")]
        public IActionResult SelectSqliteDatabase()
        {
            try
            {
                databaseMigrationService.ConfirmSqliteSelection();
                return ApiResult.Success();
            }
            catch (Exception ex)
            {
                return ApiResult.Fail(ex.GetBaseException().Message);
            }
        }

        /// <summary>保存当前 Compose 数据库连接，供解除环境变量绑定后继续连接旧库。</summary>
        [HttpPost("database/prepare-migration")]
        public IActionResult PrepareDatabaseMigration()
        {
            try
            {
                databaseMigrationService.PrepareMigration();
                return ApiResult.Success(new { message = "当前数据库连接已保存。移除 Compose 数据库变量后重建，仍会连接原数据库。" });
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning("准备数据库迁移失败：{ErrorType}", ex.GetType().Name);
                return ApiResult.Fail("无法保存当前数据库连接，请检查持久化目录写入权限和后台日志");
            }
        }

        /// <summary>将当前数据库的业务数据迁移到 SQLite/MySQL/PostgreSQL。</summary>
        [HttpPost("database/migrate")]
        public IActionResult MigrateDatabase([FromBody] DatabaseMigrationRequest request)
        {
            try
            {
                var status = databaseMigrationJobService.Start(request);
                return ApiResult.Success(status, "迁移任务已提交，请稍后刷新查看进度");
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "数据库迁移失败");
                return ApiResult.Fail(ex.GetBaseException().Message);
            }
        }

        /// <summary>查询后台数据库迁移进度；同一用户每 5 秒最多查询一次。</summary>
        [HttpGet("database/migration/status")]
        public IActionResult GetDatabaseMigrationStatus()
        {
            var clientKey = User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? User.Identity?.Name
                ?? HttpContext.Connection.RemoteIpAddress?.ToString()
                ?? "anonymous";

            if (!databaseMigrationJobService.TryGetStatus(
                clientKey, out var status, out var retryAfterSeconds))
            {
                return ApiResult.Fail(
                    $"刷新过于频繁，请 {retryAfterSeconds} 秒后再试",
                    data: new { retryAfterSeconds });
            }

            return ApiResult.Success(status);
        }


        /// <summary>
        /// 导出配置
        /// </summary>
        /// <returns></returns>
        private static readonly SemaphoreSlim BackupImportGate = new(1, 1);

        [HttpGet("exportConf")]
        public async Task<IActionResult> ExportConf([FromServices] ConfigurationBackupService backups)
            => ApiResult.Success(await backups.ExportAsync());

        [HttpPost("importConf")]
        public async Task<IActionResult> ImportConf([FromBody] System.Text.Json.JsonElement data,
            [FromServices] ConfigurationBackupService backups,
            [FromServices] Quartz.ISchedulerFactory schedulerFactory)
        {
            if (!await BackupImportGate.WaitAsync(0)) return ApiResult.Fail("正在导入配置，请稍候");
            Quartz.IScheduler scheduler = null;
            var resume = false;
            try
            {
                scheduler = await schedulerFactory.GetScheduler();
                resume = !scheduler.InStandbyMode;
                await scheduler.Standby();
                if ((await scheduler.GetCurrentlyExecutingJobs()).Count > 0)
                    return ApiResult.Fail("同步任务正在运行，请等待本轮任务结束后再导入配置");
                await backups.ImportAsync(data);
                try
                {
                    var config = commonService.GetConfig();
                    if (config != null && !await quartzJobService.InitOrReStartAllJobs(config.Cron.ToString()))
                        return ApiResult.Success(new { message = "配置已导入；同步调度未启动，请检查账号启用状态和日志，必要时重启服务" });
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "配置已导入，但刷新同步调度失败");
                    return ApiResult.Success(new { message = "配置已导入，但刷新同步调度失败，请重启服务" });
                }
                return ApiResult.Success(new { message = "配置导入成功，已刷新同步调度" });
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning("配置导入失败：{ErrorType}", ex.GetType().Name);
                return ApiResult.Fail(ex is InvalidOperationException ? ex.Message : "配置导入失败，请检查备份格式和后台日志；本次数据写入已回滚");
            }
            finally
            {
                try { if (resume && scheduler != null) await scheduler.Start(); }
                finally { BackupImportGate.Release(); }
            }
        }

        [HttpPost("paged")]
        public async Task<IActionResult> GetPagedAsync(
           PageRequestDto dto)
        {
            var (list, totalCount) = await dyCookieService.GetPagedAsync(dto.PageIndex, dto.PageSize);

            return ApiResult.Success(new
            {
                data = list,
                total = totalCount,
                pageIndex = dto.PageIndex,
                pageSize = dto.PageSize
            });
        }


        /// <summary>
        /// 查询所有用户Cookie
        /// </summary>
        /// <returns></returns>
        [HttpGet("list")]
        public async Task<IActionResult> GetAllList()
        {
            var follows = await douyinFollowService.GetGroupByCookieAsync();
            return ApiResult.Success(follows);
        }

        /// <summary>
        /// 是否已经初始化了
        /// </summary>
        /// <returns></returns>
        [HttpGet("isInit")]
        [AllowAnonymous]
        public async Task<IActionResult> IsInit()
        {
            var init = await dyCookieService.IsInit();
            return ApiResult.Success(init);
        }


        /// <summary>
        /// 配合工具自动设置cookie
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        [HttpPost("FastResetCookie")]
        [AllowAnonymous]
        public async Task<IActionResult> FastResetCookie([FromBody] DouyinCookieResetDto dto)
        {
            var cookieValid = await httpClientService.CheckCookie(new DouyinCookie { Cookies = dto.cookie });
            if (!cookieValid)
                return ApiResult.Fail("Cookie无效或已过期，请按照文档提示重新获取有效Cookie，不要使用插件获取cookie");
            var result = await dyCookieService.FastResetCookie(dto.id, dto.cookie);
         
            return result ? ApiResult.Success() : ApiResult.Fail("cookie设置失败");
        }

        /// <summary>
        /// 配合工具自动设置cookie,获取当前设置的所有Cookie
        /// </summary>
        /// <returns></returns>
        [AllowAnonymous]
        [HttpGet("Cookies")]
        public async Task<IActionResult> GetAllCookies()
        {
            var cookies = await dyCookieService.GetAllAsync();
            if (cookies != null)
                return ApiResult.Success(cookies.Select(x => new { id= x.Id,name= x.UserName, status=x.StatusMsg }));
            return ApiResult.Success();
        }


        /// <summary>Checks QR browser availability without creating a login session.</summary>
        [HttpGet("qr/available")]
        public async Task<IActionResult> GetQrLoginAvailability(CancellationToken cancellationToken)
        {
            return ApiResult.Success(new { available = await dy.net.utils.QrBrowserProvider.IsAvailableAsync(cancellationToken) });
        }

        /// <summary>
        /// 开始扫码登录：后台打开抖音登录页，返回会话 id
        /// </summary>
        [HttpPost("qr/start")]
        public IActionResult StartQrLogin()
        {
            return ApiResult.Success(qrLoginService.Start());
        }

        /// <summary>
        /// 轮询扫码状态。v 为前端已拿到的二维码版本号，版本没变时不重复返回图片
        /// </summary>
        [HttpGet("qr/status")]
        public IActionResult GetQrLoginStatus([FromQuery] string id, [FromQuery] int v = 0)
        {
            var status = qrLoginService.GetStatus(id, v);
            return status == null ? ApiResult.Fail("扫码会话不存在或已结束，请重新获取二维码") : ApiResult.Success(status);
        }

        /// <summary>
        /// 扫码浏览器的当前画面，二维码图片取不到或需要查看页面提示时使用
        /// </summary>
        [HttpGet("qr/screenshot")]
        public async Task<IActionResult> GetQrLoginScreenshot([FromQuery] string id)
        {
            var image = await qrLoginService.CaptureScreenshotAsync(id);
            // 包成对象返回：ApiResult.Success(string) 会把字符串当成 message
            return image == null ? ApiResult.Fail("暂时无法获取浏览器画面") : ApiResult.Success(new { image });
        }

        /// <summary>
        /// 把前端在浏览器画面上的点击、拖动、输入转发给扫码浏览器，用于完成抖音的身份验证
        /// </summary>
        [HttpPost("qr/action")]
        public async Task<IActionResult> PerformQrLoginAction([FromQuery] string id, [FromBody] DouyinQrLoginActionDto action)
        {
            var done = await qrLoginService.PerformActionAsync(id, action);
            return done ? ApiResult.Success() : ApiResult.Fail("操作未能发送到浏览器");
        }

        /// <summary>
        /// 取消扫码并释放浏览器
        /// </summary>
        [HttpPost("qr/cancel")]
        public IActionResult CancelQrLogin([FromQuery] string id)
        {
            qrLoginService.Cancel(id);
            return ApiResult.Success();
        }

        /// <summary>
        /// 非docker初始化
        /// </summary>
        [HttpPost("deskinit")]
        [AllowAnonymous]
        public async Task<IActionResult> DeskInitAsync(
            [FromBody] DeskInitRequest dyUserCookies,
            CancellationToken cancellationToken)
        {
            // 1. 基础赋值
            dyUserCookies.Id = IdGener.GetLong().ToString();

            // 2. 路径权限校验
            var (Success, Message) = ValidatePaths(dyUserCookies);
            if (!Success)
                return ApiResult.Fail(Message);

            RemoveCookieLineString(dyUserCookies);

            // 3. Cookie 有效性校验
            var cookieValid = await httpClientService.CheckCookie(dyUserCookies);
            if (!cookieValid)
                return ApiResult.Fail("Cookie无效或已过期，请按照文档提示重新获取有效Cookie，不要使用插件获取cookie");

            dyUserCookies.StatusCode = 0;
            dyUserCookies.StatusMsg = "正常";
            // 4. 保存到数据库
            var saved = await dyCookieService.Add(dyUserCookies);
            if (!saved)
            {
                return ApiResult.Fail("添加失败");
            }

            if (!string.Equals(
                DatabaseKinds.Normalize(dyUserCookies.DatabaseType),
                DatabaseKinds.Sqlite,
                StringComparison.Ordinal))
            {
                try
                {
                    var migration = await databaseMigrationService.MigrateAsync(
                        new DatabaseMigrationRequest
                        {
                            DbType = dyUserCookies.DatabaseType,
                            ConnectionString = dyUserCookies.DatabaseConnectionString,
                            Host = dyUserCookies.DatabaseHost,
                            Port = dyUserCookies.DatabasePort,
                            UserName = dyUserCookies.DatabaseUserName,
                            Password = dyUserCookies.DatabasePassword,
                            DatabaseName = dyUserCookies.DatabaseName
                        }, cancellationToken);
                    applicationRestartService.RestartAfterResponse();
                    return ApiResult.Success(migration, "初始化及数据库迁移成功，后台服务正在热重启");
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "初始化阶段数据库迁移失败");
                    return ApiResult.Fail($"Cookie 配置已保存，但数据库迁移失败：{ex.GetBaseException().Message}");
                }
            }

            return ApiResult.Success();
        }

        /// <summary>
        /// 校验用户填写的保存目录。路径必须先通过安全守卫（规范化、/vol 卷、授权目录、符号链接），
        /// 再检查当前进程是否真的能读写，不能把请求参数直接交给文件操作。
        /// </summary>
        private static (bool Success, string Message) ValidatePaths(DouyinCookie cookie, bool requirePrimary = true)
        {
            if (requirePrimary && string.IsNullOrWhiteSpace(cookie.SavePath))
            {
                return (false, "收藏存储路径不能为空");
            }

            var pathsToCheck = new (string Label, Func<string> Get, Action<string> Set)[]
            {
                ("收藏存储路径", () => cookie.SavePath, value => cookie.SavePath = value),
                ("喜欢视频存储路径", () => cookie.FavSavePath, value => cookie.FavSavePath = value),
                ("上传视频存储路径", () => cookie.UpSavePath, value => cookie.UpSavePath = value),
                ("合集存储路径", () => cookie.MixPath, value => cookie.MixPath = value),
                ("短剧存储路径", () => cookie.SeriesPath, value => cookie.SeriesPath = value)
            };

            foreach (var (label, get, set) in pathsToCheck)
            {
                var path = get();
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                string safePath;
                try
                {
                    safePath = UserPathGuard.ValidateDirectory(path, label, mustExist: true);
                }
                catch (UserPathException ex)
                {
                    return (false, ex.Message);
                }

                set(safePath);

                if (!DouyinFileUtils.HasDirectoryReadWritePermission(safePath))
                {
                    return (false, $"请在飞牛应用设置里面将 {safePath} 添加读写权限（{label}）");
                }
            }

            return (true, string.Empty);
        }

        /// <summary>校验配置里由用户填写的路径字段，避免把任意路径写进数据库后直接用于读写。</summary>
        private static string ValidateAppConfigPaths(AppConfig config)
        {
            if (config == null)
                return "配置不能为空";

            try
            {
                if (UserPathGuard.IsFnos && !string.IsNullOrWhiteSpace(config.AudioExportPath))
                {
                    config.AudioExportPath = UserPathGuard.ValidateDirectory(
                        config.AudioExportPath, "音频导出路径", mustExist: false);
                }

                config.StorageExpansionRoots = UserPathGuard.NormalizeStorageExpansionRoots(
                    config.StorageExpansionRoots);

                return null;
            }
            catch (UserPathException ex)
            {
                return ex.Message;
            }
        }


        /// <summary>
        /// 快速开启或停止
        /// </summary>
        [HttpPost("switch")]
        public async Task<IActionResult> SwitchAsync([FromBody] DouyinCookieSwitchDto dto)
        {
            var result = await dyCookieService.Switch(dto);
            if (result)
            {
                await ReStartJobAsync();
                return ApiResult.Success();
            }
            return ApiResult.Fail("添加失败");
        }
        /// <summary>
        /// 更新用户Cookie
        /// </summary>
        [HttpPost("update")]
        public async Task<IActionResult> AddOrUpdateAsync([FromBody] DouyinCookie dyUserCookies)
        {
            RemoveCookieLineString(dyUserCookies);

            var (pathValid, pathMessage) = ValidatePaths(dyUserCookies, requirePrimary: false);
            if (!pathValid)
                return ApiResult.Fail(pathMessage);

            var checkCk = await httpClientService.CheckCookie(dyUserCookies);
            if (!checkCk)
            {
                return ApiResult.Fail("Cookie无效或已过期，请按照文档提示重新获取有效Cookie，不要使用插件获取cookie");
            }
            dyUserCookies.StatusCode = 0;
            dyUserCookies.StatusMsg = "正常";
            if (dyUserCookies.Id == "0")
            {
                dyUserCookies.Id = IdGener.GetLong().ToString();
                var result = await dyCookieService.Add(dyUserCookies);
                if (result)
                {
                    await ReStartJobAsync();
                    return ApiResult.Success(new { id = dyUserCookies.Id });
                }
                return ApiResult.Fail("添加失败");
            }
            else
            {
                var result = await dyCookieService.UpdateCookieAsync(dyUserCookies);
                if (result)
                {
                    await ReStartJobAsync();
                    return ApiResult.Success(new { id = dyUserCookies.Id });
                }
                return ApiResult.Fail("更新失败");
            }

        }

        private static void RemoveCookieLineString(DouyinCookie dyUserCookies)
        {
            if (dyUserCookies != null && !string.IsNullOrWhiteSpace(dyUserCookies.Cookies))
            {
                var s = dyUserCookies.Cookies.Replace("\\r\\n", "\r\n");
                var ss = s.Trim(new char[] { '\r', '\n' });
                dyUserCookies.Cookies = ss;
            }
        }

        /// <summary>
        /// 批量删除用户Cookie
        /// </summary>
        [HttpGet("delete")]
        public async Task<IActionResult> DeleteAsync(string id)
        {
            var count = await dyCookieService.DeleteByIdsAsync(new List<string> { id });
            if (count > 0)
            {
                await ReStartJobAsync();
            }
            return ApiResult.Success(count);
        }

        [HttpGet("GetConfig")]
        public IActionResult GetConfig()
        {
            var data = commonService.GetConfig();
            return ApiResult.Success(data);
        }


        [HttpPost("UpdateConfig")]
        public async Task<IActionResult> UpdateConfig(AppConfig config)
        {
            var pathError = ValidateAppConfigPaths(config);
            if (pathError != null)
            {
                return ApiResult.Fail(pathError);
            }

            var update = await commonService.UpdateConfig(config);
            if (update)
            {
                if (config.OnlySyncNew)
                {
                    Serilog.Log.Debug("仅同步新视频配置已生效,后续所有类型的视频同步将只会读取最近一页约20条数据");
                }

                await ReStartJobAsync();
                return ApiResult.Success(true);
            }
            return ApiResult.Fail("配置未更新，请刷新页面后重试");
        }

        /// <summary>
        /// 
        /// </summary>
        /// <returns></returns>
        [HttpGet("ExecuteJobNow")]
        //[Authorize]
        public async Task<IActionResult> ExecuteJobNow()
        {
            var config = commonService.GetConfig();
            if (config != null)
                await quartzJobService.InitOrReStartAllJobs(config.Cron.ToString());
            return ApiResult.Success();
        }


        private async Task ReStartJobAsync()
        {
            var config = commonService.GetConfig();
            if (config != null)
                await quartzJobService.InitOrReStartAllJobs(config.Cron.ToString());
        }
        /// <summary>
        /// 镜像标签
        /// </summary>
        /// <returns></returns>
        [HttpGet("mytag")]
        public async Task<IActionResult> GetMyTag([FromServices] ImageUpdateService images)
        {
            var deploy = Appsettings.Get("deploy");
            var tag = Appsettings.Get("tagName");
            tag = deploy == "fn" ? "fn_" + Appsettings.Get("fnVersion") : tag;
            deploy = deploy == "fn" ? "fnos" : "docker";
            return ApiResult.Success(new { tag, deploy, builtAt = Environment.GetEnvironmentVariable("DYSYNC_BUILD_TIME"), source = await images.GetSourceAsync() });
        }

        /// <summary>列出 Docker Compose 中挂载到容器、且挂载目录名以 dyapp_ 开头的扩展存储根目录。</summary>
        [HttpGet("storage/expansion-roots")]
        public IActionResult GetDockerStorageExpansionRoots()
        {
            var roots = new SortedSet<string>(StringComparer.Ordinal);
            if (!string.Equals(Appsettings.Get("deploy"), "fn", StringComparison.OrdinalIgnoreCase)
                && OperatingSystem.IsLinux()
                && System.IO.File.Exists("/proc/self/mountinfo"))
            {
                foreach (var line in System.IO.File.ReadLines("/proc/self/mountinfo"))
                {
                    var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length < 5) continue;

                    var mountPath = fields[4]
                        .Replace("\\040", " ")
                        .Replace("\\011", "\t")
                        .Replace("\\012", "\n")
                        .Replace("\\134", "\\");
                    var directoryName = Path.GetFileName(mountPath.TrimEnd(Path.DirectorySeparatorChar));
                    if (directoryName.StartsWith("dyapp_", StringComparison.OrdinalIgnoreCase)
                        && Directory.Exists(mountPath))
                    {
                        roots.Add(mountPath);
                    }
                }
            }

            return ApiResult.Success(roots.ToArray());
        }

        [AllowAnonymous]
        [HttpGet("checktag")]
        public async Task<IActionResult> CheckTag([FromServices] ImageUpdateService images)
        {

            var deploy = Appsettings.Get("deploy");
            if (string.IsNullOrWhiteSpace(deploy))
            {
                return await GetDockerTagVersions(images, HttpContext.RequestAborted);
            }
            else
            {
                if (deploy == "fn")//飞牛
                {
                    return ApiResult.Success(new List<string> { "fn_" + Appsettings.Get("fnVersion") });
                }
                else
                {
                    return await GetDockerTagVersions(images, HttpContext.RequestAborted);
                }
            }


        }

        private static async Task<IActionResult> GetDockerTagVersions(ImageUpdateService images, CancellationToken token)
        {
            try
            {
                var catalog = await images.GetCatalogAsync(token, force: true);
                var tags = new List<string> { Appsettings.Get("tagName") };
                tags.AddRange(catalog.Images.OrderBy(x => x.PushedAt).Select(x => x.Tag));
                return ApiResult.Success(tags.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList());
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Serilog.Log.Warning(ex, "镜像版本列表查询失败");
                return ApiResult.Fail(ImageUpdateService.DescribeFailure(ex));
            }
        }
        /// <summary>
        /// 查询mp3目录下有没有音频文件
        /// </summary>
        /// <returns></returns>
        [HttpGet("mp3List")]
        public async Task<IActionResult> GetExistMps()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "mp3");

            if (!string.IsNullOrWhiteSpace(ServiceExtension.FnDataFolder))
            {
                path = ServiceExtension.FnDataFolder;
            }

            if (Directory.Exists(path))
            {
                var allowedExtensions = new HashSet<string> { ".mp3", ".wav" };

                var customMusics = Directory.GetFiles(path)
                 .Where(filePath =>
                     allowedExtensions.Contains(Path.GetExtension(filePath).ToLowerInvariant()) &&
                     Path.GetFileNameWithoutExtension(filePath) != "silent_10")
                 .ToList();

                var fileNames = customMusics.Select(f => new { filename = Path.GetFileName(f) }).Where(x => x.filename != "silent_10.mp3").ToList();
                return ApiResult.Success(fileNames);
            }
            else
            {
                return ApiResult.Fail("没有找到默认音频文件");
            }
        }

        /// <summary>
        /// 播放音频流
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        [AllowAnonymous]
        [HttpGet("getmp3")]
        public async Task<IActionResult> GetMp3([FromQuery] string name)
        {
            // 只允许应用内置音频目录下的单个音频文件，禁止任何目录成分。
            string safeName;
            try
            {
                safeName = UserPathGuard.ValidateFileName(name, "音频文件名");
            }
            catch (UserPathException)
            {
                return ApiResult.Fail("文件不存在");
            }

            var extension = Path.GetExtension(safeName);
            if (!string.Equals(extension, ".mp3", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(extension, ".wav", StringComparison.OrdinalIgnoreCase))
            {
                return ApiResult.Fail("文件不存在");
            }

            var root = string.IsNullOrWhiteSpace(ServiceExtension.FnDataFolder)
                ? Path.Combine(AppContext.BaseDirectory, "mp3")
                : ServiceExtension.FnDataFolder;

            string fullPath;
            string rootPath;
            try
            {
                rootPath = Path.GetFullPath(root);
                fullPath = Path.GetFullPath(Path.Combine(rootPath, safeName));
            }
            catch (Exception)
            {
                return ApiResult.Fail("文件不存在");
            }

            if (!UserPathGuard.IsUnder(fullPath, rootPath))
            {
                return ApiResult.Fail("文件不存在");
            }

            if (System.IO.File.Exists(fullPath))
            {
                // 防止音频目录里被放入指向目录外的符号链接。
                if (!UserPathGuard.IsRealFileUnder(fullPath, rootPath))
                {
                    return ApiResult.Fail("文件不存在");
                }

                //返回mp3文件流
                var fileStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read);
                return new FileStreamResult(fileStream, "audio/mpeg")
                {
                    FileDownloadName = safeName
                };
            }
            else
            {
                return ApiResult.Fail("文件不存在");
            }
        }
    }
}
