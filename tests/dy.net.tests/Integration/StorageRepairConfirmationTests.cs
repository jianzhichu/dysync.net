using dy.net.model.entity;
using dy.net.service;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace dy.net.tests.Integration;

[Collection("StorageRepair")]
public class StorageRepairConfirmationTests : SqliteTestBase
{
    [Fact]
    public async Task ConfirmationRechecksSynchronizationAndAudioScanDoesNotWriteBusinessRows()
    {
        var root = Path.Combine(Path.GetTempPath(), "confirmation-audio-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "export.mp3"); File.WriteAllBytes(path, new byte[12]);
            await Db.Insertable(new AudioExport { Id = "audio", VideoId = "video", Format = "mp3", CreatedAt = DateTime.UtcNow, OutputPath = path, FileSize = 999, Status = "completed" }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            Assert.Equal(999, (await Db.Queryable<AudioExport>().InSingleAsync("audio")).FileSize);
            await Db.Insertable(new DouyinCookie { Id = "account", Status = 1, UserName = "enabled" }).ExecuteCommandAsync();
            var runId = (await repair.GetAsync()).RunId;
            await Assert.ThrowsAsync<InvalidOperationException>(() => repair.ConfirmAsync(new() { RunId = runId, All = true }));
            Assert.False(StorageRepairRuntime.Active);
            await Db.Updateable<DouyinCookie>().SetColumns(x => x.Status == 0).Where(x => x.Id == "account").ExecuteCommandAsync();
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, All = true }); await repair.RunAsync(default);
            Assert.Equal(12, (await Db.Queryable<AudioExport>().InSingleAsync("audio")).FileSize);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task LegacyAutomaticDeletionTaskIsConvertedToUnconfirmedPreview()
    {
        var root = Path.Combine(Path.GetTempPath(), "confirmation-legacy-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "first.mp4"), new byte[10]); File.WriteAllBytes(Path.Combine(root, "second.mp4"), new byte[10]);
            await Db.Insertable(new StorageRepairState { Json = Newtonsoft.Json.JsonConvert.SerializeObject(new dy.net.model.dto.StorageRepairProgress { RunId = "old", SchemaVersion = 2, Phase = "delete" }) }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build()); await repair.RunAsync(default, new[] { root });
            Assert.Equal("preview", (await repair.GetAsync()).Phase); Assert.Equal(2, Directory.GetFiles(root).Length);
            Assert.Equal(0, (await repair.GetAsync()).Deleted);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ScanIsReadOnlyAndOnlySelectedMissingRecordIsRemoved()
    {
        var root = Path.Combine(Path.GetTempPath(), "confirmation-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var main = Path.Combine(root, "7577370053222403355.mp4"); File.WriteAllBytes(main, new byte[10]);
            await Db.Insertable(new[] {
                new DouyinVideo { Id = "present", AwemeId = "7577370053222403355", VideoSavePath = main, VideoCoverSavePath = Path.Combine(root,"poster.jpg"), FileSize = 999 },
                new DouyinVideo { Id = "missing", AwemeId = "7577370053222403356", VideoSavePath = Path.Combine(root,"7577370053222403356.mp4"), FileSize = 888 }
            }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            var state = await repair.GetAsync(); Assert.Equal("preview", state.Phase);
            Assert.Equal(999, (await Db.Queryable<DouyinVideo>().InSingleAsync("present")).FileSize);
            Assert.Equal(888, (await Db.Queryable<DouyinVideo>().InSingleAsync("missing")).FileSize);
            var remove = await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "plan_remove").SingleAsync();
            Assert.Equal("missing", remove.VideoId);
            await repair.ConfirmAsync(new() { RunId = state.RunId, Ids = new() { remove.Id } }); await repair.RunAsync(default);
            Assert.Null(await Db.Queryable<DouyinVideo>().InSingleAsync("missing"));
            Assert.Equal(999, (await Db.Queryable<DouyinVideo>().InSingleAsync("present")).FileSize);
            Assert.True(File.Exists(main)); Assert.Equal(1, (await repair.GetAsync()).RemovedRecords);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SelectingOnlyDuplicateDeletionDoesNotDeleteUnselectedRecordReferences()
    {
        var root = Path.Combine(Path.GetTempPath(), "confirmation-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var a = Path.Combine(root, "a.mp4"); var b = Path.Combine(root, "b.mp4");
            File.WriteAllBytes(a, new byte[10]); File.WriteAllBytes(b, new byte[10]);
            await Db.Insertable(new[] { new DouyinVideo { Id = "a", VideoSavePath = a }, new DouyinVideo { Id = "b", VideoSavePath = b } }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            Assert.True(File.Exists(a)); Assert.True(File.Exists(b));
            var filePlan = await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "plan_file").SingleAsync();
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, Ids = new() { filePlan.Id } }); await repair.RunAsync(default);
            Assert.True(File.Exists(a)); Assert.True(File.Exists(b)); Assert.Equal(0, (await repair.GetAsync()).Deleted);
            Assert.Equal(a, (await Db.Queryable<DouyinVideo>().InSingleAsync("a")).VideoSavePath);
            Assert.Equal(b, (await Db.Queryable<DouyinVideo>().InSingleAsync("b")).VideoSavePath);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ChangedRecordAndWrongRunAreRejectedAfterPreview()
    {
        var root = Path.Combine(Path.GetTempPath(), "confirmation-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "7577370053222403355.mp4");
            await Db.Insertable(new DouyinVideo { Id = "missing", AwemeId = "7577370053222403355", VideoSavePath = path }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            await Assert.ThrowsAsync<InvalidOperationException>(() => repair.ConfirmAsync(new() { RunId = "stale", All = true }));
            File.WriteAllBytes(path, new byte[11]); // Work reappeared after the scan.
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, All = true }); await repair.RunAsync(default);
            Assert.NotNull(await Db.Queryable<DouyinVideo>().InSingleAsync("missing")); Assert.True(File.Exists(path));
            Assert.Equal(1, await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "apply_error").CountAsync());
        }
        finally { Directory.Delete(root, true); }
    }
}
