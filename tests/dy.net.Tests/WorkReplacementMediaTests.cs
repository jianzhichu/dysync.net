using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;
using dy.net.service;
using dy.net.Tests.TestInfrastructure;

namespace dy.net.Tests;

public class MediaToolsFactAttribute : FactAttribute
{
    public MediaToolsFactAttribute()
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        if (!new[] { "ffmpeg", "ffprobe" }.All(tool => paths.Any(path => File.Exists(Path.Combine(path, tool)))))
            Skip = "Requires FFmpeg and FFprobe on PATH";
    }
}

public class WorkReplacementMediaTests
{
    [MediaToolsFact]
    public async Task MixedAlbum_RebuildsAllPartsInOrderAndPreservesRequiredAttachments()
    {
        using var temp = new TemporaryDirectory();
        var image = Path.Combine(temp.Path, "red.jpg");
        var clip = Path.Combine(temp.Path, "blue.mp4");
        var music = Path.Combine(temp.Path, "music.mp3");
        await Run("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "color=c=red:s=64x96", "-frames:v", "1", image);
        await Run("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "color=c=blue:s=96x64:r=30", "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", clip);
        await Run("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=frequency=440", "-t", "1", music);
        using var factory = new StubHttpClientFactory(new Files(new Dictionary<string, string>
        { ["/red.jpg"] = image, ["/blue.mp4"] = clip, ["/music.mp3"] = music }));
        var service = new WorkReplacementMediaService(new DouyinHttpClientService(factory, null));
        var work = new Aweme
        {
            AwemeId = "album",
            Images = new()
            {
                new ImageItemInfo { UrlList = new() { "https://www.douyin.com/red.jpg" } },
                new ImageItemInfo { DynamicVideo = new Video { PlayAddr = new PlayAddr { UrlList = new() { "https://www.douyin.com/blue.mp4" } } } },
                new ImageItemInfo { UrlList = new() { "https://www.douyin.com/red.jpg" } }
            },
            Music = new Music { PlayUrl = new ImageInfo { UrlList = new() { "https://www.douyin.com/music.mp3" } } }
        };
        var prepared = await service.PrepareAsync(work, new DouyinCookie { Cookies = "test" },
            new AppConfig { DownImage = true, DownMp3 = true, KeepDynamicVideo = true }, Path.Combine(temp.Path, "prepared"), default);
        Assert.Equal(4, prepared.LocalArtifacts.Count);
        Assert.Equal(0, prepared.IsMergeVideo);
        Assert.True(prepared.FileSize > 0);
        await service.ValidateAsync(prepared.LocalVideoPath, default);
        using var probe = JsonDocument.Parse(await Run("ffprobe", "-v", "error", "-show_format", "-show_streams", "-of", "json", prepared.LocalVideoPath));
        var duration = double.Parse(probe.RootElement.GetProperty("format").GetProperty("duration").GetString(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(duration, 7.8, 8.3); // 3 seconds image + 2 seconds live + 3 seconds image
        Assert.Contains(probe.RootElement.GetProperty("streams").EnumerateArray(), stream => stream.GetProperty("codec_type").GetString() == "audio");
        // Inspect one frame at each position: the middle live must not be replaced by its poster.
        foreach (var (time, expected) in new[] { ("1", "red"), ("4", "blue"), ("6", "red") })
        {
            var frame = Path.Combine(temp.Path, "frame-" + time + ".rgb");
            await Run("ffmpeg", "-v", "error", "-y", "-ss", time, "-i", prepared.LocalVideoPath,
                "-frames:v", "1", "-vf", "scale=1:1", "-f", "rawvideo", "-pix_fmt", "rgb24", frame);
            var rgb = await File.ReadAllBytesAsync(frame);
            Assert.True(expected == "red" ? rgb[0] > rgb[2] : rgb[2] > rgb[0]);
        }
    }

    [MediaToolsFact]
    public async Task OrdinaryVideo_PreservesNativeAudioAndDuration()
    {
        using var temp = new TemporaryDirectory();
        var input = Path.Combine(temp.Path, "input.mp4");
        await Run("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "color=c=blue:s=64x96:r=30",
            "-f", "lavfi", "-i", "sine=frequency=880", "-t", "1", "-c:v", "libx264", "-c:a", "aac", input);
        using var factory = new StubHttpClientFactory(new Files(new() { ["/video.mp4"] = input }));
        var service = new WorkReplacementMediaService(new DouyinHttpClientService(factory, null));
        var work = new Aweme { AwemeId = "ordinary", Video = new Video { PlayAddr = new PlayAddr { UrlList = new() { "https://www.douyin.com/video.mp4" } } } };
        var result = await service.PrepareAsync(work, new DouyinCookie { Cookies = "test" }, new AppConfig(), Path.Combine(temp.Path, "prepared"), default);
        using var probe = JsonDocument.Parse(await Run("ffprobe", "-v", "error", "-show_format", "-show_streams", "-of", "json", result.LocalVideoPath));
        Assert.Contains(probe.RootElement.GetProperty("streams").EnumerateArray(), stream => stream.GetProperty("codec_type").GetString() == "audio");
        Assert.InRange(double.Parse(probe.RootElement.GetProperty("format").GetProperty("duration").GetString(), System.Globalization.CultureInfo.InvariantCulture), 0.95, 1.3);
        Assert.Equal(0, result.IsMergeVideo);
    }

    [MediaToolsFact]
    public async Task StaticAlbum_ProducesPlayableVideoWithoutRequiringMusic()
    {
        using var temp = new TemporaryDirectory();
        var image = Path.Combine(temp.Path, "image.jpg");
        await Run("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "color=c=red:s=32x32", "-frames:v", "1", image);
        using var factory = new StubHttpClientFactory(new Files(new() { ["/image.jpg"] = image }));
        var service = new WorkReplacementMediaService(new DouyinHttpClientService(factory, null));
        var work = new Aweme { AwemeId = "static", Images = new() { new ImageItemInfo { UrlList = new() { "https://www.douyin.com/image.jpg" } } } };
        var result = await service.PrepareAsync(work, new DouyinCookie { Cookies = "test" }, new AppConfig(), Path.Combine(temp.Path, "prepared"), default);
        Assert.Equal(1, result.IsMergeVideo);
        Assert.Empty(result.LocalArtifacts);
        await service.ValidateAsync(result.LocalVideoPath, default);
    }

    [MediaToolsFact]
    public async Task ErrorPageAndEmptyFile_AreNeverAcceptedAsVideos()
    {
        using var temp = new TemporaryDirectory();
        var service = new WorkReplacementMediaService(null);
        foreach (var content in new[] { "", "<html>Access denied</html>", "{\"code\":401}" })
        {
            var path = Path.Combine(temp.Path, "invalid.mp4");
            await File.WriteAllTextAsync(path, content);
            await Assert.ThrowsAsync<IOException>(() => service.ValidateAsync(path, default));
        }
    }

    [MediaToolsFact]
    public async Task MissingRequiredPart_AbortsEntireWork()
    {
        using var temp = new TemporaryDirectory();
        var image = Path.Combine(temp.Path, "red.jpg");
        await Run("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "color=c=red:s=32x32", "-frames:v", "1", image);
        using var factory = new StubHttpClientFactory(new Files(new() { ["/red.jpg"] = image }));
        var service = new WorkReplacementMediaService(new DouyinHttpClientService(factory, null));
        var work = new Aweme { AwemeId = "album", Images = new()
        {
            new ImageItemInfo { UrlList = new() { "https://www.douyin.com/red.jpg" } },
            new ImageItemInfo { DynamicVideo = new Video { PlayAddr = new PlayAddr { UrlList = new() { "https://www.douyin.com/missing.mp4" } } } }
        } };
        await Assert.ThrowsAsync<ReplacementDownloadException>(() => service.PrepareAsync(work,
            new DouyinCookie { Cookies = "test" }, new AppConfig(), Path.Combine(temp.Path, "prepared"), default));
        Assert.False(File.Exists(Path.Combine(temp.Path, "prepared", "video.mp4")));
    }

    private static async Task<string> Run(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); throw; }
        Assert.True(process.ExitCode == 0, await error);
        return await output;
    }

    private sealed class Files : HttpMessageHandler
    {
        private readonly Dictionary<string, string> _files;
        public Files(Dictionary<string, string> files) => _files = files;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (!_files.TryGetValue(request.RequestUri.AbsolutePath, out var path)) return new(HttpStatusCode.NotFound);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(await File.ReadAllBytesAsync(path, token)) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue(Path.GetExtension(path) switch { ".jpg" => "image/jpeg", ".mp3" => "audio/mpeg", _ => "video/mp4" });
            return response;
        }
    }
}
