namespace dy.net.model.dto;

public class StorageProgress
{
    public string Phase { get; set; } = "idle";
    public string Cursor { get; set; } = "";
    public long Processed { get; set; }
    public long Total { get; set; }
    public long MissingWorks { get; set; }
    public long Errors { get; set; }
    public int DiagnosticsVersion { get; set; }
    public string DiagnosticCursor { get; set; } = "";
    public long DiagnosticWorks { get; set; }
    public bool DiagnosticsReady { get; set; }
    public List<string> ConfiguredRoots { get; set; } = new();
    public long ReferencedBytes { get; set; }
    public long UniqueFileBytes { get; set; }
    public long DuplicateBytes { get; set; }
    public long DuplicatePaths { get; set; }
    public long OutsideRootBytes { get; set; }
    public long OutsideRootFiles { get; set; }
    public long MissingFiles { get; set; }
    public long MissingPrimaryFiles { get; set; }
    public long MissingCovers { get; set; }
    public long UnresolvedWorks { get; set; }
    public long DiagnosticErrors { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<StorageDirectorySize> Directories { get; set; } = new();
    public DateTime? CompletedAt { get; set; }
    public long DirectoryBytes => Directories.Sum(x => x.Bytes);
}

public class StorageDiagnosticItem
{
    public string VideoId { get; set; }
    public string Title { get; set; }
    public string Author { get; set; }
    public string PathKey { get; set; }
    public string Path { get; set; }
    public string Status { get; set; }
    public string Role { get; set; }
    public string Message { get; set; }
    public long Bytes { get; set; }
    public int References { get; set; }
    public long ExtraBytes { get; set; }
}

public class StorageDiagnosticPage
{
    public List<StorageDiagnosticItem> Items { get; set; } = new();
    public int Total { get; set; }
    public int PageIndex { get; set; }
    public int PageSize { get; set; }
}

public class StorageDiagnosticGroup
{
    public string PathKey { get; set; }
    public string Path { get; set; }
    public long Bytes { get; set; }
    public int References { get; set; }
    public int Outside { get; set; }
}

public class StorageDirectorySize
{
    public string Path { get; set; }
    public long Bytes { get; set; }
    public long Files { get; set; }
    public bool Complete { get; set; }
}

