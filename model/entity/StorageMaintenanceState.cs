using SqlSugar;

namespace dy.net.model.entity;

[SugarTable("dy_storage_maintenance")]
public class StorageMaintenanceState
{
    [SugarColumn(IsPrimaryKey = true, Length = 50)]
    public string Id { get; set; } = "global";
    [SugarColumn(ColumnDataType = "TEXT", IsNullable = true)]
    public string Json { get; set; }
}
