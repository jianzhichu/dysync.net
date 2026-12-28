using SqlSugar;

namespace dy.net.model.entity
{
    /// <summary>
    /// 本地视频文件 SHA-256 缓存，按作品记录缓存一份，
    /// 文件大小或修改时间变化后自动失效重算。
    /// </summary>
    [SugarTable(TableName = "dy_library_hash")]
    [SqlSugar.SugarIndex("idx_dy_library_hash_video", nameof(VideoId), SqlSugar.OrderByType.Asc)]
    public class LibraryHash
    {
        [SugarColumn(IsPrimaryKey = true)]
        public string Id { get; set; }

        [SugarColumn(IsNullable = false, Length = 100)]
        public string VideoId { get; set; }

        [SugarColumn(IsNullable = true, Length = -1, ColumnDataType = "TEXT")]
        public string Path { get; set; }

        public long Size { get; set; }

        public long MtimeTicks { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string Sha256 { get; set; }

        public DateTime ComputedAt { get; set; }
    }
}
