using System.Diagnostics;
using System.Reflection;
using dy.net.Controllers;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using dy.net.utils;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace dy.net.tests.Integration;

public class AudioExportTests : SqliteTestBase
{
    private AudioExportWorker Worker(string directory) => new(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
        new ConfigurationBuilder().Build(), Path.Combine(directory, "auditexport"));

    [Fact]
    public async Task CreateValidatesFormatAndMissingSource()
    {
        var controller = new AudioExportsController(Db, Worker(Path.GetTempPath()));
        var invalid = Assert.IsType<OkObjectResult>(await controller.Create(new() { VideoId = "missing", Format = "exe" }));
        var missing = Assert.IsType<OkObjectResult>(await controller.Create(new() { VideoId = "missing", Format = "mp3" }));
        Assert.NotEqual(0, ((DouyinApiResponse<object>)invalid.Value).Code);
        Assert.NotEqual(0, ((DouyinApiResponse<object>)missing.Value).Code);
        Assert.Equal(0, await Db.Queryable<AudioExport>().CountAsync());
    }

    [Fact]
    public async Task ListUsesDescendingCreationTimeAndPagination()
    {
        for (int i = 0; i < 5; i++)
            await Db.Insertable(new AudioExport { Id = i.ToString(), VideoId = "video", Format = "mp3", Status = "queued", CreatedAt = new DateTime(2026, 1, 1).AddMinutes(i) }).ExecuteCommandAsync();
        var result = Assert.IsType<OkObjectResult>(await new AudioExportsController(Db, Worker(Path.GetTempPath())).List(2, 2));
        var json = System.Text.Json.JsonSerializer.Serialize(result.Value);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var data = document.RootElement.GetProperty("data");
        Assert.Equal(5, data.GetProperty("total").GetInt32());
        Assert.Equal(new[] { "2", "1" }, data.GetProperty("records").EnumerateArray().Select(x => x.GetProperty("Id").GetString()));
    }

