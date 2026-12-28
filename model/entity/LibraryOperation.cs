using SqlSugar;

namespace dy.net.model.entity
{
    /// <summary>
    /// 视频库管理操作日志：迁移、改名、清理都会写一条，作为回滚与审计依据。
    /// </summary>
    [SugarTable(TableName = "dy_library_operation")]
    [SqlSugar.SugarIndex("idx_dy_library_operation_batch", nameof(BatchId), SqlSugar.OrderByType.Asc)]
    [SqlSugar.SugarIndex("idx_dy_library_operation_video", nameof(VideoId), SqlSugar.OrderByType.Asc)]
    public class LibraryOperation
    {
        [SugarColumn(IsPrimaryKey = true)]
        public string Id { get; set; }

        /// <summary>同一批操作共用的批次号</summary>
        [SugarColumn(IsNullable = false, Length = 100)]
        public string BatchId { get; set; }

        /// <summary>relocate / cleanup / rollback</summary>
        [SugarColumn(IsNullable = false, Length = 50)]
        public string Action { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string VideoId { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string AwemeId { get; set; }

        /// <summary>操作前的作品主文件路径（清理时为被移动的原目录）</summary>
        [SugarColumn(IsNullable = true, Length = -1, ColumnDataType = "TEXT")]
        public string OldPath { get; set; }

        /// <summary>操作后的作品主文件路径（清理时为回收目录）</summary>
        [SugarColumn(IsNullable = true, Length = -1, ColumnDataType = "TEXT")]
        public string NewPath { get; set; }

        /// <summary>ok / failed</summary>
        [SugarColumn(IsNullable = false, Length = 50)]
        public string Status { get; set; }

        [SugarColumn(IsNullable = true, Length = -1, ColumnDataType = "TEXT")]
        public string Message { get; set; }

        public DateTime CreatedAt { get; set; }
    }
}
