using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;

namespace dy.net.service;

/// <summary>Builds an entire work in scratch space. This service never writes to the old media.</summary>
public class WorkReplacementMediaService
{
    private readonly DouyinHttpClientService _http;
    public WorkReplacementMediaService(DouyinHttpClientService http) => _http = http;

    public static List<string> VideoCandidates(Video video)
    {
        var rates = video?.BitRate ?? new List<VideoBitRate>();
        return rates.Where(x => x != null).OrderBy(x => x.IsH265).ThenByDescending(x => x.BitRateValue)
            .SelectMany(x => x.PlayAddr?.UrlList ?? new List<string>())
            .Concat(video?.PlayAddr?.UrlList ?? new List<string>())
            .Where(IsHttpUrl).Distinct(StringComparer.Ordinal).Take(12).ToList();
    }

    private static bool IsHttpUrl(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == "https" || uri.Scheme == "http");

    public static List<ReplacementMediaSource> BuildSources(Aweme work)
    {
        if (work == null || string.IsNullOrWhiteSpace(work.AwemeId))
            throw new InvalidOperationException("原作品内容为空，未替换，原版本已保留。");
        var result = new List<ReplacementMediaSource>();
        if (work.Images?.Count > 0)
        {
            foreach (var image in work.Images)
            {
                if (image == null) throw new InvalidOperationException("原作品包含空媒体片段，原版本已保留。");
                var dynamic = image.DynamicVideo != null;
                var urls = dynamic ? VideoCandidates(image.DynamicVideo)
                    : (image.UrlList ?? new List<string>()).Where(IsHttpUrl).Distinct().Take(12).ToList();
                if (urls.Count == 0)
                    throw new InvalidOperationException("原作品存在无法获取的媒体片段，不能以静态图片或部分作品替换。");
                result.Add(new ReplacementMediaSource { IsImage = !dynamic, Urls = urls,
                    PosterUrls = dynamic ? (image.UrlList ?? new List<string>()).Where(IsHttpUrl).Distinct().Take(12).ToList() : new() });
            }
        }
        else
        {
            var urls = VideoCandidates(work.Video);
            if (urls.Count == 0) throw new InvalidOperationException("原作品没有可用媒体，未替换，原版本已保留。");
            result.Add(new ReplacementMediaSource { Urls = urls });
        }
        return result;
    }

