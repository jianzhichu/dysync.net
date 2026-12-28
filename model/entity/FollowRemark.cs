using SqlSugar;

namespace dy.net.model.entity
{
    /// <summary>
    /// 关注作者的备注名（手工维护）。抖音接口不返回稳定的备注名，所以放在本地库，
    /// 供关注列表搜索、作者目录命名与文件名模板 {remark} 使用。
    /// </summary>
    [SugarTable(TableName = "dy_follow_remark")]
    [SqlSugar.SugarIndex("idx_dy_follow_remark_uper", nameof(UperId), SqlSugar.OrderByType.Asc)]
    public class FollowRemark
    {
        [SugarColumn(IsPrimaryKey = true)]
        public string Id { get; set; }

        [SugarColumn(IsNullable = false, Length = 100)]
        public string UperId { get; set; }

        [SugarColumn(IsNullable = true, Length = 100)]
        public string mySelfId { get; set; }

        [SugarColumn(IsNullable = false, Length = 200)]
        public string RemarkName { get; set; }

        public DateTime UpdatedAt { get; set; }
    }
}
