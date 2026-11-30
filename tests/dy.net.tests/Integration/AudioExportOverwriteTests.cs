using System.Reflection;
using dy.net.Controllers;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace dy.net.tests.Integration;

public class AudioExportOverwriteTests : SqliteTestBase
{
    [Fact]
    public async Task RenameAndFormatChangeReuseRecordAndRetainOldFileUntilSuccess()
    {
        var source = Path.GetTempFileName();
        var oldPath = Path.GetTempFileName();
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(source, "source video");
            await File.WriteAllTextAsync(oldPath, "old audio");
            await Db.Insertable(new DouyinVideo { Id = "video", VideoSavePath = source }).ExecuteCommandAsync();
            await Db.Insertable(new AudioExport { Id = "original", VideoId = "video", Format = "m4a", FileName = "old.m4a", OutputPath = oldPath, Status = "completed", CreatedAt = DateTime.Now }).ExecuteCommandAsync();
            var worker = new AudioExportWorker(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), new ConfigurationBuilder().Build(), directory);
            var controller = new AudioExportsController(Db, worker);
            var response = Assert.IsType<OkObjectResult>(await controller.Create(new() { VideoId = "video", ExportId = "original", Format = "mp3", FileName = "new", Overwrite = true }));
            var task = Assert.IsType<DouyinApiResponse<AudioExport>>(response.Value).Data;
            Assert.Equal("original", task.Id);
            Assert.Equal("new.mp3", task.FileName);
            Assert.Equal(oldPath, task.PreviousOutputPath);
            Assert.Equal(1, await Db.Queryable<AudioExport>().CountAsync());
            Assert.Equal("old audio", await File.ReadAllTextAsync(oldPath));
            var replace = typeof(AudioExportWorker).GetMethod("ReplacePreviousExportsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await (Task)replace.Invoke(worker, new object[] { Db, task })!);
            Assert.True(File.Exists(oldPath));
            // A failed attempt must retain the original cleanup path on the next retry.
            task.Status = "failed";
            await Db.Updateable(task).ExecuteCommandAsync();
            var retry = Assert.IsType<OkObjectResult>(await controller.Create(new() { VideoId = "video", ExportId = "original", Format = "mp3", FileName = "retry", Overwrite = true }));
            task = Assert.IsType<DouyinApiResponse<AudioExport>>(retry.Value).Data;
            Assert.Equal(oldPath, task.PreviousOutputPath);
            await File.WriteAllTextAsync(task.OutputPath, "new audio");
            await (Task)replace.Invoke(worker, new object[] { Db, task })!;
            Assert.False(File.Exists(oldPath));
            Assert.Null(task.PreviousOutputPath);
            Assert.Equal("source video", await File.ReadAllTextAsync(source));
            Assert.Equal(1, await Db.Queryable<AudioExport>().CountAsync());
        }
        finally
        {
            File.Delete(source);
            File.Delete(oldPath);
            Directory.Delete(directory, true);
        }
    }
}
