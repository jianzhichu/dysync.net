using System.Diagnostics;
using System.ComponentModel;
using System.Text;
using System.Security.Cryptography;
using dy.net.model.entity;
using dy.net.extension;
using Serilog;
using SqlSugar;

namespace dy.net.service;

// The database is the durable queue; a single worker limits CPU and disk usage.
public class AudioExportWorker : BackgroundService
{
    private readonly IServiceScopeFactory scopes;
    private readonly IConfiguration configuration;
    public string OutputDirectory { get; }
    public bool IsFpk => string.Equals(configuration["deploy"], "fn", StringComparison.OrdinalIgnoreCase);

    public AudioExportWorker(IServiceScopeFactory scopes, IConfiguration configuration, string outputDirectory = null)
    {
        this.scopes = scopes;
        this.configuration = configuration;
        var fpkDataRoot = string.IsNullOrWhiteSpace(ServiceExtension.FnDataFolder)
            ? AppContext.BaseDirectory : Path.GetDirectoryName(Path.GetFullPath(ServiceExtension.FnDataFolder));
        OutputDirectory = outputDirectory ?? (IsFpk ? Path.Combine(fpkDataRoot!, "auditexport") : OperatingSystem.IsWindows()
            ? Path.Combine(AppContext.BaseDirectory, "auditexport") : "/app/auditexport");
    }

    public string GetOutputPath(AudioExport task) => string.IsNullOrWhiteSpace(task.OutputPath)
        ? Path.Combine(OutputDirectory, task.Id + "." + task.Format) : task.OutputPath;

