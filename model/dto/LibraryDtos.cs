namespace dy.net.model.dto
{
    /// <summary>库体检概览</summary>
    public class LibraryOverviewDto
    {
        public int VideoCount { get; set; }

        public int AuthorCount { get; set; }

        public int MissingCount { get; set; }

        public long TotalSize { get; set; }

        public int RenameCandidateCount { get; set; }
    }

    /// <summary>疑似改名的作者</summary>
    public class LibraryAuthorRenameDto
    {
        public string AuthorId { get; set; }

        /// <summary>最近一次同步时记录的作者名</summary>
        public string CurrentName { get; set; }

        /// <summary>更早出现过的作者名，按时间倒序</summary>
        public List<string> PreviousNames { get; set; } = new();

        public int VideoCount { get; set; }

        public DateTime LastSyncTime { get; set; }
    }

    public class LibraryAuthorApplyRequest
    {
        public string AuthorId { get; set; }

        public string NewName { get; set; }
    }

    public class LibraryAuthorApplyResult
    {
        public string AuthorId { get; set; }

        public string NewName { get; set; }

        public int UpdatedVideos { get; set; }

        public int UpdatedFollows { get; set; }

        public int MovedFolders { get; set; }

        public string BatchId { get; set; }

        public List<LibraryApplyItemResult> Items { get; set; } = new();
    }

    /// <summary>存储结构整理或批量改名的规则</summary>
    public class LibraryPlanRequest
    {
        /// <summary>author：按作者建子目录；month：按发布年月建子目录；flat：全部平铺到根目录</summary>
        public string Mode { get; set; } = "author";

        /// <summary>可选，文件命名模板，变量 {author} {title} {id} {date} {year} {month} {resolution}；留空表示不改文件名</summary>
        public string FileNameTemplate { get; set; }

        /// <summary>为 true 时使用系统配置 > 命名规则里的文件命名模板（含分隔符）；否则用 FileNameTemplate</summary>
        public bool UseSystemFileNameTemplate { get; set; }

        /// <summary>参与整理的来源类型，留空表示收藏、喜欢、关注三类</summary>
        public List<string> Types { get; set; }

        public string AuthorId { get; set; }
    }

    public class LibraryPlanItem
    {
        public string VideoId { get; set; }

        public string AwemeId { get; set; }

        public string Title { get; set; }

        public string Author { get; set; }

        public string Type { get; set; }

        public string OldFolder { get; set; }

        public string NewFolder { get; set; }

        public string OldVideoPath { get; set; }

        public string NewVideoPath { get; set; }

        /// <summary>ready：可执行；unchanged：无需调整；skip：跳过并带原因</summary>
        public string Status { get; set; }

        public string Reason { get; set; }
    }

    public class LibraryPlanResponse
    {
        public string Mode { get; set; }

        public string FileNameTemplate { get; set; }

        public string FolderNameTemplate { get; set; }

        public string FileNameSeparator { get; set; }

        public int Total { get; set; }

        public int ReadyCount { get; set; }

        public int UnchangedCount { get; set; }

        public int SkipCount { get; set; }

        public List<LibraryPlanItem> Items { get; set; } = new();
    }

    public class LibraryApplyItemResult
    {
        public string VideoId { get; set; }

        public string Title { get; set; }

        public string OldFolder { get; set; }

        public string NewFolder { get; set; }

        public bool Success { get; set; }

        public string Message { get; set; }
    }

    public class LibraryApplyResult
    {
        public string BatchId { get; set; }

        public int Succeeded { get; set; }

        public int Failed { get; set; }

        public List<LibraryApplyItemResult> Items { get; set; } = new();
    }

    public class LibraryRollbackRequest
    {
        public string BatchId { get; set; }
    }

    public class LibraryDuplicateItem
    {
        public string VideoId { get; set; }

        public string AwemeId { get; set; }

        public string Title { get; set; }

        public string Author { get; set; }

        public string Type { get; set; }

        public string VideoPath { get; set; }

        public string Folder { get; set; }

        public long FileSize { get; set; }

        public string Resolution { get; set; }

        public DateTime SyncTime { get; set; }

        public bool Missing { get; set; }

        public string Sha256 { get; set; }

        /// <summary>补充说明（画面相似判定时的时长、分辨率）</summary>
        public string Detail { get; set; }
    }

    public class LibraryDuplicateGroup
    {
        /// <summary>aweme:作品ID 或 sha256:文件哈希</summary>
        public string Key { get; set; }

        /// <summary>aweme_id：同一作品被收录多次；sha256：不同作品文件内容完全一致</summary>
        public string Level { get; set; }

        public string Reason { get; set; }

        public string RecommendKeepVideoId { get; set; }

        public List<LibraryDuplicateItem> Items { get; set; } = new();
    }

    public class LibraryDuplicateScanResult
    {
        public int ScannedVideos { get; set; }

        public int HashedVideos { get; set; }

        public int MissingVideos { get; set; }

        public int GroupCount { get; set; }

        public int DuplicateCount { get; set; }

        public long ReclaimableBytes { get; set; }

        /// <summary>降级提示（例如未找到 ffmpeg，跳过画面相似判定）</summary>
        public string Warning { get; set; }

        public List<LibraryDuplicateGroup> Groups { get; set; } = new();
    }

    public class LibraryCleanGroupInput
    {
        public string KeepVideoId { get; set; }

        public List<string> RemoveVideoIds { get; set; } = new();
    }

    public class LibraryCleanRequest
    {
        public List<LibraryCleanGroupInput> Groups { get; set; } = new();
    }

    public class LibraryCleanItemResult
    {
        public string VideoId { get; set; }

        public string Title { get; set; }

        /// <summary>cleaned / skipped / failed</summary>
        public string Action { get; set; }

        public string Message { get; set; }

        public long FreedBytes { get; set; }

        public string RecyclePath { get; set; }
    }

    public class LibraryCleanResult
    {
        public string BatchId { get; set; }

        public int Cleaned { get; set; }

        public int Skipped { get; set; }

        public int Failed { get; set; }

        public long FreedBytes { get; set; }

        public List<LibraryCleanItemResult> Items { get; set; } = new();
    }

    /// <summary>目录可写状态</summary>
    public class LibraryRootStatusDto
    {
        public string Path { get; set; }

        public bool Exists { get; set; }

        public bool Writable { get; set; }

        public string Message { get; set; }
    }

    public class LibrarySettingDto
    {
        public bool UnifiedRootEnabled { get; set; }

        public string UnifiedRootPath { get; set; }

        /// <summary>author / month / flat</summary>
        public string Layout { get; set; }

        /// <summary>root 统一根优先 / custom 自定义文件夹优先</summary>
        public string SavePathPriority { get; set; }

        public bool PreferRemarkForNaming { get; set; }

        /// <summary>作品文件夹命名模板，默认 {title}</summary>
        public string FolderNameTemplate { get; set; }

        /// <summary>系统配置 > 命名规则里的文件命名模板（只读展示）</summary>
        public string SystemFileNameTemplate { get; set; }

        /// <summary>系统配置 > 命名规则里的分隔符（只读展示）</summary>
        public string FileNameSeparator { get; set; }

        public string RecyclePath { get; set; }

        /// <summary>播放器默认：自动播下一条</summary>
        public bool PlaybackAutoNext { get; set; }

        /// <summary>播放器默认：静音</summary>
        public bool PlaybackMuted { get; set; }

        /// <summary>播放器默认：倍速</summary>
        public double PlaybackSpeed { get; set; }

        /// <summary>作者在抖音改名后的处理策略：notify / auto_name / auto_organize</summary>
        public string AuthorRenamePolicy { get; set; }

        public bool GuidePending { get; set; }

        public LibraryRootStatusDto RootStatus { get; set; }

        /// <summary>当前生效的回收站根目录</summary>
        public string RecycleBasePath { get; set; }
    }

    public class LibraryTaskDto
    {
        public string Id { get; set; }

        public string Type { get; set; }

        public string Title { get; set; }

        public string Status { get; set; }

        /// <summary>运行中任务是否处于暂停状态（内存态）</summary>
        public bool Paused { get; set; }

        public int Total { get; set; }

        public int Done { get; set; }

        public string Message { get; set; }

        public string ResultJson { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime? FinishedAt { get; set; }

        public bool Acked { get; set; }
    }

    public class LibraryTaskStartRequest
    {
        /// <summary>重复扫描时是否包含画面相似判定（较慢，依赖 ffmpeg）</summary>
        public bool IncludePerceptual { get; set; } = false;
    }

    public class LibraryCleanMissingRequest
    {
        public List<string> VideoIds { get; set; }

        public bool All { get; set; }

        public bool Confirmed { get; set; }
    }

    public class LibraryBatchDeleteRequest
    {
        public List<string> VideoIds { get; set; }
    }

    public class LibraryMissingItemDto
    {
        public string VideoId { get; set; }

        public string AwemeId { get; set; }

        public string Title { get; set; }

        public string Author { get; set; }

        public string Type { get; set; }

        public string VideoPath { get; set; }

        public string Folder { get; set; }

        public long FileSize { get; set; }

        public DateTime CreateTime { get; set; }

        public DateTime SyncTime { get; set; }
    }

    public class LibraryRootInfoDto
    {
        public string Root { get; set; }

        public string Type { get; set; }

        public string CookieId { get; set; }

        public bool Exists { get; set; }

        public bool Writable { get; set; }

        public bool HasEntries { get; set; }
    }

    public class LibraryMissingScanDto
    {
        public int TotalVideos { get; set; }

        public int MissingCount { get; set; }

        public double Ratio { get; set; }

        public int BlankPathCount { get; set; }

        /// <summary>保存根目录不可用（全部不存在或为空）时拒绝清理</summary>
        public bool Blocked { get; set; }

        public string BlockReason { get; set; }

        public List<LibraryRootInfoDto> RootStates { get; set; } = new();

        public List<LibraryMissingItemDto> Items { get; set; } = new();
    }

    public class LibraryVideoQueryRequest
    {
        public string Keyword { get; set; }

        public string AuthorId { get; set; }

        /// <summary>来源类型，留空表示全部</summary>
        public string Type { get; set; }

        public DateTime? DateFrom { get; set; }

        public DateTime? DateTo { get; set; }

        public bool OnlyMissing { get; set; }

        /// <summary>排序字段：createTime（默认）/ size / title</summary>
        public string SortBy { get; set; }

        public bool SortDesc { get; set; } = true;

        public int PageIndex { get; set; } = 1;

        public int PageSize { get; set; } = 20;
    }

    public class LibraryVideoItemDto
    {
        public string VideoId { get; set; }

        public string AwemeId { get; set; }

        public string Title { get; set; }

        public string Author { get; set; }

        public string AuthorId { get; set; }

        /// <summary>展示用作者名：手工备注 > 抖音备注 > 抖音昵称</summary>
        public string AuthorDisplay { get; set; }

        public string Type { get; set; }

        public string TypeName { get; set; }

        public string Resolution { get; set; }

        public long FileSize { get; set; }

        public DateTime CreateTime { get; set; }

        public DateTime SyncTime { get; set; }

        public string VideoPath { get; set; }

        public string Folder { get; set; }

        public bool Missing { get; set; }
    }

    public class LibraryVideoPageDto
    {
        public int Total { get; set; }

        public int PageIndex { get; set; }

        public int PageSize { get; set; }

        public List<LibraryVideoItemDto> Items { get; set; } = new();
    }

    /// <summary>缺失清理 / 批量删除等后台任务的结果</summary>
    public class LibraryBatchResultDto
    {
        public string BatchId { get; set; }

        public int Total { get; set; }

        public int Cleaned { get; set; }

        public int Skipped { get; set; }

        public int Failed { get; set; }

        public long FreedBytes { get; set; }

        public string Message { get; set; }

        public List<LibraryCleanItemResult> Items { get; set; } = new();
    }

    public class LibraryRecycleBatchDto
    {
        public string BatchId { get; set; }

        public int Count { get; set; }

        public int RestoredCount { get; set; }

        public string Reason { get; set; }

        public DateTime CreatedAt { get; set; }
    }

    public class LibraryRecycleItemDto
    {
        public string Id { get; set; }

        public string BatchId { get; set; }

        public string VideoId { get; set; }

        public string AwemeId { get; set; }

        public string Title { get; set; }

        public string Author { get; set; }

        public string Type { get; set; }

        public string Reason { get; set; }

        public string OldFolder { get; set; }

        public string RecycleFolder { get; set; }

        public bool Restored { get; set; }

        public DateTime? RestoredAt { get; set; }

        public DateTime CreatedAt { get; set; }

        /// <summary>当前磁盘上是否还找得到可恢复的目录或文件</summary>
        public bool Restorable { get; set; }

        public string StatusText { get; set; }
    }

    public class LibraryRecycleListDto
    {
        public List<LibraryRecycleBatchDto> Batches { get; set; } = new();

        public List<LibraryRecycleItemDto> Items { get; set; } = new();
    }

    public class LibraryRecycleRestoreRequest
    {
        public List<string> Ids { get; set; }

        public string BatchId { get; set; }
    }

    public class LibraryRestoreItemResult
    {
        public string RecycleId { get; set; }

        public string Title { get; set; }

        public bool Success { get; set; }

        public string Message { get; set; }
    }

    public class LibraryRestoreResult
    {
        public int Restored { get; set; }

        public int Skipped { get; set; }

        public int Failed { get; set; }

        public List<LibraryRestoreItemResult> Items { get; set; } = new();
    }

    public class FollowRemarkSetRequest
    {
        public string mySelfId { get; set; }

        public string UperId { get; set; }

        public string RemarkName { get; set; }
    }

    public class FollowRemarkSetResponse
    {
        public bool Saved { get; set; }

        /// <summary>该作者在库内的历史视频数，供前端提示是否按新名称整理</summary>
        public int VideoCount { get; set; }
    }

    /// <summary>播放器偏好保存（只更新播放三项，不动其它设置）</summary>
    public class LibraryPlaybackRequest
    {
        public bool PlaybackAutoNext { get; set; } = true;

        public bool PlaybackMuted { get; set; } = true;

        public double PlaybackSpeed { get; set; } = 1.0;
    }

    /// <summary>视频体检报告条目</summary>
    public class LibraryHealthItemDto
    {
        public string Key { get; set; }

        /// <summary>integrity / naming / duplicate / storage / recycle / runtime</summary>
        public string Category { get; set; }

        public string Title { get; set; }

        /// <summary>ok / info / warn / danger</summary>
        public string Severity { get; set; }

        public int Count { get; set; }

        public string Message { get; set; }

        /// <summary>前端跳转定位：videos-missing / organize-author / organize-folder / clean-duplicates / clean-missing / recycle / settings / tasks</summary>
        public string FixTab { get; set; }

        public List<string> Samples { get; set; } = new();
    }

    public class LibraryHealthReportDto
    {
        public DateTime CheckedAt { get; set; }

        public int VideoCount { get; set; }

        public int AuthorCount { get; set; }

        public long TotalSize { get; set; }

        public int DangerCount { get; set; }

        public int WarningCount { get; set; }

        public bool FfmpegAvailable { get; set; }

        public long DatabaseBytes { get; set; }

        public long DatabaseFreeBytes { get; set; }

        public List<LibraryHealthItemDto> Items { get; set; } = new();
    }
}
