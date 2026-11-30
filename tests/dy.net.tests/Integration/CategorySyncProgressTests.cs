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
    public async Task EnablingAudioRestartsHistoryAndQueuesAlreadyDownloadedVideo()
    {
        var source = Path.GetTempFileName();
        try
        {
            var category = new DouyinCollectCate
            {
                Id = "folder", CookieId = "cookie", XId = "remote", Name = "普通收藏夹",
                CateType = VideoTypeEnum.dy_custom_collect, Sync = true,
                SyncBoundaryAwemeId = "video", SyncHistoryComplete = true, SyncReadyForDefault = true
            };
            await Db.Insertable(category).ExecuteCommandAsync();
            await Db.Insertable(new DouyinVideo { Id = "saved", AwemeId = "video", VideoSavePath = source }).ExecuteCommandAsync();
            var repo = new DouyinCollectCateRepository(Db);
            Assert.True(await repo.SwitchBatchAsync(new() { new() { Id = "folder", Sync = true, AutoExportAudio = true } }));
            category = await Db.Queryable<DouyinCollectCate>().InSingleAsync("folder");
            Assert.False(category.SyncHistoryComplete);
            Assert.False(category.SyncReadyForDefault);
            Assert.Null(category.SyncBoundaryAwemeId);
            await CategoryIncrementalSync.RunAsync(category, new(100),
                _ => Task.FromResult(new DouyinVideoInfoResponse { AwemeList = new() { new() { AwemeId = "video" } } }),
                async data =>
                {
                    await dy.net.service.AudioExportQueue.EnqueueAutomaticAsync(Db, category, data.AwemeList.Select(x => x.AwemeId));
                    return new(true, 0); // Video dedup skipped download, but export is still queued.
                },
                async () => Assert.True(await repo.SaveSyncProgressAsync(category)), x => x.Cursor, () => Task.CompletedTask, default);
            Assert.Equal(1, await Db.Queryable<AudioExport>().CountAsync());
            Assert.True(File.Exists(source));
            // Saving an already-enabled flag does not restart completed history again.
            Assert.True(await repo.SwitchBatchAsync(new() { new() { Id = "folder", Sync = true, AutoExportAudio = true } }));
            Assert.True((await Db.Queryable<DouyinCollectCate>().InSingleAsync("folder")).SyncHistoryComplete);
        }
        finally { File.Delete(source); }
    }

    [Fact]
    public async Task CompletedFolderRoundSurvivesReloadAndResetsAfterDefaultCollection()
    {
        await Db.Insertable(new[]
        {
            new DouyinCollectCate { Id = "a", CookieId = "account", XId = "a", Name = "a", CateType = VideoTypeEnum.dy_custom_collect },
            new DouyinCollectCate { Id = "b", CookieId = "account", XId = "b", Name = "b", CateType = VideoTypeEnum.dy_custom_collect },
            new DouyinCollectCate { Id = "c", CookieId = "other", XId = "c", Name = "c", CateType = VideoTypeEnum.dy_custom_collect }
        }).ExecuteCommandAsync();
        var repo = new DouyinCollectCateRepository(Db);
        await repo.MarkReadyForDefaultAsync("a");
        var firstRound = await Db.Queryable<DouyinCollectCate>().Where(x => x.CookieId == "account").ToListAsync();
        Assert.False(firstRound.All(x => x.SyncReadyForDefault));
        Assert.True(firstRound.Single(x => x.Id == "a").SyncReadyForDefault);
        // A later round can finish the remaining folder without rescanning the first.
        await repo.MarkReadyForDefaultAsync("b");
        Assert.True((await Db.Queryable<DouyinCollectCate>().Where(x => x.CookieId == "account").ToListAsync()).All(x => x.SyncReadyForDefault));
        await repo.MarkReadyForDefaultAsync("c");
        await repo.ResetReadyForDefaultAsync("account");
        Assert.False(await Db.Queryable<DouyinCollectCate>().Where(x => x.CookieId == "account" && x.SyncReadyForDefault).AnyAsync());
        Assert.True((await Db.Queryable<DouyinCollectCate>().InSingleAsync("c")).SyncReadyForDefault);
        await repo.MarkReadyForDefaultAsync("a");
        await repo.SwitchBatchAsync(new() { new() { Id = "a", Sync = true, SaveFolder = "changed" } });
        Assert.False((await Db.Queryable<DouyinCollectCate>().InSingleAsync("a")).SyncReadyForDefault);
    }

    [Fact]
    public async Task AudioFlagDefaultsOffAndSurvivesRemoteRefresh()
    {
        var category = new DouyinCollectCate { Id = "audio-cate", CookieId = "cookie", XId = "remote", Name = "音频同步", CateType = VideoTypeEnum.dy_custom_collect };
        await Db.Insertable(category).ExecuteCommandAsync();
        Assert.False((await Db.Queryable<DouyinCollectCate>().InSingleAsync(category.Id)).AutoExportAudio);
        var repo = new DouyinCollectCateRepository(Db);
        await repo.SwitchBatchAsync(new() { new() { Id = category.Id, Sync = true, AutoExportAudio = true } });
        Assert.True((await Db.Queryable<DouyinCollectCate>().InSingleAsync(category.Id)).AutoExportAudio);
        var service = new dy.net.service.DouyinCollectCateService(repo);
        var result = await service.Sync(new() { new() { CookieId = "cookie", XId = "remote", Name = "renamed", CateType = VideoTypeEnum.dy_custom_collect, Total = 3 } }, "cookie", VideoTypeEnum.dy_custom_collect);
        Assert.True(result.succ);
        var reloaded = await Db.Queryable<DouyinCollectCate>().InSingleAsync(category.Id);
        Assert.Equal("renamed", reloaded.Name);
        Assert.True(reloaded.AutoExportAudio);
        await repo.SwitchBatchAsync(new() { new() { Id = category.Id, Sync = true, AutoExportAudio = false } });
        Assert.False((await Db.Queryable<DouyinCollectCate>().InSingleAsync(category.Id)).AutoExportAudio);
    }

    [Fact]
    public async Task ProgressSurvivesReloadAndConfigurationChanges()
    {
        var category = new DouyinCollectCate { Id = "cate", CookieId = "cookie", XId = "remote", Name = "test", CateType = VideoTypeEnum.dy_mix, Sync = true };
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
