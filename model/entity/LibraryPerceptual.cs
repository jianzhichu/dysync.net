using SqlSugar;

namespace dy.net.model.entity
{
    /// <summary>
    /// 画面相似判定缓存：时长、分辨率与三帧 dHash（避开画面边缘 10% 以躲开水印）。
    /// 文件大小或修改时间不变时不必重新抽帧。
    /// </summary>
    [SugarTable(TableName = "dy_library_perceptual")]
    [SqlSugar.SugarIndex("idx_dy_library_perceptual_video", nameof(VideoId), SqlSugar.OrderByType.Asc)]
    public class LibraryPerceptual
    {
        [SugarColumn(IsPrimaryKey = true)]
        public string Id { get; set; }

        [SugarColumn(IsNullable = false, Length = 100)]
        public string VideoId { get; set; }

        [SugarColumn(IsNullable = true, Length = -1, ColumnDataType = "TEXT")]
        public string Path { get; set; }

        public long Size { get; set; }

        public long MtimeTicks { get; set; }

        public long DurationMs { get; set; }

        public int Width { get; set; }

        public int Height { get; set; }

        /// <summary>三帧 dHash（64 位，十六进制字符串），空表示该时间点抽帧失败</summary>
        [SugarColumn(IsNullable = true, Length = 32)]
        public string Hash1 { get; set; }

        [SugarColumn(IsNullable = true, Length = 32)]
        public string Hash2 { get; set; }

        [SugarColumn(IsNullable = true, Length = 32)]
        public string Hash3 { get; set; }

        public DateTime ComputedAt { get; set; }
    }
}
