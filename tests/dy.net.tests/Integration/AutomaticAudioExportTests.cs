using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using Xunit;

namespace dy.net.tests.Integration;

public class AutomaticAudioExportTests : SqliteTestBase
{
    [Theory]
    [InlineData("音频同步", VideoTypeEnum.dy_custom_collect, false, 0)]
    [InlineData("普通收藏夹", VideoTypeEnum.dy_custom_collect, false, 0)]
    [InlineData("普通收藏夹", VideoTypeEnum.dy_custom_collect, true, 1)]
    [InlineData("音频同步", VideoTypeEnum.dy_custom_collect, true, 1)]
    [InlineData("音频同步", VideoTypeEnum.dy_mix, true, 0)]
    [InlineData("音频同步", VideoTypeEnum.dy_collects, true, 0)]
    public async Task OnlyEnabledCustomFolderQueuesAudioAndRetainsSource(string name, VideoTypeEnum type, bool enabled, int expected)
    {
        var source = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(source, "original video");
            await Db.Insertable(new DouyinVideo { Id = "video", AwemeId = "aweme", VideoSavePath = source, VideoTitle = "标题", Author = "作者" }).ExecuteCommandAsync();
            var category = new DouyinCollectCate { Name = name, CateType = type, AutoExportAudio = enabled };
            Assert.Equal(expected, await AudioExportQueue.EnqueueAutomaticAsync(Db, category, new[] { "aweme", "aweme" }));
            Assert.Equal(0, await AudioExportQueue.EnqueueAutomaticAsync(Db, category, new[] { "aweme" }));
            Assert.Equal(expected, await Db.Queryable<AudioExport>().CountAsync());
            Assert.Equal("original video", await File.ReadAllTextAsync(source));
            if (expected > 0)
            {
                var task = await Db.Queryable<AudioExport>().FirstAsync();
                Assert.Equal("queued", task.Status);
                Assert.Equal("m4a", task.Format);
                Assert.Equal("video", task.VideoId);
                Assert.Equal("作者", task.Author);
                Assert.EndsWith(".m4a", task.FileName);
            }
        }
        finally { File.Delete(source); }
    }

    [Theory]
    [InlineData("queued", 0)]
    [InlineData("processing", 0)]
    [InlineData("completed", 0)]
    [InlineData("failed", 1)]
    public async Task ExistingExportsPreventDuplicateTasksButFailureCanRetry(string status, int expected)
    {
        var source = Path.GetTempFileName();
        try
        {
            await Db.Insertable(new DouyinVideo { Id = "video", AwemeId = "aweme", VideoSavePath = source }).ExecuteCommandAsync();
            await Db.Insertable(new AudioExport { Id = "previous", VideoId = "video", Format = "mp3", Status = status, CreatedAt = DateTime.Now }).ExecuteCommandAsync();
            Assert.Equal(expected, await AudioExportQueue.EnqueueAutomaticAsync(Db,
                new() { Name = "普通收藏夹", CateType = VideoTypeEnum.dy_custom_collect, AutoExportAudio = true }, new[] { "aweme" }));
        }
        finally { File.Delete(source); }
    }

    [Fact]
    public async Task MissingSourceDoesNotQueue()
    {
        await Db.Insertable(new DouyinVideo { Id = "video", AwemeId = "aweme", VideoSavePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")) }).ExecuteCommandAsync();
        Assert.Equal(0, await AudioExportQueue.EnqueueAutomaticAsync(Db,
            new() { Name = "普通收藏夹", CateType = VideoTypeEnum.dy_custom_collect, AutoExportAudio = true }, new[] { "aweme" }));
    }
}