    public string ResolveOutputPath(AudioExport task, string configuredDirectory = null)
    {
        var directory = IsFpk && !string.IsNullOrWhiteSpace(configuredDirectory) ? configuredDirectory.Trim() : OutputDirectory;
        if (!Path.IsPathFullyQualified(directory))
            throw new InvalidOperationException("音频导出路径必须是绝对路径");
        if (!string.IsNullOrWhiteSpace(task.FileName))
            return Path.Combine(Path.GetFullPath(directory), task.FileName);
        var key = string.IsNullOrWhiteSpace(task.VideoId) ? task.Id
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(task.VideoId))).ToLowerInvariant();
        return Path.Combine(Path.GetFullPath(directory), key + "." + task.Format);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Startup database initialization finishes before hosted services start.
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await db.Updateable<AudioExport>().SetColumns(x => x.Status == "queued")
                .Where(x => x.Status == "processing").ExecuteCommandAsync();
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                var task = await db.Queryable<AudioExport>().Where(x => x.Status == "queued")
                    .OrderBy(x => x.CreatedAt).OrderBy(x => x.Id).FirstAsync();
                if (task == null)
                {
                    await Task.Delay(2000, stoppingToken);
                    continue;
                }
                if (!IsFpk) task.OutputPath = ResolveOutputPath(task);
                else if (string.IsNullOrWhiteSpace(task.OutputPath))
                {
                    var config = await db.Queryable<AppConfig>().FirstAsync();
                    task.OutputPath = ResolveOutputPath(task, config?.AudioExportPath);
                }
                task.Status = "processing";
                await db.Updateable(task).ExecuteCommandAsync();
                try
                {
                    var video = await db.Queryable<DouyinVideo>().InSingleAsync(task.VideoId);
                    if (video == null || !File.Exists(video.VideoSavePath))
                        throw new InvalidOperationException("本地视频不存在，请先完成同步");
                    Directory.CreateDirectory(Path.GetDirectoryName(GetOutputPath(task))!);
                    await ExportAsync(video.VideoSavePath, task, stoppingToken);
                    task.FileSize = new FileInfo(GetOutputPath(task)).Length;
                    if (task.FileSize == 0) throw new InvalidOperationException("导出的音频为空");
                    await ReplacePreviousExportsAsync(db, task);
                    task.Status = "completed";
                    task.Error = null;
                    task.CompletedAt = DateTime.Now;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    task.Status = "queued";
                    TryDelete(GetTemporaryPath(task));
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "音频导出失败 {TaskId}", task.Id);
                    task.Status = "failed";
                    var detail = ex switch
                    {
                        UnauthorizedAccessException => "没有读写权限，请检查视频及音频导出目录的权限：" + ex.Message,
                        Win32Exception => "无法启动 FFmpeg，请检查安装路径或执行权限：" + ex.Message,
                        _ => ex.Message
                    };
                    task.Error = detail.Length > 500 ? detail[..500] : detail;
                    task.CompletedAt = DateTime.Now;
                    TryDelete(GetTemporaryPath(task));
                }
                await db.Updateable(task).ExecuteCommandAsync();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Log.Error(ex, "音频导出队列执行失败");
                await Task.Delay(5000, stoppingToken);
            }
        }
    }

    private async Task ReplacePreviousExportsAsync(ISqlSugarClient db, AudioExport task)
    {
        var output = Path.GetFullPath(GetOutputPath(task));
        if (!File.Exists(output) || new FileInfo(output).Length == 0)
            throw new InvalidOperationException("新音频尚未生成，保留原导出文件");
        var previous = await db.Queryable<AudioExport>()
            .Where(x => x.VideoId == task.VideoId && x.Format == task.Format && x.Id != task.Id && x.Status == "completed")
            .ToListAsync();
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var paths = previous.Select(GetOutputPath).Append(task.PreviousOutputPath)
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(Path.GetFullPath).Distinct(comparer);
        foreach (var path in paths)
        {
            if (comparer.Equals(path, output)) continue;
            // A custom filename can also be referenced by another video's export.
            var shared = await db.Queryable<AudioExport>()
                .Where(x => x.Id != task.Id && (x.OutputPath == path || x.PreviousOutputPath == path)
                    && (x.VideoId != task.VideoId || x.Format != task.Format)).AnyAsync();
            if (!shared) File.Delete(path);
        }
        // Successful replacement collapses legacy duplicate records instead of renaming their history.
        await db.Deleteable<AudioExport>()
            .Where(x => x.VideoId == task.VideoId && x.Format == task.Format && x.Id != task.Id && x.Status == "completed")
            .ExecuteCommandAsync();
        task.PreviousOutputPath = null;
    }
    private string GetTemporaryPath(AudioExport task) => GetOutputPath(task) + ".part." + task.Format;

    private async Task ExportAsync(string input, AudioExport task, CancellationToken token)
    {
        var executable = configuration["AudioExport:FfmpegPath"];
        if (string.IsNullOrWhiteSpace(executable))
            executable = configuration["deploy"] == "fn" ? "/usr/bin/ffmpeg"
                : OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        var args = new List<string> { "-nostdin", "-y", "-hide_banner", "-loglevel", "error", "-i", input, "-map", "0:a:0", "-vn" };
        // AAC encoding also handles source codecs incompatible with the M4A container.
        args.AddRange(task.Format == "mp3"
            ? new[] { "-c:a", "libmp3lame", "-b:a", "128k" }
            : new[] { "-c:a", "copy" });
        args.Add(GetTemporaryPath(task));
        foreach (var arg in args) info.ArgumentList.Add(arg);
        string lastError = string.Empty;
        async Task<bool> RunAsync()
        {
            using var process = new Process { StartInfo = info };
            process.Start();
            var stderr = ReadErrorTailAsync(process.StandardError);
            var stdout = DrainAsync(process.StandardOutput);
            using var registration = token.Register(() => { try { process.Kill(true); } catch { } });
            await process.WaitForExitAsync(token);
            await Task.WhenAll(stderr, stdout);
            lastError = (await stderr).Trim();
            if (process.ExitCode != 0)
                Log.Warning("FFmpeg 音频导出失败 {TaskId}，退出码 {ExitCode}，输入 {Input}，输出 {Output}，错误 {Error}",
                    task.Id, process.ExitCode, input, GetOutputPath(task), lastError);
            return process.ExitCode == 0;
        }
        if (!await RunAsync())
        {
            token.ThrowIfCancellationRequested();
            if (task.Format != "m4a") throw new InvalidOperationException("FFmpeg 导出失败：" + (string.IsNullOrEmpty(lastError) ? "未返回错误详情，请查看服务日志" : lastError));
            info.ArgumentList[info.ArgumentList.IndexOf("copy")] = "aac";
            if (!await RunAsync()) throw new InvalidOperationException("FFmpeg 导出失败：" + (string.IsNullOrEmpty(lastError) ? "未返回错误详情，请查看服务日志" : lastError));
        }
        token.ThrowIfCancellationRequested();
        File.Move(GetTemporaryPath(task), GetOutputPath(task), overwrite: true);
    }

    // Keep bounded diagnostics even when a malformed file generates large stderr output.
    private static async Task<string> ReadErrorTailAsync(StreamReader reader)
    {
        const int limit = 8192;
        var result = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
        {
            result.Append(buffer, 0, count);
            if (result.Length > limit) result.Remove(0, result.Length - limit);
        }
        return result.ToString();
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer, 0, buffer.Length) > 0) { }
    }
    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }
}
