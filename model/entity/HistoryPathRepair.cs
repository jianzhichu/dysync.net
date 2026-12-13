using SqlSugar;

namespace dy.net.model.entity;

[SugarTable("dy_history_path_repair_state")]
public class HistoryPathRepairState
{
    [SugarColumn(IsPrimaryKey = true, Length = 50)]
    public string Id { get; set; } = "global";
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)]
    public string Json { get; set; }
}

[SugarTable("dy_history_path_file")]
[SugarIndex("idx_history_path_lookup", nameof(CookieId), OrderByType.Asc, nameof(AwemeId), OrderByType.Asc)]
public class HistoryPathFile
{
    [SugarColumn(IsPrimaryKey = true, Length = 64)]
    public string Id { get; set; }
    [SugarColumn(Length = 200)]
    public string CookieId { get; set; }
    [SugarColumn(Length = 200)]
    public string AwemeId { get; set; }
    [SugarColumn(ColumnDataType = "TEXT")]
    public string Path { get; set; }
    [SugarColumn(Length = 30)]
    public string Kind { get; set; }
}

[SugarTable("dy_history_path_proposal")]
[SugarIndex("idx_history_path_proposal_run", nameof(RunId), OrderByType.Asc, nameof(Status), OrderByType.Asc)]
public class HistoryPathProposal
{
    [SugarColumn(IsPrimaryKey = true, Length = 64)]
    public string Id { get; set; }
    [SugarColumn(Length = 50)]
    public string RunId { get; set; }
    [SugarColumn(Length = 200)]
    public string VideoId { get; set; }
    [SugarColumn(Length = 200)]
    public string CookieId { get; set; }
    [SugarColumn(Length = 30)]
    public string Status { get; set; }
    [SugarColumn(ColumnDataType = "TEXT")]
    public string Json { get; set; }
}
