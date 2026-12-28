using System.Security.Cryptography;
using ClockSnowFlake;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using Newtonsoft.Json;
using SqlSugar;

namespace dy.net.service
{
    /// <summary>
    /// 视频库管理：库体检、作者改名、存储结构整理（按作者 / 按年月 / 平铺）、重复识别与清理。
    /// 写操作统一走 VideoMutationLock，先出清单再执行，执行结果写 dy_library_operation 供回滚。
    /// </summary>
    public class LibraryService
    {
        private static readonly string[] RelocatableTypes = { "dy_collects", "dy_favorite", "dy_follows" };

        private static readonly StringComparison PathComparison =
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private static readonly StringComparer PathComparer =
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        private readonly ISqlSugarClient db;
        private readonly DouyinCookieService cookieService;

        public LibraryService(ISqlSugarClient db, DouyinCookieService cookieService)
        {
            this.db = db;
            this.cookieService = cookieService;
        }

        private sealed class RootInfo
        {
            public string Root { get; set; }

            public VideoTypeEnum Type { get; set; }

            public string CookieId { get; set; }
        }

        #region 概览与作者改名

        public async Task<LibraryOverviewDto> GetOverviewAsync()
        {
            var videos = await db.Queryable<DouyinVideo>().ToListAsync();
            var renames = await GetAuthorRenamesAsync();
            return new LibraryOverviewDto
            {
                VideoCount = videos.Count,
                AuthorCount = videos.Where(x => !string.IsNullOrWhiteSpace(x.AuthorId)).Select(x => x.AuthorId).Distinct().Count(),
                MissingCount = videos.Count(x => string.IsNullOrWhiteSpace(x.VideoSavePath) || !File.Exists(x.VideoSavePath)),
                TotalSize = videos.Sum(x => x.FileSize),
                RenameCandidateCount = renames.Count
            };
        }

        /// <summary>
        /// 同一个作者 ID 在库里出现过多个昵称时，按最近同步时间取最新的作为当前名，其余作为曾用名。
        /// 作者归属只认 AuthorId（抖音 uid），名字只是显示。
        /// </summary>
        public async Task<List<LibraryAuthorRenameDto>> GetAuthorRenamesAsync()
        {
            var rows = await db.Queryable<DouyinVideo>()
                .Where(x => x.AuthorId != null && x.AuthorId != "")
                .Select(x => new DouyinVideo { AuthorId = x.AuthorId, Author = x.Author, SyncTime = x.SyncTime })
                .ToListAsync();

            var result = new List<LibraryAuthorRenameDto>();
            foreach (var group in rows.GroupBy(x => x.AuthorId))
            {
                var names = group
                    .Where(x => !string.IsNullOrWhiteSpace(x.Author))
                    .GroupBy(x => x.Author)
                    .Select(g => new { Name = g.Key, Last = g.Max(x => x.SyncTime) })
                    .OrderByDescending(x => x.Last)
                    .ToList();
                if (names.Count < 2)
                {
                    continue;
                }

                result.Add(new LibraryAuthorRenameDto
                {
                    AuthorId = group.Key,
                    CurrentName = names[0].Name,
                    PreviousNames = names.Skip(1).Select(x => x.Name).ToList(),
                    VideoCount = group.Count(),
                    LastSyncTime = group.Max(x => x.SyncTime)
                });
            }

            return result.OrderByDescending(x => x.LastSyncTime).ToList();
        }

        public async Task<LibraryAuthorApplyResult> ApplyAuthorRenameAsync(LibraryAuthorApplyRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.AuthorId) || string.IsNullOrWhiteSpace(request.NewName))
            {
                throw new ArgumentException("作者 ID 与新作者名都不能为空");
            }

            return await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                var batchId = IdGener.GetLong().ToString();
                var result = new LibraryAuthorApplyResult { AuthorId = request.AuthorId, NewName = request.NewName.Trim(), BatchId = batchId };
                var videos = await db.Queryable<DouyinVideo>().Where(x => x.AuthorId == request.AuthorId).ToListAsync();
                if (videos.Count == 0)
                {
                    return result;
                }

                var oldName = videos
                    .OrderByDescending(x => x.SyncTime)
                    .Select(x => x.Author)
                    .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? string.Empty;

                foreach (var video in videos)
                {
                    video.Author = result.NewName;
                    if (await db.Updateable(video).ExecuteCommandAsync() > 0)
                    {
                        result.UpdatedVideos++;
                    }
                }

                var follows = await db.Queryable<DouyinFollowed>().Where(x => x.UperId == request.AuthorId).ToListAsync();
                foreach (var follow in follows)
                {
                    follow.UperName = result.NewName;
                    if (await db.Updateable(follow).ExecuteCommandAsync() > 0)
                    {
                        result.UpdatedFollows++;
                    }
                }

                var allowedGroups = new Dictionary<string, List<string>>
                {
                    [request.AuthorId] = new List<string> { oldName, result.NewName }
                };
                var plan = await BuildPlanCoreAsync(new LibraryPlanRequest
                {
                    Mode = "author",
                    AuthorId = request.AuthorId,
                    Types = RelocatableTypes.ToList()
                }, allowedGroups);