    [Fact]
    public async Task NewTasksUseFixedExportDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "audio-path-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "source.mp4");
            await File.WriteAllTextAsync(source, "source");
            await Db.Insertable(new DouyinVideo { Id = "source", VideoSavePath = source, VideoTitle = "测试视频" }).ExecuteCommandAsync();
            var worker = Worker(directory);
            var controller = new AudioExportsController(Db, worker);
            var result = Assert.IsType<OkObjectResult>(await controller.Create(new() { VideoId = "source", Format = "m4a" }));
            var task = Assert.IsType<DouyinApiResponse<AudioExport>>(result.Value).Data;
            Assert.Equal("source.m4a", task.FileName);
            Assert.Equal(worker.OutputDirectory, Path.GetDirectoryName(task.OutputPath));
            Directory.CreateDirectory(worker.OutputDirectory);
            await File.WriteAllTextAsync(task.OutputPath, "audio");
            task.Status = "completed";
            await Db.Updateable(task).ExecuteCommandAsync();
            var download = Assert.IsType<PhysicalFileResult>(await controller.Download(task.Id));
            Assert.Equal(task.OutputPath, download.FileName);
            Assert.Equal(task.FileName, download.FileDownloadName);
            var productionWorker = new AudioExportWorker(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), new ConfigurationBuilder().Build());
            Assert.Equal(OperatingSystem.IsWindows() ? Path.Combine(AppContext.BaseDirectory, "auditexport") : "/app/auditexport", productionWorker.OutputDirectory);
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public async Task ExportFailureIncludesFfmpegDiagnostic()
    {
        var directory = Path.Combine(Path.GetTempPath(), "audio-error-test-" + Guid.NewGuid().ToString("N"));
        var worker = Worker(directory);
        var task = new AudioExport { Id = "missing", Format = "mp3" };
        var method = typeof(AudioExportWorker).GetMethod("ExportAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await (Task)method.Invoke(worker, new object[] { Path.Combine(directory, "missing.mp4"), task, CancellationToken.None })!);
        Assert.StartsWith("FFmpeg 导出失败：", error.Message);
        Assert.Contains("missing.mp4", error.Message);
        Assert.DoesNotContain("视频可能没有音轨或文件已损坏", error.Message);
    }
    [Fact]
    public async Task RepeatExportRequiresConfirmationAndUsesSameOutputPath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "repeat-audio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "video.mp4");
            await File.WriteAllTextAsync(source, "source");
            await Db.Insertable(new DouyinVideo { Id = "v1", Author = "历史作者", VideoTitle = "历史视频", VideoSavePath = source }).ExecuteCommandAsync();
            var controller = new AudioExportsController(Db, Worker(directory));
            var first = Assert.IsType<DouyinApiResponse<AudioExport>>(Assert.IsType<OkObjectResult>(await controller.Create(new() { VideoId = "v1", Format = "m4a" })).Value).Data;
            Assert.NotEqual(0, Assert.IsType<DouyinApiResponse<object>>(Assert.IsType<OkObjectResult>(await controller.Create(new() { VideoId = "v1", Format = "m4a", Overwrite = true })).Value).Code);
            first.Status = "completed";
            await Db.Updateable(first).ExecuteCommandAsync();
            Assert.NotEqual(0, Assert.IsType<DouyinApiResponse<object>>(Assert.IsType<OkObjectResult>(await controller.Create(new() { VideoId = "v1", Format = "m4a" })).Value).Code);
            var second = Assert.IsType<DouyinApiResponse<AudioExport>>(Assert.IsType<OkObjectResult>(await controller.Create(new() { VideoId = "v1", Format = "m4a", Overwrite = true })).Value).Data;
            Assert.NotEqual(first.Id, second.Id);
            Assert.Equal(first.OutputPath, second.OutputPath);
            second.Status = "completed";
            await Db.Updateable(second).ExecuteCommandAsync();
            var mp3 = Assert.IsType<DouyinApiResponse<AudioExport>>(Assert.IsType<OkObjectResult>(await controller.Create(new() { VideoId = "v1", Format = "mp3", Overwrite = true, FileName = "我的课程" })).Value).Data;
            Assert.NotEqual(second.OutputPath, mp3.OutputPath);
            Assert.Equal("我的课程.mp3", mp3.FileName);
            Assert.Equal(mp3.FileName, (await Db.Queryable<AudioExport>().InSingleAsync(mp3.Id)).FileName);
            var result = Assert.IsType<OkObjectResult>(await controller.List(author: "历史", title: "历史", format: "mp3", status: "queued"));
            using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(result.Value));
            Assert.Equal(1, json.RootElement.GetProperty("data").GetProperty("total").GetInt32());
            Assert.Equal(3, await Db.Queryable<AudioExport>().CountAsync());
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void FpkUsesConfiguredPathWhileDockerIgnoresIt()
    {
        var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var root = Path.Combine(Path.GetTempPath(), "audio-default");
        var custom = Path.Combine(Path.GetTempPath(), "nas-custom-audio");
        var fpkConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { ["deploy"] = "fn" }).Build();
        var dockerConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { ["deploy"] = "docker" }).Build();
        var fpk = new AudioExportWorker(scopes, fpkConfig, root);
        var docker = new AudioExportWorker(scopes, dockerConfig, root);
        var task = new AudioExport { Id = "task", VideoId = "video", Format = "mp3" };
        Assert.Equal(custom, Path.GetDirectoryName(fpk.ResolveOutputPath(task, custom)));
        Assert.Equal(root, Path.GetDirectoryName(fpk.ResolveOutputPath(task, "  ")));
        Assert.Equal(root, Path.GetDirectoryName(docker.ResolveOutputPath(task, custom)));
        Assert.Throws<InvalidOperationException>(() => fpk.ResolveOutputPath(task, "relative/path"));
    }
    [Fact]
    public async Task RenamingReplacesOldFileAndKeepsOtherFormats()
    {
        var directory = Path.Combine(Path.GetTempPath(), "rename-audio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var oldPath = Path.Combine(directory, "旧名称.m4a");
            var otherPath = Path.Combine(directory, "旧名称.mp3");
            var newPath = Path.Combine(directory, "新名称.m4a");
            await File.WriteAllTextAsync(oldPath, "old audio");
            await File.WriteAllTextAsync(otherPath, "other format");
            var old = new AudioExport { Id = "old", VideoId = "video", Format = "m4a", FileName = "旧名称.m4a", OutputPath = oldPath, Status = "completed", CreatedAt = DateTime.Now };
            var other = new AudioExport { Id = "other", VideoId = "video", Format = "mp3", FileName = "旧名称.mp3", OutputPath = otherPath, Status = "completed", CreatedAt = DateTime.Now };
            await Db.Insertable(new[] { old, other }).ExecuteCommandAsync();
            var task = new AudioExport { Id = "new", VideoId = "video", Format = "m4a", FileName = "新名称.m4a", OutputPath = newPath, FileSize = 9 };
            var worker = Worker(directory);
            var method = typeof(AudioExportWorker).GetMethod("ReplacePreviousExportsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await (Task)method.Invoke(worker, new object[] { Db, task })!);
            Assert.True(File.Exists(oldPath));
            await File.WriteAllTextAsync(newPath, "new audio");
            await (Task)method.Invoke(worker, new object[] { Db, task })!;
            Assert.False(File.Exists(oldPath));
            Assert.True(File.Exists(newPath));
            Assert.True(File.Exists(otherPath));
            var saved = await Db.Queryable<AudioExport>().InSingleAsync(old.Id);
            Assert.Equal(newPath, saved.OutputPath);
            Assert.Equal(task.FileName, saved.FileName);
            var download = Assert.IsType<PhysicalFileResult>(await new AudioExportsController(Db, worker).Download(old.Id));
            Assert.Equal(newPath, download.FileName);
            Assert.Equal(task.FileName, download.FileDownloadName);
        }
        finally { Directory.Delete(directory, true); }
    }
    [Theory]
    [InlineData(null, "/video/原视频名称.mp4", "原视频名称.m4a")]
    [InlineData("", "C:\\video\\原视频名称.mp4", "原视频名称.m4a")]
    [InlineData("自定义课程", "/video/original.mp4", "自定义课程.m4a")]
    [InlineData("自定义课程.mp3", "/video/original.mp4", "自定义课程.m4a")]
    [InlineData("../课程:第1章?", "/video/original.mp4", "_课程_第1章_.m4a")]
    public void FileNamesUseCustomNameOrOriginalVideoName(string custom, string source, string expected)
    {
        Assert.Equal(expected, AudioExportFileName.Create(custom, source, "视频标题", "m4a"));
    }

    [Fact]
    public void LongChineseFileNamesFitFilesystemLimit()
    {
        var name = AudioExportFileName.Create(new string('课', 200), null, null, "mp3");
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(name) < 200);
        Assert.EndsWith(".mp3", name);
    }
    [Theory]
    [InlineData("mp3", "aac")]
    [InlineData("m4a", "aac")]
    [InlineData("m4a", "pcm_s16le")]
    public async Task ExportsPlayableAudioFromLocalVideo(string format, string sourceCodec)
    {
        var directory = Path.Combine(Path.GetTempPath(), "audio-export-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "source with spaces.mkv");
            var info = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, RedirectStandardError = true };
            foreach (var arg in new[] { "-y", "-f", "lavfi", "-i", "color=c=black:s=32x32:d=1", "-f", "lavfi", "-i", "sine=frequency=440:duration=1", "-c:v", "mpeg4", "-c:a", sourceCodec, "-shortest", source }) info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, await error);
            var worker = Worker(directory);
            Directory.CreateDirectory(worker.OutputDirectory);
            var task = new AudioExport { Id = Guid.NewGuid().ToString("N"), Format = format };
            await (Task)typeof(AudioExportWorker).GetMethod("ExportAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(worker, new object[] { source, task, CancellationToken.None })!;
            var path = worker.GetOutputPath(task);
            Assert.True(new FileInfo(path).Length > 0);
            // A repeated export replaces the same output and leaves no partial file.
            await File.WriteAllTextAsync(path, "old content");
            await (Task)typeof(AudioExportWorker).GetMethod("ExportAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(worker, new object[] { source, task, CancellationToken.None })!;
            Assert.True(new FileInfo(path).Length > 100);
            Assert.False(File.Exists(path + ".part." + task.Format));
            var probe = new ProcessStartInfo("ffprobe") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (var arg in new[] { "-v", "error", "-show_entries", "stream=codec_type", "-of", "csv=p=0", worker.GetOutputPath(task) }) probe.ArgumentList.Add(arg);
            using var check = Process.Start(probe);
            var output = await check.StandardOutput.ReadToEndAsync();
            await check.WaitForExitAsync();
            Assert.Equal(0, check.ExitCode);
            Assert.Equal("audio", output.Trim());
        }
        finally { Directory.Delete(directory, true); }
    }
}



