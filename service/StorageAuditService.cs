using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using Newtonsoft.Json;
using SqlSugar;

namespace dy.net.service;

public class StorageAuditService
{
    private readonly ISqlSugarClient db;
    private readonly StorageRepairService repair;
    private static readonly SemaphoreSlim AuditGate = new(1, 1);
    private static readonly HashSet<string> Media = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".mov", ".webm", ".m4v", ".mp3", ".m4a", ".wav", ".aac", ".flac", ".ogg", ".ts" };
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif" };
    public StorageAuditService(ISqlSugarClient db, StorageRepairService repair) { this.db = db; this.repair = repair; }

    public async Task<StorageAuditReport> AuditAsync(string root, int sampleLimit, CancellationToken token)
    {
        if (!await AuditGate.WaitAsync(0, token)) throw new InvalidOperationException("已有存储对账正在执行，请等待结束");
        var temporary = Path.Combine(Path.GetTempPath(), "dysync-audit-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            sampleLimit = Math.Clamp(sampleLimit, 0, 100);
            var mounts = File.Exists("/proc/self/mountinfo") ? File.ReadAllLines("/proc/self/mountinfo") : Array.Empty<string>();
            var allowed = await repair.RootsAsync();
            // Include app-data mounts as well: folder totals include DB, logs and spare music.
            foreach (var line in mounts)
            {
                var parts = line.Split(' '); if (parts.Length < 6) continue;
                var mount = System.Text.RegularExpressions.Regex.Replace(parts[4], @"\\([0-7]{3})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString());
                if (new[] { "/app/db", "/app/logs", "/app/mp3", "/app/mp3_0" }.Contains(mount) && Directory.Exists(mount)) allowed.Add(mount);
            }
            allowed = StorageMaintenanceService.CollapseRoots(allowed);
            var roots = allowed;
            if (!string.IsNullOrWhiteSpace(root))
            {
                root = UserPathGuard.ValidateDirectory(root, "对账目录", true);
                if (!StorageDiagnosticsService.IsInsideRoots(root, allowed)) throw new ArgumentException("对账目录必须位于应用已配置或已挂载的存储目录内；Docker 请填写容器内路径");
                roots = new() { root };
            }
            if (roots.Count == 0) throw new InvalidOperationException("没有可访问的存储目录");
            var report = new StorageAuditReport { Scope = root == null ? "all-visible-storage" : root,
                Roots = roots.Select(x => new StorageAuditRoot { Path = x }).ToList(), Notes = new()
                {
                    "只读取文件元数据，不读取媒体内容、不计算哈希、不修改业务数据、不删除文件；临时索引在请求结束后清理。",
                    "DatabaseWorkBytes 是全部数据库作品大小；WorkReferenceBytes 是本次扫描范围内按作品引用累计的实际大小。指定子目录时，两者范围可能不同。",
                    "目录文件按长度计数；同一底层文件的 Docker 挂载别名仅计一次，硬链接不同入口仍按路径计数，不代表物理分配空间。",
                    "DirectoryBytes = WorkUniqueBytes + NonWorkBytes；WorkReferenceBytes = WorkUniqueBytes + RepeatedWorkReferenceBytes。",
                    "未引用媒体仅表示未被当前数据库路径引用，也可能是旧路径、手动保存或其他应用的文件，不代表可删除。旧记录未记入清单的原图、音乐也会计入未引用或附属分类。",
                    "扫描包含 NFO、头像、隐藏文件及应用数据；不跟随符号链接。运行期间文件可能变化，Errors 非零时结果不完整。"
                } };
            using var index = new SqlSugarClient(new ConnectionConfig { DbType = DbType.Sqlite, ConnectionString = "DataSource=" + temporary + ";Pooling=False", IsAutoCloseConnection = true });
            index.CodeFirst.InitTables<AuditReference, AuditSeen>();
            string Identity(string path) => StorageRepairService.PhysicalIdentity(path, mounts);
            string Key(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path)));
            var pending = new Dictionary<string, AuditReference>();
            async Task FlushReferences()
            {
                if (pending.Count == 0) return;
                var ids = pending.Keys.ToArray();
                var existing = await index.Queryable<AuditReference>().Where(x => ids.Contains(x.Id)).ToListAsync();
                foreach (var row in existing)
                {
                    var next = pending[row.Id]; next.WorkReferences += row.WorkReferences; next.Auxiliary |= row.Auxiliary; next.InScope |= row.InScope;
                }
                await index.Storageable(pending.Values.ToList()).ExecuteCommandAsync(); pending.Clear();
            }
            async Task AddReference(string path, bool work)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                path = UserPathGuard.ValidateFile(path, "数据库文件路径", false);
                var inScope = StorageDiagnosticsService.IsInsideRoots(path, roots);
                if (work && !inScope) report.OutsideScopeWorkReferences++;
                var id = Key(Identity(path));
                if (!pending.TryGetValue(id, out var row)) pending[id] = row = new() { Id = id, Path = path };
                if (work) row.WorkReferences++; else row.Auxiliary = true;
                row.InScope |= inScope;
                if (pending.Count >= 500) await FlushReferences();
            }
            string cursor = "";
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var videos = await db.Queryable<DouyinVideo>().WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
                if (videos.Count == 0) break;
                foreach (var video in videos)
                {
                    report.DatabaseWorks++; report.DatabaseWorkBytes += video.FileSize;
                    try
                    {
                        foreach (var path in WorkFileInventory.Discover(video, recoverLegacySidecars: false)) await AddReference(path, true);
                        await AddReference(video.VideoCoverSavePath, false);
                        await AddReference(video.AuthorAvatar, false);
                    }
                    catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or JsonException) { Error(report, "作品 " + video.Id + ": " + ex.Message, sampleLimit); }
                }
                cursor = videos[^1].Id;
            }
            cursor = "";
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var exports = await db.Queryable<AudioExport>().WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
                if (exports.Count == 0) break;
                foreach (var audio in exports)
                    try { await AddReference(audio.OutputPath, false); }
                    catch (ArgumentException ex) { Error(report, "音频 " + audio.Id + ": " + ex.Message, sampleLimit); }
                cursor = exports[^1].Id;
            }
            await FlushReferences();
            var batch = new List<(string Id, string Path, long Bytes, StorageAuditRoot Root)>();
            var categories = new Dictionary<string, StorageAuditBucket>();
            async Task FlushFiles()
            {
                if (batch.Count == 0) return;
                var ids = batch.Select(x => x.Id).Distinct().ToArray();
                var seen = (await index.Queryable<AuditSeen>().Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync()).ToHashSet();
                var references = (await index.Queryable<AuditReference>().Where(x => ids.Contains(x.Id)).ToListAsync()).ToDictionary(x => x.Id);
                var added = new List<AuditSeen>(); var matched = new List<string>();
                foreach (var file in batch)
                {
                    if (!seen.Add(file.Id)) { report.SkippedMountAliases++; continue; }
                    added.Add(new() { Id = file.Id }); references.TryGetValue(file.Id, out var reference);
                    report.DirectoryFiles++; report.DirectoryBytes += file.Bytes; file.Root.Files++; file.Root.Bytes += file.Bytes;
                    if (reference?.WorkReferences > 0)
                    {
                        report.WorkUniqueBytes += file.Bytes; report.WorkReferenceBytes += checked(file.Bytes * reference.WorkReferences);
                        file.Root.WorkUniqueBytes += file.Bytes; file.Root.WorkReferenceBytes += checked(file.Bytes * reference.WorkReferences);
                        matched.Add(file.Id);
                    }
                    var category = reference?.WorkReferences > 0 ? "referenced_work" : Category(file.Path, reference?.Auxiliary == true);
                    if (!categories.TryGetValue(category, out var bucket)) categories[category] = bucket = new() { Category = category };
                    bucket.Files++; bucket.Bytes += file.Bytes;
                    var rootBucket = file.Root.Categories.FirstOrDefault(x => x.Category == category);
                    if (rootBucket == null) { rootBucket = new() { Category = category }; file.Root.Categories.Add(rootBucket); }
                    rootBucket.Files++; rootBucket.Bytes += file.Bytes;
                    if (sampleLimit > 0)
                    {
                        bucket.LargestFiles.Add(new() { Path = file.Path, Bytes = file.Bytes });
                        bucket.LargestFiles = bucket.LargestFiles.OrderByDescending(x => x.Bytes).ThenBy(x => x.Path, StringComparer.Ordinal).Take(sampleLimit).ToList();
                    }
                }
                if (added.Count > 0) await index.Insertable(added).ExecuteCommandAsync();
                if (matched.Count > 0) await index.Updateable<AuditReference>().SetColumns(x => x.Seen == true).Where(x => matched.Contains(x.Id)).ExecuteCommandAsync();
                batch.Clear();
            }
            foreach (var item in report.Roots)
            {
                foreach (var path in Enumerate(item.Path, report, sampleLimit, token))
                {
                    token.ThrowIfCancellationRequested();
                    try { batch.Add((Key(Identity(path)), path, new FileInfo(path).Length, item)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Error(report, path + ": " + ex.Message, sampleLimit); }
                    if (batch.Count >= 500) await FlushFiles();
                }
                await FlushFiles();
            }
            report.MissingWorkReferences = await index.Queryable<AuditReference>().Where(x => x.InScope && x.WorkReferences > 0 && !x.Seen).SumAsync(x => x.WorkReferences);
            report.MissingWorkSamples = sampleLimit == 0 ? new() : await index.Queryable<AuditReference>().Where(x => x.InScope && x.WorkReferences > 0 && !x.Seen).OrderBy(x => x.Id).Take(sampleLimit).Select(x => x.Path).ToListAsync();
            report.Categories = categories.Values.OrderByDescending(x => x.Bytes).ToList(); report.FinishedAtUtc = DateTime.UtcNow;
            return report;
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
                try { File.Delete(temporary + suffix); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            AuditGate.Release();
        }
    }

    private static string Category(string path, bool auxiliary)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var ext = Path.GetExtension(path); var name = Path.GetFileNameWithoutExtension(path);
        if (parts.Any(x => x is ".actors" or ".avatars" or "author")) return "actor_avatar";
        if (parts.Any(x => x is "mp3" or "mp3_0")) return "spare_music";
        if (parts.Any(x => x is "db" or "logs" or "mp3_0") || ext is ".db" or ".sqlite" or ".sqlite3" or ".log") return "application_data";
        if (ext.Equals(".nfo", StringComparison.OrdinalIgnoreCase)) return "nfo";
        if (Images.Contains(ext)) return name.Contains("poster", StringComparison.OrdinalIgnoreCase) || name.Contains("fanart", StringComparison.OrdinalIgnoreCase) ? "cover_image" : "other_image";
        if (auxiliary) return "other_database_reference";
        if (Media.Contains(ext)) return "unreferenced_media";
        return "other_file";
    }
    private static void Error(StorageAuditReport report, string message, int limit)
    { report.Errors++; if (report.ErrorSamples.Count < limit) report.ErrorSamples.Add(message); }
    private static IEnumerable<string> Enumerate(string root, StorageAuditReport report, int limit, CancellationToken token)
    {
        var stack = new Stack<IEnumerator<string>>();
        try
        {
            FileAttributes rootAttributes;
            try { rootAttributes = File.GetAttributes(root); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error(report, root + ": " + ex.Message, limit); yield break; }
            if ((rootAttributes & FileAttributes.ReparsePoint) != 0) { report.SkippedSymlinks++; yield break; }
            stack.Push(Directory.EnumerateFileSystemEntries(root).GetEnumerator());
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested(); string path = null;
                try
                {
                    if (!stack.Peek().MoveNext()) { stack.Pop().Dispose(); continue; }
                    path = stack.Peek().Current;
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) { report.SkippedSymlinks++; continue; }
                    if ((attributes & FileAttributes.Directory) != 0) { stack.Push(Directory.EnumerateFileSystemEntries(path).GetEnumerator()); continue; }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Error(report, (path ?? root) + ": " + ex.Message, limit); if (path == null) stack.Pop().Dispose(); continue; }
                yield return path;
            }
        }
        finally { while (stack.Count > 0) stack.Pop().Dispose(); }
    }
    [SugarTable("audit_reference")]
    private class AuditReference
    {
        [SugarColumn(IsPrimaryKey = true, Length = 64)] public string Id { get; set; }
        [SugarColumn(ColumnDataType = "TEXT")] public string Path { get; set; }
        public long WorkReferences { get; set; }
        public bool Auxiliary { get; set; }
        public bool InScope { get; set; }
        public bool Seen { get; set; }
    }
    [SugarTable("audit_seen")]
    private class AuditSeen
    {
        [SugarColumn(IsPrimaryKey = true, Length = 64)] public string Id { get; set; }
    }
}
