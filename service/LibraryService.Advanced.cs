using ClockSnowFlake;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using Newtonsoft.Json;
using SqlSugar;

namespace dy.net.service
{
    /// <summary>
    /// 库管理第二批能力：统一下载根设置、回收站与恢复、缺失清理、批量管理、后台任务与备注名。
    /// </summary>
    public partial class LibraryService
    {
        #region 整理上下文

        /// <summary>生成整理清单时用到的上下文：统一根目标、备注名、作者自定义文件夹。</summary>
        internal sealed class PlanContext
        {
            public string UnifiedRoot { get; set; }

            public bool CustomPriority { get; set; }

            public bool PreferRemark { get; set; }

            public string FolderNameTemplate { get; set; }

            public Dictionary<string, string> Remarks { get; set; } = new(StringComparer.Ordinal);

            public Dictionary<string, string> FollowSavePaths { get; set; } = new(StringComparer.Ordinal);

            public Dictionary<string, string> UpSavePaths { get; set; } = new(StringComparer.Ordinal);

            public string GetRemark(string authorId)
            {
                return !string.IsNullOrWhiteSpace(authorId) && Remarks.TryGetValue(authorId, out var remark) ? remark : null;
            }

            public bool IsCustomAuthor(DouyinVideo video)
            {
                if (string.IsNullOrWhiteSpace(video.AuthorId))
                {
                    return false;
                }

                if (video.ViedoType == VideoTypeEnum.dy_follows)
                {
                    return FollowSavePaths.TryGetValue(video.AuthorId, out var savePath) && !string.IsNullOrWhiteSpace(savePath);
                }

                if (video.ViedoType == VideoTypeEnum.dy_collects || video.ViedoType == VideoTypeEnum.dy_favorite)
                {
                    if (!UpSavePaths.TryGetValue(video.AuthorId, out var up) || string.IsNullOrWhiteSpace(up))
                    {
                        return false;
                    }

                    var fallback = DouyinFileNameHelper.SanitizeLinuxFileName(video.Author ?? string.Empty, video.AuthorId, true);
                    return !PathComparer.Equals(up.Trim(), (fallback ?? string.Empty).Trim());
                }

                return false;
            }
        }

        private async Task<PlanContext> BuildPlanContextAsync(LibrarySetting setting)
        {
            setting = LibraryStorage.Normalize(setting);
            var context = new PlanContext
            {
                PreferRemark = setting.PreferRemarkForNaming,
                CustomPriority = setting.SavePathPriority == "custom",
                FolderNameTemplate = setting.FolderNameTemplate
            };
            if (setting.UnifiedRootEnabled)
            {
                var unified = SafeFullPath(setting.UnifiedRootPath);
                context.UnifiedRoot = unified == null ? null : TrimSeparators(unified);
            }

            // 有效备注：手工备注优先，其次抖音客户端同步过来的备注名
            var followsWithRemarks = await db.Queryable<DouyinFollowed>()
                .Select(x => new DouyinFollowed { UperId = x.UperId, DouyinRemarkName = x.DouyinRemarkName, LastSyncTime = x.LastSyncTime })
                .ToListAsync();
            foreach (var follow in followsWithRemarks
                .Where(x => !string.IsNullOrWhiteSpace(x.UperId) && !string.IsNullOrWhiteSpace(x.DouyinRemarkName))
                .OrderBy(x => x.LastSyncTime))
            {
                context.Remarks[follow.UperId] = follow.DouyinRemarkName.Trim();
            }

            var remarks = await db.Queryable<FollowRemark>().OrderBy(x => x.UpdatedAt).ToListAsync();
            foreach (var remark in remarks)
            {
                if (!string.IsNullOrWhiteSpace(remark.UperId) && !string.IsNullOrWhiteSpace(remark.RemarkName))
                {
                    context.Remarks[remark.UperId] = remark.RemarkName.Trim();
                }
            }

            if (context.CustomPriority)
            {
                var follows = await db.Queryable<DouyinFollowed>()
                    .Select(x => new DouyinFollowed { UperId = x.UperId, SavePath = x.SavePath })
                    .ToListAsync();
                foreach (var follow in follows)
                {
                    if (!string.IsNullOrWhiteSpace(follow.UperId) && !string.IsNullOrWhiteSpace(follow.SavePath))
                    {
                        context.FollowSavePaths[follow.UperId] = follow.SavePath;
                    }
                }

                var ups = await db.Queryable<DouyinVideoUp>()
                    .Select(x => new DouyinVideoUp { UperId = x.UperId, SavePath = x.SavePath })
                    .ToListAsync();
                foreach (var up in ups)
                {
                    if (!string.IsNullOrWhiteSpace(up.UperId) && !string.IsNullOrWhiteSpace(up.SavePath))
                    {
                        context.UpSavePaths[up.UperId] = up.SavePath;
                    }
                }
            }

            return context;
        }

        #endregion

        #region 下载设置

        internal async Task<LibrarySetting> GetSettingEntityAsync()
        {
            var row = await db.Queryable<LibrarySetting>().FirstAsync();
            return LibraryStorage.Normalize(row ?? new LibrarySetting());
        }

