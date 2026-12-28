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
}