                var byId = videos.ToDictionary(x => x.Id);
                foreach (var item in plan.Items.Where(x => x.Status == "ready"))
                {
                    if (!byId.TryGetValue(item.VideoId, out var video))
                    {
                        continue;
                    }

                    var outcome = await RelocateVideoAsync(video, item, batchId, "relocate");
                    result.Items.Add(outcome);
                    if (outcome.Success)
                    {
                        result.MovedFolders++;
                    }
                }

                return result;
            });
        }

        #endregion

        #region 存储结构整理与批量改名

        public async Task<LibraryPlanResponse> BuildPlanAsync(LibraryPlanRequest request)
        {
            var normalized = NormalizePlanRequest(request);
            return await BuildPlanCoreAsync(normalized, null);
        }

        public async Task<LibraryApplyResult> ApplyPlanAsync(LibraryPlanRequest request)
        {
            var normalized = NormalizePlanRequest(request);
            return await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                var batchId = IdGener.GetLong().ToString();
                var plan = await BuildPlanCoreAsync(normalized, null);
                var result = new LibraryApplyResult { BatchId = batchId };
                var byId = (await db.Queryable<DouyinVideo>().ToListAsync()).ToDictionary(x => x.Id);

                foreach (var item in plan.Items.Where(x => x.Status == "ready"))
                {
                    if (!byId.TryGetValue(item.VideoId, out var video))
                    {
                        continue;
                    }

                    var outcome = await RelocateVideoAsync(video, item, batchId, "relocate");
                    result.Items.Add(outcome);
                    if (outcome.Success)
                    {
                        result.Succeeded++;
                    }
                    else
                    {
                        result.Failed++;
                    }
                }

                return result;
            });
        }

        /// <summary>
        /// 按批次号回滚已经执行的结构整理：目录搬回、文件改回、数据库路径改回。
        /// </summary>
        public async Task<LibraryApplyResult> RollbackAsync(string batchId)
        {
            if (string.IsNullOrWhiteSpace(batchId))
            {
                throw new ArgumentException("缺少批次号");
            }

            return await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                var newBatchId = IdGener.GetLong().ToString();
                var result = new LibraryApplyResult { BatchId = newBatchId };
                var operations = await db.Queryable<LibraryOperation>()
                    .Where(x => x.BatchId == batchId && x.Action == "relocate" && x.Status == "ok")
                    .OrderBy(x => x.CreatedAt, OrderByType.Desc)
                    .ToListAsync();
                var byId = (await db.Queryable<DouyinVideo>().ToListAsync()).ToDictionary(x => x.Id);

                foreach (var operation in operations)
                {
                    if (string.IsNullOrWhiteSpace(operation.VideoId) || !byId.TryGetValue(operation.VideoId, out var video))
                    {
                        continue;
                    }

                    var item = new LibraryApplyItemResult { VideoId = video.Id, Title = video.VideoTitle };
                    try
                    {
                        var oldFolder = Path.GetDirectoryName(operation.OldPath ?? string.Empty);
                        var newFolder = Path.GetDirectoryName(operation.NewPath ?? string.Empty);
                        if (string.IsNullOrWhiteSpace(oldFolder) || string.IsNullOrWhiteSpace(newFolder))
                        {
                            throw new InvalidOperationException("日志缺少路径信息");
                        }
                        item.OldFolder = newFolder;
                        item.NewFolder = oldFolder;

                        var oldStem = Path.GetFileNameWithoutExtension(operation.OldPath);
                        var newStem = Path.GetFileNameWithoutExtension(operation.NewPath);
                        var folderChanged = !PathComparer.Equals(oldFolder, newFolder);
                        if (folderChanged && Directory.Exists(oldFolder) && !PathComparer.Equals(oldFolder, newFolder))
                        {
                            throw new InvalidOperationException("原目录已被占用，无法回滚");
                        }

                        if (folderChanged && Directory.Exists(newFolder))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(oldFolder));
                            Directory.Move(newFolder, oldFolder);
                        }

                        var currentFolder = folderChanged ? oldFolder : newFolder;
                        if (!PathComparer.Equals(oldStem, newStem) && Directory.Exists(currentFolder))
                        {
                            foreach (var path in Directory.EnumerateFiles(currentFolder, "*", SearchOption.TopDirectoryOnly).ToList())
                            {
                                var name = Path.GetFileName(path);
                                if (!name.StartsWith(newStem, StringComparison.Ordinal))
                                {
                                    continue;
                                }

                                var target = Path.Combine(currentFolder, oldStem + name.Substring(newStem.Length));
                                if (File.Exists(target))
                                {
                                    throw new IOException("原文件名已存在：" + Path.GetFileName(target));
                                }

                                File.Move(path, target);
                            }
                        }

                        string MapBack(string path)
                        {
                            if (string.IsNullOrWhiteSpace(path))
                            {
                                return path;
                            }

                            var mapped = path;
                            if (folderChanged && IsUnder(mapped, newFolder))
                            {
                                mapped = Path.Combine(oldFolder, Path.GetRelativePath(newFolder, mapped));
                            }

                            if (!PathComparer.Equals(oldStem, newStem))
                            {
                                var dir = Path.GetDirectoryName(mapped) ?? string.Empty;
                                var fileName = Path.GetFileName(mapped);
                                if (fileName.StartsWith(newStem, StringComparison.Ordinal))
                                {
                                    mapped = Path.Combine(dir, oldStem + fileName.Substring(newStem.Length));
                                }
                            }

                            return mapped;
                        }

                        ApplyPathMap(video, MapBack);
                        var affected = await db.Updateable(video).ExecuteCommandAsync();
                        if (affected <= 0)
                        {
                            throw new InvalidOperationException("数据库更新未生效");
                        }

                        await LogOperationAsync(newBatchId, "rollback", video.Id, video.AwemeId, operation.NewPath, operation.OldPath, "ok", "回滚批次 " + batchId);
                        item.Success = true;
                        item.Message = "已回滚";
                        result.Succeeded++;
                    }
                    catch (Exception ex)
                    {
                        item.Success = false;
                        item.Message = ex.Message;
                        result.Failed++;
                    }

                    result.Items.Add(item);
                }

                return result;
            });
        }

        private static LibraryPlanRequest NormalizePlanRequest(LibraryPlanRequest request)
        {
            var mode = (request?.Mode ?? "author").Trim().ToLowerInvariant();
            if (mode != "author" && mode != "month" && mode != "flat")
            {
                throw new ArgumentException("不支持的整理方式：" + (request?.Mode ?? string.Empty));
            }

            return new LibraryPlanRequest
            {
                Mode = mode,
                FileNameTemplate = request?.FileNameTemplate ?? string.Empty,
                Types = request?.Types == null ? null : request.Types.ToList(),
                AuthorId = request?.AuthorId
            };
        }

        private async Task<LibraryPlanResponse> BuildPlanCoreAsync(LibraryPlanRequest request, IDictionary<string, List<string>> allowedGroupsByAuthor)
        {
            var response = new LibraryPlanResponse
            {
                Mode = request.Mode,
                FileNameTemplate = request.FileNameTemplate ?? string.Empty
            };

            var requested = (request.Types ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .ToList();
            if (requested.Count == 0)
            {
                requested = RelocatableTypes.ToList();
            }

            var typeFilter = new HashSet<VideoTypeEnum>();
            foreach (var name in requested)
            {
                if (Enum.TryParse<VideoTypeEnum>(NormalizeTypeName(name), true, out var parsed))
                {
                    typeFilter.Add(parsed);
                }
            }

            if (typeFilter.Count == 0)
            {
                return response;
            }

            var roots = await GetRootsAsync();
            var videos = await db.Queryable<DouyinVideo>().ToListAsync();
            foreach (var video in videos)
            {
                if (!typeFilter.Contains(video.ViedoType))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(request.AuthorId) && !string.Equals(video.AuthorId, request.AuthorId, StringComparison.Ordinal))
                {
                    continue;
                }

                response.Items.Add(BuildPlanItem(video, request.Mode, request.FileNameTemplate, roots, allowedGroupsByAuthor));
            }

            response.Total = response.Items.Count;
            response.ReadyCount = response.Items.Count(x => x.Status == "ready");
            response.UnchangedCount = response.Items.Count(x => x.Status == "unchanged");
            response.SkipCount = response.Items.Count(x => x.Status == "skip");
            return response;
        }

        private LibraryPlanItem BuildPlanItem(DouyinVideo video, string mode, string fileNameTemplate, List<RootInfo> roots, IDictionary<string, List<string>> allowedGroupsByAuthor)
        {
            var item = new LibraryPlanItem
            {
                VideoId = video.Id,
                AwemeId = video.AwemeId,
                Title = video.VideoTitle,
                Author = video.Author,
                Type = video.ViedoType.ToString()
            };

            LibraryPlanItem Skip(string reason)
            {
                item.Status = "skip";
                item.Reason = reason;
                return item;
            }

            if (string.IsNullOrWhiteSpace(video.VideoSavePath))
            {
                return Skip("没有保存路径");
            }

            var fullVideo = SafeFullPath(video.VideoSavePath);
            if (fullVideo == null)
            {
                return Skip("保存路径无效");
            }

            var workFolder = Path.GetDirectoryName(fullVideo);
            if (string.IsNullOrWhiteSpace(workFolder))
            {
                return Skip("无法定位作品目录");
            }

            item.OldFolder = workFolder;
            item.OldVideoPath = fullVideo;
            if (!Directory.Exists(workFolder))
            {
                return Skip("目录不存在，文件可能已被移动");
            }

            var root = FindRoot(roots, video, workFolder);
            if (root == null)
            {
                return Skip("不在已配置的保存目录内");
            }

            var relative = Path.GetRelativePath(root.Root, workFolder);
            if (relative.StartsWith("..", StringComparison.Ordinal))
            {
                return Skip("不在已配置的保存目录内");
            }

            var parts = relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 2)
            {
                return Skip("目录层级超出预期");
            }

            var currentGroup = parts.Length == 2 ? parts[0] : null;
            var workFolderName = parts[parts.Length - 1];
            var authorDir = SanitizeName(video.Author, video.AuthorId, "未知博主");

            if (mode == "author" && currentGroup != null)
            {
                var allowed = new List<string> { authorDir };
                if (allowedGroupsByAuthor != null
                    && !string.IsNullOrWhiteSpace(video.AuthorId)
                    && allowedGroupsByAuthor.TryGetValue(video.AuthorId, out var extra)
                    && extra != null)
                {
                    allowed.AddRange(extra
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(x => SanitizeName(x, video.AuthorId, "未知博主")));
                }

                if (!allowed.Any(x => PathComparer.Equals(x, currentGroup)))
                {
                    return Skip("自定义目录，已跳过");
                }
            }

            string newFolder;
            if (mode == "author")
            {
                newFolder = Path.Combine(root.Root, authorDir, workFolderName);
            }
            else if (mode == "month")
            {
                var month = (video.CreateTime == default ? video.SyncTime : video.CreateTime).ToString("yyyy-MM");
                newFolder = Path.Combine(root.Root, month, workFolderName);
            }
            else
            {
                newFolder = Path.Combine(root.Root, workFolderName);
            }

            newFolder = TrimSeparators(newFolder);
            item.NewFolder = newFolder;

            var oldStem = Path.GetFileNameWithoutExtension(fullVideo);
            var newStem = oldStem;
            if (!string.IsNullOrWhiteSpace(fileNameTemplate))
            {
                var rendered = LibraryTemplate.Render(fileNameTemplate, video);
                if (!string.IsNullOrWhiteSpace(rendered))
                {
                    newStem = DouyinFileNameHelper.SanitizeLinuxFileName(rendered, oldStem, false);
                }
            }

            var extension = Path.GetExtension(fullVideo);
            item.NewVideoPath = Path.Combine(newFolder, newStem + extension);
            if (string.IsNullOrWhiteSpace(item.NewVideoPath))
            {
                return Skip("无法计算目标路径");
            }

            var folderChanged = !PathComparer.Equals(newFolder, workFolder);
            var stemChanged = !string.Equals(newStem, oldStem, StringComparison.Ordinal);
            if (!folderChanged && !stemChanged)
            {
                item.Status = "unchanged";
                item.Reason = "无需调整";
                return item;
            }

            if (folderChanged && Directory.Exists(newFolder))
            {
                return Skip("目标目录已存在");
            }

            if (!folderChanged && stemChanged && File.Exists(Path.Combine(newFolder, newStem + extension)))
            {
                return Skip("目标文件已存在");
            }

            item.Status = "ready";
            item.Reason = string.Empty;
            return item;
        }

        private async Task<LibraryApplyItemResult> RelocateVideoAsync(DouyinVideo video, LibraryPlanItem plan, string batchId, string action)
        {
            var result = new LibraryApplyItemResult
            {
                VideoId = video.Id,
                Title = video.VideoTitle,
                OldFolder = plan.OldFolder,
                NewFolder = plan.NewFolder
            };

            var oldFolder = plan.OldFolder;
            var newFolder = plan.NewFolder;
            var oldStem = Path.GetFileNameWithoutExtension(plan.OldVideoPath);
            var newStem = Path.GetFileNameWithoutExtension(plan.NewVideoPath);
            var folderChanged = !PathComparer.Equals(oldFolder, newFolder);
            var renamed = new List<(string From, string To)>();
            var moved = false;

            try
            {
                if (!Directory.Exists(oldFolder))
                {
                    throw new InvalidOperationException("源目录不存在");
                }

                if (folderChanged)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(newFolder));
                    Directory.Move(oldFolder, newFolder);
                    moved = true;
                    TryDeleteEmptyParent(oldFolder);
                }

                if (!string.Equals(oldStem, newStem, StringComparison.Ordinal))
                {
                    foreach (var path in Directory.EnumerateFiles(newFolder, "*", SearchOption.TopDirectoryOnly).ToList())
                    {
                        var name = Path.GetFileName(path);
                        if (!name.StartsWith(oldStem, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        var target = Path.Combine(newFolder, newStem + name.Substring(oldStem.Length));
                        if (PathComparer.Equals(path, target))
                        {
                            continue;
                        }

                        if (File.Exists(target))
                        {
                            throw new IOException("目标文件已存在：" + Path.GetFileName(target));
                        }

                        File.Move(path, target);
                        renamed.Add((path, target));
                    }
                }

                string MapPath(string path)
                {
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        return path;
                    }

                    var mapped = path;
                    if (folderChanged && IsUnder(mapped, oldFolder))
                    {
                        mapped = Path.Combine(newFolder, Path.GetRelativePath(oldFolder, mapped));
                    }

                    if (!string.Equals(oldStem, newStem, StringComparison.Ordinal))
                    {
                        var dir = Path.GetDirectoryName(mapped) ?? string.Empty;
                        var fileName = Path.GetFileName(mapped);
                        if (fileName.StartsWith(oldStem, StringComparison.Ordinal))
                        {
                            mapped = Path.Combine(dir, newStem + fileName.Substring(oldStem.Length));
                        }
                    }

                    return mapped;
                }

                ApplyPathMap(video, MapPath);
                var affected = await db.Updateable(video).ExecuteCommandAsync();
                if (affected <= 0)
                {
                    throw new InvalidOperationException("数据库更新未生效");
                }

                await LogOperationAsync(batchId, action, video.Id, video.AwemeId, plan.OldVideoPath, plan.NewVideoPath, "ok", video.VideoTitle);
                result.Success = true;
                result.Message = "已完成";
                return result;
            }
            catch (Exception ex)
            {
                foreach (var pair in renamed.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (File.Exists(pair.To) && !File.Exists(pair.From))
                        {
                            File.Move(pair.To, pair.From);
                        }
                    }
                    catch (Exception revertEx)
                    {
                        Serilog.Log.Warning(revertEx, "回滚文件改名失败：{Path}", pair.From);
                    }
                }

                if (moved)
                {
                    try
                    {
                        if (Directory.Exists(newFolder) && !Directory.Exists(oldFolder))
                        {
                            Directory.Move(newFolder, oldFolder);
                        }
                    }
                    catch (Exception revertEx)
                    {
                        Serilog.Log.Warning(revertEx, "回滚目录迁移失败：{Path}", oldFolder);
                    }
                }

                result.Success = false;
                result.Message = ex.Message;
                await LogOperationAsync(batchId, action, video.Id, video.AwemeId, plan.OldVideoPath, plan.NewVideoPath, "failed", ex.Message);
                return result;
            }
        }

        private static void TryDeleteEmptyParent(string movedFolder)
        {
            try
            {
                var parent = Path.GetDirectoryName(movedFolder);
                if (string.IsNullOrWhiteSpace(parent))
                {
                    return;
                }

                if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                {
                    Directory.Delete(parent);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "删除空的来源目录失败：{Path}", movedFolder);
            }
        }

        private static void ApplyPathMap(DouyinVideo video, Func<string, string> map)
        {
            video.VideoSavePath = map(video.VideoSavePath);
            video.VideoCoverSavePath = map(video.VideoCoverSavePath);
            if (!string.IsNullOrWhiteSpace(video.SavedFiles))
            {
                var files = JsonConvert.DeserializeObject<List<string>>(video.SavedFiles) ?? new List<string>();
                video.SavedFiles = JsonConvert.SerializeObject(files.Select(map));
            }

            if (!string.IsNullOrWhiteSpace(video.DynamicVideos))
            {
                var clips = JsonConvert.DeserializeObject<List<DouyinMergeVideoDto>>(video.DynamicVideos) ?? new List<DouyinMergeVideoDto>();
                foreach (var clip in clips)
                {
                    clip.Path = map(clip.Path);
                }

                video.DynamicVideos = JsonConvert.SerializeObject(clips);
            }

            WorkFileInventory.Refresh(video);
        }

        #endregion

        #region 重复识别与清理

        public async Task<LibraryDuplicateScanResult> ScanDuplicatesAsync()
        {
            var videos = await db.Queryable<DouyinVideo>().ToListAsync();
            var result = new LibraryDuplicateScanResult
            {
                ScannedVideos = videos.Count,
                MissingVideos = videos.Count(x => string.IsNullOrWhiteSpace(x.VideoSavePath) || !File.Exists(x.VideoSavePath))
            };

            var withPath = videos.Where(x => !string.IsNullOrWhiteSpace(x.VideoSavePath)).ToList();
            var assigned = new HashSet<string>();

            foreach (var group in withPath.Where(x => !string.IsNullOrWhiteSpace(x.AwemeId)).GroupBy(x => x.AwemeId).Where(g => g.Count() > 1))
            {
                var items = OrderForKeep(group.Select(x => ToDuplicateItem(x, null))).ToList();
                result.Groups.Add(new LibraryDuplicateGroup
                {
                    Key = "aweme:" + group.Key,
                    Level = "aweme_id",
                    Reason = "同一作品 ID 在库中出现 " + items.Count + " 次",
                    RecommendKeepVideoId = items.FirstOrDefault()?.VideoId,
                    Items = items
                });
                foreach (var video in group)
                {
                    assigned.Add(video.Id);
                }
            }

            var sizeGroups = withPath
                .Where(x => !assigned.Contains(x.Id) && x.FileSize > 0)
                .GroupBy(x => x.FileSize)
                .Where(g => g.Count() > 1)
                .ToList();

            foreach (var sizeGroup in sizeGroups)
            {
                var byHash = new Dictionary<string, List<DouyinVideo>>(StringComparer.Ordinal);
                foreach (var video in sizeGroup)
                {
                    var sha = await GetOrComputeHashAsync(video);
                    if (string.IsNullOrWhiteSpace(sha))
                    {
                        continue;
                    }

                    result.HashedVideos++;
                    if (!byHash.TryGetValue(sha, out var list))
                    {
                        list = new List<DouyinVideo>();
                        byHash[sha] = list;
                    }

                    list.Add(video);
                }

                foreach (var pair in byHash.Where(p => p.Value.Count > 1))
                {
                    var items = OrderForKeep(pair.Value.Select(x => ToDuplicateItem(x, pair.Key))).ToList();
                    result.Groups.Add(new LibraryDuplicateGroup
                    {
                        Key = "sha256:" + pair.Key,
                        Level = "sha256",
                        Reason = "不同作品 ID 的文件内容完全一致（SHA-256 相同）",
                        RecommendKeepVideoId = items.FirstOrDefault()?.VideoId,
                        Items = items
                    });
                    foreach (var video in pair.Value)
                    {
                        assigned.Add(video.Id);
                    }
                }
            }

            result.GroupCount = result.Groups.Count;
            result.DuplicateCount = result.Groups.Sum(g => Math.Max(0, g.Items.Count - 1));
            result.ReclaimableBytes = result.Groups.Sum(g => g.Items
                .Where(x => x.VideoId != g.RecommendKeepVideoId && !x.Missing)
                .Sum(x => x.FileSize));
            return result;
        }

        /// <summary>
        /// 清理重复：
        /// 1. 选中删除的作品目录整体移入保存根目录下的 _library_recycle/批次号 目录，不做物理删除；
        /// 2. 删除对应作品记录，并写入指定账号、指定来源类型的抑制记录，避免下次同步重新下载；
        /// 3. 每个动作写操作日志。
        /// 合集、短剧与条目共用目录、与其他作品共用目录的项会被跳过。
        /// </summary>
        public async Task<LibraryCleanResult> CleanDuplicatesAsync(LibraryCleanRequest request)
        {
            if (request?.Groups == null || request.Groups.Count == 0)
            {
                throw new ArgumentException("没有需要清理的重复项");
            }

            return await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                var batchId = IdGener.GetLong().ToString();
                var result = new LibraryCleanResult { BatchId = batchId };
                var all = await db.Queryable<DouyinVideo>().ToListAsync();
                var byId = all.ToDictionary(x => x.Id);
                var roots = await GetRootsAsync();

                foreach (var input in request.Groups)
                {
                    if (input?.RemoveVideoIds == null || input.RemoveVideoIds.Count == 0)
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(input.KeepVideoId) || !byId.TryGetValue(input.KeepVideoId, out var keep))
                    {
                        result.Items.Add(new LibraryCleanItemResult
                        {
                            VideoId = input.KeepVideoId,
                            Action = "skipped",
                            Message = "保留项不存在，已跳过整组"
                        });
                        result.Skipped++;
                        continue;
                    }

                    var keepFolder = FolderOf(keep.VideoSavePath);
                    foreach (var removeId in input.RemoveVideoIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList())
                    {
                        if (removeId == input.KeepVideoId || !byId.TryGetValue(removeId, out var remove))
                        {
                            continue;
                        }

                        var item = new LibraryCleanItemResult { VideoId = remove.Id, Title = remove.VideoTitle };
                        try
                        {
                            if (remove.ViedoType == VideoTypeEnum.dy_mix || remove.ViedoType == VideoTypeEnum.dy_series)
                            {
                                throw new InvalidOperationException("合集、短剧按整目录命名，暂不参与清理");
                            }

                            if (string.IsNullOrWhiteSpace(remove.AwemeId))
                            {
                                throw new InvalidOperationException("缺少作品 ID，无法登记，已跳过");
                            }

                            var folder = FolderOf(remove.VideoSavePath);
                            if (folder == null || !Directory.Exists(folder))
                            {
                                throw new InvalidOperationException("作品目录不存在，已跳过");
                            }

                            if (keepFolder != null && PathComparer.Equals(folder, keepFolder))
                            {
                                throw new InvalidOperationException("与保留项在同一目录，已跳过");
                            }

                            var shared = all.Any(x => x.Id != remove.Id && PathComparer.Equals(FolderOf(x.VideoSavePath), folder));
                            if (shared)
                            {
                                throw new InvalidOperationException("目录内还有其他作品记录，已跳过");
                            }

                            var root = FindRoot(roots, remove, folder);
                            if (root == null)
                            {
                                throw new InvalidOperationException("不在已配置的保存目录内，已跳过");
                            }

                            var recycleDir = Path.Combine(root.Root, "_library_recycle", batchId);
                            Directory.CreateDirectory(recycleDir);
                            var dest = Path.Combine(recycleDir, Path.GetFileName(folder) + "_" + remove.Id);
                            Directory.Move(folder, dest);
                            try
                            {
                                await db.Deleteable<DouyinVideo>().Where(x => x.Id == remove.Id).ExecuteCommandAsync();
                            }
                            catch
                            {
                                try
                                {
                                    if (Directory.Exists(dest) && !Directory.Exists(folder))
                                    {
                                        Directory.Move(dest, folder);
                                    }
                                }
                                catch (Exception revertEx)
                                {
                                    Serilog.Log.Warning(revertEx, "清理失败后还原目录失败：{Path}", folder);
                                }

                                throw;
                            }

                            await db.Insertable(new LibraryTombstone
                            {
                                Id = IdGener.GetLong().ToString(),
                                AwemeId = remove.AwemeId,
                                CookieId = remove.CookieId,
                                ViedoType = (int)remove.ViedoType,
                                AuthorId = remove.AuthorId,
                                Reason = "duplicate",
                                BatchId = batchId,
                                CreatedAt = DateTime.Now
                            }).ExecuteCommandAsync();

                            all.Remove(remove);
                            byId.Remove(remove.Id);

                            await LogOperationAsync(batchId, "cleanup", remove.Id, remove.AwemeId, folder, dest, "ok", remove.VideoTitle);
                            item.Action = "cleaned";
                            item.Message = "已移入回收目录并删除记录";
                            item.RecyclePath = dest;
                            item.FreedBytes = remove.FileSize;
                            result.Cleaned++;
                            result.FreedBytes += remove.FileSize;
                        }
                        catch (Exception ex)
                        {
                            item.Action = ex is InvalidOperationException ? "skipped" : "failed";
                            item.Message = ex.Message;
                            if (item.Action == "skipped")
                            {
                                result.Skipped++;
                            }
                            else
                            {
                                result.Failed++;
                            }
                        }

                        result.Items.Add(item);
                    }
                }

                return result;
            });
        }

        private static LibraryDuplicateItem ToDuplicateItem(DouyinVideo video, string sha256 = null)
        {
            var full = SafeFullPath(video.VideoSavePath);
            return new LibraryDuplicateItem
            {
                VideoId = video.Id,
                AwemeId = video.AwemeId,
                Title = video.VideoTitle,
                Author = video.Author,
                Type = video.ViedoType.ToString(),
                VideoPath = video.VideoSavePath,
                Folder = full == null ? null : Path.GetDirectoryName(full),
                FileSize = video.FileSize,
                Resolution = video.Resolution,
                SyncTime = video.SyncTime,
                Missing = full == null || !File.Exists(full),
                Sha256 = sha256
            };
        }

        private static IEnumerable<LibraryDuplicateItem> OrderForKeep(IEnumerable<LibraryDuplicateItem> items)
        {
            return items
                .OrderByDescending(x => ParsePixels(x.Resolution))
                .ThenByDescending(x => x.FileSize)
                .ThenBy(x => x.SyncTime)
                .ThenBy(x => x.VideoId, StringComparer.Ordinal);
        }

        private static long ParsePixels(string resolution)
        {
            if (string.IsNullOrWhiteSpace(resolution))
            {
                return 0;
            }

            var parts = resolution.ToLowerInvariant().Split('x');
            if (parts.Length != 2 || !long.TryParse(parts[0], out var width) || !long.TryParse(parts[1], out var height))
            {
                return 0;
            }

            return width * height;
        }

        private async Task<string> GetOrComputeHashAsync(DouyinVideo video)
        {
            try
            {
                var path = SafeFullPath(video.VideoSavePath);
                if (path == null || !File.Exists(path))
                {
                    return null;
                }

                var info = new FileInfo(path);
                var cached = await db.Queryable<LibraryHash>().Where(x => x.VideoId == video.Id).FirstAsync();
                if (cached != null
                    && cached.Size == info.Length
                    && cached.MtimeTicks == info.LastWriteTimeUtc.Ticks
                    && PathComparer.Equals(cached.Path, path)
                    && !string.IsNullOrWhiteSpace(cached.Sha256))
                {
                    return cached.Sha256;
                }

                string sha;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true))
                using (var hasher = SHA256.Create())
                {
                    var bytes = await hasher.ComputeHashAsync(stream);
                    sha = Convert.ToHexString(bytes).ToLowerInvariant();
                }

                if (cached == null)
                {
                    await db.Insertable(new LibraryHash
                    {
                        Id = IdGener.GetLong().ToString(),
                        VideoId = video.Id,
                        Path = path,
                        Size = info.Length,
                        MtimeTicks = info.LastWriteTimeUtc.Ticks,
                        Sha256 = sha,
                        ComputedAt = DateTime.Now
                    }).ExecuteCommandAsync();
                }
                else
                {
                    cached.Path = path;
                    cached.Size = info.Length;
                    cached.MtimeTicks = info.LastWriteTimeUtc.Ticks;
                    cached.Sha256 = sha;
                    cached.ComputedAt = DateTime.Now;
                    await db.Updateable(cached).ExecuteCommandAsync();
                }

                return sha;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "计算文件哈希失败：{Path}", video.VideoSavePath);
                return null;
            }
        }

        #endregion

        #region 目录定位与公共方法

        private async Task<List<RootInfo>> GetRootsAsync()
        {
            var roots = new List<RootInfo>();
            var config = await db.Queryable<AppConfig>().FirstAsync();
            var cookies = await cookieService.GetAllAsync() ?? new List<DouyinCookie>();

            var expansion = new List<string>();
            try
            {
                expansion = (JsonConvert.DeserializeObject<List<string>>(config?.StorageExpansionRoots ?? "[]") ?? new List<string>())
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(SafeFullPath)
                    .Where(x => x != null)
                    .ToList();
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "解析扩展存储根目录失败");
            }

            foreach (var cookie in cookies)
            {
                AddRoot(roots, cookie.Id, VideoTypeEnum.dy_collects, ResolveRoot(cookie, config, expansion, VideoTypeEnum.dy_collects));
                AddRoot(roots, cookie.Id, VideoTypeEnum.dy_favorite, ResolveRoot(cookie, config, expansion, VideoTypeEnum.dy_favorite));
                AddRoot(roots, cookie.Id, VideoTypeEnum.dy_follows, ResolveRoot(cookie, config, expansion, VideoTypeEnum.dy_follows));
            }

            return roots.OrderByDescending(x => x.Root.Length).ToList();
        }

        private static string ResolveRoot(DouyinCookie cookie, AppConfig config, List<string> expansion, VideoTypeEnum type)
        {
            var index = type switch
            {
                VideoTypeEnum.dy_favorite => config?.ActiveFavoriteStorageRootIndex ?? 0,
                VideoTypeEnum.dy_follows => config?.ActiveFollowedStorageRootIndex ?? 0,
                _ => config?.ActiveCollectStorageRootIndex ?? 0
            };

            if (index > 0 && index <= expansion.Count)
            {
                var typeFolder = type switch
                {
                    VideoTypeEnum.dy_favorite => "favorite",
                    VideoTypeEnum.dy_follows => "followed",
                    _ => "collect"
                };
                return SafeFullPath(Path.Combine(expansion[index - 1], typeFolder, cookie.Id ?? string.Empty));
            }

            var primary = type switch
            {
                VideoTypeEnum.dy_favorite => cookie.FavSavePath,
                VideoTypeEnum.dy_follows => cookie.UpSavePath,
                _ => cookie.SavePath
            };
            return SafeFullPath(primary);
        }

        private static void AddRoot(List<RootInfo> roots, string cookieId, VideoTypeEnum type, string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            var trimmed = TrimSeparators(root);
            if (roots.Any(x => x.Type == type && PathComparer.Equals(x.CookieId ?? string.Empty, cookieId ?? string.Empty) && PathComparer.Equals(x.Root, trimmed)))
            {
                return;
            }

            roots.Add(new RootInfo { Root = trimmed, Type = type, CookieId = cookieId });
        }

        private static RootInfo FindRoot(List<RootInfo> roots, DouyinVideo video, string workFolder)
        {
            return roots
                .Where(x => x.Type == video.ViedoType)
                .Where(x => string.IsNullOrWhiteSpace(video.CookieId) || PathComparer.Equals(x.CookieId ?? string.Empty, video.CookieId))
                .Where(x => IsUnder(workFolder, x.Root))
                .OrderByDescending(x => x.Root.Length)
                .FirstOrDefault();
        }

        private static string FolderOf(string videoSavePath)
        {
            var full = SafeFullPath(videoSavePath);
            return full == null ? null : Path.GetDirectoryName(full);
        }

        private static string NormalizeTypeName(string name)
        {
            return name.Trim().ToLowerInvariant() switch
            {
                "collect" or "collects" or "dy_collect" or "收藏" => "dy_collects",
                "favorite" or "favorites" or "喜欢" => "dy_favorite",
                "follow" or "follows" or "followed" or "关注" => "dy_follows",
                _ => name.Trim()
            };
        }

        private static string SanitizeName(string name, string fallbackId, string fallbackName)
        {
            var fallback = string.IsNullOrWhiteSpace(fallbackId) ? fallbackName : fallbackId;
            var sanitized = DouyinFileNameHelper.SanitizeLinuxFileName(name ?? string.Empty, fallback ?? fallbackName, true);
            return string.IsNullOrWhiteSpace(sanitized) ? fallbackName : sanitized;
        }

        private static string SafeFullPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            try
            {
                return Path.GetFullPath(path.Trim());
            }
            catch
            {
                return null;
            }
        }

        private static string TrimSeparators(string path)
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool IsUnder(string fullPath, string root)
        {
            var full = TrimSeparators(SafeFullPath(fullPath) ?? string.Empty);
            var r = TrimSeparators(SafeFullPath(root) ?? string.Empty);
            if (full.Length == 0 || r.Length == 0)
            {
                return false;
            }

            if (string.Equals(full, r, PathComparison))
            {
                return true;
            }

            return full.StartsWith(r + Path.DirectorySeparatorChar, PathComparison)
                || full.StartsWith(r + Path.AltDirectorySeparatorChar, PathComparison);
        }

        private async Task LogOperationAsync(string batchId, string action, string videoId, string awemeId, string oldPath, string newPath, string status, string message)
        {
            try
            {
                await db.Insertable(new LibraryOperation
                {
                    Id = IdGener.GetLong().ToString(),
                    BatchId = batchId,
                    Action = action,
                    VideoId = videoId,
                    AwemeId = awemeId,
                    OldPath = oldPath,
                    NewPath = newPath,
                    Status = status,
                    Message = message,
                    CreatedAt = DateTime.Now
                }).ExecuteCommandAsync();
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "写入库管理日志失败");
            }
        }

        #endregion
    }
}
