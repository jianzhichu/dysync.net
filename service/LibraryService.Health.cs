using ClockSnowFlake;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;
using dy.net.utils;
using Newtonsoft.Json;
using SqlSugar;

namespace dy.net.service
{
    /// <summary>
    /// 视频体检、数据库自动备份与关注同步后的作者改名策略。
    /// </summary>
    public partial class LibraryService
    {
        #region 数据库自动备份

        private async Task TryBackupDatabaseAsync(string reason)
        {
            try
            {
                var config = db.CurrentConnectionConfig;
                if (config == null || config.DbType != DbType.Sqlite)
                {
                    return;
                }

                var dbPath = ParseSqlitePath(config.ConnectionString);
                if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
                {
                    return;
                }

                var fullDbPath = Path.GetFullPath(dbPath);
                var backupDir = Path.Combine(Path.GetDirectoryName(fullDbPath) ?? ".", "backup");
                Directory.CreateDirectory(backupDir);
                var target = Path.Combine(backupDir, $"dy_{DateTime.Now:yyyyMMdd_HHmmss_fff}.sqlite");
                try
                {
                    await db.Ado.ExecuteCommandAsync("VACUUM INTO '" + target.Replace("'", "''") + "'");
                }
                catch
                {
                    try
                    {
                        await db.Ado.ExecuteCommandAsync("PRAGMA wal_checkpoint(FULL)");
                    }
                    catch
                    {
                        // 非 WAL 模式忽略
                    }

                    File.Copy(fullDbPath, target, true);
                }

                foreach (var old in Directory.EnumerateFiles(backupDir, "dy_*.sqlite")
                    .OrderByDescending(x => x,StringComparer.Ordinal)
                    .Skip(3)
                    .ToList())
                {
                    try
                    {
                        File.Delete(old);
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Debug(ex, "[库管理] 清理旧数据库备份失败：{Path}", old);
                    }
                }

                Serilog.Log.Information("[库管理] 已自动备份数据库：{Path}（{Reason}）", target, reason);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[库管理] 自动备份数据库失败（{Reason}），本次操作继续", reason);
            }
        }

        private static string ParseSqlitePath(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                return null;
            }

            foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length != 2)
                {
                    continue;
                }

