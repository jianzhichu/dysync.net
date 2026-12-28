using ClockSnowFlake;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using SqlSugar;
//using static Org.BouncyCastle.Math.EC.ECCurve;

namespace dy.net.service
{
    public class DouyinCommonService
    {
        private readonly ISqlSugarClient sqlSugarClient;

        public DouyinCommonService(ISqlSugarClient sqlSugarClient)
        {
            this.sqlSugarClient = sqlSugarClient;
        }

        public AppConfig GetConfig()
        {
            return sqlSugarClient.Queryable<AppConfig>().First();
        }

        /// <summary>
        /// 读取库管理设置（统一下载根、目录结构、回收站），没有记录时返回默认值。
        /// </summary>
        public LibrarySetting GetLibrarySetting()
        {
            var row = sqlSugarClient.Queryable<LibrarySetting>().First();
            return LibraryStorage.Normalize(row);
        }

        /// <summary>
        /// 读取关注备注名，优先匹配同一作者 ID 的最近一条。
        /// </summary>
        public string GetFollowRemark(string uperId)
        {
            if (string.IsNullOrWhiteSpace(uperId))
            {
                return null;
            }

            var remark = sqlSugarClient.Queryable<FollowRemark>()
                .Where(x => x.UperId == uperId)
                .OrderByDescending(x => x.UpdatedAt)
                .Select(x => x.RemarkName)
                .First();
            if (!string.IsNullOrWhiteSpace(remark))
            {
                return remark.Trim();
            }

            // 系统没有手工备注时，回退到抖音客户端同步过来的备注名
            var douyinRemark = sqlSugarClient.Queryable<DouyinFollowed>()
                .Where(x => x.UperId == uperId && x.DouyinRemarkName != null && x.DouyinRemarkName != "")
                .OrderByDescending(x => x.LastSyncTime)
                .Select(x => x.DouyinRemarkName)
                .First();
            return string.IsNullOrWhiteSpace(douyinRemark) ? null : douyinRemark.Trim();
        }
        /// <summary>
        /// 初始化并返回配置
        /// </summary>
        /// <returns></returns>
        public AppConfig InitConfig()
        {
            var conf = GetConfig();
            if (conf != null)
            {
                if (string.IsNullOrWhiteSpace(conf.PriorityLevel))
                {
                    conf.PriorityLevel = "[{\"id\":1,\"name\":\"喜欢的视频\",\"sort\":1},{\"id\":2,\"name\":\"收藏的视频\",\"sort\":2},{\"id\":3,\"name\":\"关注的视频\",\"sort\":3}]";
                }
                conf.IsFirstRunning = true;//标记为程序刚启动第一次运行
                if (!conf.VideoEncoder.HasValue)
                    conf.VideoEncoder = 264;
                sqlSugarClient.Updateable(conf).ExecuteCommand();
                //兼容旧版本
                return conf;
            }
            else
            {
                AppConfig config = new AppConfig
                {
                    Id = IdGener.GetLong().ToString(),
                    Cron = 30,
                    BatchCount = 18,
                    LogKeepDay = 7,
                    //UperSaveTogether = false,//博主视频：true-->每个视频单独一个文件夹 false-->所有视频放在同一个文件夹
                    //UperUseViedoTitle = false,//博主视频：true-->使用视频标题作为文件名 false-->使用视频id作为文件名
                    DownImageVideo = true,//默认下载图文视频
                    DownMp3 = false,
                    DownImage = false,
                    FollowedTitleTemplate = "",
                    FullFollowedTitleTemplate = "",
                    FollowedTitleSeparator = "",
                    AutoDistinct = true,//默认开启
                    PriorityLevel = "[{\"id\":1,\"name\":\"喜欢的视频\",\"sort\":1},{\"id\":2,\"name\":\"收藏的视频\",\"sort\":2},{\"id\":3,\"name\":\"关注的视频\",\"sort\":3}]",
                    IsFirstRunning = true,
                    OnlySyncNew = true,
                    DebugLogEnabled = true,
                    DownDynamicVideo = false,
                    KeepDynamicVideo = false,
                    MegDynamicVideo = true,
                    VideoEncoder = 264
                };
                sqlSugarClient.Insertable(config).ExecuteCommand();
                return config;
            }


        }

