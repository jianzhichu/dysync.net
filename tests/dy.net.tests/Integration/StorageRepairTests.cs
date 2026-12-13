using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using dy.net.repository;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using Xunit;

namespace dy.net.tests.Integration;

[Collection("StorageRepair")]
public class StorageRepairTests : SqliteTestBase
{
    private const string Work = "7577370053222403355";
    [Fact]
    public async Task StaleDirectoryManifestEntryIsRemovedWithoutHidingMissingFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "manifest-directory-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var videoPath = Path.Combine(root, Work + ".mp4"); var cover = Path.Combine(root, Work + "-poster.jpg");
            File.WriteAllBytes(videoPath, new byte[123]); File.WriteAllBytes(cover, new byte[7]);
            var video = new DouyinVideo { Id = "video", AwemeId = Work, VideoSavePath = videoPath, VideoCoverSavePath = cover,
                SavedFiles = JsonConvert.SerializeObject(new[] { videoPath, root, cover }), FileSizeStatus = "missing" };
            await Db.Insertable(video).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            Assert.Equal("preview", (await repair.GetAsync()).Phase);
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, All = true });
            await repair.RunAsync(default);
            var updated = await Db.Queryable<DouyinVideo>().InSingleAsync("video");
            Assert.Equal("ok", updated.FileSizeStatus); Assert.Equal(130, updated.FileSize);
            Assert.DoesNotContain(root, JsonConvert.DeserializeObject<List<string>>(updated.SavedFiles));
            Assert.Equal(0, (await repair.GetAsync()).Unresolved);
            File.Delete(cover);
            dy.net.utils.WorkFileInventory.Refresh(updated);
            Assert.Equal("missing", updated.FileSizeStatus);
            Assert.Contains(cover, JsonConvert.DeserializeObject<List<string>>(updated.SavedFiles));
        }
        finally { Directory.Delete(root, true); }
    }
    private class ReadOnlyHistoryRepair : StorageRepairService
    {
        private readonly string history;
        public ReadOnlyHistoryRepair(SqlSugar.ISqlSugarClient db, string history) : base(db, new ConfigurationBuilder().Build()) => this.history = history;
        protected override IEnumerable<string> MountLines() => new[] { $"22 1 8:1 /history {history} ro - ext4 /dev/sda rw" };
    }
    [Fact]
    public async Task ReadOnlyDuplicatesAreRetainedWithoutPendingDeletionOrErrors()
    {
        var root = Path.Combine(Path.GetTempPath(), "readonly-repair-" + Guid.NewGuid());
        var current = Path.Combine(root, "current"); var history = Path.Combine(root, "history");
        Directory.CreateDirectory(current); Directory.CreateDirectory(history);
        try
        {
            var keep = Path.Combine(current, Work + ".mp4"); var old = Path.Combine(history, Work + ".mp4");
            File.WriteAllBytes(keep, new byte[10]); File.WriteAllBytes(old, new byte[10]);
            await Db.Insertable(new DouyinCookie { Id = "account", UserName = "test", SavePath = current }).ExecuteCommandAsync();
            await Db.Insertable(new DouyinVideo { Id = "video", CookieId = "account", AwemeId = Work, VideoSavePath = old }).ExecuteCommandAsync();
            var repair = new ReadOnlyHistoryRepair(Db, history);
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            Assert.Equal("preview", (await repair.GetAsync()).Phase);
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, All = true });
            await repair.RunAsync(default);
            var state = await repair.GetAsync();
            Assert.True(state.Phase == "complete", Newtonsoft.Json.JsonConvert.SerializeObject(state)); Assert.Equal(0, state.Errors); Assert.Equal(0, state.Deleted);
            Assert.True(File.Exists(old)); Assert.True(File.Exists(keep));
            Assert.Equal(keep, (await Db.Queryable<DouyinVideo>().InSingleAsync("video")).VideoSavePath);
            Assert.Equal(1, await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "retained_readonly").CountAsync());
            Assert.Equal(0, await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "delete_pending").CountAsync());
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task OneRunRepairsAllReferencesAndSizesBeforeDeletingIdenticalMedia()
    {
        var root = Path.Combine(Path.GetTempPath(), "storage-repair-" + Guid.NewGuid());
        var current = Path.Combine(root, "current"); var history = Path.Combine(root, "history", "work@" + Work);
        Directory.CreateDirectory(current); Directory.CreateDirectory(history);
        try
        {
            var keep = Path.Combine(current, Work + ".mp4"); var duplicate = Path.Combine(history, Work + ".mp4");
            File.WriteAllBytes(keep, new byte[123]); File.WriteAllBytes(duplicate, new byte[123]);
            File.WriteAllBytes(Path.Combine(current, "poster.jpg"), new byte[7]);
            var different = Path.Combine(history, "other.mp4"); File.WriteAllBytes(different, Enumerable.Repeat((byte)1, 123).ToArray());
            await Db.Insertable(new DouyinCookie { Id = "account", UserName = "one", SavePath = current }).ExecuteCommandAsync();
            var video = new DouyinVideo { Id = "one", CookieId = "account", AwemeId = Work, VideoSavePath = duplicate,
                VideoCoverSavePath = Path.Combine(root, "old-category", "poster.jpg"), FileSize = 999,
                DynamicVideos = JsonConvert.SerializeObject(new[] { new DouyinMergeVideoDto { Path = duplicate } }),
                SavedFiles = JsonConvert.SerializeObject(new[] { duplicate }) };
            await Db.Insertable(video).ExecuteCommandAsync();
            // Another account can reference identical content; its account identity must remain intact.
            await Db.Insertable(new DouyinVideo { Id = "two", CookieId = "second", AwemeId = Work, VideoSavePath = duplicate, FileSize = 999 }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            Assert.True((await repair.StartAsync()).Running);
            await repair.RunAsync(default, new[] { root });
            Assert.Equal("preview", (await repair.GetAsync()).Phase);
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, All = true });
            await repair.RunAsync(default);
            var state = await repair.GetAsync();
            Assert.True(state.Phase == "complete", Newtonsoft.Json.JsonConvert.SerializeObject(state));
            Assert.True(state.Deleted == 1, JsonConvert.SerializeObject(state) + JsonConvert.SerializeObject(await Db.Queryable<StorageRepairLog>().ToListAsync()));
            Assert.False(File.Exists(duplicate)); Assert.True(File.Exists(keep)); Assert.True(File.Exists(different));
            var updated = await Db.Queryable<DouyinVideo>().InSingleAsync("one");
            Assert.Equal(keep, updated.VideoSavePath);
            Assert.Equal(Path.Combine(current, "poster.jpg"), updated.VideoCoverSavePath);
            Assert.Equal(130, updated.FileSize);
            Assert.DoesNotContain(duplicate, updated.DynamicVideos); Assert.DoesNotContain(duplicate, updated.SavedFiles);
            Assert.Equal("second", (await Db.Queryable<DouyinVideo>().InSingleAsync("two")).CookieId);
            Assert.Equal(253, (await Db.Queryable<DouyinVideoStatistic>().InSingleAsync("global")).TotalFileSize);
            Assert.Equal(1, await Db.Queryable<StorageRepairLog>().Where(x => x.Action == "deleted").CountAsync());
            Assert.False(StorageRepairRuntime.Active);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DifferentContentIsPreservedAndMissingFilesAreReported()
    {
        var root = Path.Combine(Path.GetTempPath(), "storage-repair-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var first = Path.Combine(root, "a"); var second = Path.Combine(root, "b"); Directory.CreateDirectory(first); Directory.CreateDirectory(second);
            File.WriteAllBytes(Path.Combine(first, Work + ".mp4"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(second, Work + ".mp4"), new byte[] { 4, 5, 6 });
            await Db.Insertable(new DouyinCookie { Id = "account", UserName = "one", SavePath = root }).ExecuteCommandAsync();
            await Db.Insertable(new DouyinVideo { Id = "missing", CookieId = "account", AwemeId = Work,
                VideoSavePath = Path.Combine(root, "old", Work + ".mp4"), FileSize = 999 }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            Assert.Equal("preview", (await repair.GetAsync()).Phase);
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, All = true });
            await repair.RunAsync(default);
            var state = await repair.GetAsync();
            Assert.True(state.Phase == "complete", Newtonsoft.Json.JsonConvert.SerializeObject(state)); Assert.Equal(0, state.Deleted); Assert.Equal(0, state.Unresolved);
            Assert.True(File.Exists(Path.Combine(first, Work + ".mp4"))); Assert.True(File.Exists(Path.Combine(second, Work + ".mp4")));
            Assert.Null(await Db.Queryable<DouyinVideo>().InSingleAsync("missing"));
            Assert.Equal(1, state.RemovedRecords);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task FolderMigrationUpdatesEveryRecordCoverAndManifestInTheMovedDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "folder-repair-" + Guid.NewGuid());
        var source = Path.Combine(root, "category", "work"); Directory.CreateDirectory(source);
        try
        {
            File.WriteAllBytes(Path.Combine(source, "one.mp4"), new byte[10]);
            File.WriteAllBytes(Path.Combine(source, "two.mp4"), new byte[20]);
            File.WriteAllBytes(Path.Combine(source, "poster.jpg"), new byte[3]);
            var videos = new[] { "one", "two" }.Select(id => new DouyinVideo { Id = id, AwemeId = id, Tag1 = "category", Author = "author",
                VideoSavePath = Path.Combine(source, id + ".mp4"), VideoCoverSavePath = Path.Combine(source, "poster.jpg"),
                SavedFiles = JsonConvert.SerializeObject(new[] { Path.Combine(source, id + ".mp4") }), ViedoType = VideoTypeEnum.dy_collects }).ToList();
            await Db.Insertable(videos).ExecuteCommandAsync();
            var statistics = new DouyinVideoStatisticsService(Db); await statistics.EnsureInitializedAsync();
            var service = new DouyinVideoService(new DouyinVideoRepository(Db), new DouyinCookieRepository(Db), Db, statistics);
            Assert.True(await service.HandOldFolderVideos());
            var updated = await Db.Queryable<DouyinVideo>().OrderBy(x => x.Id).ToListAsync();
            Assert.All(updated, video =>
            {
                Assert.True(File.Exists(video.VideoSavePath)); Assert.True(File.Exists(video.VideoCoverSavePath));
                Assert.DoesNotContain(source, video.SavedFiles);
                Assert.Contains(Path.Combine(root, "author", "work"), video.VideoSavePath);
            });
            Assert.Equal(36, updated.Sum(x => x.FileSize));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void MountAliasesHaveTheSamePhysicalIdentityAndDeletionStaysWithinRoots()
    {
        var lines = new[] { "21 1 8:1 /media/coll /app/collect rw - ext4 /dev/sda rw", "22 1 8:1 /media/coll /app/history rw - ext4 /dev/sda rw" };
        Assert.Equal(StorageRepairService.PhysicalIdentity("/app/collect/work.mp4", lines), StorageRepairService.PhysicalIdentity("/app/history/work.mp4", lines));
        var file = Path.GetTempFileName();
        try { Assert.Throws<ArgumentException>(() => StorageRepairService.ValidateDeletePath(file, new[] { Path.Combine(Path.GetTempPath(), "other-root") })); }
        finally { File.Delete(file); }
    }
}
