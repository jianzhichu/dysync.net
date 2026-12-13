using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using Newtonsoft.Json;
using SqlSugar;
using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;

namespace dy.net.service;

public partial class StorageRepairService
{
    private List<StorageRepairLog> logBuffer;
    private List<StorageFileReference> referenceBuffer;
    private readonly Dictionary<string, StorageRepairFile> pathCache = new();
    private readonly Dictionary<string, List<StorageRepairFile>> candidatesByWork = new();
    private readonly HashSet<string> overflowWorks = new();
    private long lastProgressWrite;
    private async Task PulseAsync(StorageRepairProgress state)
    {
        if ((Stopwatch.GetTimestamp() - lastProgressWrite) / (double)Stopwatch.Frequency < 1) return;
        lastProgressWrite = Stopwatch.GetTimestamp(); await SaveAsync(state);
    }

    private async Task ScanLargeAsync(StorageRepairProgress state, List<DouyinCookie> cookies, CancellationToken token)
    {
        state.Phase = "scan"; state.Percent = 5; state.Message = "流式扫描存储目录（已完成目录不会重复扫描）"; await SaveAsync(state);
        var owners = cookies.SelectMany(c => AccountPaths(c).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => (c.Id, Path: Path.GetFullPath(x)))).ToList();
        var files = new List<StorageRepairFile>(500); var children = new List<StorageRepairDirectory>(500); var done = new List<string>(64);
        async Task Flush()
        {
            if (files.Count == 0 && children.Count == 0 && done.Count == 0) return;
            var result = await db.Ado.UseTranAsync(async () =>
            {
                if (files.Count > 0) await db.Storageable(files).ExecuteCommandAsync();
                if (children.Count > 0)
                {
                    var ids = children.Select(x => x.Id).ToArray();
                    var existing = (await db.Queryable<StorageRepairDirectory>().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync()).ToHashSet();
                    var additions = children.Where(x => !existing.Contains(x.Id)).DistinctBy(x => x.Id).ToList();
                    if (additions.Count > 0) await db.Insertable(additions).ExecuteCommandAsync();
                }
                if (done.Count > 0)
                {
                    var ids = done.ToArray();
                    await db.Updateable<StorageRepairDirectory>().SetColumns(x => x.Complete == true).Where(x => ids.Contains(x.Id)).ExecuteCommandAsync();
                }
                // Directory completion and scan-error/deletion guards must share the same durable checkpoint.
                await SaveAsync(state);
            });
            if (!result.IsSuccess) throw result.ErrorException ?? new InvalidOperationException(result.ErrorMessage);
            files.Clear(); children.Clear(); done.Clear(); await PulseAsync(state);
        }
        while (true)
        {
            var directories = await db.Queryable<StorageRepairDirectory>().Where(x => !x.Complete).OrderBy(x => x.Id).Take(64).ToListAsync();
            if (directories.Count == 0) break;
            foreach (var entry in directories)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var directory = entry.Path;
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) { done.Add(entry.Id); continue; }
                    var ids = WorkId.Matches(Path.GetFileName(directory)).Select(x => x.Value).Distinct().Take(2).ToList();
                    if (ids.Count == 0)
                    {
                        var discovered = new HashSet<string>();
                        foreach (var path in Directory.EnumerateFiles(directory))
                        {
                            token.ThrowIfCancellationRequested();
                            foreach (var match in WorkId.Matches(Path.GetFileNameWithoutExtension(path)).Select(x => x.Value)) discovered.Add(match);
                            if (discovered.Count > 1) break;
                        }
                        ids = discovered.Take(2).ToList();
                    }
                    foreach (var path in Directory.EnumerateFiles(directory))
                    {
                        token.ThrowIfCancellationRequested(); var ext = Path.GetExtension(path).ToLowerInvariant();
                        if (!Media.Contains(ext) && !Images.Contains(ext)) continue;
                        var info = new FileInfo(path); if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        var safe = UserPathGuard.ValidateFile(path, "媒体文件"); var stem = Path.GetFileNameWithoutExtension(path);
                        var ownIds = WorkId.Matches(stem).Select(x => x.Value).Distinct().Take(2).ToList(); var workIds = ownIds.Count > 0 ? ownIds : ids;
                        var accounts = owners.Where(x => StorageDiagnosticsService.IsInsideRoots(safe, new[] { x.Path })).Select(x => x.Id).Distinct().Take(2).ToList();
                        var kind = Media.Contains(ext) ? ext : stem.Equals("poster", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("-poster", StringComparison.OrdinalIgnoreCase) ? "cover" : "image";
                        files.Add(new() { Id = Key(safe), Path = safe, AwemeId = workIds.Count == 1 ? workIds[0] : "", CookieId = accounts.Count == 1 ? accounts[0] : "",
                            Kind = kind, SizeKey = kind + ":" + info.Length, Bytes = info.Length, ModifiedAt = info.LastWriteTimeUtc, ModifiedTicks = info.LastWriteTimeUtc.Ticks });
                        state.Files++; if (files.Count >= 500) await Flush();
                    }
                    foreach (var child in Directory.EnumerateDirectories(directory))
                    {
                        if (new[] { ".actors", ".avatars", "@eaDir", "#recycle" }.Contains(Path.GetFileName(child))) continue;
                        children.Add(new() { Id = Key(child), Path = child });
                        if (children.Count >= 500) await Flush();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                { state.Errors++; state.DeletionBlocked = true; await LogAsync(state, "scan_error", entry.Id, ex.Message, entry.Path); }
                done.Add(entry.Id);
            }
            await Flush();
        }
        state.Files = await db.Queryable<StorageRepairFile>().CountAsync(); await SaveAsync(state);
    }

    private class RepairGroup { public string Key { get; set; } public int Count { get; set; } }
    private async Task MarkHashCandidatesAsync(bool full)
    {
        string cursor = "";
        while (true)
        {
            var groups = full
                ? db.Queryable<StorageRepairFile>().Where(x => x.SampleKey != "").GroupBy(x => x.SampleKey).Select(x => new RepairGroup { Key = x.SampleKey, Count = SqlFunc.AggregateCount(x.Id) }).MergeTable()
                : db.Queryable<StorageRepairFile>().Where(x => x.Bytes > 0 && x.Kind != "cover" && x.Kind != "image").GroupBy(x => x.SizeKey).Select(x => new RepairGroup { Key = x.SizeKey, Count = SqlFunc.AggregateCount(x.Id) }).MergeTable();
            var keys = await groups.Where(x => x.Count > 1).WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Key, cursor)).OrderBy(x => x.Key).Take(500).Select(x => x.Key).ToListAsync();
            if (keys.Count == 0) break;
            if (full) await db.Updateable<StorageRepairFile>().SetColumns(x => x.FullHashCandidate == true).Where(x => keys.Contains(x.SampleKey)).ExecuteCommandAsync();
            else await db.Updateable<StorageRepairFile>().SetColumns(x => x.HashCandidate == true).Where(x => keys.Contains(x.SizeKey)).ExecuteCommandAsync();
            cursor = keys[^1];
        }
    }
    private async Task<string> SampleAsync(StorageRepairFile file, StorageRepairProgress state, CancellationToken token)
    {
        using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            var offsets = new[] { 0L, Math.Max(0, file.Bytes / 2 - 32768), Math.Max(0, file.Bytes - 65536) }.Distinct();
            foreach (var offset in offsets)
            {
                stream.Position = offset; int remaining = (int)Math.Min(65536, file.Bytes - offset);
                while (remaining > 0)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(0, remaining), token); if (read == 0) throw new IOException("文件长度在采样期间变化");
                    sha.AppendData(buffer, 0, read); remaining -= read; state.SampleBytesRead += read;
                }
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
    private async Task<string> FullHashAsync(StorageRepairFile file, StorageRepairProgress state, CancellationToken token)
    {
        using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = ArrayPool<byte>.Shared.Rent(131072);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, 131072), token)) > 0)
            {
                sha.AppendData(buffer, 0, read); state.HashBytesRead += read;
                state.Percent = 25 + (int)Math.Min(14, 14 * state.HashBytesRead / Math.Max(1, state.HashBytesTotal)); await PulseAsync(state);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
    private async Task HashLargeAsync(StorageRepairProgress state, CancellationToken token)
    {
        state.Phase = "hash"; state.Percent = Math.Max(20, state.Percent); state.Message = "按大小和分段指纹筛选，仅对疑似重复文件做完整 SHA-256"; await SaveAsync(state);
        if (!state.HashPrepared) { await MarkHashCandidatesAsync(false); state.HashPrepared = true; state.HashCandidates = await db.Queryable<StorageRepairFile>().Where(x => x.HashCandidate).CountAsync(); await SaveAsync(state); }
        while (!state.SamplesComplete)
        {
            var cursor = state.SampleCursor;
            var files = await db.Queryable<StorageRepairFile>().Where(x => x.HashCandidate).WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
            if (files.Count == 0) { state.SamplesComplete = true; await SaveAsync(state); break; }
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var sample = await SampleAsync(file, state, token); CheckUnchanged(file);
                    file.SampleKey = file.SizeKey + ":" + sample;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                { state.Errors++; await LogAsync(state, "hash_error", file.Id, ex.Message, file.Path); }
            }
            await CommitHashBatchAsync(files, state, false);
        }
        if (!state.FullHashPrepared)
        {
            await MarkHashCandidatesAsync(true); state.FullHashPrepared = true;
            state.HashBytesTotal = await db.Queryable<StorageRepairFile>().Where(x => x.FullHashCandidate).SumAsync(x => x.Bytes); await SaveAsync(state);
        }
        while (true)
        {
            var cursor = state.HashCursor;
            var files = await db.Queryable<StorageRepairFile>().Where(x => x.FullHashCandidate).WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(50).ToListAsync();
            if (files.Count == 0) break;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                if (file.Digest != "")
                {
                    try { CheckUnchanged(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        file.Digest = ""; file.ContentKey = ""; state.Errors++;
                        await db.Updateable(file).UpdateColumns(x => new { x.Digest, x.ContentKey }).ExecuteCommandAsync();
                        await LogAsync(state, "hash_error", file.Id, ex.Message, file.Path);
                    }
                    continue;
                }
                try { file.Digest = await FullHashAsync(file, state, token); CheckUnchanged(file); file.ContentKey = file.SizeKey + ":" + file.Digest; state.HashedFiles++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                { file.Digest = ""; state.Errors++; await LogAsync(state, "hash_error", file.Id, ex.Message, file.Path); }
                // Checkpoint each completed large file: a restart never re-reads the entire dataset.
                await db.Updateable(file).UpdateColumns(x => new { x.Digest, x.ContentKey }).ExecuteCommandAsync();
                await PulseAsync(state);
            }
            await CommitHashBatchAsync(files, state, true);
        }
        while (!state.CanonicalComplete)
        {
            var cursor = state.CanonicalCursor;
            var groups = await db.Queryable<StorageRepairFile>().Where(x => x.ContentKey != "").GroupBy(x => x.ContentKey)
                .Select(x => new RepairGroup { Key = x.ContentKey, Count = SqlFunc.AggregateCount(x.Id) }).MergeTable().Where(x => x.Count > 1)
                .WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Key, cursor)).OrderBy(x => x.Key).Take(100).ToListAsync();
            if (groups.Count == 0) { state.CanonicalComplete = true; await SaveAsync(state); break; }
            foreach (var group in groups)
            {
                token.ThrowIfCancellationRequested();
                var keep = await db.Queryable<StorageRepairFile>().Where(x => x.ContentKey == group.Key).OrderBy(x => x.CookieId, OrderByType.Desc).OrderBy(x => x.Id).FirstAsync();
                await db.Updateable<StorageRepairFile>().SetColumns(x => new StorageRepairFile { Deduplicate = true, CanonicalPath = keep.Path }).Where(x => x.ContentKey == group.Key && x.Id != keep.Id).ExecuteCommandAsync();
                state.CanonicalCursor = group.Key;
            }
            await SaveAsync(state);
        }
        state.HashedFiles = await db.Queryable<StorageRepairFile>().Where(x => x.Digest != "").CountAsync(); await SaveAsync(state);
    }
    private static void CheckUnchanged(StorageRepairFile file)
    {
        var info = new FileInfo(file.Path);
        if (!info.Exists || info.Length != file.Bytes || info.LastWriteTimeUtc.Ticks != file.ModifiedTicks) throw new IOException("校验期间文件已变化，已保留");
    }
    private async Task CommitHashBatchAsync(List<StorageRepairFile> files, StorageRepairProgress state, bool full)
    {
        var result = await db.Ado.UseTranAsync(async () =>
        {
            await db.Updateable(files).UpdateColumns(x => new { x.SampleKey, x.Digest, x.ContentKey }).ExecuteCommandAsync();
            if (full) state.HashCursor = files[^1].Id; else state.SampleCursor = files[^1].Id;
            await SaveAsync(state);
        });
        if (!result.IsSuccess) throw result.ErrorException ?? new InvalidOperationException(result.ErrorMessage);
    }

    private async Task<StorageRepairFile> LookupPathAsync(string path)
    {
        var key = Key(Path.GetFullPath(path));
        if (!pathCache.TryGetValue(key, out var file)) { file = await db.Queryable<StorageRepairFile>().InSingleAsync(key); pathCache[key] = file; }
        return file;
    }
    private static List<string> KnownPaths(DouyinVideo video)
    {
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(video.VideoSavePath)) paths.Add(video.VideoSavePath);
        if (!string.IsNullOrWhiteSpace(video.VideoCoverSavePath)) paths.Add(video.VideoCoverSavePath);
        if (!string.IsNullOrWhiteSpace(video.AuthorAvatar)) paths.Add(video.AuthorAvatar);
        if (!string.IsNullOrWhiteSpace(video.SavedFiles)) paths.AddRange(JsonConvert.DeserializeObject<List<string>>(video.SavedFiles) ?? new());
        if (!string.IsNullOrWhiteSpace(video.DynamicVideos)) paths.AddRange((JsonConvert.DeserializeObject<List<DouyinMergeVideoDto>>(video.DynamicVideos) ?? new()).Select(x => x.Path));
        return paths.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
    }
    private async Task PreloadPathsAsync(IEnumerable<string> paths)
    {
        var keys = new HashSet<string>();
        foreach (var path in paths)
        {
            try { keys.Add(Key(Path.GetFullPath(path))); }
            catch (ArgumentException) { /* The individual record is reported by the repair loop. */ }
        }
        foreach (var chunk in keys.Chunk(500))
        {
            foreach (var key in chunk) pathCache[key] = null;
            foreach (var file in await db.Queryable<StorageRepairFile>().Where(x => chunk.Contains(x.Id)).ToListAsync()) pathCache[file.Id] = file;
        }
    }
    private async Task PreloadVideosAsync(List<DouyinVideo> videos)
    {
        pathCache.Clear(); candidatesByWork.Clear(); overflowWorks.Clear();
        var paths = new List<string>();
        foreach (var video in videos)
        {
            try { paths.AddRange(KnownPaths(video)); }
            catch (JsonException) { }
        }
        await PreloadPathsAsync(paths);
        var works = videos.Select(x => x.AwemeId).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
        if (works.Length == 0) return;
        string cursor = "";
        while (true)
        {
            var files = await db.Queryable<StorageRepairFile>().Where(x => works.Contains(x.AwemeId))
                .WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(500).ToListAsync();
            if (files.Count == 0) break;
            foreach (var file in files)
            {
                cursor = file.Id;
                if (overflowWorks.Contains(file.AwemeId)) continue;
                if (!candidatesByWork.TryGetValue(file.AwemeId, out var list)) candidatesByWork[file.AwemeId] = list = new();
                if (list.Count >= 1000) { list.Clear(); overflowWorks.Add(file.AwemeId); continue; }
                list.Add(file);
            }
        }
    }

    private async Task RepairLargeAsync(StorageRepairProgress state, CancellationToken token)
    {
        state.Phase = "repair"; state.Total = await db.Queryable<DouyinVideo>().CountAsync(); state.Message = "分批核对路径、大小及数据库引用"; await SaveAsync(state);
        while (!state.VideosComplete)
        {
            var cursor = state.RepairCursor;
            var videos = await db.Queryable<DouyinVideo>().WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
            if (videos.Count == 0) { state.VideosComplete = true; await SaveAsync(state); break; }
            await PreloadVideosAsync(videos);
            var updates = new List<DouyinVideo>(); logBuffer = new(); referenceBuffer = new();
            try
            {
                foreach (var video in videos)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var before = Snapshot(video);
                        video.VideoSavePath = await ResolveAsync(video.VideoSavePath, video);
                        var directory = string.IsNullOrWhiteSpace(video.VideoSavePath) ? null : Path.GetDirectoryName(video.VideoSavePath);
                        video.VideoCoverSavePath = await ResolveAsync(video.VideoCoverSavePath, video, directory, true);
                        var originalFiles = string.IsNullOrWhiteSpace(video.SavedFiles) ? new List<string>() : JsonConvert.DeserializeObject<List<string>>(video.SavedFiles) ?? new();
                        // Recover image/music sidecars from the database index rather than rescanning a shared directory for each work.
                        if (video.IsMergeVideo == 1 && string.IsNullOrWhiteSpace(video.SavedFiles) && candidatesByWork.TryGetValue(video.AwemeId ?? "", out var sidecars))
                            originalFiles.AddRange(sidecars.Where(x => (x.CookieId == "" || x.CookieId == video.CookieId)
                                && WorkFileInventory.PathComparer.Equals(Path.GetDirectoryName(x.Path), directory)
                                && (x.Kind == "image" || AudioSidecar(x.Kind))).Select(x => x.Path));
                        var resolved = new List<string>();
                        foreach (var path in originalFiles) resolved.Add(await ResolveAsync(path, video, directory, path.EndsWith("poster.jpg", StringComparison.OrdinalIgnoreCase)));
                        video.SavedFiles = JsonConvert.SerializeObject(resolved.Distinct(WorkFileInventory.PathComparer));
                        if (!string.IsNullOrWhiteSpace(video.DynamicVideos))
                        {
                            var clips = JsonConvert.DeserializeObject<List<DouyinMergeVideoDto>>(video.DynamicVideos) ?? new();
                            foreach (var clip in clips) clip.Path = await ResolveAsync(clip.Path, video);
                            video.DynamicVideos = JsonConvert.SerializeObject(clips);
                        }
                        WorkFileInventory.Refresh(video);
                        var after = Snapshot(video);
                        var missingPrimary = await CanRemoveMissingRecordAsync(video);
                        if (missingPrimary) await LogAsync(state, "plan_remove", video.Id, "主媒体缺失且未找到候选；确认后仅删除数据库作品记录，保留残余文件", before, null, video.VideoTitle);
                        else if (video.FileSizeStatus != "ok" && HasUsablePrimary(video))
                        {
                            CleanMissingReferences(video); after = Snapshot(video);
                            state.Unresolved++;
                            await LogAsync(state, "plan_cleanup", video.Id, "待确认：主媒体保留，清理不存在的封面、分片及文件清单引用并重算大小；缺失内容不会恢复", before, after, video.VideoTitle);
                        }
                        else if (video.FileSizeStatus != "ok" && !state.DeletionBlocked && state.Errors == 0
                            && !string.IsNullOrWhiteSpace(video.VideoSavePath) && !Directory.Exists(video.VideoSavePath)
                            && StorageDiagnosticsService.IsInsideRoots(Path.GetFullPath(video.VideoSavePath), state.Roots))
                        {
                            state.Unresolved++;
                            await LogAsync(state, "plan_drop", video.Id, "待确认：主媒体无法定位或存在歧义，删除此数据库作品记录；所有实际文件及候选副本均保留，不自动选择候选", before, null, video.VideoTitle);
                        }
                        else
                        {
                            if (before != after) await LogAsync(state, "plan_update", video.Id, "待确认：修正路径、文件清单及实际大小", before, after, video.VideoTitle);
                            if (video.FileSizeStatus != "ok") { state.Unresolved++; await LogAsync(state, "unresolved", video.Id, "扫描范围不完整或路径不可核对，请先恢复挂载及访问权限再扫描", before, after, video.VideoTitle); }
                        }
                        await CaptureReferencesAsync(video);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
                    { state.Errors++; state.DeletionBlocked = true; await LogAsync(state, "record_error", video.Id, ex.Message, title: video.VideoTitle); }
                    state.Processed++;
                }
                var result = await db.Ado.UseTranAsync(async () =>
                {
                    await FlushRecordBuffersAsync();
                    state.RepairCursor = videos[^1].Id; state.Percent = 40 + (int)(40 * state.Processed / Math.Max(1, state.Total));
                    await SaveAsync(state); // Same transaction as rows, references and logs: replay never skips an uncommitted batch.
                });
                if (!result.IsSuccess) throw result.ErrorException ?? new InvalidOperationException(result.ErrorMessage);
            }
            finally { logBuffer = null; referenceBuffer = null; }
        }
        while (true)
        {
            var cursor = state.ExportCursor;
            var exports = await db.Queryable<AudioExport>().WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
            if (exports.Count == 0) break;
            pathCache.Clear(); await PreloadPathsAsync(exports.Where(x => !string.IsNullOrWhiteSpace(x.OutputPath)).Select(x => x.OutputPath));
            referenceBuffer = new(); logBuffer = new(); var updates = new List<AudioExport>();
            try
            {
                foreach (var export in exports)
                {
                    token.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(export.OutputPath)) { if (export.Status == "completed") state.DeletionBlocked = true; continue; }
                    var before = export.OutputPath; var size = export.FileSize;
                    var file = await LookupPathAsync(before); if (file?.CanonicalPath != null) export.OutputPath = file.CanonicalPath;
                    if (File.Exists(export.OutputPath)) export.FileSize = new FileInfo(export.OutputPath).Length;
                    if (before != export.OutputPath || size != export.FileSize)
                    { await LogAsync(state, "plan_audio", export.Id, "待确认：修正音频导出引用与大小", JsonConvert.SerializeObject(new { OutputPath = before, FileSize = size }), JsonConvert.SerializeObject(new { export.OutputPath, export.FileSize })); }
                    await AddReferenceAsync("audio:" + export.Id, export.OutputPath);
                }
                var result = await db.Ado.UseTranAsync(async () =>
                {
                    await FlushRecordBuffersAsync(); state.ExportCursor = exports[^1].Id; await SaveAsync(state);
                });
                if (!result.IsSuccess) throw result.ErrorException ?? new InvalidOperationException(result.ErrorMessage);
            }
            finally { logBuffer = null; referenceBuffer = null; }
        }
    }
    private static bool AudioSidecar(string kind) => kind is ".mp3" or ".m4a" or ".wav" or ".aac" or ".flac";
    private async Task FlushRecordBuffersAsync()
    {
        foreach (var chunk in referenceBuffer.DistinctBy(x => x.Id).Chunk(500)) await db.Storageable(chunk.ToList()).ExecuteCommandAsync();
        foreach (var chunk in logBuffer.DistinctBy(x => x.Id).Chunk(100)) await db.Storageable(chunk.ToList()).ExecuteCommandAsync();
    }

    private readonly Dictionary<string, (long Bytes, long Ticks, string Digest)> keeperChecks = new(WorkFileInventory.PathComparer);
    private async Task<bool> KeeperMatchesAsync(string path, string expectedDigest, CancellationToken token)
    {
        var info = new FileInfo(path);
        if (keeperChecks.TryGetValue(path, out var cached) && cached.Bytes == info.Length && cached.Ticks == info.LastWriteTimeUtc.Ticks)
            return cached.Digest == expectedDigest;
        var bytes = info.Length; var ticks = info.LastWriteTimeUtc.Ticks;
        var digest = await DigestAsync(path, token); info.Refresh();
        if (!info.Exists || bytes != info.Length || ticks != info.LastWriteTimeUtc.Ticks) throw new IOException("保留文件在校验期间变化");
        if (keeperChecks.Count >= 128) keeperChecks.Clear();
        keeperChecks[path] = (bytes, ticks, digest); return digest == expectedDigest;
    }
    private async Task CommitDeletionAsync(StorageRepairFile file, StorageRepairProgress state)
    {
        var result = await db.Ado.UseTranAsync(async () =>
        {
            file.Deleted = true; file.DeletePending = false;
            await db.Updateable(file).UpdateColumns(x => new { x.Deleted, x.DeletePending }).ExecuteCommandAsync();
            await LogAsync(state, "deleted", file.Id, "完整 SHA-256 相同，引用已更新，重复文件已删除", file.Path, file.CanonicalPath);
            await db.Deleteable<StorageRepairLog>().Where(x => x.Id == Key(state.RunId + ":delete_pending:" + file.Id)).ExecuteCommandAsync();
            state.Deleted++; state.DuplicateBytes += file.Bytes; state.DeleteCursor = file.Id; state.DeleteProcessed++;
            state.Percent = 85 + (int)Math.Min(14, 14 * state.DeleteProcessed / Math.Max(1, state.DeleteTotal)); await SaveAsync(state);
        });
        if (!result.IsSuccess) throw result.ErrorException ?? new InvalidOperationException(result.ErrorMessage);
    }
    protected virtual IEnumerable<string> MountLines() => File.Exists("/proc/self/mountinfo") ? File.ReadAllLines("/proc/self/mountinfo") : Array.Empty<string>();
    public static bool IsReadOnlyMount(string path, IEnumerable<string> mountLines)
    {
        var full = Path.GetFullPath(path); int longest = -1; bool readOnly = false;
        foreach (var line in mountLines)
        {
            var parts = line.Split(' '); if (parts.Length < 6) continue;
            var root = Path.GetFullPath(Unescape(parts[4]));
            if (root.Length <= longest || !StorageDiagnosticsService.IsInsideRoots(full, new[] { root })) continue;
            longest = root.Length; readOnly = parts[5].Split(',').Contains("ro");
        }
        return readOnly;
    }
    private async Task ClearDeleteIntentAsync(StorageRepairFile file, StorageRepairProgress state)
    {
        if (!file.DeletePending) return;
        var result = await db.Ado.UseTranAsync(async () =>
        {
            file.DeletePending = false;
            await db.Updateable(file).UpdateColumns(x => x.DeletePending).ExecuteCommandAsync();
            await db.Deleteable<StorageRepairLog>().Where(x => x.Id == Key(state.RunId + ":delete_pending:" + file.Id)).ExecuteCommandAsync();
        });
        if (!result.IsSuccess) throw result.ErrorException ?? new InvalidOperationException(result.ErrorMessage);
    }
    private async Task DeleteLargeAsync(StorageRepairProgress state, CancellationToken token)
    {
        state.Phase = "delete"; state.Percent = Math.Max(state.Percent, 85); state.Message = "按断点复核并删除重复副本";
        state.DeleteTotal = state.DeleteProcessed + await db.Queryable<StorageRepairFile>().Where(x => x.Deduplicate && !x.Deleted)
            .WhereIF(state.DeleteCursor != "", x => SqlFunc.GreaterThan(x.Id, state.DeleteCursor)).CountAsync();
        await SaveAsync(state);
        if (state.DeletionBlocked) { await LogAsync(state, "retained", "run", "存在无法核对的记录，本轮保留重复文件"); return; }
        var mountLines = MountLines().ToArray();
        while (true)
        {
            var cursor = state.DeleteCursor;
            var files = await db.Queryable<StorageRepairFile>().Where(x => x.Deduplicate && !x.Deleted)
                .WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(50).ToListAsync();
            if (files.Count == 0) break;
            var ids = files.SelectMany(x => new[] { x.Id, Key("physical:" + PhysicalIdentity(x.Path, mountLines)) }).ToArray();
            var referenced = (await db.Queryable<StorageFileReference>().Where(x => ids.Contains(x.PathKey)).Select(x => x.PathKey).Distinct().ToListAsync()).ToHashSet();
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (referenced.Contains(file.Id) || referenced.Contains(Key("physical:" + PhysicalIdentity(file.Path, mountLines)))) await LogAsync(state, "retained", file.Id, "仍有数据库引用，保留文件", file.Path);
                    else
                    {
                        var keep = ValidateDeletePath(file.CanonicalPath, state.Roots);
                        if (file.DeletePending && !File.Exists(file.Path))
                        {
                            // Recovery of a crash between filesystem deletion and its database commit.
                            if (!StorageDiagnosticsService.IsInsideRoots(Path.GetFullPath(file.Path), state.Roots) || !await KeeperMatchesAsync(keep, file.Digest, token))
                                throw new IOException("未能核对中断前删除的保留副本");
                            await CommitDeletionAsync(file, state); continue;
                        }
                        var source = ValidateDeletePath(file.Path, state.Roots);
                        if (PhysicalIdentity(source, mountLines) == PhysicalIdentity(keep, mountLines))
                            await LogAsync(state, "alias", file.Id, "两个挂载路径指向同一底层文件，未删除", source, keep);
                        else if (IsReadOnlyMount(source, mountLines))
                        {
                            await ClearDeleteIntentAsync(file, state);
                            await LogAsync(state, "retained_readonly", file.Id, "历史目录是只读挂载，重复文件已保留；如需删除，请将该挂载改为可写并重建容器后重新修复", source, keep);
                        }
                        else
                        {
                            if (await DigestAsync(source, token) != file.Digest || !await KeeperMatchesAsync(keep, file.Digest, token)) throw new IOException("删除前校验发生变化，已保留文件");
                            // Persist the intent before touching the filesystem; restarting can safely finish the journal entry.
                            file.DeletePending = true;
                            await db.Updateable(file).UpdateColumns(x => x.DeletePending).ExecuteCommandAsync();
                            await LogAsync(state, "delete_pending", file.Id, "已确认重复，等待完成删除记录", source, keep);
                            File.Delete(source);
                            await CommitDeletionAsync(file, state); continue;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    if (File.Exists(file.Path)) await ClearDeleteIntentAsync(file, state);
                    state.Errors++; await LogAsync(state, "delete_error", file.Id, ex.Message, file.Path, file.CanonicalPath);
                }
                state.DeleteCursor = file.Id; state.DeleteProcessed++;
                state.Percent = 85 + (int)Math.Min(14, 14 * state.DeleteProcessed / Math.Max(1, state.DeleteTotal)); await PulseAsync(state);
            }
            await SaveAsync(state);
        }
    }
}
