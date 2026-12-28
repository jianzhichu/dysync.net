using SqlSugar;

namespace dy.net.model.entity
{
    /// <summary>
    /// 库管理清理后的抑制记录：只拦截指定账号、指定来源类型下的这一条作品，
    /// 不做全库按作品 ID 拉黑，保留在其他分类里的副本仍可正常同步。
    /// </summary>
    [SugarTable(TableName = "dy_library_tombstone")]
    [SqlSugar.SugarIndex("idx_dy_library_tombstone_aweme", nameof(AwemeId), SqlSugar.OrderByType.Asc)]
    public class LibraryTombstone
    {
        [SugarColumn(IsPrimaryKey = true)]
        public string Id { get; set; }

        [SugarColumn(IsNullable = false, Length = 100)]
        public string AwemeId { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string CookieId { get; set; }

        /// <summary>来源类型，对应 VideoTypeEnum 的整数值</summary>
        public int ViedoType { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string AuthorId { get; set; }

        [SugarColumn(IsNullable = true, Length = 200)]
        public string Reason { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string BatchId { get; set; }

        public DateTime CreatedAt { get; set; }
    }
}
