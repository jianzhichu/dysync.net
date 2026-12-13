using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using Newtonsoft.Json;
using SqlSugar;

namespace dy.net.service;

/// <summary>Persisted, manually initiated maintenance. Requests only read cached results.</summary>
public class StorageMaintenanceService
{
    private readonly ISqlSugarClient db;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public StorageMaintenanceService(ISqlSugarClient db) => this.db = db;

    public async Task<StorageProgress> GetAsync()
    {
        var row = await db.Queryable<StorageMaintenanceState>().InSingleAsync("global");
        return string.IsNullOrEmpty(row?.Json) ? new() : JsonConvert.DeserializeObject<StorageProgress>(row.Json) ?? new();
    }

    private async Task SaveAsync(StorageProgress progress)
    {
        var row = new StorageMaintenanceState { Json = JsonConvert.SerializeObject(progress) };
        await db.Storageable(row).ExecuteCommandAsync();
    }

    public async Task<StorageProgress> StartAsync(bool restart)
    {
        if (!await Gate.WaitAsync(0)) return await GetAsync();
        try
        {
            var state = await GetAsync();
            if (state.Phase is "repair" or "diagnose" or "scan") return state;
            if (restart || state.Phase != "failed" || state.DiagnosticsVersion != 1)
            {
                state = new() { DiagnosticsVersion = 1 };
                state.ConfiguredRoots = await GetRootsAsync(state);
                await db.Deleteable<StorageFileReference>().ExecuteCommandAsync();
            }
            state.Total = await db.Queryable<DouyinVideo>().CountAsync();
            state.Phase = "repair";
            state.CompletedAt = null;
            await SaveAsync(state);
            return state;
        }
        finally { Gate.Release(); }
    }

    private static void Warn(StorageProgress state, string message)
    {
        state.Errors++;
        if (state.Warnings.Count < 30) state.Warnings.Add(message);
    }

