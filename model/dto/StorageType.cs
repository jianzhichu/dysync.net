namespace dy.net.model.dto
{
    /// <summary>
    /// 媒体实际保存的位置。数值 0 必须保留为本地存储，以兼容历史数据库记录。
    /// </summary>
    public enum StorageType
    {
        Local = 0,
        WebDav = 1,
        OpenList = 2
    }

    /// <summary>
    /// StorageType 扩展方法。
    /// </summary>
    public static class StorageTypeExtensions
    {
        /// <summary>
        /// 判断是否为远程存储（WebDAV 或 OpenList），与本地存储相对。
        /// </summary>
        public static bool IsRemote(this StorageType type) =>
            type is StorageType.WebDav or StorageType.OpenList;
    }
}
