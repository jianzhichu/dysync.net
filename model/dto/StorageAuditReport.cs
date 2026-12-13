namespace dy.net.model.dto;

public class StorageAuditBucket
{
    public string Category { get; set; }
    public long Files { get; set; }
    public long Bytes { get; set; }
    public double GiB => Math.Round(Bytes / 1073741824d, 6);
    public List<StorageAuditSample> LargestFiles { get; set; } = new();
}
public class StorageAuditSample
{
    public string Path { get; set; }
    public long Bytes { get; set; }
}
public class StorageAuditRoot
{
    public string Path { get; set; }
    public long Files { get; set; }
    public long Bytes { get; set; }
    public double GiB => Math.Round(Bytes / 1073741824d, 6);
    public long WorkUniqueBytes { get; set; }
    public long WorkReferenceBytes { get; set; }
    public long NonWorkBytes => Bytes - WorkUniqueBytes;
    public List<StorageAuditBucket> Categories { get; set; } = new();
}
public class StorageAuditReport
{
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime FinishedAtUtc { get; set; }
    public bool Complete => Errors == 0;
    public string Scope { get; set; }
    public long DatabaseWorks { get; set; }
    public long DatabaseWorkBytes { get; set; }
    public double DatabaseWorkGiB => Math.Round(DatabaseWorkBytes / 1073741824d, 6);
    public long DirectoryBytes { get; set; }
    public double DirectoryGiB => Math.Round(DirectoryBytes / 1073741824d, 6);
    public long DirectoryFiles { get; set; }
    public long WorkUniqueBytes { get; set; }
    public long WorkReferenceBytes { get; set; }
    public long RepeatedWorkReferenceBytes => WorkReferenceBytes - WorkUniqueBytes;
    public long NonWorkBytes => DirectoryBytes - WorkUniqueBytes;
    public long DirectoryMinusWorkReferenceBytes => DirectoryBytes - WorkReferenceBytes;
    public long DirectoryMinusDatabaseWorkBytes => DirectoryBytes - DatabaseWorkBytes;
    public long OutsideScopeWorkReferences { get; set; }
    public long MissingWorkReferences { get; set; }
    public List<string> MissingWorkSamples { get; set; } = new();
    public long SkippedMountAliases { get; set; }
    public long SkippedSymlinks { get; set; }
    public long Errors { get; set; }
    public List<string> ErrorSamples { get; set; } = new();
    public List<StorageAuditRoot> Roots { get; set; } = new();
    public List<StorageAuditBucket> Categories { get; set; } = new();
    public List<string> Notes { get; set; } = new();
}