        public async Task<LibrarySettingDto> GetSettingAsync()
        {
            var entity = await GetSettingEntityAsync();
            var exists = Directory.Exists(entity.UnifiedRootPath);
            var writable = exists && LibraryFileOps.ValidateWritable(entity.UnifiedRootPath, out _);
            LibraryFileOps.ValidateWritable(entity.UnifiedRootPath, out var message);
            var recycleBase = !string.IsNullOrWhiteSpace(entity.RecyclePath)
                ? entity.RecyclePath
                : (entity.UnifiedRootEnabled && !string.IsNullOrWhiteSpace(entity.UnifiedRootPath)
                    ? Path.Combine(entity.UnifiedRootPath, LibraryStorage.RecycleFolderName)
                    : "各来源保存目录下的 " + LibraryStorage.RecycleFolderName);
            var config = await db.Queryable<AppConfig>().FirstAsync();
            return new LibrarySettingDto
            {
                UnifiedRootEnabled = entity.UnifiedRootEnabled,
                UnifiedRootPath = entity.UnifiedRootPath,
                Layout = entity.Layout,
                SavePathPriority = entity.SavePathPriority,
                PreferRemarkForNaming = entity.PreferRemarkForNaming,
                FolderNameTemplate = entity.FolderNameTemplate,
                SystemFileNameTemplate = config?.FullFollowedTitleTemplate ?? string.Empty,
                FileNameSeparator = config?.FollowedTitleSeparator ?? string.Empty,
                RecyclePath = entity.RecyclePath,
                RecycleBasePath = recycleBase,
                PlaybackAutoNext = entity.PlaybackAutoNext ?? true,
                PlaybackMuted = entity.PlaybackMuted ?? true,
                PlaybackSpeed = entity.PlaybackSpeed ?? 1.0,
                AuthorRenamePolicy = entity.AuthorRenamePolicy,
                GuidePending = entity.GuideVersion < CurrentGuideVersion,
                RootStatus = new LibraryRootStatusDto
                {
                    Path = entity.UnifiedRootPath,
                    Exists = exists,
                    Writable = writable,
                    Message = string.IsNullOrWhiteSpace(message) ? "目录可用" : message
                }
            };
        }

        private const int CurrentGuideVersion = 1;

        public async Task<bool> SavePlaybackAsync(LibraryPlaybackRequest request)
        {
            if (request == null)
            {
                throw new ArgumentException("播放设置不能为空");
            }

            var existing = await db.Queryable<LibrarySetting>().Where(x => x.Id == "default").FirstAsync();
            var entity = existing ?? LibraryStorage.Normalize(new LibrarySetting { Id = "default", UpdatedAt = DateTime.Now });
            entity.PlaybackAutoNext = request.PlaybackAutoNext;
            entity.PlaybackMuted = request.PlaybackMuted;
            entity.PlaybackSpeed = request.PlaybackSpeed <= 0 ? 1.0 : Math.Clamp(request.PlaybackSpeed, 0.5, 3.0);
            entity.UpdatedAt = DateTime.Now;
            if (existing == null)
            {
                await db.Insertable(entity).ExecuteCommandAsync();
            }
            else
            {
                await db.Updateable(existing).ExecuteCommandAsync();
            }

            return true;
        }

        public async Task<bool> CompleteGuideAsync()
        {
            var existing = await db.Queryable<LibrarySetting>().Where(x => x.Id == "default").FirstAsync();
            if (existing == null)
            {
                var entity = LibraryStorage.Normalize(new LibrarySetting { Id = "default", UpdatedAt = DateTime.Now });
                entity.GuideVersion = CurrentGuideVersion;
                await db.Insertable(entity).ExecuteCommandAsync();
            }
            else
            {
                existing.GuideVersion = CurrentGuideVersion;
                existing.UpdatedAt = DateTime.Now;
                await db.Updateable(existing).ExecuteCommandAsync();
            }

            return true;
        }

        public async Task<LibrarySettingDto> SaveSettingAsync(LibrarySettingDto request)
        {
            if (request == null)
            {
                throw new ArgumentException("设置内容不能为空");
            }

            var layout = (request.Layout ?? LibraryStorage.DefaultLayout).Trim().ToLowerInvariant();
            if (layout != "author" && layout != "month" && layout != "flat")
            {
                throw new ArgumentException("不支持的目录结构：" + request.Layout);
            }

            var priority = (request.SavePathPriority ?? LibraryStorage.DefaultSavePathPriority).Trim().ToLowerInvariant();
            if (priority != "root" && priority != "custom")
            {
                throw new ArgumentException("不支持的作者自定义文件夹优先级：" + request.SavePathPriority);
            }

            var folderTemplate = (request.FolderNameTemplate ?? LibraryStorage.DefaultFolderTemplate).Trim();
            if (folderTemplate.Length > 200)
            {
                throw new ArgumentException("文件夹命名模板不能超过 200 个字符");
            }

            var policy = (request.AuthorRenamePolicy ?? LibraryStorage.DefaultAuthorRenamePolicy).Trim().ToLowerInvariant();
            if (policy != "notify" && policy != "auto_name" && policy != "auto_organize")
            {
                throw new ArgumentException("不支持的作者改名策略：" + request.AuthorRenamePolicy);
            }

            var speed = request.PlaybackSpeed <= 0 ? 1.0 : Math.Clamp(request.PlaybackSpeed, 0.5, 3.0);
            var existing = await db.Queryable<LibrarySetting>().Where(x => x.Id == "default").FirstAsync();
            var entity = LibraryStorage.Normalize(new LibrarySetting
            {
                Id = "default",
                UnifiedRootEnabled = request.UnifiedRootEnabled,
                UnifiedRootPath = request.UnifiedRootPath,
                Layout = layout,
                SavePathPriority = priority,
                PreferRemarkForNaming = request.PreferRemarkForNaming,
                FolderNameTemplate = folderTemplate,
                RecyclePath = request.RecyclePath,
                PlaybackAutoNext = request.PlaybackAutoNext,
                PlaybackMuted = request.PlaybackMuted,
                PlaybackSpeed = speed,
                AuthorRenamePolicy = policy,
                GuideVersion = existing?.GuideVersion ?? 0,
                UpdatedAt = DateTime.Now
            });

            if (entity.UnifiedRootEnabled && !LibraryFileOps.ValidateWritable(entity.UnifiedRootPath, out var rootError))
            {
                throw new ArgumentException(rootError);
            }

            if (!string.IsNullOrWhiteSpace(entity.RecyclePath))
            {
                try
                {
                    Directory.CreateDirectory(entity.RecyclePath);
                }
                catch (Exception ex)
                {
                    throw new ArgumentException("回收站目录无法创建：" + ex.Message);
                }

                if (!LibraryFileOps.ValidateWritable(entity.RecyclePath, out var recycleError))
                {
                    throw new ArgumentException(recycleError);
                }
            }

            if (existing == null)
            {
                await db.Insertable(entity).ExecuteCommandAsync();
            }
            else
            {
                await db.Updateable(entity).ExecuteCommandAsync();
            }

            await LogOperationAsync(IdGener.GetLong().ToString(), "settings", null, null, null, null, "ok",
                "保存视频库设置：统一根=" + (entity.UnifiedRootEnabled ? entity.UnifiedRootPath : "关闭") + "，结构=" + entity.Layout + "，优先级=" + entity.SavePathPriority + "，文件夹模板=" + entity.FolderNameTemplate);
            return await GetSettingAsync();
        }

