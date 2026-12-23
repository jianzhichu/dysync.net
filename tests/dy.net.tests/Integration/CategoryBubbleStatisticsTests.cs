using dy.net.model.entity;
using dy.net.service;
using System.Text.Json;
using Xunit;

namespace dy.net.tests.Integration;

public class CategoryBubbleStatisticsTests : SqliteTestBase
{
    [Fact]
    public async Task AuthorMaximumDoesNotDependOnSortingOrPage()
    {
        var stats = new DouyinVideoStatisticsService(Db);
        await stats.EnsureInitializedAsync();
        Assert.Equal(0, await stats.GetMaximumAuthorCountAsync());
        await Db.Insertable(new[] {
            new DouyinVideoAuthorStatistic { AuthorKey = "a", Name = "A", VideoCount = 1 },
            new DouyinVideoAuthorStatistic { AuthorKey = "b", Name = "B", VideoCount = 327 },
            new DouyinVideoAuthorStatistic { AuthorKey = "c", Name = "C", VideoCount = 1 }
        }).ExecuteCommandAsync();
        var (ascending, _) = await stats.GetAuthorsPagedAsync(1, 1, descending: false);
        Assert.Equal(1, ascending.Single().Count);
        Assert.Equal(327, await stats.GetMaximumAuthorCountAsync());
        await stats.GetAuthorsPagedAsync(2, 1, descending: true);
        Assert.Equal(327, await stats.GetMaximumAuthorCountAsync());
    }

    [Fact]
    public async Task ExistingStatisticsUpgradeWithNullableFieldsWithoutRebuilding()
    {
        await Db.Insertable(new DouyinVideoStatistic
        {
            Id = "global", SchemaVersion = 2, VideoCount = 2, TotalFileSize = 350,
            UpdatedAt = DateTime.UtcNow
        }).ExecuteCommandAsync();
        await Db.Insertable(new DouyinVideoCategoryStatistic
        {
            CategoryKey = "legacy", Name = "legacy", VideoCount = 2
        }).ExecuteCommandAsync();
        // 在隔离测试库中模拟包含旧统计数据、尚无新字段的表结构。
        Db.Ado.ExecuteCommand("ALTER TABLE dy_video_statistic DROP COLUMN CategorySizeVersion");
        Db.Ado.ExecuteCommand("ALTER TABLE dy_video_category_statistic DROP COLUMN TotalFileSize");
        Db.Utilities.RemoveCacheAll();
        Db.CodeFirst.InitTables(typeof(DouyinVideoStatistic), typeof(DouyinVideoCategoryStatistic));
        var global = await Db.Queryable<DouyinVideoStatistic>().SingleAsync();
        var category = await Db.Queryable<DouyinVideoCategoryStatistic>().SingleAsync();
        Assert.Null(global.CategorySizeVersion);
        Assert.Equal(350, global.TotalFileSize);
        Assert.Equal(2, category.VideoCount);
        Assert.Null(category.TotalFileSize);
        await new DouyinVideoStatisticsService(Db).EnsureInitializedAsync();
        Assert.Equal(2, (await Db.Queryable<DouyinVideoStatistic>().SingleAsync()).VideoCount);
    }

    [Fact]
    public async Task StartupDoesNotRebuildExistingVideos()
    {
        await Db.Insertable(Video("legacy", "legacy", 100)).ExecuteCommandAsync();
        var stats = new DouyinVideoStatisticsService(Db);
        await stats.EnsureInitializedAsync();
        Assert.Equal(0, await Db.Queryable<DouyinVideoStatistic>().CountAsync());
        Assert.False(await stats.IsCategorySizeReadyAsync());
        Assert.Equal(0, await Db.Queryable<DouyinVideoCategoryStatistic>().CountAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => stats.GetAllTagBubblesAsync());
        await stats.RebuildAsync();
        Assert.True(await new DouyinVideoStatisticsService(Db).IsCategorySizeReadyAsync());
        Assert.Equal(100, (await Db.Queryable<DouyinVideoCategoryStatistic>().SingleAsync()).TotalFileSize);
    }

    private static DouyinVideo Video(string id, string tag, long bytes) => new()
    {
        Id = id, AwemeId = id, Tag1 = tag, FileSize = bytes, Author = "author",
        SyncTime = DateTime.Today.AddDays(-100), CreateTime = DateTime.Today
    };

    [Fact]
    public async Task UpgradeRebuildsSizesAndAllRangeReadsOnlySummary()
    {
        var stats = new DouyinVideoStatisticsService(Db);
        await Db.Insertable(new[] { Video("a", "Food", 100), Video("b", "Food", 250), Video("c", "", 50) }).ExecuteCommandAsync();
        await stats.RebuildAsync();
        // ??????????????????????
        await Db.Updateable<DouyinVideoStatistic>().SetColumns(x => x.CategorySizeVersion == 0).Where(x => x.Id == "global").ExecuteCommandAsync();
        await Db.Updateable<DouyinVideoCategoryStatistic>().SetColumns(x => x.TotalFileSize == 0).Where(x => x.VideoCount > 0).ExecuteCommandAsync();
        await stats.EnsureInitializedAsync();
        Assert.Equal(0, (await Db.Queryable<DouyinVideoCategoryStatistic>().ToListAsync()).Single(x => x.Name == "Food").TotalFileSize);
        await Assert.ThrowsAsync<InvalidOperationException>(() => stats.GetAllTagBubblesAsync());
        await stats.RebuildAsync();
        var row = await Db.Queryable<DouyinVideoCategoryStatistic>().Where(x => x.Name == "Food").FirstAsync();
        Assert.Equal(2, row.VideoCount);
        Assert.Equal(350, row.TotalFileSize);
        Assert.Equal(50, (await Db.Queryable<DouyinVideoCategoryStatistic>().ToListAsync()).Single(x => x.Name == "其他").TotalFileSize);
        // ????????????????????????????
        await Db.Deleteable<DouyinVideo>().ExecuteCommandAsync();
        var json = JsonSerializer.SerializeToElement(await stats.GetAllTagBubblesAsync());
        Assert.Equal(350, json[0].GetProperty("bytes").GetInt64());
        Assert.Equal(2, json[0].GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task IncrementalUpdatesHandleSizeChangeCategoryMoveAndDeletion()
    {
        var stats = new DouyinVideoStatisticsService(Db);
        await stats.EnsureInitializedAsync();
        var original = Video("a", "Food", 100);
        await stats.ApplyChangesAsync(Array.Empty<DouyinVideo>(), new[] { original });
        var resized = Video("a", "Food", 230);
        await stats.ApplyChangesAsync(new[] { original }, new[] { resized });
        var row = await Db.Queryable<DouyinVideoCategoryStatistic>().SingleAsync();
        Assert.Equal(1, row.VideoCount);
        Assert.Equal(230, row.TotalFileSize);
        var moved = Video("a", "Food", 90);
        await stats.ApplyChangesAsync(new[] { resized }, new[] { moved });
        row = await Db.Queryable<DouyinVideoCategoryStatistic>().SingleAsync();
        Assert.Equal("Food", row.Name);
        Assert.Equal(90, row.TotalFileSize);
        await stats.ApplyChangesAsync(new[] { moved }, Array.Empty<DouyinVideo>());
        Assert.Equal(0, await Db.Queryable<DouyinVideoCategoryStatistic>().CountAsync());
    }
}
