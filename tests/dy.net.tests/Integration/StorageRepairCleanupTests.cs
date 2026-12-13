using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using Xunit;

namespace dy.net.tests.Integration;

[Collection("StorageRepair")]
public class StorageRepairCleanupTests : SqliteTestBase
{
    [Fact]
    public async Task MissingCoverAndClipsHaveAnExecutablePreviewAndAreCleanedOnlyAfterConfirmation()
    {
        var root = Path.Combine(Path.GetTempPath(), "cleanup-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var main = Path.Combine(root, "7577370053222403355.mp4"); var cover = Path.Combine(root, "poster.jpg");
            var missing = Path.Combine(root, "missing-clip.mp4"); var kept = Path.Combine(root, "kept-clip.mp4");
            File.WriteAllBytes(main, new byte[10]); File.WriteAllBytes(kept, new byte[3]);
            var video = new DouyinVideo { Id = "video", AwemeId = "7577370053222403355", VideoSavePath = main, VideoCoverSavePath = cover, FileSize = 999,
                SavedFiles = JsonConvert.SerializeObject(new[] { main, cover, missing, kept }),
                DynamicVideos = JsonConvert.SerializeObject(new[] { new DouyinMergeVideoDto { Path = missing }, new DouyinMergeVideoDto { Path = kept } }) };
            await Db.Insertable(video).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            var pending = await repair.LogsAsync(1, 50, "unresolved");
            Assert.Equal(1, pending.Total); Assert.Equal("plan_cleanup", pending.Items[0].Action);
            Assert.Equal(999, (await Db.Queryable<DouyinVideo>().InSingleAsync("video")).FileSize);
            Assert.Equal(cover, (await Db.Queryable<DouyinVideo>().InSingleAsync("video")).VideoCoverSavePath);
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, Ids = new() { pending.Items[0].Id } });
            await repair.RunAsync(default);
            var updated = await Db.Queryable<DouyinVideo>().InSingleAsync("video");
            Assert.Null(updated.VideoCoverSavePath); Assert.Equal(13, updated.FileSize); Assert.Equal("ok", updated.FileSizeStatus);
            var saved = JsonConvert.DeserializeObject<List<string>>(updated.SavedFiles);
            Assert.DoesNotContain(missing, saved); Assert.DoesNotContain(cover, saved);
            var clips = JsonConvert.DeserializeObject<List<DouyinMergeVideoDto>>(updated.DynamicVideos);
            Assert.Equal(kept, Assert.Single(clips).Path);
            Assert.Equal(0, (await repair.LogsAsync(1, 50, "unresolved")).Total);
            Assert.Equal(0, (await repair.GetAsync()).Unresolved);
            Assert.True(File.Exists(main)); Assert.True(File.Exists(kept));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CoverRestoredAfterPreviewCancelsCleanup()
    {
        var root = Path.Combine(Path.GetTempPath(), "cleanup-restored-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try
        {
            var main = Path.Combine(root, "7577370053222403355.mp4"); var cover = Path.Combine(root, "poster.jpg");
            File.WriteAllBytes(main, new byte[10]);
            await Db.Insertable(new DouyinVideo { Id = "video", AwemeId = "7577370053222403355", VideoSavePath = main, VideoCoverSavePath = cover }).ExecuteCommandAsync();
            var repair = new StorageRepairService(Db, new ConfigurationBuilder().Build());
            await repair.StartAsync(); await repair.RunAsync(default, new[] { root });
            File.WriteAllBytes(cover, new byte[3]);
            await repair.ConfirmAsync(new() { RunId = (await repair.GetAsync()).RunId, All = true }); await repair.RunAsync(default);
            Assert.Equal(cover, (await Db.Queryable<DouyinVideo>().InSingleAsync("video")).VideoCoverSavePath);
            Assert.True(File.Exists(cover)); Assert.Equal(1, (await repair.GetAsync()).Errors);
        }
        finally { Directory.Delete(root, true); }
    }
}
