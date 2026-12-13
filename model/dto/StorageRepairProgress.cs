namespace dy.net.model.dto;
public class StorageRepairConfirmation
{
    public string RunId { get; set; }
    public bool All { get; set; }
    public bool OnlyUnreferenced { get; set; }
    public List<string> Ids { get; set; } = new();
}
public class StorageRepairLogPage
{
    public int Total { get; set; }
    public int PageIndex { get; set; }
    public int PageSize { get; set; }
    public List<dy.net.model.entity.StorageRepairLog> Items { get; set; } = new();
}

public class StorageRepairProgress
{
    public string RunId { get; set; }
    public string Phase { get; set; } = "idle";
    public string Message { get; set; }
    public int Percent { get; set; }
    public long Files { get; set; }
    public long Total { get; set; }
    public long Processed { get; set; }
    public long Repaired { get; set; }
    public long Deleted { get; set; }
    public long DuplicateBytes { get; set; }
    public long UnreferencedDeleted { get; set; }
    public long UnreferencedDeletedBytes { get; set; }
    public long Unresolved { get; set; }
    public long Errors { get; set; }
    public long Pending { get; set; }
    public long UnreferencedPending { get; set; }
    public long RemovedRecords { get; set; }
    public bool ConfirmedExecution { get; set; }
    public string ResumePhase { get; set; }
    public int SchemaVersion { get; set; }
    public bool HashPrepared { get; set; }
    public string SampleCursor { get; set; } = "";
    public bool SamplesComplete { get; set; }
    public bool FullHashPrepared { get; set; }
    public string HashCursor { get; set; } = "";
    public bool CanonicalComplete { get; set; }
    public string CanonicalCursor { get; set; } = "";
    public string RepairCursor { get; set; } = "";
    public bool VideosComplete { get; set; }
    public string ExportCursor { get; set; } = "";
    public string DeleteCursor { get; set; } = "";
    public bool DeletionBlocked { get; set; }
    public long HashCandidates { get; set; }
    public long HashedFiles { get; set; }
    public long HashBytesTotal { get; set; }
    public long HashBytesRead { get; set; }
    public long SampleBytesRead { get; set; }
    public long DeleteTotal { get; set; }
    public long DeleteProcessed { get; set; }
    public List<string> Roots { get; set; } = new();
    public bool Running => Phase is "queued" or "waiting" or "scan" or "hash" or "repair" or "delete" or "apply";
}