        #endregion

        #region 回收站、恢复与清理核心

        private async Task<string> CleanSingleVideoAsync(DouyinVideo remove, ICollection<DouyinVideo> all, List<RootInfo> roots, LibrarySetting setting, string batchId, string reason, string keepFolder = null)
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
            var hasFolder = folder != null && Directory.Exists(folder);
            if (reason != "missing" && !hasFolder)
            {
                throw new InvalidOperationException("作品目录不存在，已跳过");
            }

            if (hasFolder)
            {
                if (keepFolder != null && PathComparer.Equals(folder, keepFolder))
                {
                    throw new InvalidOperationException("与保留项在同一目录，已跳过");
                }

                if (all.Any(x => x.Id != remove.Id && PathComparer.Equals(FolderOf(x.VideoSavePath), folder)))
                {
                    throw new InvalidOperationException("目录内还有其他作品记录，已跳过");
                }
            }

            var root = hasFolder ? (FindRoot(roots, remove, folder) ?? FindRootAny(roots, folder)) : null;
            if (hasFolder && root == null)
            {
                throw new InvalidOperationException("不在已配置的保存目录内，已跳过");
            }

            string recycleFolder = null;
            if (hasFolder)
            {
                var recycleBase = LibraryStorage.ResolveRecycleBase(setting, root.Root);
                var recycleRoot = Path.Combine(recycleBase, LibraryStorage.RecycleFolderName);
                LibraryFileOps.EnsureNomedia(recycleRoot);
                var batchDir = Path.Combine(recycleRoot, batchId);
                Directory.CreateDirectory(batchDir);
                recycleFolder = Path.Combine(batchDir, Path.GetFileName(folder) + "_" + remove.Id);
                LibraryFileOps.MoveDirectory(folder, recycleFolder);
            }

            var recycleId = IdGener.GetLong().ToString();
            try
            {
                await db.Insertable(new LibraryRecycle
                {
                    Id = recycleId,
                    BatchId = batchId,
                    VideoId = remove.Id,
                    AwemeId = remove.AwemeId,
                    Title = remove.VideoTitle,
                    ViedoType = (int)remove.ViedoType,
                    CookieId = remove.CookieId,
                    Author = remove.Author,
                    AuthorId = remove.AuthorId,
                    OldFolder = folder,
                    RecycleFolder = recycleFolder,
                    Reason = reason,
                    RecordJson = JsonConvert.SerializeObject(remove),
                    Restored = false,
                    CreatedAt = DateTime.Now
                }).ExecuteCommandAsync();

                var affected = await db.Deleteable<DouyinVideo>().Where(x => x.Id == remove.Id).ExecuteCommandAsync();
                if (affected <= 0)
                {
                    throw new InvalidOperationException("删除作品记录未生效");
                }
            }
            catch
            {
                try
                {
                    await db.Deleteable<LibraryRecycle>().Where(x => x.Id == recycleId).ExecuteCommandAsync();
                    if (recycleFolder != null && Directory.Exists(recycleFolder) && folder != null && !Directory.Exists(folder))
                    {
                        LibraryFileOps.MoveDirectory(recycleFolder, folder);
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
                Reason = reason,
                BatchId = batchId,
                CreatedAt = DateTime.Now
            }).ExecuteCommandAsync();

            await LogOperationAsync(batchId, "cleanup", remove.Id, remove.AwemeId, folder, recycleFolder ?? folder, "ok", remove.VideoTitle);
            return recycleFolder;
        }

        private static RootInfo FindRootAny(List<RootInfo> roots, string workFolder)
        {
            return roots
                .Where(x => IsUnder(workFolder, x.Root))
                .OrderByDescending(x => x.Root.Length)
                .FirstOrDefault();
        }