    public virtual async Task<PreparedWorkReplacement> PrepareAsync(Aweme work, DouyinCookie cookie,
        AppConfig config, string directory, CancellationToken cancellationToken)
    {
        var sources = BuildSources(work);
        Directory.CreateDirectory(directory);
        var artifacts = new List<string>();
        var segments = new List<string>();
        int width = 0, height = 0;
        for (int index = 0; index < sources.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = sources[index];
            var raw = await DownloadAsync(source.Urls,
                Path.Combine(directory, $"source-{index:D4}" + (source.IsImage ? ".jpg" : ".mp4")), cookie, cancellationToken);
            var info = await ProbeAsync(raw, !source.IsImage, cancellationToken);
            if (config.DownImage && !source.IsImage && source.PosterUrls.Count > 0)
            {
                var poster = await DownloadAsync(source.PosterUrls, Path.Combine(directory, $"poster-{index:D4}.jpg"), cookie, cancellationToken);
                await ProbeAsync(poster, false, cancellationToken);
                artifacts.Add(poster);
            }
            if (index == 0)
            {
                width = Math.Max(2, info.Width / 2 * 2);
                height = Math.Max(2, info.Height / 2 * 2);
            }
            if ((source.IsImage && config.DownImage) || (!source.IsImage && sources.Count > 1 && config.KeepDynamicVideo)
                || (!source.IsImage && work.Images?.Count > 0 && config.KeepDynamicVideo)) artifacts.Add(raw);
            var segment = Path.Combine(directory, $"segment-{index:D4}.mp4");
            var args = new List<string> { "-v", "error", "-xerror", "-y" };
            if (source.IsImage) args.AddRange(new[] { "-loop", "1" });
            args.AddRange(new[] { "-i", raw });
            if (!info.HasAudio || source.IsImage)
                args.AddRange(new[] { "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo" });
            args.AddRange(new[] { "-map", "0:v:0", "-map", info.HasAudio && !source.IsImage ? "0:a:0" : "1:a:0",
                "-vf", $"scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1",
                "-r", "30", "-c:v", "libx264", "-preset", "fast", "-crf", "20", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-ar", "48000", "-ac", "2", "-shortest" });
            if (source.IsImage) args.AddRange(new[] { "-t", "3" });
            args.Add(segment);
            await RunAsync("ffmpeg", args, cancellationToken);
            await ValidateAsync(segment, cancellationToken);
            segments.Add(segment);
        }

        var concat = Path.Combine(directory, "segments.txt");
        await File.WriteAllLinesAsync(concat, segments.Select(x => "file '" + x.Replace("\\", "/").Replace("'", "'\\''") + "'"), cancellationToken);
        var joined = Path.Combine(directory, "joined.mp4");
        await RunAsync("ffmpeg", new[] { "-v", "error", "-xerror", "-y", "-f", "concat", "-safe", "0", "-i", concat,
            "-c:v", "copy", "-c:a", "aac", "-af", "aresample=async=1:first_pts=0", "-movflags", "+faststart", joined }, cancellationToken);
        var output = Path.Combine(directory, "video.mp4");
        var music = work.Music?.PlayUrl?.UrlList?.Where(IsHttpUrl).Distinct().Take(12).ToList();
        // Ordinary videos already carry their soundtrack. Album music belongs to the whole work.
        if (work.Images?.Count > 0 && music?.Count > 0)
        {
            var audio = await DownloadAsync(music, Path.Combine(directory, "music.mp3"), cookie, cancellationToken);
            await RunAsync("ffmpeg", new[] { "-v", "error", "-xerror", "-y", "-i", joined, "-stream_loop", "-1", "-i", audio,
                "-map", "0:v:0", "-map", "1:a:0", "-c:v", "copy", "-c:a", "aac", "-shortest", "-movflags", "+faststart", output }, cancellationToken);
            if (config.DownMp3) artifacts.Add(audio);
        }
        else File.Move(joined, output, true);
        await ValidateAsync(output, cancellationToken);
        await using var stream = File.OpenRead(output);
        using var hasher = System.Security.Cryptography.SHA256.Create();
        var hash = await hasher.ComputeHashAsync(stream, cancellationToken);
        return new PreparedWorkReplacement
        {
            LocalVideoPath = output, LocalDirectory = directory, LocalArtifacts = artifacts,
            FileHash = Convert.ToHexString(hash).ToLowerInvariant(), FileSize = stream.Length,
            Resolution = $"{width}×{height}", IsMergeVideo = sources.All(x => x.IsImage) ? 1 : 0,
            VideoUrl = work.Images?.Count > 0 ? null : sources[0].Urls.First()
        };
    }

    private async Task<string> DownloadAsync(List<string> urls, string path, DouyinCookie cookie, CancellationToken token)
    {
        var result = await _http.DownloadAsync(urls[0], path, cookie.Cookies, urls.Skip(1).ToList(), token);
        if (!result.Success) throw new ReplacementDownloadException(result);
        return result.ActualSavePath;
    }

    public virtual async Task ValidateAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path) || new FileInfo(path).Length <= 0) throw new IOException("替换文件为空。");
        await ProbeAsync(path, true, token);
        await RunAsync("ffmpeg", new[] { "-v", "error", "-xerror", "-i", path, "-map", "0:v:0", "-map", "0:a?", "-f", "null", "-" }, token);
    }

    private static async Task<(int Width, int Height, bool HasAudio)> ProbeAsync(string path, bool requireDuration, CancellationToken token)
    {
        var json = await RunAsync("ffprobe", new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", path }, token);
        using var doc = JsonDocument.Parse(json);
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToList();
        var video = streams.FirstOrDefault(x => x.TryGetProperty("codec_type", out var kind) && kind.GetString() == "video");
        if (video.ValueKind != JsonValueKind.Object || !video.TryGetProperty("width", out var w)
            || !video.TryGetProperty("height", out var h) || w.GetInt32() <= 0 || h.GetInt32() <= 0)
            throw new IOException("下载内容不是有效图像或视频，原版本已保留。");
        if (requireDuration && (!doc.RootElement.TryGetProperty("format", out var format)
            || !format.TryGetProperty("duration", out var duration)
            || !double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            || !double.IsFinite(seconds) || seconds <= 0)) throw new IOException("视频没有有效时长，原版本已保留。");
        return (w.GetInt32(), h.GetInt32(), streams.Any(x => x.TryGetProperty("codec_type", out var kind) && kind.GetString() == "audio"));
    }

    private static async Task<string> RunAsync(string executable, IEnumerable<string> arguments, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var info = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new IOException($"无法启动 {executable}");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            if (!process.HasExited) process.Kill(true);
            throw new TimeoutException("媒体处理超时，原版本已保留。");
        }
        catch { if (!process.HasExited) process.Kill(true); throw; }
        var output = await stdout;
        var error = await stderr;
        if (process.ExitCode != 0) throw new IOException($"媒体校验或合成失败（{executable}，退出码 {process.ExitCode}）。" + error[..Math.Min(error.Length, 600)]);
        return output;
    }
}
