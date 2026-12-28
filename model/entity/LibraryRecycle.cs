using SqlSugar;

namespace dy.net.model.entity
{
    /// <summary>
    /// 回收站清单：每次清理（重复、缺失、批量删除）都留一条，
    /// 保存被删记录的完整快照与原目录、回收目录，用于恢复与一键匹配恢复。
    /// </summary>
    [SugarTable(TableName = "dy_library_recycle")]
    [SqlSugar.SugarIndex("idx_dy_library_recycle_batch", nameof(BatchId), SqlSugar.OrderByType.Asc)]
    [SqlSugar.SugarIndex("idx_dy_library_recycle_video", nameof(VideoId), SqlSugar.OrderByType.Asc)]
    public class LibraryRecycle
    {
        [SugarColumn(IsPrimaryKey = true)]
        public string Id { get; set; }

        [SugarColumn(IsNullable = false, Length = 100)]
        public string BatchId { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string VideoId { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string AwemeId { get; set; }

        [SugarColumn(IsNullable = true, Length = 500)]
        public string Title { get; set; }

        public int ViedoType { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string CookieId { get; set; }

        [SugarColumn(IsNullable = true, Length = 300)]
        public string Author { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string AuthorId { get; set; }

        /// <summary>原作品目录</summary>
        [SugarColumn(IsNullable = true, Length = -1, ColumnDataType = "TEXT")]
        public string OldFolder { get; set; }

        /// <summary>回收目录，空表示只是删了记录、没有移动目录（文件缺失清理）</summary>
        [SugarColumn(IsNullable = true, Length = -1, ColumnDataType = "TEXT")]
        public string RecycleFolder { get; set; }

        /// <summary>duplicate / missing / batch_delete</summary>
        [SugarColumn(IsNullable = true, Length = 50)]
        public string Reason { get; set; }

        /// <summary>被删作品记录的 JSON 快照</summary>
        [SugarColumn(IsNullable = true, Length = -1, ColumnDataType = "TEXT")]
        public string RecordJson { get; set; }

        public bool Restored { get; set; }

        [SugarColumn(IsNullable = true)]
        public DateTime? RestoredAt { get; set; }

        public DateTime CreatedAt { get; set; }
    }
}