    public async Task StepAsync(CancellationToken token)
    {
        if (!await Gate.WaitAsync(0, token)) return;
        var state = new StorageProgress();
        try
        {
            state = await GetAsync();
            if (state.Phase == "repair")
            {
                var rows = await db.Queryable<DouyinVideo>().WhereIF(!string.IsNullOrEmpty(state.Cursor), x => SqlFunc.GreaterThan(x.Id, state.Cursor))
                    .OrderBy(x => x.Id).Take(100).ToListAsync();
                foreach (var video in rows)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var originalSize = video.FileSize;
                        var originalManifest = video.SavedFiles;
                        WorkFileInventory.Refresh(video);
                        if (video.FileSizeStatus != "ok") state.MissingWorks++;
                        await DouyinVideoService.WithVideoMutationLockAsync(async () =>
                        {
                            var current = await db.Queryable<DouyinVideo>().InSingleAsync(video.Id);
                            // A download/rename/delete may have completed while measuring the files.
                            if (current == null || current.SyncTime != video.SyncTime || current.FileSize != originalSize || current.SavedFiles != originalManifest) return false;
                            if (current.VideoSavePath != video.VideoSavePath || current.DynamicVideos != video.DynamicVideos) return false;
                            var old = JsonConvert.DeserializeObject<DouyinVideo>(JsonConvert.SerializeObject(current));
                            current.FileSize = video.FileSize;
                            current.SavedFiles = video.SavedFiles;
                            current.FileSizeStatus = video.FileSizeStatus;
                            var transaction = await db.Ado.UseTranAsync(async () =>
                            {
                                await db.Updateable(current).UpdateColumns(x => new { x.FileSize, x.SavedFiles, x.FileSizeStatus }).ExecuteCommandAsync();
                                await new DouyinVideoStatisticsService(db).ApplyChangesAsync(new[] { old }, new[] { current });
                            });
                            if (!transaction.IsSuccess) throw transaction.ErrorException ?? new InvalidOperationException(transaction.ErrorMessage);
                            return true;
                        });
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
                    { Warn(state, $"{video.Id}: {ex.Message}"); }
                    state.Cursor = video.Id;
                    state.Processed++;
                }
                if (rows.Count == 0)
                {
                    await DouyinVideoService.WithVideoMutationLockAsync(async () =>
                    {
                        await new DouyinVideoStatisticsService(db).RebuildAsync();
                        return true;
                    });
                    // Older in-flight jobs can enter diagnostics after an upgrade as well.
                    if (state.DiagnosticsVersion != 1)
                    {
                        state.ConfiguredRoots = await GetRootsAsync(state);
                        state.DiagnosticsVersion = 1;
                        await db.Deleteable<StorageFileReference>().ExecuteCommandAsync();
                    }
                    state.Phase = "diagnose";
                }
                await SaveAsync(state);
            }
            else if (state.Phase == "diagnose")
            {
                var rows = await db.Queryable<DouyinVideo>()
                    .WhereIF(!string.IsNullOrEmpty(state.DiagnosticCursor), x => SqlFunc.GreaterThan(x.Id, state.DiagnosticCursor))
                    .OrderBy(x => x.Id).Take(100).ToListAsync();
                var diagnostics = new StorageDiagnosticsService(db);
                await diagnostics.CaptureBatchAsync(rows, state.ConfiguredRoots, token);
                foreach (var video in rows)
                {
                    state.DiagnosticCursor = video.Id;
                    state.DiagnosticWorks++;
                }
                if (rows.Count == 0)
                {
                    await diagnostics.SummarizeAsync(state);
                    state.Directories = state.ConfiguredRoots.Select(x => new StorageDirectorySize { Path = x }).ToList();
                    state.Phase = "scan";
                }
                await SaveAsync(state);
            }
            else if (state.Phase == "scan")
            {
                var directory = state.Directories.FirstOrDefault(x => !x.Complete);
                if (directory != null)
                {
                    directory.Bytes = 0;
                    directory.Files = 0;
                    var pending = new Stack<string>();
                    pending.Push(directory.Path);
                    while (pending.Count > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        var path = pending.Pop();
                        try
                        {
                            // Do not follow links into another root or count linked subtrees twice.
                            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                            { Warn(state, $"跳过链接目录: {path}"); continue; }
                            foreach (var file in Directory.EnumerateFileSystemEntries(path))
                            {
                                token.ThrowIfCancellationRequested();
                                try
                                {
                                    var info = new FileInfo(file);
                                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) { Warn(state, $"跳过链接: {file}"); continue; }
                                    if ((info.Attributes & FileAttributes.Directory) != 0) pending.Push(file);
                                    else
                                    {
                                        directory.Bytes += info.Length;
                                        directory.Files++;
                                        if (directory.Files % 1000 == 0) await SaveAsync(state);
                                    }
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn(state, $"{file}: {ex.Message}"); }
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn(state, $"{path}: {ex.Message}"); }
                    }
                    directory.Complete = true;
                }
                else { state.Phase = "complete"; state.CompletedAt = DateTime.UtcNow; }
                await SaveAsync(state);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { /* Resume the last committed batch/root on startup. */ }
        catch (Exception ex)
        {
            state.Phase = "failed";
            Warn(state, ex.Message);
            await SaveAsync(state);
            Serilog.Log.Error(ex, "Storage maintenance failed");
        }
        finally { Gate.Release(); }
    }

    private async Task<List<string>> GetRootsAsync(StorageProgress state)
    {
        var cookies = await db.Queryable<DouyinCookie>().ToListAsync();
        var config = await db.Queryable<AppConfig>().FirstAsync();
        var candidates = cookies.SelectMany(x => new[] { x.SavePath, x.FavSavePath, x.UpSavePath, x.MixPath, x.SeriesPath }).ToList();
        if (!string.IsNullOrWhiteSpace(config?.StorageExpansionRoots))
            candidates.AddRange(JsonConvert.DeserializeObject<List<string>>(config.StorageExpansionRoots) ?? new());
        candidates.Add(config?.AudioExportPath);
        var roots = new List<string>();
        foreach (var path in candidates.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            try { roots.Add(UserPathGuard.ValidateDirectory(path, "下载目录", mustExist: false)); }
            catch (ArgumentException ex) { Warn(state, ex.Message); }
        }
        return CollapseRoots(roots);
    }

    public static List<string> CollapseRoots(IEnumerable<string> paths)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var result = new List<string>();
        foreach (var path in paths.Select(Path.GetFullPath).Distinct(WorkFileInventory.PathComparer).OrderBy(x => x.Length))
            if (!result.Any(root => path.Equals(root, comparison) || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, comparison)))
                result.Add(Path.TrimEndingDirectorySeparator(path));
        return result;
    }
}

