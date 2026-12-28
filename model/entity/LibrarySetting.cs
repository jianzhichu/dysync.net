using SqlSugar;

namespace dy.net.model.entity
{
    /// <summary>
    /// 视频库设置（单行表）：统一下载根、目录结构、命名模板、回收站位置、播放器默认值与改名策略。
    /// 编辑入口统一在系统配置（存储位置 / 命名规则），视频管理只读取摘要。
    /// </summary>
    [SugarTable(TableName = "dy_library_setting")]
    public class LibrarySetting
    {
        [SugarColumn(IsPrimaryKey = true, Length = 100)]
        public string Id { get; set; }

        /// <summary>是否启用统一下载根：收藏、喜欢、关注三类共用同一个根目录</summary>
        public bool UnifiedRootEnabled { get; set; }

        /// <summary>统一下载根路径，默认 /app/all，需要在 docker compose 里把宿主目录映射过来</summary>
        [SugarColumn(IsNullable = true, Length = 500)]
        public string UnifiedRootPath { get; set; }

        /// <summary>目录结构：author 按作者 / month 按发布年月 / flat 平铺</summary>
        [SugarColumn(IsNullable = true, Length = 20)]
        public string Layout { get; set; }

        /// <summary>作者自定义文件夹与统一根的关系：root 统一根优先 / custom 自定义文件夹优先（仍留在各自来源根）</summary>
        [SugarColumn(IsNullable = true, Length = 20)]
        public string SavePathPriority { get; set; }

        /// <summary>新下载与整理时作者名是否优先使用备注名</summary>
        public bool PreferRemarkForNaming { get; set; }

        /// <summary>作品文件夹命名模板，默认 {title}</summary>
        [SugarColumn(IsNullable = true, Length = 200)]
        public string FolderNameTemplate { get; set; }

        /// <summary>回收站根目录，留空表示自动选择：启用统一根时放在统一根下，否则放在各来源根下</summary>
        [SugarColumn(IsNullable = true, Length = 500)]
        public string RecyclePath { get; set; }

        /// <summary>播放器默认：自动播下一条</summary>
        public bool? PlaybackAutoNext { get; set; }

        /// <summary>播放器默认：静音</summary>
        public bool? PlaybackMuted { get; set; }

        /// <summary>播放器默认：倍速</summary>
        [SugarColumn(IsNullable = true)]
        public double? PlaybackSpeed { get; set; }

        /// <summary>作者在抖音改名后的处理策略：notify 仅提醒 / auto_name 自动统一库内作者名 / auto_organize 自动改名并整理磁盘</summary>
        [SugarColumn(IsNullable = true, Length = 30)]
        public string AuthorRenamePolicy { get; set; }

        /// <summary>已完成的升级引导版本，0 表示尚未完成首次引导</summary>
        public int GuideVersion { get; set; }

        public DateTime UpdatedAt { get; set; }
    }
}
