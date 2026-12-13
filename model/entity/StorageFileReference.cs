using SqlSugar;

namespace dy.net.model.entity;

/// <summary>Persisted file references from the most recent storage diagnostic snapshot.</summary>
[SugarTable("dy_storage_file_reference")]
[SugarIndex("idx_storage_reference_path", nameof(PathKey), OrderByType.Asc)]
[SugarIndex("idx_storage_reference_video", nameof(VideoId), OrderByType.Asc)]
[SugarIndex("idx_storage_reference_status", nameof(Status), OrderByType.Asc)]
public class StorageFileReference
{
    [SugarColumn(IsPrimaryKey = true, Length = 64)]
    public string Id { get; set; }
    [SugarColumn(Length = 64)]
    public string PathKey { get; set; }
    [SugarColumn(Length = 200)]
    public string VideoId { get; set; }
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)]
    public string Path { get; set; }
    [SugarColumn(Length = 30)]
    public string Status { get; set; }
    [SugarColumn(Length = 30)]
    public string Role { get; set; }
    public long Bytes { get; set; }
    public bool OutsideRoots { get; set; }
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)]
    public string Message { get; set; }
}