        public async Task<LibraryRecycleListDto> GetRecycleAsync(string batchId = null, bool includeRestored = false)
        {
            var all = await db.Queryable<LibraryRecycle>().OrderBy(x => x.CreatedAt, OrderByType.Desc).ToListAsync();
            var result = new LibraryRecycleListDto
            {
                Batches = all.GroupBy(x => x.BatchId)
                    .Select(g => new LibraryRecycleBatchDto
                    {
                        BatchId = g.Key,
                        Count = g.Count(),
                        RestoredCount = g.Count(x => x.Restored),
                        Reason = g.GroupBy(x => x.Reason).OrderByDescending(x => x.Count()).Select(x => x.Key).FirstOrDefault(),
                        CreatedAt = g.Min(x => x.CreatedAt)
                    })
                    .OrderByDescending(x => x.CreatedAt)
                    .Take(100)
                    .ToList()
            };

            IEnumerable<LibraryRecycle> items = all.Where(x => includeRestored || !x.Restored);
            if (!string.IsNullOrWhiteSpace(batchId))
            {
                items = items.Where(x => x.BatchId == batchId);
            }

            result.Items = items.Take(500).Select(ToRecycleItem).ToList();
            return result;
        }

        private static LibraryRecycleItemDto ToRecycleItem(LibraryRecycle x)
        {
            var restorable = !x.Restored && IsRecycleRestorable(x);
            return new LibraryRecycleItemDto
            {
                Id = x.Id,
                BatchId = x.BatchId,
                VideoId = x.VideoId,
                AwemeId = x.AwemeId,
                Title = x.Title,
                Author = x.Author,
                Type = ((VideoTypeEnum)x.ViedoType).ToString(),
                Reason = x.Reason,
                OldFolder = x.OldFolder,
                RecycleFolder = x.RecycleFolder,
                Restored = x.Restored,
                RestoredAt = x.RestoredAt,
                CreatedAt = x.CreatedAt,
                Restorable = restorable,
                StatusText = x.Restored ? "已恢复" : (restorable ? "可恢复" : "文件仍缺失")
            };
        }

        private static bool IsRecycleRestorable(LibraryRecycle x)
        {
            if (!string.IsNullOrWhiteSpace(x.RecycleFolder) && Directory.Exists(x.RecycleFolder))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(x.OldFolder) && Directory.Exists(x.OldFolder))
            {
                try
                {
                    return Directory.EnumerateFiles(x.OldFolder, "*", SearchOption.AllDirectories).Any();
                }
                catch
                {
                    return false;
                }
            }

            return false;
        }

        private async Task RestoreOneAsync(LibraryRecycle record, string newBatchId)
        {
            if (record.Restored)
            {
                throw new InvalidOperationException("该条目已恢复");
            }

            // 重复清理的恢复是撤销去重决定，保留副本仍在库中属正常情形，不判重；
            // 其余原因（缺失清理等）恢复前判重，避免与已重新入库的同一作品并存。
            if (!string.IsNullOrWhiteSpace(record.AwemeId) && !string.Equals(record.Reason, "duplicate", StringComparison.OrdinalIgnoreCase))
            {
                var already = await db.Queryable<DouyinVideo>()
                    .Where(x => x.AwemeId == record.AwemeId && x.Id != record.VideoId)
                    .AnyAsync();
                if (already)
                {
                    throw new InvalidOperationException("库中已有该作品的其他记录，无需恢复");
                }
            }

            var folder = record.OldFolder;
            var recycleFolderExists = !string.IsNullOrWhiteSpace(record.RecycleFolder) && Directory.Exists(record.RecycleFolder);
            var oldFolderExists = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder);
            if (recycleFolderExists)
            {
                if (oldFolderExists)
                {
                    throw new InvalidOperationException("原目录已存在，无法自动恢复");
                }

                LibraryFileOps.MoveDirectory(record.RecycleFolder, folder);
            }
            else if (string.IsNullOrWhiteSpace(record.RecycleFolder))
            {
                // 缺失记录清理时没有移动目录，要求原目录已重新出现且里面有文件
                if (!oldFolderExists)
                {
                    throw new InvalidOperationException("原目录仍不存在，文件仍缺失");
                }

                var hasFiles = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any();
                if (!hasFiles)
                {
                    throw new InvalidOperationException("原目录为空，文件仍缺失");
                }
            }
            else
            {
                throw new InvalidOperationException("回收目录不存在，文件仍缺失或已被手工移走");
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(record.RecordJson))
                {
                    var snapshot = JsonConvert.DeserializeObject<DouyinVideo>(record.RecordJson);
                    if (snapshot != null)
                    {
                        if (string.IsNullOrWhiteSpace(snapshot.Id))
                        {
                            snapshot.Id = string.IsNullOrWhiteSpace(record.VideoId) ? IdGener.GetLong().ToString() : record.VideoId;
                        }

                        var exists = await db.Queryable<DouyinVideo>().Where(x => x.Id == snapshot.Id).AnyAsync();
                        if (!exists)
                        {
                            await db.Insertable(snapshot).ExecuteCommandAsync();
                        }
                    }
                }