                var key = kv[0].Trim().ToLowerInvariant();
                if (key == "data source" || key == "datasource" || key == "filename")
                {
                    return kv[1].Trim();
                }
            }

            return null;
        }

        #endregion

        #region 视频体检

        public async Task<string> HealthCheckAsync(Action<int, int, string> progress, LibraryTaskControl control = null)
        {
            progress?.Invoke(10, 0, "读取视频记录");
            var videos = await db.Queryable<DouyinVideo>().ToListAsync();
            var report = new LibraryHealthReportDto
            {
                CheckedAt = DateTime.Now,
                VideoCount = videos.Count,
                AuthorCount = videos.Where(x => !string.IsNullOrWhiteSpace(x.AuthorId)).Select(x => x.AuthorId).Distinct().Count(),
                TotalSize = videos.Sum(x => x.FileSize),
                FfmpegAvailable = VideoPerceptual.IsAvailable()
            };

            var setting = await GetSettingEntityAsync();
            var roots = await GetRootsAsync();
            var rootPaths = roots.Select(x => x.Root).Distinct(PathComparer).ToList();
            progress?.Invoke(10, 2, "检查文件与目录");
            if (control != null)
            {
                await control.CheckpointAsync();
            }

            var fullPaths = videos.ToDictionary(x => x.Id, x => SafeFullPath(x.VideoSavePath));
            var folderByVideo = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var video in videos)
            {
                fullPaths.TryGetValue(video.Id, out var full);
                if (!string.IsNullOrWhiteSpace(full))
                {
                    folderByVideo[video.Id] = Path.GetDirectoryName(full);
                }
            }

            var missing = videos.Where(x => string.IsNullOrWhiteSpace(x.VideoSavePath) || fullPaths[x.Id] == null || !File.Exists(fullPaths[x.Id])).ToList();
            AddHealthItem(report, "missing_files", "integrity", "文件缺失", missing.Count > 0 ? "danger" : "ok", missing.Count,
                missing.Count > 0 ? $"有 {missing.Count} 条记录在磁盘上找不到视频文件" : "所有记录的视频文件都存在",
                missing.Count > 0 ? "videos-missing" : null,
                missing.OrderByDescending(x => x.CreateTime).Take(5).Select(x => x.VideoTitle ?? x.AwemeId).ToList());

            var zeroByte = videos.Where(x => fullPaths[x.Id] != null && File.Exists(fullPaths[x.Id]) && new FileInfo(fullPaths[x.Id]).Length == 0)
                .Select(x => x.VideoTitle ?? x.AwemeId).ToList();
            AddHealthItem(report, "zero_byte", "integrity", "0 字节视频", zeroByte.Count > 0 ? "warn" : "ok", zeroByte.Count,
                zeroByte.Count > 0 ? "文件大小为 0，通常是下载中断遗留" : "没有 0 字节视频文件", zeroByte.Count > 0 ? "videos-missing" : null, zeroByte.Take(5).ToList());

            if (control != null)
            {
                await control.CheckpointAsync();
            }

            var sharedFolders = folderByVideo.Where(x => !string.IsNullOrWhiteSpace(x.Value))
                .GroupBy(x => x.Value, PathComparer).Where(g => g.Count() > 1).ToList();
            AddHealthItem(report, "shared_folder", "integrity", "同目录多条记录", sharedFolders.Count > 0 ? "warn" : "ok", sharedFolders.Count,
                sharedFolders.Count > 0 ? $"{sharedFolders.Count} 个目录被多个作品记录共用，清理时会自动跳过" : "没有多个作品共用同一目录",
                sharedFolders.Count > 0 ? "recycle" : null, sharedFolders.Take(5).Select(g => g.Key).ToList());

            var notUnderRoot = videos.Where(x => !string.IsNullOrWhiteSpace(x.VideoSavePath) && fullPaths[x.Id] != null
                    && !rootPaths.Any(r => IsUnder(fullPaths[x.Id], r)))
                .ToList();
            AddHealthItem(report, "not_under_root", "integrity", "不在已配置保存根内", notUnderRoot.Count > 0 ? "warn" : "ok", notUnderRoot.Count,
                notUnderRoot.Count > 0 ? $"{notUnderRoot.Count} 条记录的路径不在当前保存根下（常见于改过统一根或账号目录）" : "所有记录都在已配置的保存根内",
                notUnderRoot.Count > 0 ? "settings" : null,
                notUnderRoot.Take(5).Select(x => x.VideoSavePath).ToList());

            var numericFolders = videos.Where(x => folderByVideo.TryGetValue(x.Id, out var folder) && !string.IsNullOrWhiteSpace(folder)
                    && Path.GetFileName(folder).All(char.IsDigit))
                .ToList();
            AddHealthItem(report, "numeric_folder", "naming", "纯数字作品目录", numericFolders.Count > 0 ? "warn" : "ok", numericFolders.Count,
                numericFolders.Count > 0 ? $"{numericFolders.Count} 条记录的作品目录名只有作品 ID，看不出作者与标题，可用“整理迁移”按文件夹模板改名" : "没有纯数字作品目录",
                numericFolders.Count > 0 ? "organize-folder" : null,
                numericFolders.Take(5).Select(x => x.VideoTitle ?? x.AwemeId).ToList());

            var coverMissing = videos.Count(x => !string.IsNullOrWhiteSpace(x.VideoCoverSavePath)
                && !File.Exists(x.VideoCoverSavePath));
            AddHealthItem(report, "cover_missing", "integrity", "封面文件缺失", coverMissing > 0 ? "warn" : "ok", coverMissing,
                coverMissing > 0 ? $"{coverMissing} 条记录的封面文件找不到（可能被清理或移动）" : "已登记封面文件均存在", coverMissing > 0 ? "videos-missing" : null);

            if (control != null)
            {
                await control.CheckpointAsync();
            }

            progress?.Invoke(10, 5, "扫描孤儿目录");
            var videoFolderSet = new HashSet<string>(folderByVideo.Values.Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => TrimSeparators(SafeFullPath(x) ?? x)), PathComparer);
            var orphans = ScanOrphanFolders(rootPaths, videoFolderSet, control);
            AddHealthItem(report, "orphan_folders", "integrity", "孤儿目录（磁盘有文件、库中无记录）", orphans.Count > 0 ? "warn" : "ok", orphans.Count,
                orphans.Count > 0 ? $"发现 {orphans.Count} 个含视频文件但数据库里没有记录的目录" : "没有发现孤儿视频目录",
                orphans.Count > 0 ? "videos-missing" : null, orphans.Take(5).ToList());

            var duplicateAweme = videos.Where(x => !string.IsNullOrWhiteSpace(x.AwemeId)).GroupBy(x => x.AwemeId).Where(g => g.Count() > 1).ToList();
            var duplicateRecords = duplicateAweme.Sum(g => g.Count() - 1);
            AddHealthItem(report, "duplicate_aweme", "duplicate", "同一作品 ID 多条记录", duplicateRecords > 0 ? "warn" : "ok", duplicateRecords,
                duplicateRecords > 0 ? $"{duplicateAweme.Count} 组作品 ID 存在多条记录，可在“清理删除 > 重复清理”处理" : "没有同一作品 ID 的重复记录",
                duplicateRecords > 0 ? "clean-duplicates" : null,
                duplicateAweme.Take(5).Select(g => g.Select(x => x.VideoTitle ?? x.AwemeId).FirstOrDefault()).ToList());
            AddHealthItem(report, "perceptual_hint", "duplicate", "文件内容与画面相似重复", "info", 0,
                report.FfmpegAvailable
                    ? "可在“清理删除 > 重复清理”勾选包含画面相似判定（可选、较慢，首次会建立画面特征缓存）"
                    : "未检测到 ffmpeg/ffprobe，画面相似判定不可用，可在清理删除页按作品 ID 与文件哈希两层扫描",
                "clean-duplicates");

            progress?.Invoke(10, 7, "检查作者改名与存储根");
            var renames = await GetAuthorRenamesAsync();
            AddHealthItem(report, "author_renames", "naming", "作者改名待确认", renames.Count > 0 ? "warn" : "ok", renames.Count,
                renames.Count > 0 ? $"{renames.Count} 位作者在库里出现过多个昵称，可到“整理迁移 > 作者改名”统一" : "没有待确认的作者改名",
                renames.Count > 0 ? "organize-author" : null,
                renames.Take(5).Select(x => x.CurrentName + "（曾用：" + string.Join("、", x.PreviousNames) + "）").ToList());

            var followMismatch = await CountFollowNameMismatchAsync(videos);
            AddHealthItem(report, "follow_name_mismatch", "naming", "抖音昵称与库内作者名不一致", followMismatch > 0 ? "warn" : "ok", followMismatch,
                followMismatch > 0 ? $"{followMismatch} 位作者在抖音改了昵称，库内仍显示旧名" : "关注列表昵称与库内作者名一致",
                followMismatch > 0 ? "organize-author" : null);

            var badRoots = new List<string>();
            foreach (var root in rootPaths)
            {
                var exists = Directory.Exists(root);
                var writable = exists && LibraryFileOps.ValidateWritable(root, out _);
                if (!exists || !writable)
                {
                    badRoots.Add(root + (exists ? "（不可写）" : "（不存在）"));
                }
            }

            AddHealthItem(report, "storage_roots", "storage", "保存根目录状态", badRoots.Count > 0 ? "danger" : "ok", badRoots.Count,
                badRoots.Count > 0 ? $"有 {badRoots.Count} 个保存根不可用，请检查容器挂载映射" : $"共 {rootPaths.Count} 个保存根，均存在且可写",
                badRoots.Count > 0 ? "settings" : null, badRoots.Take(5).ToList());

            if (setting.UnifiedRootEnabled)
            {
                var ok = LibraryFileOps.ValidateWritable(setting.UnifiedRootPath, out var rootMessage);
                AddHealthItem(report, "unified_root", "storage", "统一下载根", ok ? "ok" : "danger", ok ? 0 : 1,
                    ok ? $"已启用统一下载根 {setting.UnifiedRootPath}，目录可写" : $"统一下载根 {setting.UnifiedRootPath} 不可用：{rootMessage}",
                    ok ? null : "settings");
            }
            else
            {
                AddHealthItem(report, "unified_root", "storage", "统一下载根", "info", 0,
                    "未启用统一下载根，收藏、喜欢、关注按抖音授权页各自的目录存放", "settings");
            }

            if (control != null)
            {
                await control.CheckpointAsync();
            }

            progress?.Invoke(10, 9, "检查回收站与运行环境");
            var pendingRecycle = await db.Queryable<LibraryRecycle>().Where(x => !x.Restored).CountAsync();
            AddHealthItem(report, "recycle_pending", "recycle", "回收站待处理条目", pendingRecycle > 0 ? "info" : "ok", pendingRecycle,
                pendingRecycle > 0 ? $"回收站还有 {pendingRecycle} 条未恢复条目，可恢复或确认不再需要后手工清理回收目录" : "回收站没有未恢复条目",
                pendingRecycle > 0 ? "recycle" : null);

            var cutoff = DateTime.Now.AddHours(-12);
            var runningTaskCount = await db.Queryable<LibraryTask>()
                .Where(x => x.Status == "running" && x.CreatedAt < cutoff)
                .CountAsync();
            AddHealthItem(report, "stale_tasks", "runtime", "残留运行中任务", runningTaskCount > 0 ? "warn" : "ok", runningTaskCount,
                runningTaskCount > 0 ? $"有 {runningTaskCount} 个任务长时间停在运行中，可能因服务重启而中断，可在后台任务页查看" : "没有残留的运行中任务",
                runningTaskCount > 0 ? "tasks" : null);

            var prune = await CheckDatabaseAsync(report);
            AddHealthItem(report, "database", "runtime", "数据库完整性", prune ? "ok" : "danger", prune ? 0 : 1,
                prune ? "SQLite 快速检查通过" : "SQLite 快速检查返回异常，请先备份数据库并检查磁盘", prune ? null : "settings");

            AddHealthItem(report, "ffmpeg", "runtime", "ffmpeg/ffprobe 可用性", report.FfmpegAvailable ? "ok" : "info", report.FfmpegAvailable ? 0 : 1,
                report.FfmpegAvailable ? "画面相似判定所需的 ffmpeg/ffprobe 可用" : "未检测到 ffmpeg/ffprobe，不影响下载、整理与清理");

            report.DangerCount = report.Items.Count(x => x.Severity == "danger" && x.Count > 0 || (x.Severity == "danger" && x.Key == "database"));
            report.WarningCount = report.Items.Count(x => x.Severity == "warn" && x.Count > 0);
            report.Items = report.Items
                .OrderBy(x => x.Severity == "danger" ? 0 : x.Severity == "warn" ? 1 : x.Severity == "info" ? 2 : 3)
                .ToList();
            progress?.Invoke(10, 10, "体检完成");
            return JsonConvert.SerializeObject(report);
        }

        private static void AddHealthItem(
            LibraryHealthReportDto report,
            string key,
            string category,
            string title,
            string severity,
            int count,
            string message,
            string fixTab = null,
            List<string> samples = null)
        {
            report.Items.Add(new LibraryHealthItemDto
            {
                Key = key,
                Category = category,
                Title = title,
                Severity = severity,
                Count = count,
                Message = message,
                FixTab = fixTab,
                Samples = samples ?? new List<string>()
            });
        }

        private static List<string> ScanOrphanFolders(List<string> roots, HashSet<string> videoFolders, LibraryTaskControl control)
        {
            var result = new List<string>();
            var visited = new HashSet<string>(PathComparer);
            var inspected = 0;
            foreach (var root in roots)
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                var stack = new Stack<(string Path, int Depth)>();
                stack.Push((root, 0));
                while (stack.Count > 0 && inspected < 20000)
                {
                    if (control?.IsStopRequested == true)
                    {
                        break;
                    }

                    var (dir, depth) = stack.Pop();
                    var normalized = TrimSeparators(SafeFullPath(dir) ?? dir);
                    if (!visited.Add(normalized))
                    {
                        continue;
                    }

                    inspected++;
                    try
                    {
                        if (depth > 0 && !Path.GetFileName(normalized).StartsWith(".", StringComparison.Ordinal))
                        {
                            var hasVideo = Directory.EnumerateFiles(normalized, "*.mp4", SearchOption.TopDirectoryOnly).Any();
                            if (hasVideo && !videoFolders.Contains(normalized))
                            {
                                result.Add(normalized);
                                continue;
                            }
                        }

                        if (depth < 3)
                        {
                            foreach (var child in Directory.EnumerateDirectories(normalized))
                            {
                                var name = Path.GetFileName(child);
                                if (name.StartsWith(".", StringComparison.Ordinal))
                                {
                                    continue;
                                }

                                stack.Push((child, depth + 1));
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Debug(ex, "[库管理] 体检扫描目录失败：{Path}", normalized);
                    }
                }
            }

            return result;
        }

        private async Task<bool> CheckDatabaseAsync(LibraryHealthReportDto report)
        {
            try
            {
                var config = db.CurrentConnectionConfig;
                if (config != null && config.DbType == DbType.Sqlite)
                {
                    var dbPath = ParseSqlitePath(config.ConnectionString);
                    if (!string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath))
                    {
                        var info = new FileInfo(dbPath);
                        report.DatabaseBytes = info.Length;
                        try
                        {
                            var drive = new DriveInfo(Path.GetPathRoot(info.FullName) ?? "/");
                            report.DatabaseFreeBytes = drive.AvailableFreeSpace;
                        }
                        catch
                        {
                            report.DatabaseFreeBytes = 0;
                        }
                    }
                }

                var check = await db.Ado.SqlQuerySingleAsync<string>("PRAGMA quick_check");
                return string.IsNullOrWhiteSpace(check) || string.Equals(check.Trim(), "ok", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[库管理] 数据库快速检查失败");
                return false;
            }
        }

        private async Task<int> CountFollowNameMismatchAsync(List<DouyinVideo> videos)
        {
            var latestAuthorByAuthorId = videos
                .Where(x => !string.IsNullOrWhiteSpace(x.AuthorId) && !string.IsNullOrWhiteSpace(x.Author))
                .GroupBy(x => x.AuthorId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.SyncTime).First().Author);
            if (latestAuthorByAuthorId.Count == 0)
            {
                return 0;
            }

            var follows = await db.Queryable<DouyinFollowed>()
                .Select(x => new DouyinFollowed { UperId = x.UperId, UperName = x.UperName })
                .ToListAsync();
            return follows
                .Where(x => !string.IsNullOrWhiteSpace(x.UperId) && !string.IsNullOrWhiteSpace(x.UperName))
                .Where(x => latestAuthorByAuthorId.TryGetValue(x.UperId, out var author) && !string.Equals(author, x.UperName, StringComparison.Ordinal))
                .Select(x => x.UperId).Distinct().Count();
        }

        #endregion

        #region 关注同步后的作者改名策略

        /// <summary>
        /// 关注列表同步完成后按设置处理作者改名：仅提醒（默认，不动任何数据）、自动统一库内作者名、自动改名并整理磁盘。
        /// </summary>
        public async Task<int> HandleFollowSyncAuthorPolicyAsync(List<FollowingsItem> items)
        {
            if (items == null || items.Count == 0)
            {
                return 0;
            }

            var setting = await GetSettingEntityAsync();
            if (setting.AuthorRenamePolicy == LibraryStorage.DefaultAuthorRenamePolicy)
            {
                return 0;
            }

            var changed = 0;
            var pairs = items
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.UperId) && !string.IsNullOrWhiteSpace(x.NickName))
                .GroupBy(x => x.UperId, StringComparer.Ordinal)
                .Select(g => g.Last())
                .ToList();
            foreach (var pair in pairs)
            {
                try
                {
                    var rows = await db.Queryable<DouyinVideo>()
                        .Where(x => x.AuthorId == pair.UperId)
                        .Select(x => new DouyinVideo { Id = x.Id, Author = x.Author })
                        .ToListAsync();
                    if (rows.Count == 0 || rows.All(x => string.Equals(x.Author, pair.NickName, StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    if (setting.AuthorRenamePolicy == "auto_name")
                    {
                        var videos = await db.Queryable<DouyinVideo>().Where(x => x.AuthorId == pair.UperId).ToListAsync();
                        foreach (var video in videos)
                        {
                            video.Author = pair.NickName;
                            await db.Updateable(video).ExecuteCommandAsync();
                        }

                        changed++;
                        Serilog.Log.Information("[库管理] 按设置自动统一作者名：{AuthorId} -> {Name}（仅数据库）", pair.UperId, pair.NickName);
                    }
                    else if (setting.AuthorRenamePolicy == "auto_organize")
                    {
                        await ApplyAuthorRenameAsync(new LibraryAuthorApplyRequest
                        {
                            AuthorId = pair.UperId,
                            NewName = pair.NickName
                        });
                        changed++;
                        Serilog.Log.Information("[库管理] 按设置自动改名并整理目录：{AuthorId} -> {Name}", pair.UperId, pair.NickName);
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "[库管理] 自动处理作者改名失败：{AuthorId} -> {Name}", pair.UperId, pair.NickName);
                }
            }

            return changed;
        }

        #endregion
    }
}