        /// <summary>
        /// 更新AppConfig的IsFirstRunning属性为fasle
        /// </summary>
        /// <returns></returns>
        public async Task SetConfigNotFirstRunning()
        {
            //更新IsFirstRunning为false
            await sqlSugarClient.Updateable<AppConfig>()
                .SetColumns(x => x.IsFirstRunning == false)
                .Where(x => x.IsFirstRunning == true)
                .ExecuteCommandAsync();
        }


        /// <summary>
        /// 更新配置
        /// </summary>
        /// <param name="config"></param>
        /// <returns></returns>

        public async Task<bool> UpdateConfig(AppConfig config)
        {

            var cc = await sqlSugarClient.Queryable<AppConfig>().FirstAsync(x => x.Id == config.Id);
            // AppConfig is a singleton record. Older clients may omit its string Id or send
            // the default "0"; fall back to the persisted row and always preserve its key.
            if (cc == null && (string.IsNullOrWhiteSpace(config.Id) || config.Id == "0"))
                cc = await sqlSugarClient.Queryable<AppConfig>().FirstAsync();
            if (cc == null)
                return false;

            else
            {
                config.Id = cc.Id;
                int update = await sqlSugarClient.Updateable(config)
                    .IgnoreColumns(x => new { x.IsFirstRunning, x.Id })
                    .Where(x => x.Id == cc.Id)
                    .ExecuteCommandAsync();
                return update > 0;
            }

        }

        public async Task<bool> UpdateStorageRootIndexAsync(VideoTypeEnum videoType, int rootIndex)
        {
            var config = await sqlSugarClient.Queryable<AppConfig>().FirstAsync();
            if (config == null)
                return false;

            switch (videoType)
            {
                case VideoTypeEnum.dy_favorite:
                    return await sqlSugarClient.Updateable<AppConfig>()
                        .SetColumns(x => x.ActiveFavoriteStorageRootIndex == rootIndex)
                        .Where(x => x.Id == config.Id).ExecuteCommandAsync() > 0;
                case VideoTypeEnum.dy_follows:
                    return await sqlSugarClient.Updateable<AppConfig>()
                        .SetColumns(x => x.ActiveFollowedStorageRootIndex == rootIndex)
                        .Where(x => x.Id == config.Id).ExecuteCommandAsync() > 0;
                case VideoTypeEnum.dy_mix:
                    return await sqlSugarClient.Updateable<AppConfig>()
                        .SetColumns(x => x.ActiveMixStorageRootIndex == rootIndex)
                        .Where(x => x.Id == config.Id).ExecuteCommandAsync() > 0;
                case VideoTypeEnum.dy_series:
                    return await sqlSugarClient.Updateable<AppConfig>()
                        .SetColumns(x => x.ActiveSeriesStorageRootIndex == rootIndex)
                        .Where(x => x.Id == config.Id).ExecuteCommandAsync() > 0;
                default:
                    return await sqlSugarClient.Updateable<AppConfig>()
                        .SetColumns(x => x.ActiveCollectStorageRootIndex == rootIndex)
                        .Where(x => x.Id == config.Id).ExecuteCommandAsync() > 0;
            }
        }
        /// <summary>
        /// 重置所有Cookie的同步状态为0
        /// </summary>
        /// <returns></returns>
        //public bool UpdateAllCookieSyncedToZero()
        //{

        //    var cookies = sqlSugarClient.Queryable<DouyinCookie>().ToList();
        //    foreach (var cookie in cookies)
        //    {
        //        cookie.CollHasSyncd = 0;
        //        cookie.FavHasSyncd = 0;
        //        cookie.UperSyncd = 0;
        //    }
        //    return sqlSugarClient.Updateable(cookies).ExecuteCommand() > 0;
        //}

