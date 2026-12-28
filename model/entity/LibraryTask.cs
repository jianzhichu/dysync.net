using SqlSugar;

namespace dy.net.model.entity
{
    /// <summary>
    /// 库管理后台任务：历史迁移、重复扫描、缺失清理、批量删除。
    /// 任务在服务端后台执行，结果写入 ResultJson，前端轮询并在下次登录时提示未确认的完成任务。
    /// </summary>
    [SugarTable(TableName = "dy_library_task")]
    public class LibraryTask
    {
        [SugarColumn(IsPrimaryKey = true)]
        public string Id { get; set; }

        /// <summary>migrate / duplicate_scan / clean_missing / batch_delete</summary>
        [SugarColumn(IsNullable = false, Length = 50)]
        public string Type { get; set; }

        [SugarColumn(IsNullable = true, Length = 300)]
        public string Title { get; set; }

        /// <summary>running / done / failed</summary>
        [SugarColumn(IsNullable = false, Length = 20)]
        public string Status { get; set; }

        public int Total { get; set; }

        public int Done { get; set; }

        [SugarColumn(IsNullable = true, Length = 500)]
        public string Message { get; set; }

        [SugarColumn(IsNullable = true, Length = -1, ColumnDataType = "TEXT")]
        public string ResultJson { get; set; }

        public DateTime CreatedAt { get; set; }

        [SugarColumn(IsNullable = true)]
        public DateTime? FinishedAt { get; set; }

        public bool Acked { get; set; }
    }
}
