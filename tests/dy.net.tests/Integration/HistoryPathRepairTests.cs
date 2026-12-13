using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using Newtonsoft.Json;
using Xunit;

namespace dy.net.tests.Integration;

public class HistoryPathRepairTests : SqliteTestBase
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "history-repair-" + Guid.NewGuid());
    private const string Work = "7577370053222403355";
    private string Current => Path.Combine(folder, "current");
    private string History => Path.Combine(folder, "history");

    private async Task<DouyinVideo> SeedAsync()
    {
        Directory.CreateDirectory(Current); Directory.CreateDirectory(History);
        await Db.Insertable(new DouyinCookie { Id = "account", UserName = "first", SavePath = Current }).ExecuteCommandAsync();
        var old = new DouyinVideo { Id = "video", CookieId = "account", AwemeId = Work, VideoTitle = "work", SyncTime = DateTime.Now,
            VideoSavePath = Path.Combine(Current, "author", Work + ".mp4"), VideoCoverSavePath = Path.Combine(Current, "category", "poster.jpg"),
            FileSize = 999, ViedoType = VideoTypeEnum.dy_collects };
        old.SavedFiles = JsonConvert.SerializeObject(new[] { old.VideoSavePath, old.VideoCoverSavePath });
        await Db.Insertable(old).ExecuteCommandAsync();
        await new DouyinVideoStatisticsService(Db).EnsureInitializedAsync();
        return old;
    }
    private void Write(string directory, string name, int bytes)
    { Directory.CreateDirectory(directory); File.WriteAllBytes(Path.Combine(directory, name), new byte[bytes]); }
    private async Task DrainAsync(HistoryPathRepairService service)
    {
        for (int step = 0; step < 40; step++)
        {
            var state = await service.GetAsync();
            if (state.Phase is "ready" or "applied" or "undone") return;
            Assert.NotEqual("failed", state.Phase);
            await service.StepAsync(default);
        }
        Assert.Fail("History task did not finish");
    }

    [Fact]
    public async Task PreviewDoesNotMutateApplyRepairsCoverAndManifestAndUndoRestoresExactly()
    {
        try
        {
            var old = await SeedAsync();
            var workFolder = Path.Combine(History, "author", "work@" + Work);
            Write(workFolder, Work + ".mp4", 123); Write(workFolder, "poster.jpg", 7);
            var service = new HistoryPathRepairService(Db);
            await service.StartAsync(new() { new() { CookieId = "account", Path = History } });
            await DrainAsync(service);
            var state = await service.GetAsync();
            Assert.Equal(1, state.Ready);
            Assert.Equal(old.VideoSavePath, (await Db.Queryable<DouyinVideo>().InSingleAsync(old.Id)).VideoSavePath);
            await service.CommandAsync("apply");
            await DrainAsync(new HistoryPathRepairService(Db));
            var repaired = await Db.Queryable<DouyinVideo>().InSingleAsync(old.Id);
            Assert.Equal(Path.Combine(workFolder, Work + ".mp4"), repaired.VideoSavePath);
            Assert.Equal(Path.Combine(workFolder, "poster.jpg"), repaired.VideoCoverSavePath);
            Assert.Equal("account", repaired.CookieId);
            Assert.Equal(130, repaired.FileSize);
            Assert.DoesNotContain(Current, repaired.SavedFiles);
            Assert.Equal(130, (await Db.Queryable<DouyinVideoStatistic>().InSingleAsync("global")).TotalFileSize);
            Assert.True(File.Exists(repaired.VideoSavePath));
            await service.CommandAsync("undo"); await DrainAsync(service);
            var undone = await Db.Queryable<DouyinVideo>().InSingleAsync(old.Id);
            Assert.Equal(old.VideoSavePath, undone.VideoSavePath);
            Assert.Equal(old.VideoCoverSavePath, undone.VideoCoverSavePath);
            Assert.Equal(old.SavedFiles, undone.SavedFiles);
            Assert.Equal(999, undone.FileSize);
            Assert.Equal(999, (await Db.Queryable<DouyinVideoStatistic>().InSingleAsync("global")).TotalFileSize);
            Assert.True(File.Exists(Path.Combine(workFolder, Work + ".mp4")));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task MultipleCandidatesRemainConflictsAndOtherAccountsAreNeverRepaired()
    {
        try
        {
            var old = await SeedAsync();
            Write(Path.Combine(History, "one"), Work + ".mp4", 10);
            Write(Path.Combine(History, "two"), Work + ".mp4", 20);
            await Db.Insertable(new DouyinCookie { Id = "other", UserName = "second" }).ExecuteCommandAsync();
            var second = new DouyinVideo { Id = "other-video", CookieId = "other", AwemeId = Work, VideoSavePath = Path.Combine(folder, "missing.mp4") };
            await Db.Insertable(second).ExecuteCommandAsync();
            var service = new HistoryPathRepairService(Db);
            await service.StartAsync(new() { new() { CookieId = "account", Path = History } });
            await DrainAsync(service);
            Assert.Equal(1, (await service.GetAsync()).Conflicts);
            Assert.Equal(0, (await service.GetAsync()).Ready);
            Assert.Single(await Db.Queryable<HistoryPathProposal>().ToListAsync());
            await service.CommandAsync("apply"); await DrainAsync(service);
            Assert.Equal(old.VideoSavePath, (await Db.Queryable<DouyinVideo>().InSingleAsync(old.Id)).VideoSavePath);
            Assert.Equal(second.VideoSavePath, (await Db.Queryable<DouyinVideo>().InSingleAsync(second.Id)).VideoSavePath);
            await Assert.ThrowsAsync<ArgumentException>(() => service.StartAsync(new()
            {
                new() { CookieId = "account", Path = History }, new() { CookieId = "other", Path = History }
            }));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task ApplySkipsConcurrentDatabaseChangesAndDisappearingCandidates()
    {
        try
        {
            var old = await SeedAsync();
            Write(History, Work + ".mp4", 10);
            var service = new HistoryPathRepairService(Db);
            await service.StartAsync(new() { new() { CookieId = "account", Path = History } }); await DrainAsync(service);
            await Db.Updateable<DouyinVideo>().SetColumns(x => x.VideoSavePath == Path.Combine(Current, "new-download.mp4")).Where(x => x.Id == old.Id).ExecuteCommandAsync();
            await service.CommandAsync("apply"); await DrainAsync(service);
            Assert.Equal(1, (await service.GetAsync()).Skipped);
            Assert.Equal(Path.Combine(Current, "new-download.mp4"), (await Db.Queryable<DouyinVideo>().InSingleAsync(old.Id)).VideoSavePath);
            await service.StartAsync(new() { new() { CookieId = "account", Path = History } }); await DrainAsync(service);
            File.Delete(Path.Combine(History, Work + ".mp4"));
            await service.CommandAsync("apply"); await DrainAsync(service);
            Assert.Equal(1, (await service.GetAsync()).Skipped);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task DynamicClipsAreMappedIndividuallyAndUndoDoesNotOverwriteLaterChanges()
    {
        try
        {
            var old = await SeedAsync();
            var clip1 = Work + "_001.mp4"; var clip2 = Work + "_002.mp4";
            old.VideoSavePath = Path.Combine(Current, clip1);
            old.DynamicVideos = JsonConvert.SerializeObject(new[] { new DouyinMergeVideoDto { Path = old.VideoSavePath }, new DouyinMergeVideoDto { Path = Path.Combine(Current, clip2) } });
            old.SavedFiles = null;
            await Db.Updateable(old).ExecuteCommandAsync();
            Write(History, clip1, 11); Write(History, clip2, 22); Write(History, "poster.jpg", 3);
            var service = new HistoryPathRepairService(Db);
            await service.StartAsync(new() { new() { CookieId = "account", Path = History } }); await DrainAsync(service);
            await service.CommandAsync("apply"); await DrainAsync(service);
            var repaired = await Db.Queryable<DouyinVideo>().InSingleAsync(old.Id);
            Assert.Equal(36, repaired.FileSize);
            Assert.DoesNotContain(Current, repaired.DynamicVideos);
            await Db.Updateable<DouyinVideo>().SetColumns(x => x.FileSize == 500).Where(x => x.Id == old.Id).ExecuteCommandAsync();
            await service.CommandAsync("undo"); await DrainAsync(service);
            Assert.Equal(500, (await Db.Queryable<DouyinVideo>().InSingleAsync(old.Id)).FileSize);
            Assert.Equal(1, (await service.GetAsync()).Skipped);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
