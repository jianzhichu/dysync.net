using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using SqlSugar;
using System.Security.Cryptography;
using System.Text;

namespace dy.net.service;

/// <summary>Bounded batches and database aggregation keep million-file diagnostics out of process memory.</summary>
public class StorageDiagnosticsService
{
    private readonly ISqlSugarClient db;
    public StorageDiagnosticsService(ISqlSugarClient db) => this.db = db;
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static bool IsInsideRoots(string path, IEnumerable<string> roots)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return roots.Any(root => path.Equals(root, comparison) || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, comparison));
    }

    public Task CaptureAsync(DouyinVideo video, List<string> roots) => CaptureBatchAsync(new[] { video }, roots, CancellationToken.None);

    public async Task CaptureBatchAsync(IEnumerable<DouyinVideo> batch, List<string> roots, CancellationToken token)
    {
        var videos = batch.ToList();
        if (videos.Count == 0) return;
        var references = new List<StorageFileReference>();
        foreach (var video in videos)
        {
            token.ThrowIfCancellationRequested();
            references.AddRange(BuildReferences(video, roots));
        }
        var ids = videos.Select(x => x.Id).ToArray();
        var result = await db.Ado.UseTranAsync(async () =>
        {
            // Replaying a batch after a crash replaces its rows instead of inflating reference counts.
            await db.Deleteable<StorageFileReference>().Where(x => ids.Contains(x.VideoId)).ExecuteCommandAsync();
            if (references.Count > 0) await db.Insertable(references).ExecuteCommandAsync();
        });
        if (!result.IsSuccess) throw result.ErrorException ?? new InvalidOperationException(result.ErrorMessage);
    }

    private static List<StorageFileReference> BuildReferences(DouyinVideo video, List<string> roots)
    {
        var references = new List<StorageFileReference>();
        StorageFileReference Make(string path, string status, string role, string message = null)
        {
            var key = Hash(OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path);
            return new() { Id = Hash(video.Id + ":" + key), PathKey = key, VideoId = video.Id, Path = path,
                Status = status, Role = role, Message = message, OutsideRoots = !string.IsNullOrEmpty(path) && !IsInsideRoots(path, roots) };
        }
        try
        {
            var paths = WorkFileInventory.Discover(video);
            if (paths.Count == 0) references.Add(Make("", "unresolved", "unknown", "记录没有可恢复的文件路径"));
            foreach (var path in paths)
            {
                string role = WorkFileInventory.PathComparer.Equals(path, video.VideoCoverSavePath) ? "cover"
                    : !video.OnlyImgOrOnlyMp3 && WorkFileInventory.PathComparer.Equals(path, video.VideoSavePath) ? "primary"
                    : new[] { ".mp3", ".m4a", ".wav", ".aac", ".flac" }.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant()) ? "audio" : "source";
                var reference = Make(path, "present", role);
                try
                {
                    // GetAttributes distinguishes missing paths from access failures (File.Exists does not).
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.Directory) != 0) throw new IOException("文件路径实际指向目录");
                    reference.Bytes = new FileInfo(path).Length;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                { reference.Status = "missing"; reference.Message = "文件不存在"; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { reference.Status = "error"; reference.Message = ex.Message; }
                references.Add(reference);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or Newtonsoft.Json.JsonException)
        { references.Add(Make(video.VideoSavePath ?? "", "error", "unknown", ex.Message)); }

        return references;
    }

    private ISugarQueryable<StorageDiagnosticGroup> GroupedFiles() => db.Queryable<StorageFileReference>()
        .Where(x => x.Status == "present")
        .GroupBy(x => x.PathKey)
        .Select(x => new StorageDiagnosticGroup
        {
            PathKey = x.PathKey, Path = SqlFunc.AggregateMax(x.Path),
            Bytes = SqlFunc.AggregateMax(x.Bytes), References = SqlFunc.AggregateCount(x.Id),
            Outside = SqlFunc.AggregateMax(SqlFunc.IIF(x.OutsideRoots, 1, 0))
        }).MergeTable();

    public async Task SummarizeAsync(StorageProgress state)
    {
        state.ReferencedBytes = await db.Queryable<StorageFileReference>().Where(x => x.Status == "present").SumAsync(x => x.Bytes);
        state.UniqueFileBytes = await GroupedFiles().SumAsync(x => x.Bytes);
        state.DuplicateBytes = state.ReferencedBytes - state.UniqueFileBytes;
        state.DuplicatePaths = await GroupedFiles().Where(x => x.References > 1).CountAsync();
        state.OutsideRootBytes = await GroupedFiles().Where(x => x.Outside == 1).SumAsync(x => x.Bytes);
        state.OutsideRootFiles = await GroupedFiles().Where(x => x.Outside == 1).CountAsync();
        state.MissingFiles = await db.Queryable<StorageFileReference>().Where(x => x.Status == "missing").CountAsync();
        state.MissingPrimaryFiles = await db.Queryable<StorageFileReference>().Where(x => x.Status == "missing" && x.Role == "primary").CountAsync();
        state.MissingCovers = await db.Queryable<StorageFileReference>().Where(x => x.Status == "missing" && x.Role == "cover").CountAsync();
        state.UnresolvedWorks = await db.Queryable<StorageFileReference>().Where(x => x.Status == "unresolved").CountAsync();
        state.DiagnosticErrors = await db.Queryable<StorageFileReference>().Where(x => x.Status == "error").CountAsync();
        state.MissingWorks = await db.Queryable<StorageFileReference>().Where(x => x.Status == "missing" || x.Status == "unresolved")
            .Select(x => x.VideoId).Distinct().CountAsync();
        state.DiagnosticsReady = true;
    }

    public async Task<StorageDiagnosticPage> GetDetailsAsync(string kind, int pageIndex, int pageSize, string pathKey = null)
    {
        var state = await new StorageMaintenanceService(db).GetAsync();
        pageIndex = Math.Max(1, pageIndex);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var result = new StorageDiagnosticPage { PageIndex = pageIndex, PageSize = pageSize };
        if (!state.DiagnosticsReady) return result;
        if (kind == "duplicates")
        {
            var query = GroupedFiles().Where(x => x.References > 1);
            result.Total = await query.CountAsync();
            var groups = await query.OrderBy(x => x.PathKey).ToPageListAsync(pageIndex, pageSize);
            result.Items = groups.Select(x => new StorageDiagnosticItem { PathKey = x.PathKey, Path = x.Path, Bytes = x.Bytes,
                References = x.References, ExtraBytes = x.Bytes * (x.References - 1), Status = "present" }).ToList();
            return result;
        }
        var files = db.Queryable<StorageFileReference>();
        switch (kind)
        {
            case "missing": files = files.Where(x => x.Status == "missing" || x.Status == "unresolved" || x.Status == "error"); break;
            case "outside": files = files.Where(x => x.OutsideRoots && x.Status == "present"); break;
            case "references" when !string.IsNullOrWhiteSpace(pathKey): files = files.Where(x => x.PathKey == pathKey && x.Status == "present"); break;
            default: throw new ArgumentException("不支持的诊断明细类型");
        }
        result.Total = await files.CountAsync();
        result.Items = await files.OrderBy(x => x.VideoId).OrderBy(x => x.Id).Select(x => new StorageDiagnosticItem
        { VideoId = x.VideoId, PathKey = x.PathKey, Path = x.Path, Status = x.Status, Role = x.Role, Bytes = x.Bytes, Message = x.Message }).ToPageListAsync(pageIndex, pageSize);
        var ids = result.Items.Select(x => x.VideoId).Distinct().ToArray();
        if (ids.Length > 0)
        {
            var videos = await db.Queryable<DouyinVideo>().Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, x.VideoTitle, x.Author }).ToListAsync();
            var byId = videos.ToDictionary(x => x.Id);
            foreach (var item in result.Items)
                if (byId.TryGetValue(item.VideoId, out var video)) { item.Title = video.VideoTitle; item.Author = video.Author; }
        }
        return result;
    }
}
