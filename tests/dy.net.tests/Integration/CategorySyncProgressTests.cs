using dy.net.job;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;
using dy.net.repository;
using Xunit;

namespace dy.net.tests.Integration;

public class CategorySyncProgressTests : SqliteTestBase
{
    [Fact]
    public async Task ProgressSurvivesReloadAndConfigurationChanges()
    {
        var category = new DouyinCollectCate { Id = "cate", CookieId = "cookie", XId = "remote", Name = "test", CateType = VideoTypeEnum.dy_mix };
        await Db.Insertable(category).ExecuteCommandAsync();
        var repo = new DouyinCollectCateRepository(Db);
        await CategoryIncrementalSync.RunAsync(category, new(100, 1),
            _ => Task.FromResult(new DouyinVideoInfoResponse { Cursor = "p2", HasMore = 1, AwemeList = new() { new() { AwemeId = "v1" } } }),
            _ => Task.FromResult(new CategoryIncrementalSync.PageResult(true, 1)),
            async () => Assert.True(await repo.SaveSyncProgressAsync(category)), x => x.Cursor, () => Task.CompletedTask, default);
        await repo.SwitchBatchAsync(new() { new() { Id = "cate", Sync = true, SaveFolder = "new-folder" } });
        await repo.TouchSyncScanAsync("cate");
        var reloaded = await Db.Queryable<DouyinCollectCate>().InSingleAsync("cate");
        Assert.Equal("p2", reloaded.SyncHistoryCursor);
        Assert.False(reloaded.SyncHistoryComplete);
        Assert.Equal("new-folder", reloaded.SaveFolder);
        Assert.True(reloaded.Sync);
        Assert.NotNull(reloaded.SyncLastScannedAt);
        await CategoryIncrementalSync.RunAsync(reloaded, new(100, 1), cursor =>
            { Assert.Equal("p2", cursor); return Task.FromResult(new DouyinVideoInfoResponse { HasMore = 0, AwemeList = new() }); },
            _ => Task.FromResult(new CategoryIncrementalSync.PageResult(true, 0)),
            async () => Assert.True(await repo.SaveSyncProgressAsync(reloaded)), x => x.Cursor, () => Task.CompletedTask, default);
        Assert.True((await Db.Queryable<DouyinCollectCate>().InSingleAsync("cate")).SyncHistoryComplete);
    }

    [Fact]
    public async Task FailedCheckpointLeavesPersistedCursorForRetry()
    {
        var category = new DouyinCollectCate { Id = "cate", CookieId = "cookie", XId = "remote", Name = "test", CateType = VideoTypeEnum.dy_mix, SyncHistoryCursor = "p2" };
        await Db.Insertable(category).ExecuteCommandAsync();
        await Assert.ThrowsAsync<IOException>(() => CategoryIncrementalSync.RunAsync(category, new(100, 1),
            _ => Task.FromResult(new DouyinVideoInfoResponse { Cursor = "p3", HasMore = 1, AwemeList = new() { new() { AwemeId = "v2" } } }),
            _ => Task.FromResult(new CategoryIncrementalSync.PageResult(true, 1)),
            () => throw new IOException("checkpoint failed"), x => x.Cursor, () => Task.CompletedTask, default));
        Assert.Equal("p2", (await Db.Queryable<DouyinCollectCate>().InSingleAsync("cate")).SyncHistoryCursor);
    }
}