        /// <summary>
        /// 查询是否已删除
        /// </summary>
        /// <param name="videoId"></param>
        /// <returns></returns>
        public async Task<bool> ExistDeleteVideo(string videoId)
        {
            var count = await sqlSugarClient.Queryable<DouyinVideoDelete>().Where(x => x.ViedoId == videoId).CountAsync();
            return count > 0;
        }

        /// <summary>
        /// 返回本次不应再下载的作品 ID：永久删除黑名单，加上库管理清理留下的抑制记录。
        /// 抑制记录按账号与来源类型匹配，只拦被清理的那一条收录，不会影响同一作品保留在别处的副本。
        /// </summary>
        internal async Task<HashSet<string>> GetDeletedVideoIds(IEnumerable<string> videoIds, string cookieId = null, VideoTypeEnum? videoType = null)
        {
            var ids = videoIds?
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct()
                .ToList() ?? new List<string>();

            if (!ids.Any())
            {
                return new HashSet<string>();
            }

            var deletedIds = await sqlSugarClient.Queryable<DouyinVideoDelete>()
                .Where(x => ids.Contains(x.ViedoId))
                .Select(x => x.ViedoId)
                .ToListAsync();

            var typeValue = videoType.HasValue ? (int?)videoType.Value : null;
            var suppressedIds = await sqlSugarClient.Queryable<LibraryTombstone>()
                .Where(x => ids.Contains(x.AwemeId))
                .WhereIF(!string.IsNullOrWhiteSpace(cookieId), x => x.CookieId == cookieId)
                .WhereIF(typeValue.HasValue, x => x.ViedoType == typeValue.Value)
                .Select(x => x.AwemeId)
                .ToListAsync();

            return deletedIds.Concat(suppressedIds).ToHashSet();
        }

        /// <summary>
        /// 新增要删除的视频
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public async Task<bool> AddDeleteVideo(DouyinVideoDelete dto)
        {
            dto.Id = IdGener.GetLong().ToString();
            dto.DeleteTime = DateTime.Now;
            return sqlSugarClient.Insertable(dto).ExecuteCommand() > 0;
        }

        /// <summary>
        /// 查询已删除视频列表
        /// </summary>
        /// <returns></returns>
        public async Task<List<DouyinVideoDelete>> GetDouyinDeleteVideos()
        {
            return await sqlSugarClient.Queryable<DouyinVideoDelete>()
                .ToListAsync();
        }


        /// <summary>
        /// 获取已经下载过视频的作者的保存路径
        /// </summary>
        /// <param name="uperId"></param>
        /// <returns></returns>
        public string GetDouyinUpSavePath(string uperId)
        {
            return  sqlSugarClient.Queryable<DouyinVideoUp>().Where(x => x.UperId == uperId).Select(x => x.SavePath).First();
        }

        /// <summary>
        /// 保存下载过视频的作者的保存路径
        /// </summary>
        /// <param name="uperId"></param>
        /// <param name="SavePath"></param>
        /// <returns></returns>
        public  bool SaveDouyinUpSavePath(string uperId, string SavePath)
        {
            if (string.IsNullOrEmpty(uperId))
                return false;
            var upSavePath =  GetDouyinUpSavePath(uperId);
            if (string.IsNullOrWhiteSpace(upSavePath))
            {
                 sqlSugarClient.Insertable(new DouyinVideoUp
                {
                    Id = IdGener.GetLong().ToString(),
                    SavePath = SavePath,
                    UperId = uperId
                }).ExecuteCommand();
            }
            return true;

        }

