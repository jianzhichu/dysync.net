using dy.net.extension;
using dy.net.service;
using dy.net.utils;
using Serilog;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using dy.net.storage;
using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace dy.net
{
    public class Program
    {
        // 常量定义
        private static readonly string DefaultListenUrl = Environment.GetEnvironmentVariable("DYSYNC_LISTEN_URL") ?? "http://*:10101";
        private const string SpaRootPath = "app/dist";
        private const string SpaSourcePath = "app/";
        private const string SwaggerDocTitle = "dysync.net WebApi Docs";

        /// <summary>
        /// 
        /// </summary>
        public static async Task Main(string[] args)
        {
            // 初始化编码提供器
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            // 构建Web应用
            var builder = WebApplication.CreateBuilder(args);
            var isDevelopment = builder.Environment.IsDevelopment();
            // 配置主机
            ConfigureHost(builder, isDevelopment);
            // 配置服务--数据库保存路径从命令行参数传入的第一个参数
            string dbPath = args.Length > 0 ? args[0] : "";
            // The backup is deliberately completed before DI can construct SqlSugar and run CodeFirst.
            // A failed schema update therefore leaves the previous database, WAL/SHM and key ring recoverable.
            var upgradeBackup = DatabaseUpgradeBackup.Prepare(dbPath);
            ConfigureServices(builder.Services, builder.Configuration, builder.Environment, dbPath);
            // 构建应用
            var app = builder.Build();

            // 数据库建库/CodeFirst 只在启动阶段执行一次，完成后才开始接受请求。
            await app.Services.InitializeDatabaseAsync();

            using (var scope = app.Services.CreateScope())
            {
                var config = scope.ServiceProvider.GetRequiredService<DouyinCommonService>().GetConfig();
                ServiceExtension.SetDebugLoggingEnabled(config?.DebugLogEnabled != false);
            }

            // 配置中间件
            ConfigureMiddleware(app, builder.Environment);
            Log.Information($"dysync.net is run successfully  on  {DefaultListenUrl}");
            // 初始化应用服务
            await InitApplicationServices(app, isDevelopment, dbPath);
            upgradeBackup.MarkSchemaReady();
            Console.WriteLine();

            await app.RunAsync();
        }

        /// <summary>
        /// 配置主机设置
        /// </summary>
        private static void ConfigureHost(WebApplicationBuilder builder, bool isDevelopment)
        {
            InitAppsettings(builder);
            //from docker yaml file 环境变量 或者 dockerfile 或appsettings.json 
            // 设置监听地址
            builder.WebHost.UseUrls(DefaultListenUrl);
            // 配置日志
            builder.ConfigureLogging();
        }

        private static void InitAppsettings(WebApplicationBuilder builder)
        {
            // 配置配置文件
            builder.Host.ConfigureAppConfiguration((context, config) =>
            {
                // 定义配置文件名（统一小写，适配Linux大小写敏感特性）
                const string configFileName = "appsettings.json";

                // 步骤1：获取多维度的候选基础路径（覆盖不同部署场景）
                var candidateBasePaths = new List<string>
                {
                    // 候选1：程序集所在目录（优先，解决工作目录不一致问题）
                    Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),
                    // 候选2：当前工作目录（兜底）
                    Directory.GetCurrentDirectory(),
                    // 候选3：应用根目录（针对单文件发布/容器部署场景）
                    AppContext.BaseDirectory,
                    // 候选4：自定义环境变量指定的配置目录（灵活性扩展）
                    Environment.GetEnvironmentVariable("APP_CONFIG_DIR")
                }
                // 过滤空值和无效路径
                .Where(path => !string.IsNullOrEmpty(path) && Directory.Exists(path))
                .Distinct() // 去重
                .ToList();

                // 步骤2：遍历候选路径，查找存在的配置文件
                string configFilePath = null;
                foreach (var basePath in candidateBasePaths)
                {
                    var tempPath = Path.Combine(basePath, configFileName);
                    if (File.Exists(tempPath))
                    {
                        configFilePath = tempPath;
                        break; // 找到第一个存在的配置文件即可
                    }
                }

                // 步骤3：配置加载（增加容错和日志提示）
                if (!string.IsNullOrEmpty(configFilePath))
                {
                    // 找到配置文件，正常加载
                    var basePath = Path.GetDirectoryName(configFilePath);
                    config.SetBasePath(basePath)
                          .AddJsonFile(configFileName, optional: false, reloadOnChange: true)
                          .AddEnvironmentVariables();

                    // 可选：输出日志，确认配置文件加载路径（方便排查）
                    //Console.WriteLine($"成功加载配置文件：{configFilePath}");
                }
                else
                {
                    Log.Error($"未找到配置文件 {configFileName}，已检查以下路径：{string.Join("; ", candidateBasePaths)}");
                    // 未找到配置文件，抛出明确异常（或根据需求调整为兜底逻辑）
                    throw new FileNotFoundException(
                        $"未找到配置文件 {configFileName}，已检查以下路径：{string.Join("; ", candidateBasePaths)}",
                        configFileName);
                }
            });
        }

        /// <summary>
        /// 配置依赖注入服务
        /// </summary>
        private static void ConfigureServices(IServiceCollection services, IConfiguration config, IWebHostEnvironment environment, string dbPath)
        {

            //打印logo
            //PrintApp();

            services.AddSingleton(new Appsettings(config));

            // WebDAV 密码使用 Data Protection 加密；密钥与 SQLite 一同持久化，容器重启后仍可解密。
            var databaseRoot = string.IsNullOrWhiteSpace(dbPath)
                ? Path.Combine(Environment.CurrentDirectory, "db")
                : Path.Combine(dbPath, "db");
            var keyRingPath = Path.Combine(databaseRoot, "keys");
            Directory.CreateDirectory(keyRingPath);
            services.AddDataProtection()
                .SetApplicationName("dysync.net")
                .PersistKeysToFileSystem(new DirectoryInfo(keyRingPath));
            // 雪花ID生成器
            services.AddSnowFlakeId(options => options.WorkId = new Random().Next(1, 100));

            // MVC控制器+异常拦截器
            services.AddControllers()
                .AddJsonOptions(options =>
                    options.JsonSerializerOptions.Encoder =
                        JavaScriptEncoder.Create(UnicodeRanges.All))
                .AddGlobalExceptionFilter();

            // HTTP客户端
            services.AddHttpClients();

            // 数据库
            if (!string.IsNullOrWhiteSpace(dbPath))
            {
                // 飞牛的数据目录与数据库类型无关；切换到 MySQL/PostgreSQL 后
                // 仍需把自定义音频保存在原持久化目录。
                ServiceExtension.FnDataFolder = Path.Combine(dbPath, "mp3");
                Directory.CreateDirectory(ServiceExtension.FnDataFolder);
            }
            var databaseConfiguration = new DatabaseConfigurationService(config, dbPath);
            services.AddSingleton(databaseConfiguration);
            services.AddSqlsugar(databaseConfiguration);

            // 定时任务
            services.AddQuartzService(databaseConfiguration);

            // 需要明确生命周期或运行时构造参数的服务先手动注册；
            // 约定扫描会跳过已经注册的具体服务类型。
            services.AddScoped<DatabaseMigrationService>();
            services.AddSingleton<ApplicationRestartService>();
            services.AddSingleton<DatabaseMigrationJobService>();
            services.AddHostedService(provider =>
                provider.GetRequiredService<DatabaseMigrationJobService>());
            // 扫码会话保存在内存里，必须是单例
            services.AddSingleton<DouyinQrLoginService>();

            // 仓储和服务注册
            services.AddServicesFromNamespace("dy.net.repository")
                    .AddServicesFromNamespace("dy.net.service");

            services.AddScoped<LocalMediaStorage>();
            services.AddScoped<WebDavMediaStorage>();
            services.AddScoped<OpenListMediaStorage>();
            services.AddSingleton<OpenListClient>();
            services.AddScoped<MediaStorageRouter>();
            services.AddHostedService<OpenListTransferWorker>();
            services.AddHostedService<OpenListDirectoryRepairWorker>();
            services.AddHostedService<StorageMigrationWorker>();
            services.AddHostedService<VideoRedownloadWorker>();
            services.AddHostedService<VideoTaskWorker>();

            services.AddScoped<FFmpegHelper>();

            // SPA静态文件支持
            services.AddSpaStaticFiles(options => options.RootPath = SpaRootPath);

            // 开发环境启用Swagger
            //if (environment.IsDevelopment())
            //{
            //    services.AddSwagger();
            //}

            // 响应压缩
            services.AddResponseCompression();

            // JWT认证。密钥优先读取 Jwt:Key；未配置时持久化到数据库目录 jwt.key。
            var jwtTokenService = new JwtTokenService(config, dbPath);
            services.AddSingleton(jwtTokenService);
            services.ConfigureJwtAuthentication(jwtTokenService);
        }



        /// <summary>
        /// 配置中间件
        /// </summary>
        private static void ConfigureMiddleware(WebApplication app, IWebHostEnvironment environment)
        {
            // 响应压缩
            app.UseResponseCompression();

            // 开发环境启用SwaggerUI
            //if (environment.IsDevelopment())
            //{
            //    app.UseCustomSwaggerUI(options => options.Title = SwaggerDocTitle);
            //}

            // 路由
            app.UseRouting();

            // 认证授权
            app.UseAuthentication();
            app.UseAuthorization();

            // 配置文件上传路径
            //ConfigureUploadPath(app, isDevelopment);

            // API路由映射
            app.MapControllers();

            app.UseStaticFiles();
            // 生产环境启用SPA
            if (!environment.IsDevelopment())
            {
                app.UseSpaStaticFiles();
                app.UseSpa(spa => spa.Options.SourcePath = SpaSourcePath);
            }
        }

        /// <summary>
        /// 初始化应用服务数据
        /// </summary>
        private static async Task InitApplicationServices(WebApplication app, bool isDevelopment, string dbPath)
        {
            using var scope = app.Services.CreateScope();
            var services = scope.ServiceProvider;

            try
            {
                // 初始化用户
                var userService = services.GetRequiredService<AdminUserService>();
                userService.InitUser("douyin", "douyin2026");

                var pwdTxt = Path.Combine(AppContext.BaseDirectory, "db", "pwd.txt");
                if (!string.IsNullOrWhiteSpace(dbPath))
                {
                    pwdTxt = Path.Combine(dbPath, "pwd.txt");
                }

                if (File.Exists(pwdTxt))
                {
                    var pwd = File.ReadAllText(pwdTxt);
                    var reset = userService.ResetPwd(pwd);
                    File.Delete(pwdTxt);
                }

                var commonService = services.GetRequiredService<DouyinCommonService>();

                // 更新视频类型--兼容老版本--不再需要
                //commonService.UpdateCollectViedoType();
                // 重置博主作品同步状态为未同步
                //commonService.UpdateAllCookieSyncedToZero();

                //await commonService.UpdateFollowedSavePathAsync();
                //await commonService.UpdateImageVideoSavePath();

                // 初始化Cookie
                var cookieService = services.GetRequiredService<DouyinCookieService>();
                var deploy = Appsettings.Get("deploy");
                if (deploy != null && deploy == "docker")//docker环境直接初始化一个默认的配置
                {
                    cookieService.InitCookie();
                }
                // 初始化配置
                var config = commonService.InitConfig();

                //Serilog.Log.Information("isRestart1=" + config.IsFirstRunning);
                //await cookieService.UpdateCookieToSupportOldVersionAsync();

                if (!isDevelopment)
                {
                    var cookie = await cookieService.GetOpendCookies();
                    if (cookie != null && cookie.Any())
                    {
                        // 启动定时任务
                        var quartzJobService = services.GetRequiredService<DouyinQuartzJobService>();
                        await quartzJobService.InitOrReStartAllJobs(config?.Cron <= 0 ? "30" : config.Cron.ToString());
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Failed to initialize services on startup");
                // Never listen with a partially migrated schema. fnOS can retain/restore the pre-upgrade backup.
                throw;
            }
        }

    }
}
