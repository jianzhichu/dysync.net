namespace dy.net.model.entity
{
    /// <summary>
    /// Explicit business schema allow-list. Quartz entities must never be passed to
    /// SqlSugar CodeFirst because their schema is owned by QuartzSchemaInitializer.
    /// </summary>
    public static class BusinessEntityRegistry
    {
        public static readonly Type[] Types =
        {
            typeof(AdminUserInfo),
            typeof(AudioExport),
            typeof(AppConfig),
            typeof(DouyinCollectCate),
            typeof(DouyinCookie),
            typeof(DouyinFollowed),
            typeof(DouyinReDownload),
            typeof(DouyinVideo),
            typeof(DouyinVideoStatistic),
            typeof(DouyinVideoCategoryStatistic),
            typeof(DouyinVideoAuthorStatistic),
            typeof(DouyinVideoDelete),
            typeof(DouyinVideoUp),
            typeof(LibraryOperation),
            typeof(LibraryTombstone),
            typeof(LibraryHash),
            typeof(LibrarySetting),
            typeof(LibraryRecycle),
            typeof(LibraryTask),
            typeof(FollowRemark),
            typeof(LibraryPerceptual)
        };
    }
}
