namespace dy.net.model.dto;

public class HistoryRootBinding
{
    public string CookieId { get; set; }
    public string Path { get; set; }
}

public class HistoryRepairProgress
{
    public string RunId { get; set; }
    public string Phase { get; set; } = "idle";
    public string ResumePhase { get; set; }
    public string Cursor { get; set; } = "";
    public long Processed { get; set; }
    public long IndexedFiles { get; set; }
    public long Ready { get; set; }
    public long Conflicts { get; set; }
    public long NotFound { get; set; }
    public long Applied { get; set; }
    public long Skipped { get; set; }
    public long Undone { get; set; }
    public long Errors { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<HistoryRootBinding> Roots { get; set; } = new();
    public List<HistoryRootBinding> PendingDirectories { get; set; } = new();
}

public class HistoryPathSnapshot
{
    public string CookieId { get; set; }
    public DateTime SyncTime { get; set; }
    public string VideoSavePath { get; set; }
    public string VideoCoverSavePath { get; set; }
    public string SavedFiles { get; set; }
    public string DynamicVideos { get; set; }
    public long FileSize { get; set; }
    public string FileSizeStatus { get; set; }
}

public class HistoryPathChange
{
    public string OldPath { get; set; }
    public string NewPath { get; set; }
    public string Status { get; set; }
    public List<string> Candidates { get; set; } = new();
}

public class HistoryRepairPreview
{
    public string Id { get; set; }
    public string VideoId { get; set; }
    public string Title { get; set; }
    public string AccountName { get; set; }
    public string Status { get; set; }
    public string Message { get; set; }
    public HistoryPathSnapshot Before { get; set; }
    public HistoryPathSnapshot After { get; set; }
    public List<HistoryPathChange> Changes { get; set; } = new();
}
