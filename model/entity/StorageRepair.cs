using SqlSugar;
namespace dy.net.model.entity;

[SugarTable("dy_storage_repair_state")]
public class StorageRepairState
{
    [SugarColumn(IsPrimaryKey = true, Length = 50)] public string Id { get; set; } = "global";
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)] public string Json { get; set; }
}

[SugarTable("dy_storage_repair_file")]
[SugarIndex("idx_storage_repair_work", nameof(AwemeId), OrderByType.Asc)]
[SugarIndex("idx_storage_repair_content", nameof(Bytes), OrderByType.Asc, nameof(Digest), OrderByType.Asc)]
[SugarIndex("idx_storage_repair_size", nameof(SizeKey), OrderByType.Asc)]
[SugarIndex("idx_storage_repair_sample", nameof(SampleKey), OrderByType.Asc)]
[SugarIndex("idx_storage_repair_digest", nameof(ContentKey), OrderByType.Asc)]
public class StorageRepairFile
{
    [SugarColumn(IsPrimaryKey = true, Length = 64)] public string Id { get; set; }
    [SugarColumn(ColumnDataType = "TEXT")] public string Path { get; set; }
    [SugarColumn(Length = 200)] public string AwemeId { get; set; } = "";
    [SugarColumn(Length = 200)] public string CookieId { get; set; } = "";
    [SugarColumn(Length = 20)] public string Kind { get; set; }
    public long Bytes { get; set; }
    public DateTime ModifiedAt { get; set; }
    public long ModifiedTicks { get; set; }
    [SugarColumn(Length = 128)] public string SizeKey { get; set; } = "";
    [SugarColumn(Length = 128)] public string SampleKey { get; set; } = "";
    [SugarColumn(Length = 128)] public string ContentKey { get; set; } = "";
    public bool HashCandidate { get; set; }
    public bool FullHashCandidate { get; set; }
    public bool DeletePending { get; set; }
    [SugarColumn(Length = 64)] public string Digest { get; set; } = "";
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)] public string CanonicalPath { get; set; }
    public bool Deduplicate { get; set; }
    public bool Deleted { get; set; }
}

[SugarTable("dy_storage_repair_directory")]
[SugarIndex("idx_storage_repair_directory_done", nameof(Complete), OrderByType.Asc)]
public class StorageRepairDirectory
{
    [SugarColumn(IsPrimaryKey = true, Length = 64)] public string Id { get; set; }
    [SugarColumn(ColumnDataType = "TEXT")] public string Path { get; set; }
    public bool Complete { get; set; }
}

[SugarTable("dy_storage_repair_log")]
[SugarIndex("idx_storage_repair_log_run", nameof(RunId), OrderByType.Asc)]
[SugarIndex("idx_storage_repair_log_page", nameof(RunId), OrderByType.Asc, nameof(Id), OrderByType.Asc)]
[SugarIndex("idx_storage_repair_log_filter", nameof(RunId), OrderByType.Asc, nameof(Action), OrderByType.Asc, nameof(Id), OrderByType.Asc)]
public class StorageRepairLog
{
    // Existing log rows must remain unconfirmed when upgrading a populated table.
    public bool Confirmed { get; set; }
    public bool Done { get; set; }
    [SugarColumn(IsPrimaryKey = true, Length = 64)] public string Id { get; set; }
    [SugarColumn(Length = 50)] public string RunId { get; set; }
    [SugarColumn(Length = 200, IsNullable = true)] public string VideoId { get; set; }
    [SugarColumn(Length = 30)] public string Action { get; set; }
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)] public string Title { get; set; }
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)] public string Before { get; set; }
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)] public string After { get; set; }
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)] public string Message { get; set; }
}
