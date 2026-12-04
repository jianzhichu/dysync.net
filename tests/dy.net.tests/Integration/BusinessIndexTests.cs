using dy.net.model.entity;
using Xunit;

namespace dy.net.tests.Integration;

public class BusinessIndexTests : SqliteTestBase
{
    [Theory]
    [InlineData("idx_dy_collect_video_aweme_id", "AwemeId")]
    [InlineData("idx_dy_follow_self_sec", "mySelfId,SecUid")]
    [InlineData("idx_dy_cate_cookie_type_sync", "CookieId,CateType,Sync")]
    [InlineData("idx_audio_export_queue", "Status,CreatedAt,Id")]
    [InlineData("idx_dy_delete_video_id", "ViedoId")]
    [InlineData("idx_dy_author_stat_count", "VideoCount,Name")]
    public void CodeFirstCreatesQueryIndexesInColumnOrder(string name, string columns)
    {
        var actual = Db.Ado.GetDataTable($"PRAGMA index_info('{name}')");
        Assert.Equal(columns.Split(','), actual.Rows.Cast<System.Data.DataRow>()
            .Select(row => (string)row["name"]));
    }

    [Fact]
    public void RepeatedCodeFirstDoesNotRecreateIndexesOrAnalyzeVideoTable()
    {
        var statements = new List<string>();
        Db.Aop.OnLogExecuting = (sql, _) => statements.Add(sql);
        Db.CodeFirst.InitTables(BusinessEntityRegistry.Types);
        Assert.DoesNotContain(statements, sql => sql.TrimStart().StartsWith("CREATE INDEX", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(statements, sql => sql.TrimStart().StartsWith("ANALYZE", StringComparison.OrdinalIgnoreCase));
    }
}
