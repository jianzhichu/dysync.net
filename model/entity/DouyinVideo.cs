using dy.net.model.dto;
using dy.net.utils;
using SqlSugar;

namespace dy.net.model.entity
{

    [SugarTable(TableName = "dy_collect_video")]
    [SugarIndex("idx_dy_collect_video_aweme_id", nameof(AwemeId), OrderByType.Asc)]
    [SugarIndex("idx_dy_collect_video_sync_time", nameof(SyncTime), OrderByType.Desc)]
    [SugarIndex("idx_dy_collect_video_type_sync", nameof(ViedoType), OrderByType.Asc, nameof(SyncTime), OrderByType.Desc)]
    [SugarIndex("idx_dy_collect_video_cookie_sync", nameof(CookieId), OrderByType.Asc, nameof(SyncTime), OrderByType.Desc)]
    [SugarIndex("idx_dy_collect_video_type_cookie_sync", nameof(ViedoType), OrderByType.Asc, nameof(CookieId), OrderByType.Asc, nameof(SyncTime), OrderByType.Desc)]
    [SugarIndex("idx_dy_collect_video_category", nameof(CateId), OrderByType.Asc, nameof(CateXId), OrderByType.Asc, nameof(ViedoType), OrderByType.Asc)]
    [SugarIndex("idx_dy_collect_video_author_title_time", nameof(AuthorId), OrderByType.Asc, nameof(ViedoType), OrderByType.Asc, nameof(VideoTitleSimplify), OrderByType.Asc, nameof(CreateTime), OrderByType.Desc)]
    [SugarIndex("idx_dy_collect_video_dy_user_id", nameof(DyUserId), OrderByType.Asc)]
    public class DouyinVideo
    {
        /// <summary>
        /// 
        /// </summary>
        [SugarColumn(IsPrimaryKey = true)]
        public string Id { get; set; }

        [SugarColumn(Length = 200, IsNullable = true)]
        public string DyUserId { get; set; }
        [SugarColumn(IsIgnore = true)]
        public string DyUser { get; set; }

        [SugarColumn(Length = 200, IsNullable = true)]
        public string CookieId { get; set; }
        /// <summary>
        /// aweme_id
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string AwemeId { get; set; }

        public DateTime SyncTime { get; set; }

        public DateTime CreateTime { get; set; }
        /// <summary>
        /// 视频标题
        /// </summary>
        [SugarColumn(ColumnDataType = "TEXT", Length = -1, IsNullable = true)]
        public string VideoTitle { get; set; }

        /// <summary>
        /// 如果配置文件   UperFileNameUseViedoTitle=true
        /// 简化后的标题 默认空 只有关注的博主的 视频会存储该字段，实际UP主的视频文件名是 VideoTitleSimplify + VideoTitleSimplifyPrefix
        /// </summary>
        [SugarColumn(Length = 500, IsNullable = true)]
        public string VideoTitleSimplify { get; set; }

        /// <summary>
        /// 精简标题的前缀 默认空，其实就是序号，类似 001-，002-
        /// </summary>
        [SugarColumn(Length = 50, IsNullable = true)]
        public string VideoTitleSimplifyPrefix { get; set; }
        /// <summary>
        /// 标签（分类）
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string Tag1 { get; set; }

        /// <summary>
        /// 标签（分类）
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string Tag2 { get; set; }

        [SugarColumn(Length = 200, IsNullable = true)]
        public string Tag3 { get; set; }

        ///// <summary>
        ///// 视频描述
        ///// </summary>
        //public string VideoDesc { get; set; }
        /// <summary>
        /// 视频地址（解析会有多个取第一个）
        /// </summary>
        [SugarColumn(ColumnDataType = "TEXT", Length = -1, IsNullable = true)]
        public string VideoUrl { get; set; }
        /// <summary>
        /// 视频下载后保存路径
        /// </summary>
        [SugarColumn(ColumnDataType = "TEXT", Length = -1, IsNullable = true)]
        public string VideoSavePath { get; set; }
        /// <summary>
        /// 视频封面地址
        /// </summary>

        [SugarColumn(ColumnDataType = "TEXT", Length = -1, IsNullable = true)]
        public string VideoCoverUrl { get; set; }
        /// <summary>
        /// 视频封面保存路径
        /// </summary>
        [SugarColumn(ColumnDataType = "TEXT", Length = -1, IsNullable = true)]
        public string VideoCoverSavePath { get; set; }
        /// <summary>
        /// 作者
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string Author { get; set; }
        /// <summary>
        /// 作者ID
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string AuthorId { get; set; }
        /// <summary>
        /// 作者头像
        /// </summary>
        [SugarColumn(ColumnDataType = "TEXT", Length = -1, IsNullable = true)]
        public string AuthorAvatar { get; set; }

        [SugarColumn(ColumnDataType = "TEXT", Length = -1, IsNullable = true)]
        public string AuthorAvatarUrl { get; set; }

        /// <summary>
        /// 文件hash值唯一值
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string FileHash { get; set; }

        /// <summary>
        /// 文件大小(字节)
        /// </summary>
        [SugarColumn(IsNullable = true)]
        public long FileSize { get; set; }

        [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)]
        public string SavedFiles { get; set; }

        [SugarColumn(Length = 30, IsNullable = true)]
        public string FileSizeStatus { get; set; }

        /// <summary>
        /// 分辨率（如1920x1080, 3840x2160等）
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string Resolution { get; set; }

        /// <summary>
        /// 作者发布视频日期
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public string createTimeStr => CreateTime.ToString("yyyy-MM-dd HH:mm:ss");
        [SugarColumn(IsIgnore = true)]
        public string SyncTimeStr => SyncTime.ToString("yyyy-MM-dd HH:mm:ss");

        /// <summary>
        /// 1喜欢的，2收藏的，3关注的 ,4 图片视频
        /// </summary>
        [SugarColumn(IsNullable = true)]
        public VideoTypeEnum ViedoType { get; set; }

        /// <summary>
        /// 是否合成视频
        /// </summary>
        public int IsMergeVideo { get; set; }

        [SugarColumn(IsIgnore = true)]
        public string ViedoTypeStr => ViedoType.GetDesc();

        [SugarColumn(IsIgnore = true)]
        public string ViedoCate => (string.IsNullOrWhiteSpace(Tag1) ? "" : Tag1) + "/" + (string.IsNullOrWhiteSpace(Tag2) ? "" : Tag2);


        // 普通字符串字段，显式标记为 SQLite TEXT 类型
        [SugarColumn(ColumnDataType = "TEXT", Length = -1, IsNullable = true)]
        public string DynamicVideos { get; set; }

        /// <summary>
        /// 是否仅下载图片或仅下载音频
        /// </summary>
        public bool OnlyImgOrOnlyMp3 { get; set; }

        /// <summary>
        ///  自定义收藏夹、合集、短剧 绑定的Id
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string CateId { get; set; }

        /// <summary>
        ///  自定义收藏夹、合集、短剧 绑定的XId
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string CateXId { get; set; }
    }
}
