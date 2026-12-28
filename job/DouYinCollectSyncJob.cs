using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;
using dy.net.service;
using dy.net.utils;
using System.Threading.Tasks;

namespace dy.net.job
{
    public class DouyinCollectSyncJob : DouyinBasicSyncJob
    {
        public DouyinCollectSyncJob(DouyinCookieService douyinCookieService, DouyinHttpClientService douyinHttpClientService, DouyinVideoService douyinVideoService, DouyinCommonService douyinCommonService, DouyinFollowService douyinFollowService, DouyinMergeVideoService douyinMergeVideoService, DouyinCollectCateService douyinCollectCateService) : base(douyinCookieService, douyinHttpClientService, douyinVideoService, douyinCommonService, douyinFollowService, douyinMergeVideoService, douyinCollectCateService)
        {
        }
        protected override VideoTypeEnum VideoType => VideoTypeEnum.dy_collects;


        protected override string GetAuthorAvatarBasePath(DouyinCookie cookie)
        {
            return Path.Combine(GetStorageBasePath(cookie, douyinCommonService.GetConfig()), "author");
        }

        protected override async Task<DouyinVideoInfoResponse> FetchVideoData(DouyinCookie cookie, string cursor, DouyinFollowed followed, DouyinCollectCate cate)
        {
            return await douyinHttpClientService.SyncCollectVideos(cursor, count, cookie.Cookies);
        }




        protected override string CreateSaveFolder(DouyinCookie cookie, Aweme item, AppConfig config, DouyinFollowed followed, DouyinCollectCate cate)
        {
            // 1. 简化获取博主自定义保存路径（合并空值判断）
            string saveFolder = !string.IsNullOrWhiteSpace(item?.Author?.Uid)
                ? base.douyinCommonService.GetDouyinUpSavePath(item.Author.Uid)
                : string.Empty;

            // 2. 简化博主文件夹命名逻辑
            string authorFolder = !string.IsNullOrWhiteSpace(saveFolder)
                ? saveFolder
                : (item?.Author == null || (string.IsNullOrWhiteSpace(item.Author.Nickname) && string.IsNullOrWhiteSpace(item.Author.Uid)))
                    ? "未知博主"
                    : DouyinFileNameHelper.SanitizeLinuxFileName(item.Author.Nickname, item.Author.Uid, true);

            if (string.IsNullOrWhiteSpace(saveFolder)&&!string.IsNullOrEmpty(authorFolder))
            {
                base.douyinCommonService.SaveDouyinUpSavePath(item.Author.Uid, authorFolder);
            }

            try
            {
                // 自定义博主文件夹名只能是单级名称，不能借 ../ 跳出账号保存根目录。
                authorFolder = UserPathGuard.ValidateFileName(authorFolder, "保存文件夹");
            }
            catch (UserPathException)
            {
                authorFolder = DouyinFileNameHelper.SanitizeLinuxFileName(item?.Author?.Nickname, item?.Author?.Uid, true);
            }

            // 3. 备注名命名（可选）：没有自定义文件夹且设置里开启“优先用备注名”时，作者目录用备注名
            var authorId = item?.Author?.Uid;
            var hasCustomFolder = !string.IsNullOrWhiteSpace(saveFolder);
            var setting = GetLibrarySetting();
            var remark = base.douyinCommonService.GetFollowRemark(authorId);
            if (!hasCustomFolder && setting.PreferRemarkForNaming && !string.IsNullOrWhiteSpace(remark))
            {
                authorFolder = UserPathGuard.ValidateFileName(DouyinFileNameHelper.SanitizeLinuxFileName(remark, authorId, true), "保存文件夹");
            }

            // 4. 按文件夹模板生成作品文件夹名（默认 {title} 保持原逻辑）
            var displayAuthor = item?.Author?.Nickname;
            if (setting.PreferRemarkForNaming && !string.IsNullOrWhiteSpace(remark))
            {
                displayAuthor = remark;
            }

            string videoFolderName = ResolveVideoFolderName(item, displayAuthor, remark, config, setting);

            // 5. 统一根模式：按设置的结构落到统一根下；自定义文件夹优先时该作者仍走来源根
            var unifiedBase = LibraryStorage.ResolveUnifiedBase(
                setting,
                VideoTypeEnum.dy_collects,
                LibraryStorage.FromAwemeTimestamp(item?.CreateTime ?? 0),
                authorFolder,
                hasCustomFolder);

            // 6. 简化文件夹路径拼接+存在判断（核心逻辑不变）
            if (unifiedBase != null)
            {
                string unifiedFolder = Path.Combine(unifiedBase, videoFolderName);
                if (Directory.Exists(unifiedFolder))
                {
                    unifiedFolder = Path.Combine(unifiedBase, $"{videoFolderName}_{item.AwemeId}");
                }
                else
                {
                    Directory.CreateDirectory(unifiedFolder);
                }

                return unifiedFolder;
            }

            var storageBasePath = GetStorageBasePath(cookie, config);
            string folder = Path.Combine(storageBasePath, authorFolder, videoFolderName);
            if (Directory.Exists(folder))
            {
                // 文件夹存在则拼接AwemeId（保留你的原逻辑）
                folder = Path.Combine(storageBasePath, authorFolder, $"{videoFolderName}_{item.AwemeId}");
            }
            else
            {
                Directory.CreateDirectory(folder);
            }

            return folder;
        }
    }
}
