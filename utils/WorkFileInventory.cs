using dy.net.model.entity;
using dy.net.model.dto;
using Newtonsoft.Json;
using System.Text.RegularExpressions;

namespace dy.net.utils;

/// <summary>Counts only files belonging to one work, never a whole shared directory.</summary>
public static class WorkFileInventory
{
    public static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static List<string> Discover(DouyinVideo video)
        => Discover(video, recoverLegacySidecars: true);

    internal static List<string> Discover(DouyinVideo video, bool recoverLegacySidecars)
    {
        var paths = new HashSet<string>(PathComparer);
        var workDirectories = new HashSet<string>(PathComparer);
        foreach (var file in new[] { video.VideoSavePath, video.VideoCoverSavePath }.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(file));
            if (!string.IsNullOrWhiteSpace(parent)) workDirectories.Add(Path.TrimEndingDirectorySeparator(parent));
        }
        void Add(string path, bool fromManifest = false)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var safe = UserPathGuard.ValidateFile(path, "作品文件", mustExist: false);
            // A file manifest is never a directory list. Recognize stale work-directory entries even after a move.
            if (fromManifest && (Directory.Exists(safe) || (!File.Exists(safe) && workDirectories.Contains(Path.TrimEndingDirectorySeparator(safe))))) return;
            paths.Add(safe);
        }
        if (!string.IsNullOrWhiteSpace(video.SavedFiles))
            foreach (var path in JsonConvert.DeserializeObject<List<string>>(video.SavedFiles) ?? new()) Add(path, fromManifest: true);
        if (!video.OnlyImgOrOnlyMp3) Add(video.VideoSavePath);
        // Shared posters in series/mixes belong to directory overhead, not every episode.
        if (video.ViedoType != VideoTypeEnum.dy_mix && video.ViedoType != VideoTypeEnum.dy_series)
            Add(video.VideoCoverSavePath);
        if (!string.IsNullOrWhiteSpace(video.DynamicVideos))
            foreach (var file in JsonConvert.DeserializeObject<List<dy.net.model.dto.DouyinMergeVideoDto>>(video.DynamicVideos) ?? new()) Add(file.Path);

        // Legacy records have no manifest. Recover only the exact numbered sidecar naming convention.
        var primary = video.VideoSavePath;
        if (!string.IsNullOrWhiteSpace(primary))
        {
            var directory = UserPathGuard.ValidateDirectory(Path.GetDirectoryName(primary), "作品目录", mustExist: false);
            var stem = Path.GetFileNameWithoutExtension(primary);
            if (stem.EndsWith("-poster", StringComparison.Ordinal)) stem = stem[..^7];
            if (recoverLegacySidecars && Directory.Exists(directory) && video.IsMergeVideo == 1 && string.IsNullOrWhiteSpace(video.SavedFiles))
            {
                var pattern = new Regex("^" + Regex.Escape(stem) + @"\d{3,}\.(jpg|jpeg|png|webp|mp3|m4a|aac|wav)$", RegexOptions.IgnoreCase);
                foreach (var path in Directory.EnumerateFiles(directory))
                    if (pattern.IsMatch(Path.GetFileName(path))) Add(path);
            }
        }
        return paths.ToList();
    }

    public static (long Bytes, int Missing) Measure(IEnumerable<string> paths)
    {
        long size = 0;
        int missing = 0;
        foreach (var path in paths.Distinct(PathComparer))
        {
            var file = new FileInfo(UserPathGuard.ValidateFile(path, "作品文件", mustExist: false));
            file.Refresh();
            if (!file.Exists) { missing++; continue; }
            size = checked(size + file.Length);
        }
        return (size, missing);
    }

    public static void Refresh(DouyinVideo video)
    {
        var paths = Discover(video);
        var result = Measure(paths);
        video.FileSize = result.Bytes;
        video.SavedFiles = JsonConvert.SerializeObject(paths);
        video.FileSizeStatus = result.Missing > 0 ? "missing" : paths.Count == 0 ? "unresolved" : "ok";
    }
}