        /// <summary>
        /// 将所有关注博主的保存路径统一刷成博主姓名，防止博主名字改变后出现多个文件夹
        /// </summary>
        /// <returns></returns>
        public async Task UpdateFollowedSavePathAsync()
        {
            var existNoSavePath = await sqlSugarClient.Queryable<DouyinFollowed>().Where(x => string.IsNullOrWhiteSpace(x.SavePath)).AnyAsync();
            if (existNoSavePath)
            {
                var list = await sqlSugarClient.Queryable<DouyinFollowed>().ToListAsync();
                var noSavePathList = list.Where(x => string.IsNullOrWhiteSpace(x.SavePath))?.ToList();
                foreach (var item in noSavePathList)
                {
                    var path = DouyinFileNameHelper.SanitizeLinuxFileName(item.UperName, "抖音号" + item.UperId, true);
                    path = DouyinFileNameHelper.LimitUnifiedCount(path, 20);
                    var existFollow = list.Where(x => x.UperId != item.UperId && x.SavePath == path).Any();
                    if (existFollow)
                    {
                        item.SavePath = path + "_" + item.UperId;
                    }
                    else
                    {
                        item.SavePath = path;
                    }
                }
                if (noSavePathList != null)
                {
                    await sqlSugarClient.Updateable(noSavePathList).UpdateColumns(x => new { x.SavePath }).ExecuteCommandAsync();
                }
            }
        }

        public async Task<bool> UpdateImageVideoSavePath()
        {
            var exist = await sqlSugarClient.Queryable<DouyinVideo>().Where(x => x.IsMergeVideo == 1 && x.VideoSavePath.EndsWith("-poster.jpg")).AnyAsync();
            if (exist)
            {
                // 这里只修正保存路径，不改变任何统计字段，因此无需产生统计差量。
                var updateCount = sqlSugarClient.Updateable<DouyinVideo>()
                    .SetColumns(it => new DouyinVideo
                    {
                        VideoSavePath = SqlFunc.Replace(it.VideoSavePath, "-poster.jpg", ".mp4")
                    })
                    .Where(it => it.IsMergeVideo == 1 && it.VideoSavePath.EndsWith("-poster.jpg"))
                    .ExecuteCommand();
                if (updateCount > 0)
                    Serilog.Log.Information($"更新了{updateCount}条图文视频存储路径,修复图文视频无法在页面播放的问题");
            }
            return true;
        }
        #region 测试创建数据库

        ///// <summary>
        ///// 创建SQLite数据库连接字符串
        ///// </summary>
        //private  string CreateSqliteDBConn()
        //{
        //    var dbFolder = Path.Combine(Environment.CurrentDirectory, "db");
        //    Directory.CreateDirectory(dbFolder); // 不存在则创建，无需判断

        //    var dbPath = Path.Combine(dbFolder, "dy.sqlite");
        //    if (!File.Exists(dbPath))
        //    {
        //        using (File.Create(dbPath)) { } // 使用using确保文件流关闭
        //    }

        //    return $"DataSource={dbPath}";
        //}
        ///// <summary>
        ///// 初始化数据库
        ///// </summary>
        //public  ISqlSugarClient InitDataBase(DbType dbType, string connString)
        //{
        //    // 处理SQLite连接字符串
        //    if (dbType == DbType.Sqlite)
        //    {
        //        connString = CreateSqliteDBConn();
        //    }

        //    if (string.IsNullOrWhiteSpace(connString))
        //    {
        //        return null;
        //    }

        //    return new SqlSugarClient(new ConnectionConfig
        //    {
        //        ConnectionString = connString,
        //        InitKeyType = InitKeyType.Attribute,
        //        DbType = dbType,
        //        IsAutoCloseConnection = true
        //    }, db =>
        //    {
        //        // 日志配置
        //        db.Aop.OnLogExecuting = (sql, pars) => Serilog.Log.Information(sql);
        //        db.Aop.OnError = e =>
        //        {
        //            Serilog.Log.Error(e.Message);
        //            Serilog.Log.Error(e.Sql);
        //        };

        //        // 创建数据库和表
        //        db.DbMaintenance.CreateDatabase();
        //        var modelTypes = Assembly.GetExecutingAssembly()
        //                                 .GetTypes()
        //                                 .Where(t => t.Namespace?.StartsWith("dy.net.model") ?? false)
        //                                 .ToArray();
        //        db.CodeFirst.InitTables(modelTypes);
        //    });
        //}
        #endregion

    }

}
