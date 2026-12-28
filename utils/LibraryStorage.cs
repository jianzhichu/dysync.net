using dy.net.model.dto;
using dy.net.model.entity;

namespace dy.net.utils
{
    /// <summary>
    /// 统一下载根与目录结构的解析规则，供同步任务与库管理整理共用，保证规则一致。
    /// </summary>
    public static class LibraryStorage
    {
        public const string DefaultUnifiedRoot = "/app/all";
        public const string RecycleFolderName = ".library_recycle";
        public const string DefaultLayout = "author";
        public const string DefaultSavePathPriority = "root";
        public const string DefaultFolderTemplate = "{title}";
        public const string DefaultAuthorRenamePolicy = "notify";

        /// <summary>统一下载根只覆盖收藏、喜欢、关注三类；合集、短剧、自定义收藏夹保持各自目录。</summary>
        public static bool IsUnifiedApplicable(VideoTypeEnum type)
            => type == VideoTypeEnum.dy_collects || type == VideoTypeEnum.dy_favorite || type == VideoTypeEnum.dy_follows;

        public static LibrarySetting Normalize(LibrarySetting setting)
        {
            setting ??= new LibrarySetting();
            if (string.IsNullOrWhiteSpace(setting.Id))
            {
                setting.Id = "default";
            }

            if (string.IsNullOrWhiteSpace(setting.UnifiedRootPath))
            {
                setting.UnifiedRootPath = DefaultUnifiedRoot;
            }

            setting.UnifiedRootPath = setting.UnifiedRootPath.Trim();
            var layout = (setting.Layout ?? DefaultLayout).Trim().ToLowerInvariant();
            setting.Layout = layout == "month" || layout == "flat" || layout == "author" ? layout : DefaultLayout;
            var priority = (setting.SavePathPriority ?? DefaultSavePathPriority).Trim().ToLowerInvariant();
            setting.SavePathPriority = priority == "custom" ? "custom" : DefaultSavePathPriority;
            setting.RecyclePath = string.IsNullOrWhiteSpace(setting.RecyclePath) ? null : setting.RecyclePath.Trim();
            if (string.IsNullOrWhiteSpace(setting.FolderNameTemplate))
            {
                setting.FolderNameTemplate = DefaultFolderTemplate;
            }

            setting.FolderNameTemplate = setting.FolderNameTemplate.Trim();
            setting.PlaybackAutoNext = setting.PlaybackAutoNext ?? true;
            setting.PlaybackMuted = setting.PlaybackMuted ?? true;
            setting.PlaybackSpeed = setting.PlaybackSpeed.HasValue && setting.PlaybackSpeed.Value > 0
                ? Math.Clamp(setting.PlaybackSpeed.Value, 0.5, 3.0)
                : 1.0;
            var policy = (setting.AuthorRenamePolicy ?? DefaultAuthorRenamePolicy).Trim().ToLowerInvariant();
            setting.AuthorRenamePolicy = policy == "auto_name" || policy == "auto_organize" ? policy : DefaultAuthorRenamePolicy;
            return setting;
        }

        /// <summary>
        /// 统一根模式下计算作品的基础目录（已包含作者或年月子目录）；返回 null 表示按原来源根与旧逻辑处理。
        /// authorHasCustomFolder 表示该作品作者有自定义文件夹名（关注列表或下载记录里手填过保存文件夹）。
        /// </summary>
        public static string ResolveUnifiedBase(LibrarySetting setting, VideoTypeEnum type, DateTime publishTime, string authorFolder, bool authorHasCustomFolder)
        {
            setting = Normalize(setting);
            if (!setting.UnifiedRootEnabled || !IsUnifiedApplicable(type))
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(setting.UnifiedRootPath))
            {
                return null;
            }

            if (setting.Layout == "author" && authorHasCustomFolder && setting.SavePathPriority == "custom")
            {
                // 自定义文件夹优先：该作者仍留在各自来源根，由调用方按旧逻辑处理。
                return null;
            }

            var root = setting.UnifiedRootPath;
            switch (setting.Layout)
            {
                case "author":
                    return string.IsNullOrWhiteSpace(authorFolder) ? root : Path.Combine(root, authorFolder);
                case "month":
                    return Path.Combine(root, publishTime.ToString("yyyy-MM"));
                default:
                    return root;
            }
        }

        /// <summary>
        /// 回收站根目录：优先用设置里指定的路径；否则启用统一根时放在统一根下，未启用时放在原来源根下。
        /// </summary>
        public static string ResolveRecycleBase(LibrarySetting setting, string sourceRoot)
        {
            setting = Normalize(setting);
            if (!string.IsNullOrWhiteSpace(setting.RecyclePath))
            {
                return setting.RecyclePath;
            }

            if (setting.UnifiedRootEnabled && !string.IsNullOrWhiteSpace(setting.UnifiedRootPath))
            {
                return setting.UnifiedRootPath;
            }

            return sourceRoot;
        }

        public static DateTime FromAwemeTimestamp(long createTime)
        {
            return createTime > 0 ? DateTimeUtil.Convert10BitTimestamp(createTime) : DateTime.Now;
        }
    }
}
