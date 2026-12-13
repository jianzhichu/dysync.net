using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using Newtonsoft.Json;
using SqlSugar;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace dy.net.service;

public class HistoryPathRepairService
{
    private readonly ISqlSugarClient db;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Regex WorkId = new(@"(?<!\d)\d{15,22}(?!\d)", RegexOptions.Compiled);
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".mov", ".webm", ".m4v" };
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp" };
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a", ".wav", ".aac", ".flac" };
    public HistoryPathRepairService(ISqlSugarClient db) => this.db = db;
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static bool Active(string phase) => phase is "index" or "preview" or "apply" or "undo";
    public async Task<HistoryRepairProgress> GetAsync()
    {
        var row = await db.Queryable<HistoryPathRepairState>().InSingleAsync("global");
        return row?.Json == null ? new() : JsonConvert.DeserializeObject<HistoryRepairProgress>(row.Json) ?? new();
    }
    private Task SaveAsync(HistoryRepairProgress state) => db.Storageable(new HistoryPathRepairState { Json = JsonConvert.SerializeObject(state) }).ExecuteCommandAsync();

    public async Task<object> AccountsAsync() => await db.Queryable<DouyinCookie>()
        .Select(x => new { x.Id, x.UserName, x.SavePath, x.FavSavePath, x.UpSavePath, x.MixPath, x.SeriesPath }).ToListAsync();

    public async Task<HistoryRepairProgress> StartAsync(List<HistoryRootBinding> bindings)
    {
        if (!await Gate.WaitAsync(0)) throw new InvalidOperationException("正在处理任务，请稍后重试");
        try
        {
            var previous = await GetAsync();
            if (Active(previous.Phase)) throw new InvalidOperationException("已有历史路径任务正在运行");
            if (bindings == null || bindings.Count == 0 || bindings.Count > 30) throw new ArgumentException("请填写 1 至 30 个历史目录，并指定所属账号");
            var cookies = await db.Queryable<DouyinCookie>().ToListAsync();
            var roots = new List<HistoryRootBinding>();
            foreach (var binding in bindings)
            {
                var cookie = cookies.FirstOrDefault(x => x.Id == binding.CookieId) ?? throw new ArgumentException("账号不存在");
                var path = UserPathGuard.ValidateDirectory(binding.Path, "历史目录", mustExist: true);
                foreach (var other in cookies.Where(x => x.Id != cookie.Id))
                    foreach (var otherPath in AccountPaths(other).Where(x => !string.IsNullOrWhiteSpace(x)))
                    {
                        var normalized = UserPathGuard.ValidateDirectory(otherPath, "其他账号目录", mustExist: false);
                        if (Overlap(path, normalized)) throw new ArgumentException("历史目录与其他账号的当前目录重叠，请核对账号归属");
                    }
                roots.Add(new() { CookieId = cookie.Id, Path = path });
            }
            foreach (var cookie in cookies.Where(x => bindings.Any(b => b.CookieId == x.Id)))
                foreach (var path in AccountPaths(cookie).Where(x => !string.IsNullOrWhiteSpace(x)))
                {
                    var safe = UserPathGuard.ValidateDirectory(path, "当前媒体目录", mustExist: false);
                    if (Directory.Exists(safe)) roots.Add(new() { CookieId = cookie.Id, Path = safe });
                }
            foreach (var root in roots)
                if (roots.Any(x => x.CookieId != root.CookieId && Overlap(root.Path, x.Path)))
                    throw new ArgumentException("不同账号的扫描目录不能重叠");
            var collapsed = roots.GroupBy(x => x.CookieId).SelectMany(g => StorageMaintenanceService.CollapseRoots(g.Select(x => x.Path))
                .Select(path => new HistoryRootBinding { CookieId = g.Key, Path = path })).ToList();
            var state = new HistoryRepairProgress { RunId = Guid.NewGuid().ToString("N"), Phase = "index", Roots = collapsed,
                PendingDirectories = collapsed.Select(x => new HistoryRootBinding { CookieId = x.CookieId, Path = x.Path }).ToList() };
            await db.Deleteable<HistoryPathFile>().ExecuteCommandAsync();
            await SaveAsync(state);
            return state;
        }
        finally { Gate.Release(); }
    }
    private static IEnumerable<string> AccountPaths(DouyinCookie cookie) => new[] { cookie.SavePath, cookie.FavSavePath, cookie.UpSavePath, cookie.MixPath, cookie.SeriesPath };
    private static bool Overlap(string a, string b) => StorageDiagnosticsService.IsInsideRoots(a, new[] { b }) || StorageDiagnosticsService.IsInsideRoots(b, new[] { a });
    private static void Warn(HistoryRepairProgress state, string message)
    {
        state.Errors++;
        if (state.Warnings.Count < 30) state.Warnings.Add(message);
    }

    public async Task<HistoryRepairProgress> CommandAsync(string command)
    {
        if (!await Gate.WaitAsync(0)) throw new InvalidOperationException("任务正在处理，请稍后重试");
        try
        {
            var state = await GetAsync();
            switch (command)
            {
                case "apply" when state.Phase == "ready" && state.Errors == 0: state.Phase = "apply"; state.Cursor = ""; break;
                case "apply" when state.Errors > 0: throw new InvalidOperationException("索引扫描存在异常，无法确认候选唯一性，请处理异常后重新扫描");
                case "undo" when state.Phase is "applied" or "undone": state.Phase = "undo"; state.Cursor = ""; break;
                case "resume" when state.Phase == "failed" && Active(state.ResumePhase): state.Phase = state.ResumePhase; break;
                default: throw new InvalidOperationException("当前任务状态不支持此操作");
            }
            await SaveAsync(state);
            return state;
        }
        finally { Gate.Release(); }
    }

    public async Task<object> PreviewPageAsync(int pageIndex, int pageSize, string runId = null)
    {
        var state = await GetAsync();
        runId ??= state.RunId;
        pageIndex = Math.Max(1, pageIndex); pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.Queryable<HistoryPathProposal>().Where(x => x.RunId == runId);
        var total = await query.CountAsync();
        var rows = await query.OrderBy(x => x.VideoId).ToPageListAsync(pageIndex, pageSize);
        return new { total, pageIndex, pageSize, items = rows.Select(x => { var item = JsonConvert.DeserializeObject<HistoryRepairPreview>(x.Json); item.Status = x.Status; return item; }).ToList() };
    }

    public async Task StepAsync(CancellationToken token)
    {
        if (!await Gate.WaitAsync(0, token)) return;
        var state = new HistoryRepairProgress();
        try
        {
            state = await GetAsync();
            if (!Active(state.Phase)) return;
            if (state.Phase == "index") await IndexStepAsync(state, token);
            else if (state.Phase == "preview") await PreviewStepAsync(state, token);
            else await MutationStepAsync(state, token);
            await SaveAsync(state);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            state.ResumePhase = state.Phase;
            state.Phase = "failed";
            Warn(state, ex.Message);
            await SaveAsync(state);
            Serilog.Log.Error(ex, "History path repair failed");
        }
        finally { Gate.Release(); }
    }

    private async Task IndexStepAsync(HistoryRepairProgress state, CancellationToken token)
    {
        for (int i = 0; i < 20 && state.PendingDirectories.Count > 0; i++)
        {
            token.ThrowIfCancellationRequested();
            var directory = state.PendingDirectories[^1];
            try
            {
                var safe = UserPathGuard.ValidateDirectory(directory.Path, "扫描目录", mustExist: true);
                if ((File.GetAttributes(safe) & FileAttributes.ReparsePoint) != 0) throw new IOException("跳过链接目录");
                var paths = Directory.GetFiles(safe);
                var directoryId = WorkId.Matches(Path.GetFileName(safe)).Select(x => x.Value).Distinct().ToList();
                if (directoryId.Count == 0)
                    directoryId = paths.SelectMany(x => WorkId.Matches(Path.GetFileNameWithoutExtension(x)).Select(m => m.Value)).Distinct().ToList();
                var batch = new List<HistoryPathFile>();
                foreach (var path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                    var ext = Path.GetExtension(path);
                    var stem = Path.GetFileNameWithoutExtension(path);
                    var kind = VideoExtensions.Contains(ext) ? "video" : AudioExtensions.Contains(ext) ? "audio"
                        : ImageExtensions.Contains(ext) ? (stem.Equals("poster", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("-poster", StringComparison.OrdinalIgnoreCase) ? "cover" : "image") : null;
                    if (kind == null) continue;
                    var ownIds = WorkId.Matches(stem).Select(x => x.Value).Distinct().ToList();
                    var ids = ownIds.Count > 0 ? ownIds : directoryId;
                    if (ids.Count != 1) continue;
                    var normalized = UserPathGuard.ValidateFile(path, "索引文件");
                    batch.Add(new() { Id = Hash(directory.CookieId + ":" + (OperatingSystem.IsWindows() ? normalized.ToUpperInvariant() : normalized)),
                        CookieId = directory.CookieId, AwemeId = ids[0], Path = normalized, Kind = kind });
                    if (batch.Count >= 500) { await db.Storageable(batch).ExecuteCommandAsync(); batch.Clear(); }
                }
                if (batch.Count > 0) await db.Storageable(batch).ExecuteCommandAsync();
                var children = Directory.GetDirectories(safe).Where(x => !new[] { ".actors", ".avatars", "@eaDir", "#recycle" }.Contains(Path.GetFileName(x)))
                    .Where(x => (File.GetAttributes(x) & FileAttributes.ReparsePoint) == 0)
                    .Select(x => new HistoryRootBinding { CookieId = directory.CookieId, Path = x }).ToList();
                state.PendingDirectories.RemoveAt(state.PendingDirectories.Count - 1);
                state.PendingDirectories.AddRange(children);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Warn(state, $"{directory.Path}: {ex.Message}");
                state.PendingDirectories.RemoveAt(state.PendingDirectories.Count - 1);
            }
        }
        state.IndexedFiles = await db.Queryable<HistoryPathFile>().CountAsync();
        if (state.PendingDirectories.Count == 0) { state.Phase = "preview"; state.Cursor = ""; }
    }

    private async Task PreviewStepAsync(HistoryRepairProgress state, CancellationToken token)
    {
        var accountIds = state.Roots.Select(x => x.CookieId).Distinct().ToArray();
        var videos = await db.Queryable<DouyinVideo>().Where(x => accountIds.Contains(x.CookieId))
            .WhereIF(!string.IsNullOrEmpty(state.Cursor), x => SqlFunc.GreaterThan(x.Id, state.Cursor)).OrderBy(x => x.Id).Take(50).ToListAsync();
        foreach (var video in videos)
        {
            token.ThrowIfCancellationRequested();
            var proposal = await BuildProposalAsync(state, video);
            if (proposal != null) await db.Storageable(proposal).ExecuteCommandAsync();
            state.Cursor = video.Id; state.Processed++;
        }
        if (videos.Count == 0)
        {
            state.Phase = "ready";
            state.Ready = await CountAsync(state, "ready"); state.Conflicts = await CountAsync(state, "conflict"); state.NotFound = await CountAsync(state, "missing");
        }
    }

    private async Task<HistoryPathProposal> BuildProposalAsync(HistoryRepairProgress state, DouyinVideo video)
    {
        var preview = new HistoryRepairPreview { Id = Hash(state.RunId + ":" + video.Id), VideoId = video.Id, Title = video.VideoTitle, Before = Snapshot(video) };
        var account = await db.Queryable<DouyinCookie>().InSingleAsync(video.CookieId);
        preview.AccountName = account?.UserName;
        try
        {
            var paths = WorkFileInventory.Discover(video);
            var missing = paths.Where(IsMissingFile).ToList();
            if (missing.Count == 0 && paths.Count > 0) return null;
            var candidates = await db.Queryable<HistoryPathFile>().Where(x => x.CookieId == video.CookieId && x.AwemeId == video.AwemeId).ToListAsync();
            // Resolve the main file first; cover lookup is then restricted to that exact work directory.
            missing = missing.OrderBy(x => WorkFileInventory.PathComparer.Equals(x, video.VideoSavePath) ? 0 : 1).ToList();
            string mainPath = video.VideoSavePath;
            foreach (var path in missing)
            {
                bool cover = WorkFileInventory.PathComparer.Equals(path, video.VideoCoverSavePath);
                var ext = Path.GetExtension(path);
                var kind = cover ? "cover" : VideoExtensions.Contains(ext) ? "video" : AudioExtensions.Contains(ext) ? "audio" : "image";
                var pool = candidates.Where(x => x.Kind == kind && File.Exists(x.Path)).ToList();
                if (cover && !string.IsNullOrEmpty(mainPath) && File.Exists(mainPath))
                    pool = pool.Where(x => WorkFileInventory.PathComparer.Equals(Path.GetDirectoryName(x.Path), Path.GetDirectoryName(mainPath))).ToList();
                var exact = pool.Where(x => WorkFileInventory.PathComparer.Equals(Path.GetFileName(x.Path), Path.GetFileName(path))).ToList();
                if (exact.Count > 0) pool = exact;
                // Numbered dynamic clips must never be replaced by another clip or a full video.
                else if (kind == "video" && !string.IsNullOrEmpty(video.DynamicVideos)) pool.Clear();
                var change = new HistoryPathChange { OldPath = path, Candidates = pool.Select(x => x.Path).Distinct(WorkFileInventory.PathComparer).ToList() };
                change.Status = change.Candidates.Count == 1 ? "unique" : change.Candidates.Count > 1 ? "conflict" : "missing";
                if (change.Status == "unique")
                {
                    change.NewPath = change.Candidates[0];
                    if (WorkFileInventory.PathComparer.Equals(path, video.VideoSavePath)) mainPath = change.NewPath;
                }
                preview.Changes.Add(change);
            }
            preview.Status = preview.Changes.Any(x => x.Status == "conflict") ? "conflict"
                : preview.Changes.Any(x => x.Status == "unique") ? "ready" : "missing";
            if (preview.Status == "ready")
            {
                var replacement = preview.Changes.Where(x => x.Status == "unique").ToDictionary(x => x.OldPath, x => x.NewPath, WorkFileInventory.PathComparer);
                string Map(string path) => path != null && replacement.TryGetValue(path, out var value) ? value : path;
                var updated = JsonConvert.DeserializeObject<DouyinVideo>(JsonConvert.SerializeObject(video));
                updated.VideoSavePath = Map(video.VideoSavePath); updated.VideoCoverSavePath = Map(video.VideoCoverSavePath);
                updated.SavedFiles = JsonConvert.SerializeObject(paths.Select(Map).Distinct(WorkFileInventory.PathComparer));
                if (!string.IsNullOrWhiteSpace(updated.DynamicVideos))
                {
                    var clips = JsonConvert.DeserializeObject<List<DouyinMergeVideoDto>>(updated.DynamicVideos);
                    foreach (var clip in clips) clip.Path = Map(clip.Path);
                    updated.DynamicVideos = JsonConvert.SerializeObject(clips);
                }
                WorkFileInventory.Refresh(updated);
                preview.After = Snapshot(updated);
                if (preview.Changes.Any(x => x.Status == "missing")) preview.Message = "仅修复唯一匹配路径；其余缺失文件保持原样";
            }
            if (paths.Count == 0) preview.Message = "记录缺少可恢复路径，需要人工核对";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        { preview.Status = "conflict"; preview.Message = ex.Message; }
        return new() { Id = preview.Id, RunId = state.RunId, VideoId = video.Id, CookieId = video.CookieId, Status = preview.Status, Json = JsonConvert.SerializeObject(preview) };
    }

    private Task<int> CountAsync(HistoryRepairProgress state, string status) => db.Queryable<HistoryPathProposal>().Where(x => x.RunId == state.RunId && x.Status == status).CountAsync();
    private static bool IsMissingFile(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0) throw new IOException("文件路径实际指向目录");
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
    }
    private async Task MutationStepAsync(HistoryRepairProgress state, CancellationToken token)
    {
        bool undo = state.Phase == "undo";
        var required = undo ? "applied" : "ready";
        var rows = await db.Queryable<HistoryPathProposal>().Where(x => x.RunId == state.RunId && x.Status == required)
            .WhereIF(!string.IsNullOrEmpty(state.Cursor), x => SqlFunc.GreaterThan(x.Id, state.Cursor)).OrderBy(x => x.Id).Take(30).ToListAsync();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                var preview = JsonConvert.DeserializeObject<HistoryRepairPreview>(row.Json);
                var current = await db.Queryable<DouyinVideo>().InSingleAsync(row.VideoId);
                var expected = undo ? preview.After : preview.Before;
                var target = undo ? preview.Before : preview.After;
                if (current == null || JsonConvert.SerializeObject(Snapshot(current)) != JsonConvert.SerializeObject(expected))
                { row.Status = undo ? "undo_conflict" : "skipped"; preview.Message = "记录在预览或应用后已变化，未覆盖"; }
                else
                {
                    try
                    {
                        if (!undo)
                            foreach (var change in preview.Changes.Where(x => x.Status == "unique"))
                            {
                                var safe = UserPathGuard.ValidateFile(change.NewPath, "候选文件");
                                if (!StorageDiagnosticsService.IsInsideRoots(safe, state.Roots.Where(x => x.CookieId == row.CookieId).Select(x => x.Path)))
                                    throw new ArgumentException("候选文件已不在该账号扫描范围内");
                                if (File.Exists(change.OldPath)) throw new IOException("旧路径已恢复，请重新扫描后核对");
                            }
                        var old = JsonConvert.DeserializeObject<DouyinVideo>(JsonConvert.SerializeObject(current));
                        Restore(current, target);
                        if (!undo) { WorkFileInventory.Refresh(current); preview.After = Snapshot(current); }
                        row.Status = undo ? "undone" : "applied";
                        preview.Status = row.Status; row.Json = JsonConvert.SerializeObject(preview);
                        var result = await db.Ado.UseTranAsync(async () =>
                        {
                            // Only paths, measured sizes and status change; account and metadata remain untouched.
                            await db.Updateable(current).UpdateColumns(x => new { x.VideoSavePath, x.VideoCoverSavePath, x.SavedFiles, x.DynamicVideos, x.FileSize, x.FileSizeStatus }).ExecuteCommandAsync();
                            await new DouyinVideoStatisticsService(db).ApplyChangesAsync(new[] { old }, new[] { current });
                            await db.Updateable(row).ExecuteCommandAsync();
                        });
                        if (!result.IsSuccess) throw result.ErrorException ?? new InvalidOperationException(result.ErrorMessage);
                        return true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    { row.Status = undo ? "undo_conflict" : "skipped"; preview.Message = ex.Message; }
                }
                preview.Status = row.Status; row.Json = JsonConvert.SerializeObject(preview);
                await db.Updateable(row).ExecuteCommandAsync();
                return false;
            });
            state.Cursor = row.Id;
        }
        state.Applied = await CountAsync(state, "applied"); state.Undone = await CountAsync(state, "undone");
        state.Skipped = await CountAsync(state, "skipped") + await CountAsync(state, "undo_conflict");
        if (rows.Count == 0) state.Phase = undo ? "undone" : "applied";
    }

    private static HistoryPathSnapshot Snapshot(DouyinVideo video) => new() { CookieId = video.CookieId, SyncTime = video.SyncTime,
        VideoSavePath = video.VideoSavePath, VideoCoverSavePath = video.VideoCoverSavePath, SavedFiles = video.SavedFiles,
        DynamicVideos = video.DynamicVideos, FileSize = video.FileSize, FileSizeStatus = video.FileSizeStatus };
    private static void Restore(DouyinVideo video, HistoryPathSnapshot snapshot)
    {
        video.VideoSavePath = snapshot.VideoSavePath; video.VideoCoverSavePath = snapshot.VideoCoverSavePath;
        video.SavedFiles = snapshot.SavedFiles; video.DynamicVideos = snapshot.DynamicVideos;
        video.FileSize = snapshot.FileSize; video.FileSizeStatus = snapshot.FileSizeStatus;
    }
}