                // 删除对应抑制记录，让该作品可以正常同步
                await db.Deleteable<LibraryTombstone>().Where(x => x.BatchId == record.BatchId && x.AwemeId == record.AwemeId).ExecuteCommandAsync();
                record.Restored = true;
                record.RestoredAt = DateTime.Now;
                await db.Updateable(record).ExecuteCommandAsync();
                await LogOperationAsync(newBatchId, "restore", record.VideoId, record.AwemeId, record.RecycleFolder, folder, "ok", record.Title);
            }
            catch
            {
                if (recycleFolderExists && Directory.Exists(folder) && !Directory.Exists(record.RecycleFolder))
                {
                    try
                    {
                        LibraryFileOps.MoveDirectory(folder, record.RecycleFolder);
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Warning(ex, "恢复失败后回退回收目录失败：{Path}", folder);
                    }
                }

                throw;
            }
        }

        public async Task<LibraryRestoreResult> RestoreAsync(LibraryRecycleRestoreRequest request)
        {
            if (request == null || ((request.Ids == null || request.Ids.Count == 0) && string.IsNullOrWhiteSpace(request.BatchId)))
            {
                throw new ArgumentException("缺少要恢复的回收站条目");
            }

            return await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                var newBatchId = IdGener.GetLong().ToString();
                var result = new LibraryRestoreResult();
                List<LibraryRecycle> records;
                if (request.Ids != null && request.Ids.Count > 0)
                {
                    var ids = request.Ids.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
                    records = await db.Queryable<LibraryRecycle>().Where(x => !x.Restored && ids.Contains(x.Id)).ToListAsync();
                }
                else
                {
                    var batch = request.BatchId;
                    records = await db.Queryable<LibraryRecycle>().Where(x => !x.Restored && x.BatchId == batch).ToListAsync();
                }

                foreach (var record in records)
                {
                    var item = new LibraryRestoreItemResult { RecycleId = record.Id, Title = record.Title };
                    try
                    {
                        await RestoreOneAsync(record, newBatchId);
                        item.Success = true;
                        item.Message = "已恢复";
                        result.Restored++;
                    }
                    catch (Exception ex)
                    {
                        item.Success = false;
                        item.Message = ex.Message;
                        if (ex is InvalidOperationException)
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

                return result;
            });
        }

        /// <summary>
        /// 一键匹配恢复：遍历未恢复的回收站条目，回收目录还在、或原目录已重新出现且有文件的，自动恢复记录并解除抑制。
        /// </summary>
        public async Task<LibraryRestoreResult> AutoMatchRestoreAsync()
        {
            return await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                var newBatchId = IdGener.GetLong().ToString();
                var result = new LibraryRestoreResult();
                var records = await db.Queryable<LibraryRecycle>()
                    .Where(x => !x.Restored)
                    .OrderBy(x => x.CreatedAt, OrderByType.Asc)
                    .ToListAsync();
                foreach (var record in records)
                {
                    if (!IsRecycleRestorable(record))
                    {
                        result.Skipped++;
                        continue;
                    }

                    var item = new LibraryRestoreItemResult { RecycleId = record.Id, Title = record.Title };
                    try
                    {
                        await RestoreOneAsync(record, newBatchId);
                        item.Success = true;
                        item.Message = "已匹配并恢复";
                        result.Restored++;
                    }
                    catch (Exception ex)
                    {
                        item.Success = false;
                        item.Message = ex.Message;
                        if (ex is InvalidOperationException)
                        {
                            result.Skipped++;
                        }
                        else
                        {
                            result.Failed++;
                        }
                    }

                    if (result.Items.Count < 200)
                    {
                        result.Items.Add(item);
                    }
                }

                return result;
            });
        }

        #endregion

        #region 缺失文件清理

        public async Task<LibraryMissingScanDto> ScanMissingAsync()
        {
            var videos = await db.Queryable<DouyinVideo>().ToListAsync();
            var roots = await GetRootsAsync();
            var result = new LibraryMissingScanDto { TotalVideos = videos.Count };

            var distinctRoots = roots.GroupBy(x => x.Root, PathComparer).Select(g => g.First()).ToList();
            foreach (var root in distinctRoots)
            {
                var exists = Directory.Exists(root.Root);
                var hasEntries = false;
                if (exists)
                {
                    try
                    {
                        hasEntries = Directory.EnumerateFileSystemEntries(root.Root).Any();
                    }
                    catch
                    {
                        hasEntries = false;
                    }
                }

                result.RootStates.Add(new LibraryRootInfoDto
                {
                    Root = root.Root,
                    Type = root.Type.ToString(),
                    CookieId = root.CookieId,
                    Exists = exists,
                    Writable = exists && LibraryFileOps.ValidateWritable(root.Root, out _),
                    HasEntries = hasEntries
                });
            }

            if (distinctRoots.Count == 0 || !result.RootStates.Any(x => x.Exists && x.HasEntries))
            {
                result.Blocked = true;
                result.BlockReason = "没有任何保存根目录可用（不存在或为空），可能挂载盘未挂上。为避免误删，已拒绝清理。";
            }

            var missing = videos.Where(x => string.IsNullOrWhiteSpace(x.VideoSavePath) || !File.Exists(x.VideoSavePath)).ToList();
            result.MissingCount = missing.Count;
            result.BlankPathCount = missing.Count(x => string.IsNullOrWhiteSpace(x.VideoSavePath));
            result.Ratio = videos.Count == 0 ? 0 : Math.Round((double)missing.Count / videos.Count, 4);
            result.Items = missing
                .OrderByDescending(x => x.CreateTime)
                .Take(300)
                .Select(x => new LibraryMissingItemDto
                {
                    VideoId = x.Id,
                    AwemeId = x.AwemeId,
                    Title = x.VideoTitle,
                    Author = x.Author,
                    Type = x.ViedoType.ToString(),
                    VideoPath = x.VideoSavePath,
                    Folder = FolderOf(x.VideoSavePath),
                    FileSize = x.FileSize,
                    CreateTime = x.CreateTime,
                    SyncTime = x.SyncTime
                })
                .ToList();
            return result;
        }

        public async Task<string> CleanMissingAsync(LibraryCleanMissingRequest request, Action<int, int, string> progress, LibraryTaskControl control = null)
        {
            var scan = await ScanMissingAsync();
            if (scan.Blocked)
            {
                throw new ArgumentException(scan.BlockReason);
            }

            var allVideos = await db.Queryable<DouyinVideo>().ToListAsync();
            var missingAll = allVideos.Where(x => string.IsNullOrWhiteSpace(x.VideoSavePath) || !File.Exists(x.VideoSavePath)).ToList();
            HashSet<string> idFilter = null;
            if (request != null && !request.All && request.VideoIds != null && request.VideoIds.Count > 0)
            {
                idFilter = new HashSet<string>(request.VideoIds.Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.Ordinal);
            }

            var targets = missingAll.Where(x => idFilter == null || idFilter.Contains(x.Id)).ToList();
            if (targets.Count == 0)
            {
                return JsonConvert.SerializeObject(new LibraryBatchResultDto { Message = "没有需要清理的缺失记录" });
            }

            var ratio = allVideos.Count == 0 ? 0 : (double)missingAll.Count / allVideos.Count;
            if (ratio > 0.3 && !(request?.Confirmed ?? false))
            {
                throw new ArgumentException("文件缺失比例约 " + Math.Round(ratio * 100) + "%，超过三成。请确认挂载盘正常、文件确实丢失后，勾选“我已核对”再执行。");
            }

            return await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                await TryBackupDatabaseAsync("before_clean_missing");
                var batchId = IdGener.GetLong().ToString();
                var result = new LibraryBatchResultDto { BatchId = batchId, Total = targets.Count };
                var all = await db.Queryable<DouyinVideo>().ToListAsync();
                var byId = all.ToDictionary(x => x.Id);
                var roots = await GetRootsAsync();
                var setting = await GetSettingEntityAsync();
                var done = 0;
                foreach (var target in targets)
                {
                    if (control != null)
                    {
                        await control.CheckpointAsync();
                        if (control.IsStopRequested)
                        {
                            break;
                        }
                    }

                    done++;
                    if (!byId.TryGetValue(target.Id, out var remove))
                    {
                        result.Skipped++;
                        continue;
                    }

                    try
                    {
                        await CleanSingleVideoAsync(remove, all, roots, setting, batchId, "missing");
                        all.Remove(remove);
                        byId.Remove(remove.Id);
                        result.Cleaned++;
                        result.FreedBytes += remove.FileSize;
                    }
                    catch (Exception ex)
                    {
                        if (ex is InvalidOperationException)
                        {
                            result.Skipped++;
                        }
                        else
                        {
                            result.Failed++;
                        }

                        if (result.Items.Count < 200)
                        {
                            result.Items.Add(new LibraryCleanItemResult
                            {
                                VideoId = target.Id,
                                Title = target.VideoTitle,
                                Action = ex is InvalidOperationException ? "skipped" : "failed",
                                Message = ex.Message
                            });
                        }
                    }

                    if (done % 10 == 0 || done == targets.Count)
                    {
                        progress?.Invoke(targets.Count, done, "缺失记录清理 " + done + "/" + targets.Count);
                    }
                }

                result.Message = "缺失记录清理完成：清理 " + result.Cleaned + "，跳过 " + result.Skipped + "，失败 " + result.Failed;
                return JsonConvert.SerializeObject(result);
            });
        }

        #endregion

        #region 批量管理与后台迁移

        public async Task<LibraryVideoPageDto> QueryVideosAsync(LibraryVideoQueryRequest request)
        {
            request ??= new LibraryVideoQueryRequest();
            var pageIndex = Math.Max(1, request.PageIndex);
            var pageSize = Math.Clamp(request.PageSize, 1, 200);

            // 备注名（手工 > 抖音备注）参与关键词搜索与展示
            var remarks = await db.Queryable<FollowRemark>().OrderBy(x => x.UpdatedAt).ToListAsync();
            var remarkMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var follows = await db.Queryable<DouyinFollowed>()
                .Select(x => new DouyinFollowed { UperId = x.UperId, DouyinRemarkName = x.DouyinRemarkName, LastSyncTime = x.LastSyncTime })
                .ToListAsync();
            foreach (var follow in follows
                .Where(x => !string.IsNullOrWhiteSpace(x.UperId) && !string.IsNullOrWhiteSpace(x.DouyinRemarkName))
                .OrderBy(x => x.LastSyncTime))
            {
                remarkMap[follow.UperId] = follow.DouyinRemarkName.Trim();
            }

            foreach (var remark in remarks)
            {
                if (!string.IsNullOrWhiteSpace(remark.UperId) && !string.IsNullOrWhiteSpace(remark.RemarkName))
                {
                    remarkMap[remark.UperId] = remark.RemarkName.Trim();
                }
            }

            var query = db.Queryable<DouyinVideo>();
            if (!string.IsNullOrWhiteSpace(request.Keyword))
            {
                var keyword = request.Keyword.Trim();
                var remarkAuthorIds = remarkMap.Where(x => x.Value.Contains(keyword, StringComparison.OrdinalIgnoreCase)).Select(x => x.Key).ToList();
                query = query.Where(x => x.VideoTitle.Contains(keyword) || x.Author.Contains(keyword) || x.AwemeId.Contains(keyword)
                    || (x.AuthorId != null && remarkAuthorIds.Contains(x.AuthorId)));
            }

            if (!string.IsNullOrWhiteSpace(request.AuthorId))
            {
                var authorId = request.AuthorId.Trim();
                query = query.Where(x => x.AuthorId == authorId);
            }

            if (!string.IsNullOrWhiteSpace(request.Type) && Enum.TryParse<VideoTypeEnum>(NormalizeTypeName(request.Type), true, out var type))
            {
                query = query.Where(x => x.ViedoType == type);
            }

            if (request.DateFrom.HasValue)
            {
                var from = request.DateFrom.Value.Date;
                query = query.Where(x => x.CreateTime >= from);
            }

            if (request.DateTo.HasValue)
            {
                var to = request.DateTo.Value.Date.AddDays(1);
                query = query.Where(x => x.CreateTime < to);
            }

            var sortBy = (request.SortBy ?? "createTime").Trim().ToLowerInvariant();
            var desc = request.SortDesc;
            List<DouyinVideo> rows;
            int total;
            if (request.OnlyMissing)
            {
                var allRows = await query.ToListAsync();
                allRows = allRows.Where(x => string.IsNullOrWhiteSpace(x.VideoSavePath) || !File.Exists(x.VideoSavePath)).ToList();
                allRows = SortVideos(allRows, sortBy, desc).ToList();
                total = allRows.Count;
                rows = allRows.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToList();
            }
            else
            {
                total = await query.CountAsync();
                var ordered = sortBy switch
                {
                    "size" => desc ? query.OrderByDescending(x => x.FileSize) : query.OrderBy(x => x.FileSize),
                    "title" => desc ? query.OrderByDescending(x => x.VideoTitle) : query.OrderBy(x => x.VideoTitle),
                    _ => desc ? query.OrderByDescending(x => x.CreateTime) : query.OrderBy(x => x.CreateTime)
                };
                rows = await ordered.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToListAsync();
            }

            return new LibraryVideoPageDto
            {
                Total = total,
                PageIndex = pageIndex,
                PageSize = pageSize,
                Items = rows.Select(x =>
                {
                    var full = SafeFullPath(x.VideoSavePath);
                    remarkMap.TryGetValue(x.AuthorId ?? string.Empty, out var display);
                    return new LibraryVideoItemDto
                    {
                        VideoId = x.Id,
                        AwemeId = x.AwemeId,
                        Title = x.VideoTitle,
                        Author = x.Author,
                        AuthorDisplay = string.IsNullOrWhiteSpace(display) ? x.Author : display,
                        AuthorId = x.AuthorId,
                        Type = x.ViedoType.ToString(),
                        TypeName = TypeDisplayName(x.ViedoType),
                        Resolution = x.Resolution,
                        FileSize = x.FileSize,
                        CreateTime = x.CreateTime,
                        SyncTime = x.SyncTime,
                        VideoPath = x.VideoSavePath,
                        Folder = full == null ? null : Path.GetDirectoryName(full),
                        Missing = full == null || !File.Exists(full)
                    };
                }).ToList()
            };
        }

        private static IEnumerable<DouyinVideo> SortVideos(IEnumerable<DouyinVideo> rows, string sortBy, bool desc)
        {
            return sortBy switch
            {
                "size" => desc ? rows.OrderByDescending(x => x.FileSize) : rows.OrderBy(x => x.FileSize),
                "title" => desc ? rows.OrderByDescending(x => x.VideoTitle) : rows.OrderBy(x => x.VideoTitle),
                _ => desc ? rows.OrderByDescending(x => x.CreateTime) : rows.OrderBy(x => x.CreateTime)
            };
        }

        internal static string TypeDisplayName(VideoTypeEnum type)
        {
            return type switch
            {
                VideoTypeEnum.dy_collects => "收藏",
                VideoTypeEnum.dy_favorite => "喜欢",
                VideoTypeEnum.dy_follows => "关注",
                VideoTypeEnum.dy_mix => "合集",
                VideoTypeEnum.dy_series => "短剧",
                _ => type.ToString()
            };
        }

        public async Task<string> BatchDeleteAsync(List<string> videoIds, Action<int, int, string> progress, LibraryTaskControl control = null)
        {
            var ids = (videoIds ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            if (ids.Count == 0)
            {
                throw new ArgumentException("没有选择要删除的作品");
            }

            return await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                await TryBackupDatabaseAsync("before_batch_delete");
                var batchId = IdGener.GetLong().ToString();
                var all = await db.Queryable<DouyinVideo>().ToListAsync();
                var byId = all.ToDictionary(x => x.Id);
                var targets = ids.Where(x => byId.ContainsKey(x)).Select(x => byId[x]).ToList();
                var result = new LibraryBatchResultDto { BatchId = batchId, Total = targets.Count };
                var roots = await GetRootsAsync();
                var setting = await GetSettingEntityAsync();
                var done = 0;
                foreach (var remove in targets)
                {
                    if (control != null)
                    {
                        await control.CheckpointAsync();
                        if (control.IsStopRequested)
                        {
                            break;
                        }
                    }

                    done++;
                    try
                    {
                        await CleanSingleVideoAsync(remove, all, roots, setting, batchId, "batch_delete");
                        all.Remove(remove);
                        byId.Remove(remove.Id);
                        result.Cleaned++;
                        result.FreedBytes += remove.FileSize;
                    }
                    catch (Exception ex)
                    {
                        if (ex is InvalidOperationException)
                        {
                            result.Skipped++;
                        }
                        else
                        {
                            result.Failed++;
                        }

                        if (result.Items.Count < 200)
                        {
                            result.Items.Add(new LibraryCleanItemResult
                            {
                                VideoId = remove.Id,
                                Title = remove.VideoTitle,
                                Action = ex is InvalidOperationException ? "skipped" : "failed",
                                Message = ex.Message
                            });
                        }
                    }

                    if (done % 5 == 0 || done == targets.Count)
                    {
                        progress?.Invoke(targets.Count, done, "批量删除 " + done + "/" + targets.Count);
                    }
                }

                result.Message = "批量删除完成：清理 " + result.Cleaned + "，跳过 " + result.Skipped + "，失败 " + result.Failed;
                return JsonConvert.SerializeObject(result);
            });
        }

        /// <summary>
        /// 后台迁移：按当前下载设置的结构，把收藏、喜欢、关注的历史文件整理到统一下载根（或统一结构）。
        /// 逐条处理，单条失败不影响其它条目，结果写操作日志与任务表。
        /// </summary>
        public async Task<string> MigrateUnifiedAsync(Action<int, int, string> progress, LibraryTaskControl control = null)
        {
            var setting = await GetSettingEntityAsync();
            if (!setting.UnifiedRootEnabled)
            {
                throw new ArgumentException("尚未启用统一下载根，请先在“系统配置 > 存储位置”里启用并保存");
            }

            if (!LibraryFileOps.ValidateWritable(setting.UnifiedRootPath, out var error))
            {
                throw new ArgumentException(error);
            }

            var request = NormalizePlanRequest(new LibraryPlanRequest
            {
                Mode = setting.Layout,
                FileNameTemplate = string.Empty,
                UseSystemFileNameTemplate = true
            });
            return await DouyinVideoService.WithVideoMutationLockAsync(async () =>
            {
                await TryBackupDatabaseAsync("before_migrate");
                var batchId = IdGener.GetLong().ToString();
                var plan = await BuildPlanCoreAsync(request, null);
                var result = new LibraryApplyResult { BatchId = batchId };
                var byId = (await db.Queryable<DouyinVideo>().ToListAsync()).ToDictionary(x => x.Id);
                var ready = plan.Items.Where(x => x.Status == "ready").ToList();
                progress?.Invoke(ready.Count, 0, "共 " + plan.Items.Count + " 条记录，需要迁移 " + ready.Count + " 条");
                var done = 0;
                foreach (var item in ready)
                {
                    if (control != null)
                    {
                        await control.CheckpointAsync();
                        if (control.IsStopRequested)
                        {
                            break;
                        }
                    }

                    done++;
                    if (byId.TryGetValue(item.VideoId, out var video))
                    {
                        var outcome = await RelocateVideoAsync(video, item, batchId, "relocate");
                        if (outcome.Success)
                        {
                            result.Succeeded++;
                        }
                        else
                        {
                            result.Failed++;
                        }

                        if (result.Items.Count < 200)
                        {
                            result.Items.Add(outcome);
                        }
                    }

                    if (done % 5 == 0 || done == ready.Count)
                    {
                        progress?.Invoke(ready.Count, done, "历史文件迁移 " + done + "/" + ready.Count);
                    }
                }

                Serilog.Log.Information("[库管理] 历史文件迁移完成：成功 {Ok}，失败 {Fail}，跳过 {Skip}，批次 {Batch}", result.Succeeded, result.Failed, plan.SkipCount, batchId);
                return JsonConvert.SerializeObject(result);
            });
        }

        #endregion

        #region 关注备注名

        public async Task<List<FollowRemark>> GetFollowRemarksAsync(string mySelfId = null)
        {
            var query = db.Queryable<FollowRemark>();
            if (!string.IsNullOrWhiteSpace(mySelfId))
            {
                query = query.Where(x => x.mySelfId == mySelfId);
            }

            return await query.OrderBy(x => x.UperId).ToListAsync();
        }

        public async Task<int> SetFollowRemarkAsync(FollowRemarkSetRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.UperId))
            {
                throw new ArgumentException("缺少作者 ID");
            }

            var uperId = request.UperId.Trim();
            var remark = (request.RemarkName ?? string.Empty).Trim();
            if (remark.Length > 100)
            {
                remark = remark.Substring(0, 100);
            }

            var rows = await db.Queryable<FollowRemark>().Where(x => x.UperId == uperId).ToListAsync();
            var existing = rows.FirstOrDefault(x => string.Equals(x.mySelfId ?? string.Empty, request.mySelfId ?? string.Empty, StringComparison.Ordinal));
            if (string.IsNullOrWhiteSpace(remark))
            {
                if (existing != null)
                {
                    await db.Deleteable<FollowRemark>().Where(x => x.Id == existing.Id).ExecuteCommandAsync();
                }

                return 0;
            }

            if (existing == null)
            {
                await db.Insertable(new FollowRemark
                {
                    Id = IdGener.GetLong().ToString(),
                    UperId = uperId,
                    mySelfId = request.mySelfId,
                    RemarkName = remark,
                    UpdatedAt = DateTime.Now
                }).ExecuteCommandAsync();
            }
            else
            {
                existing.RemarkName = remark;
                existing.UpdatedAt = DateTime.Now;
                await db.Updateable(existing).ExecuteCommandAsync();
            }

            return await db.Queryable<DouyinVideo>().Where(x => x.AuthorId == uperId).CountAsync();
        }

        #endregion
    }
}
