using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using Newtonsoft.Json;
using Quartz;
using SqlSugar;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace dy.net.service;

public static class StorageRepairRuntime
{
    public static readonly SemaphoreSlim Gate = new(1, 1);
    public static volatile bool Active;
}

public partial class StorageRepairService
{
    private readonly ISqlSugarClient db;
    private readonly ISchedulerFactory schedulers;
    private readonly IConfiguration configuration;
    private static readonly Regex WorkId = new(@"(?<!\d)\d{15,22}(?!\d)", RegexOptions.Compiled);
    private static readonly HashSet<string> Media = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".mov", ".webm", ".m4v", ".mp3", ".m4a", ".wav", ".aac", ".flac", ".ogg", ".ts" };
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp" };
    public StorageRepairService(ISqlSugarClient db, IConfiguration configuration, ISchedulerFactory schedulers = null)
    { this.db = db; this.configuration = configuration; this.schedulers = schedulers; }
    private static string Key(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? value.ToUpperInvariant() : value)));
    protected virtual Task SaveAsync(StorageRepairProgress state) => db.Storageable(new StorageRepairState { Json = JsonConvert.SerializeObject(state) }).ExecuteCommandAsync();
    public async Task<StorageRepairProgress> GetAsync()
    {
        var row = await db.Queryable<StorageRepairState>().InSingleAsync("global");
        return row?.Json == null ? new() : JsonConvert.DeserializeObject<StorageRepairProgress>(row.Json) ?? new();
    }
    public async Task<StorageRepairProgress> StartAsync()
    {
        if (!await StorageRepairRuntime.Gate.WaitAsync(0)) return await GetAsync();
        try
        {
            var state = await GetAsync();
            if (state.Running) { StorageRepairRuntime.Active = true; return state; }
            if (state.Phase == "failed" && state.ConfirmedExecution)
                throw new InvalidOperationException("上次确认执行已中断，请在处理清单中重新确认继续执行");
            StorageRepairRuntime.Active = true;
            await EnsureSynchronizationStoppedAsync(CancellationToken.None);
            if (state.SchemaVersion == 3 && state.Phase == "failed" && !string.IsNullOrEmpty(state.ResumePhase)) state.Phase = state.ResumePhase;
            else state = new() { RunId = Guid.NewGuid().ToString("N"), SchemaVersion = 3, Phase = "queued", Message = "准备扫描，仅生成待确认清单" };
            StorageRepairRuntime.Active = true;
            await SaveAsync(state);
            return state;
        }
        catch { StorageRepairRuntime.Active = false; throw; }
        finally { StorageRepairRuntime.Gate.Release(); }
    }
    private async Task EnsureSynchronizationStoppedAsync(CancellationToken token)
    {
        var enabled = await db.Queryable<DouyinCookie>().Where(x => x.Status == 1).Select(x => x.UserName).ToListAsync();
        if (enabled.Count > 0)
            throw new InvalidOperationException("请先在抖音授权中停止所有账号同步：" + string.Join("、", enabled));
        if (schedulers != null)
        {
            var scheduler = await schedulers.GetScheduler(token);
            var executing = await scheduler.GetCurrentlyExecutingJobs(token);
            if (executing.Count > 0)
                throw new InvalidOperationException("同步任务尚未退出，请等待所有正在执行的任务结束后再修复");
        }
        if (await db.Queryable<AudioExport>().Where(x => x.Status == "processing").AnyAsync())
            throw new InvalidOperationException("音频导出任务仍在执行，请等待导出结束后再修复");
    }
    public async Task<StorageRepairLogPage> LogsAsync(int pageIndex, int pageSize, string action = null, string keyword = null, bool unreferencedOnly = false)
    {
        var state = await GetAsync();
        action = action?.Trim(); keyword = keyword?.Trim();
        pageIndex = Math.Max(1, pageIndex); pageSize = Math.Clamp(pageSize, 1, 100);
        var grouped = action is "pending" or "completed" or "incomplete";
        var completedActions = new[] { "repaired", "audio_repaired", "deleted", "orphan_deleted", "alias" };
        var incompleteActions = new[] { "error", "record_error", "scan_error", "hash_error", "delete_error", "apply_error", "retained", "retained_readonly", "orphan_retained", "delete_pending" };
        var query = db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId)
            .WhereIF(unreferencedOnly, x => x.Action == "plan_orphan" || x.Action == "orphan_deleted" || x.Action == "orphan_retained")
            .WhereIF(action == "pending", x => !x.Done && x.Action.StartsWith("plan_"))
            .WhereIF(action == "completed", x => (x.Done && x.Action.StartsWith("plan_")) || completedActions.Contains(x.Action))
            .WhereIF(action == "incomplete", x => (!x.Done && x.Action == "unresolved") || incompleteActions.Contains(x.Action))
            .WhereIF(action == "unresolved", x => !x.Done && (x.Action == "unresolved" || x.Action == "plan_cleanup" || x.Action == "plan_drop"))
            .WhereIF(!string.IsNullOrEmpty(action) && action != "unresolved" && !grouped, x => x.Action == action)
            .WhereIF(!string.IsNullOrEmpty(keyword), x => x.Title.Contains(keyword) || x.VideoId.Contains(keyword)
                || x.Before.Contains(keyword) || x.After.Contains(keyword) || x.Message.Contains(keyword));
        var total = await query.CountAsync();
        pageIndex = Math.Min(pageIndex, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
        return new() { Total = total, PageIndex = pageIndex, PageSize = pageSize,
            Items = await query.OrderBy(x => x.Id).ToPageListAsync(pageIndex, pageSize) };
    }
    private Task LogAsync(StorageRepairProgress state, string action, string id, string message, string before = null, string after = null, string title = null)
    {
        var log = new StorageRepairLog { Id = Key(state.RunId + ":" + action + ":" + id), RunId = state.RunId,
            VideoId = id, Action = action, Message = message, Before = before, After = after, Title = title };
        if (logBuffer != null) { logBuffer.Add(log); return Task.CompletedTask; }
        return db.Storageable(log).ExecuteCommandAsync();
    }

    public async Task RunAsync(CancellationToken token, IEnumerable<string> rootsOverride = null)
    {
        if (!await StorageRepairRuntime.Gate.WaitAsync(0, token)) return;
        var state = new StorageRepairProgress();
        try
        {
            state = await GetAsync();
            if (!state.Running) return;
            // Never resume an older version's automatic mutation/deletion workflow.
            if (state.SchemaVersion != 3) state = new() { RunId = Guid.NewGuid().ToString("N"), SchemaVersion = 3, Phase = "queued" };
            keeperChecks.Clear();
            physicalReferenceMounts = MountLines().ToArray();
            StorageRepairRuntime.Active = true;
            var resumePhase = state.Phase == "waiting" ? state.ResumePhase ?? "queued" : state.Phase;
            state.ResumePhase = resumePhase;
            state.Phase = "waiting"; state.Message = "再次确认所有同步任务已停止"; await SaveAsync(state);
            await EnsureSynchronizationStoppedAsync(token);
            // All video writes, including other HTTP requests, serialize through this lock.
            await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                if (state.ConfirmedExecution || resumePhase == "apply")
                {
                    await ApplyConfirmedAsync(state, token);
                    return true;
                }
                if (resumePhase == "queued")
                {
                    state.Roots = rootsOverride == null ? await RootsAsync() : StorageMaintenanceService.CollapseRoots(rootsOverride);
                    if (state.Roots.Count == 0) throw new InvalidOperationException("未找到可访问的媒体存储目录");
                    var initialized = await db.Ado.UseTranAsync(async () =>
                    {
                        await db.Deleteable<StorageRepairFile>().ExecuteCommandAsync();
                        await db.Deleteable<StorageRepairDirectory>().ExecuteCommandAsync();
                        await db.Deleteable<StorageFileReference>().ExecuteCommandAsync();
                        await db.Insertable(state.Roots.Select(x => new StorageRepairDirectory { Id = Key(x), Path = x }).ToList()).ExecuteCommandAsync();
                        state.Phase = "scan"; state.ResumePhase = "scan"; await SaveAsync(state);
                    });
                    if (!initialized.IsSuccess) throw initialized.ErrorException ?? new InvalidOperationException(initialized.ErrorMessage);
                }
                else { state.Phase = resumePhase; await SaveAsync(state); }
                var cookies = await db.Queryable<DouyinCookie>().ToListAsync();
                if (state.Phase == "scan") { await ScanAsync(state, cookies, token); state.Phase = "hash"; await SaveAsync(state); }
                if (state.Phase == "hash") { await HashAsync(state, token); state.Phase = "repair"; await SaveAsync(state); }
                if (state.Phase == "repair") await RepairAsync(state, token);
                await PlanDuplicatesAsync(state, token);
                await PlanUnreferencedMediaAsync(state, token);
                state.Pending = await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && x.Action.StartsWith("plan_") && !x.Done).CountAsync();
                state.UnreferencedPending = await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && x.Action == "plan_orphan" && !x.Done).CountAsync();
                state.Phase = "preview"; state.Percent = 100;
                state.Message = "扫描完成，尚未修改作品数据或删除文件。请勾选处理项并确认执行。";
                await SaveAsync(state);
                return true;
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { /* The persisted active run restarts safely on next startup. */ }
        catch (Exception ex)
        {
            // Reload the last committed checkpoint; a failed batch must not advance its cursor.
            state = await GetAsync();
            state.ResumePhase = state.Phase == "waiting" ? state.ResumePhase : state.Phase;
            state.Phase = "failed"; state.Errors++; state.Message = ex.Message;
            await LogAsync(state, "error", "run", ex.Message); await SaveAsync(state);
            Serilog.Log.Error(ex, "Storage repair failed");
        }
        finally
        {
            StorageRepairRuntime.Active = false; StorageRepairRuntime.Gate.Release();
        }
    }

    internal async Task<List<string>> RootsAsync()
    {
        var cookies = await db.Queryable<DouyinCookie>().ToListAsync();
        var roots = cookies.SelectMany(AccountPaths).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        var config = await db.Queryable<AppConfig>().FirstAsync();
        if (!string.IsNullOrWhiteSpace(config?.StorageExpansionRoots)) roots.AddRange(JsonConvert.DeserializeObject<List<string>>(config.StorageExpansionRoots) ?? new());
        if (!string.IsNullOrWhiteSpace(config?.AudioExportPath)) roots.Add(config.AudioExportPath);
        if (string.Equals(configuration["deploy"], "docker", StringComparison.OrdinalIgnoreCase) && File.Exists("/proc/self/mountinfo"))
            foreach (var line in File.ReadLines("/proc/self/mountinfo"))
            {
                var parts = line.Split(' '); if (parts.Length < 6) continue;
                var path = Unescape(parts[4]);
                if ((path.StartsWith("/app/", StringComparison.Ordinal) || Path.GetFileName(path).StartsWith("dyapp_", StringComparison.Ordinal))
                    && !new[] { "/app/db", "/app/logs", "/app/mp3", "/app/mp3_0" }.Any(x => StorageDiagnosticsService.IsInsideRoots(path, new[] { x }))) roots.Add(path);
            }
        return StorageMaintenanceService.CollapseRoots(roots.Where(Directory.Exists).Select(x => UserPathGuard.ValidateDirectory(x, "存储目录", true)));
    }
    private static IEnumerable<string> AccountPaths(DouyinCookie c) => new[] { c.SavePath, c.FavSavePath, c.UpSavePath, c.MixPath, c.SeriesPath };
    private static string Unescape(string path) => Regex.Replace(path, @"\\([0-7]{3})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString());
    private Task ScanAsync(StorageRepairProgress state, List<DouyinCookie> cookies, CancellationToken token) => ScanLargeAsync(state, cookies, token);
    private static async Task<string> DigestAsync(string path, CancellationToken token)
    {
        using var stream = new FileStream(UserPathGuard.ValidateFile(path, "校验文件"), FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, true);
        using var sha = SHA256.Create(); return Convert.ToHexString(await sha.ComputeHashAsync(stream, token));
    }
    private Task HashAsync(StorageRepairProgress state, CancellationToken token) => HashLargeAsync(state, token);
    private async Task<string> ResolveAsync(string path, DouyinVideo video, string primaryDirectory = null, bool cover = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        path = UserPathGuard.ValidateFile(path, "记录路径", false);
        var exact = await LookupPathAsync(path);
        if (File.Exists(path))
        {
            if (exact?.CanonicalPath != null)
            {
                CheckUnchanged(exact);
                var keep = await LookupPathAsync(exact.CanonicalPath);
                if (keep == null) return path;
                CheckUnchanged(keep);
            }
            return exact?.CanonicalPath ?? path;
        }
        if (string.IsNullOrWhiteSpace(video.AwemeId)) return path;
        var kind = cover ? "cover" : Path.GetExtension(path).ToLowerInvariant();
        var candidates = candidatesByWork.TryGetValue(video.AwemeId, out var workFiles)
            ? workFiles.Where(x => x.Kind == kind && (x.CookieId == video.CookieId || x.CookieId == "")).ToList() : new List<StorageRepairFile>();
        if (overflowWorks.Contains(video.AwemeId)) return path;
        if (cover && primaryDirectory != null)
        {
            var names = new[] { Path.Combine(primaryDirectory, "poster.jpg"), Path.Combine(primaryDirectory, video.AwemeId + "-poster.jpg") };
            foreach (var name in names) { var coverFile = await LookupPathAsync(name); if (coverFile != null) candidates.Add(coverFile); }
            candidates = candidates.Where(x => WorkFileInventory.PathComparer.Equals(Path.GetDirectoryName(x.Path), primaryDirectory)).ToList();
        }
        var sameName = candidates.Where(x => WorkFileInventory.PathComparer.Equals(Path.GetFileName(x.Path), Path.GetFileName(path))).ToList();
        if (sameName.Count > 0) candidates = sameName;
        else if (!cover && !string.IsNullOrEmpty(video.DynamicVideos)) return path;
        var owned = candidates.Where(x => x.CookieId == video.CookieId).ToList();
        if (owned.Count > 0) candidates = owned;
        foreach (var candidate in candidates)
        {
            CheckUnchanged(candidate);
            if (candidate.CanonicalPath != null)
            {
                var keep = await LookupPathAsync(candidate.CanonicalPath);
                if (keep != null) CheckUnchanged(keep);
            }
        }
        var matches = candidates.Select(x => x.CanonicalPath ?? x.Path).Where(File.Exists).Distinct(WorkFileInventory.PathComparer).ToList();
        return matches.Count == 1 ? matches[0] : path;
    }
    private static string Snapshot(DouyinVideo video) => JsonConvert.SerializeObject(new
    {
        video.VideoSavePath, video.VideoCoverSavePath,
        SavedFiles = string.IsNullOrWhiteSpace(video.SavedFiles) ? null : JsonConvert.DeserializeObject<List<string>>(video.SavedFiles),
        DynamicVideos = string.IsNullOrWhiteSpace(video.DynamicVideos) ? null : JsonConvert.DeserializeObject<List<DouyinMergeVideoDto>>(video.DynamicVideos),
        video.FileSize, video.FileSizeStatus
    });
    private Task RepairAsync(StorageRepairProgress state, CancellationToken token) => RepairLargeAsync(state, token);
    private async Task CaptureReferencesAsync(DouyinVideo video)
    {
        var paths = WorkFileInventory.Discover(video);
        if (!string.IsNullOrWhiteSpace(video.VideoCoverSavePath)) paths.Add(video.VideoCoverSavePath);
        if (!string.IsNullOrWhiteSpace(video.AuthorAvatar)) paths.Add(video.AuthorAvatar);
        foreach (var path in paths.Distinct(WorkFileInventory.PathComparer)) await AddReferenceAsync(video.Id, path);
    }
    private Task AddReferenceAsync(string videoId, string path)
    {
        var key = Key(Path.GetFullPath(path));
        var reference = new StorageFileReference { Id = Key(videoId + ":" + key), PathKey = key, VideoId = videoId, Path = path, Status = "reference", Role = "reference" };
        var references = new List<StorageFileReference> { reference };
        if (physicalReferenceMounts?.Length > 0)
        {
            var physicalKey = Key("physical:" + PhysicalIdentity(path, physicalReferenceMounts));
            references.Add(new StorageFileReference { Id = Key(videoId + ":" + physicalKey), PathKey = physicalKey, VideoId = videoId, Path = path, Status = "reference", Role = "reference" });
        }
        if (referenceBuffer != null) { referenceBuffer.AddRange(references); return Task.CompletedTask; }
        return db.Storageable(references).ExecuteCommandAsync();
    }
    private Task DeleteAsync(StorageRepairProgress state, CancellationToken token) => DeleteLargeAsync(state, token);
    public static string ValidateDeletePath(string path, IEnumerable<string> roots)
    {
        var safe = UserPathGuard.ValidateFile(path, "删除候选文件");
        if (!StorageDiagnosticsService.IsInsideRoots(safe, roots)) throw new ArgumentException("删除目标超出扫描目录");
        for (var entry = new FileInfo(safe) as FileSystemInfo; entry != null; entry = entry is FileInfo f ? f.Directory : (entry as DirectoryInfo)?.Parent)
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("删除目标包含符号链接");
        return safe;
    }
    public static string PhysicalIdentity(string path, IEnumerable<string> mountLines = null)
    {
        string identity = Path.GetFullPath(path); int longest = -1;
        var lines = mountLines ?? (File.Exists("/proc/self/mountinfo") ? File.ReadLines("/proc/self/mountinfo") : Array.Empty<string>());
        foreach (var line in lines)
        {
            var parts = line.Split(' '); if (parts.Length < 6) continue;
            var root = Path.GetFullPath(Unescape(parts[4]));
            if (root.Length <= longest || !StorageDiagnosticsService.IsInsideRoots(Path.GetFullPath(path), new[] { root })) continue;
            longest = root.Length;
            identity = parts[2] + ":" + Path.GetFullPath(Path.Combine(Unescape(parts[3]), Path.GetRelativePath(root, path)));
        }
        return identity;
    }
}

public class StorageRepairWorker : BackgroundService
{
    private readonly IServiceScopeFactory scopes;
    public StorageRepairWorker(IServiceScopeFactory scopes) => this.scopes = scopes;
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<StorageRepairService>();
                if ((await service.GetAsync()).Running) await service.RunAsync(stoppingToken);
                await Task.Delay(1000, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { Serilog.Log.Error(ex, "Storage repair worker error"); await Task.Delay(3000, stoppingToken); }
        }
    }
}
