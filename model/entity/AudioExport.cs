using SqlSugar;

namespace dy.net.model.entity;

[SugarTable("dy_audio_export")]
[SugarIndex("idx_audio_export_created", nameof(CreatedAt), OrderByType.Desc)]
[SqlSugar.SugarIndex("idx_audio_export_queue", nameof(Status), SqlSugar.OrderByType.Asc, nameof(CreatedAt), SqlSugar.OrderByType.Asc, nameof(Id), SqlSugar.OrderByType.Asc)]
[SqlSugar.SugarIndex("idx_audio_export_video_format_status", nameof(VideoId), SqlSugar.OrderByType.Asc, nameof(Format), SqlSugar.OrderByType.Asc, nameof(Status), SqlSugar.OrderByType.Asc)]
public class AudioExport
{
    [SugarColumn(IsPrimaryKey = true, Length = 32)]
    public string Id { get; set; }
    [SugarColumn(Length = 200)]
    public string VideoId { get; set; }
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)]
    public string VideoTitle { get; set; }
    [SugarColumn(Length = 500, IsNullable = true)]
    public string Author { get; set; }
    [SugarColumn(Length = 8)]
    public string Format { get; set; }
    [SugarColumn(Length = 255, IsNullable = true)]
    public string FileName { get; set; }
    [SugarColumn(Length = 16)]
    public string Status { get; set; }
    public DateTime CreatedAt { get; set; }
    [SugarColumn(IsNullable = true)]
    public DateTime? CompletedAt { get; set; }
    public long FileSize { get; set; }
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)]
    public string OutputPath { get; set; }
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)]
    public string PreviousOutputPath { get; set; }
    [SugarColumn(Length = 500, IsNullable = true)]
    public string Error { get; set; }
}


