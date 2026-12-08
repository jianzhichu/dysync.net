using ClockSnowFlake;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.repository;
using dy.net.utils;
using Serilog;
using SqlSugar;

namespace dy.net.service
{
    public class DouyinVideoService
    {

        private readonly ISqlSugarClient sqlSugarClient;

        private readonly DouyinVideoRepository _dyCollectVideoRepository;
        private readonly DouyinCookieRepository douyinCookieRepository;
        private readonly DouyinVideoStatisticsService videoStatisticsService;
        private static readonly SemaphoreSlim VideoMutationLock = new(1, 1);

        public DouyinVideoService(
            DouyinVideoRepository dyCollectVideoRepository,
            DouyinCookieRepository douyinCookieRepository,
            ISqlSugarClient sqlSugarClient,
            DouyinVideoStatisticsService videoStatisticsService)
        {
            _dyCollectVideoRepository = dyCollectVideoRepository;
            this.douyinCookieRepository = douyinCookieRepository;
            this.sqlSugarClient = sqlSugarClient;
            this.videoStatisticsService = videoStatisticsService;
        }


        public Task<int> QueueAutomaticAudioExportsAsync(DouyinCollectCate category, IEnumerable<string> awemeIds)
            => AudioExportQueue.EnqueueAutomaticAsync(sqlSugarClient, category, awemeIds);

        public async Task<bool> DeleteById(string Id)
        {
            return await WithVideoMutationLockAsync(async () =>
            {
                var video = await _dyCollectVideoRepository.GetByIdAsync(Id);
                if (video == null)
                    return false;

                return await _dyCollectVideoRepository.UseTranAsync(async () =>
                {
                    if (!await _dyCollectVideoRepository.DeleteByIdAsync(Id))
                        throw new InvalidOperationException($"视频删除失败：{Id}");
                    await videoStatisticsService.ApplyChangesAsync(new[] { video }, Array.Empty<DouyinVideo>());
                }, ex => Log.Error(ex, "删除视频及更新统计失败：VideoId={VideoId}", Id));
            });
        }

        public async Task<bool> BatchInsertOrUpdate(List<DouyinVideo> videos)
        {
            // 边界处理：传入列表为空直接返回成功
            if (videos == null || !videos.Any())
                return true;

            return await WithVideoMutationLockAsync(async () =>
            {
                // 1. 提取所有AwemeId（无需去重，用户保证无重复）
                videos = videos.GroupBy(v => v.AwemeId).Select(g => g.Last()).ToList();
                var allAwemeIds = videos.Select(v => v.AwemeId).ToList();

            // 2. 查询数据库中已存在的视频记录（用于后续更新）
                var existingVideos = await _dyCollectVideoRepository
                    .Query(x => allAwemeIds.Contains(x.AwemeId))
                    .ToListAsync();
                var oldStatisticSnapshots = existingVideos.Select(CloneStatisticFields).ToList();

            // 3. 分拆数据集：不存在的（插入）、已存在的（更新）
                var existingAwemeIdSet = existingVideos.Select(v => v.AwemeId).ToHashSet();
                var videosToInsert = videos
                    .Where(v => !existingAwemeIdSet.Contains(v.AwemeId))
                    .ToList();
                var videosToUpdate = videos
                    .Where(v => existingAwemeIdSet.Contains(v.AwemeId))
                    .ToList();

            // 4. 事务包裹：确保插入/更新原子性
                var transaction = await _dyCollectVideoRepository.UseTranAsync(async () =>
                {
                    int insertedCount = 0;
                    int updatedCount = 0;

               // 5. 批量插入新记录
                    if (videosToInsert.Any())
                    {
                        insertedCount = await _dyCollectVideoRepository.InsertRangeAsync(videosToInsert);
                        if (insertedCount != videosToInsert.Count)
                            throw new InvalidOperationException($"视频批量新增数量不一致：期望 {videosToInsert.Count}，实际 {insertedCount}");
                    }

               // 6. 批量更新已存在记录（核心逻辑）
                    if (videosToUpdate.Any())
                    {
                   // 建立AwemeId与待更新数据的映射（O(1)匹配效率）
                        var updateMap = videosToUpdate.ToDictionary(v => v.AwemeId);

                   // 遍历已存在实体，赋值需要更新的字段
                        foreach (var existingVideo in existingVideos)
                        {
                            if (updateMap.TryGetValue(existingVideo.AwemeId, out var updateData))
                            {
                                existingVideo.VideoSavePath = updateData.VideoSavePath;
                                existingVideo.VideoCoverSavePath = updateData.VideoCoverSavePath;
                                existingVideo.ViedoType = updateData.ViedoType;
                                existingVideo.FileHash = updateData.FileHash;
                                existingVideo.FileSize = updateData.FileSize;
                                existingVideo.VideoTitle = updateData.VideoTitle;
                                existingVideo.CateId = updateData.CateId;
                                existingVideo.CateXId = updateData.CateXId;
                                existingVideo.CookieId = updateData.CookieId;
                                existingVideo.SyncTime = updateData.SyncTime;
                            }
                        }
                    // 批量更新数据库
                        updatedCount = await _dyCollectVideoRepository.UpdateRangeAsync(existingVideos);
                    }

                    await videoStatisticsService.ApplyChangesAsync(
                        oldStatisticSnapshots,
                        videosToInsert.Concat(existingVideos));
                }, ex =>
                {
                    Serilog.Log.Error(ex, "批量插入/更新抖音视频失败，AwemeIds：{AwemeIds}", string.Join(",", allAwemeIds));
                });
                return transaction;
            });
        }

        public async Task<bool> UpdateOne(DouyinVideo video)
        {
            if (video == null)
                return false;

            return await WithVideoMutationLockAsync(async () =>
            {
                var oldVideo = await _dyCollectVideoRepository.GetByIdAsync(video.Id);
                if (oldVideo == null)
                    return false;

                return await _dyCollectVideoRepository.UseTranAsync(async () =>
                {
                    // MySQL 对“值未变化”的 UPDATE 可能返回 0，不能据此判断事务失败。
                    await _dyCollectVideoRepository.UpdateAsync(video);
                    await videoStatisticsService.ApplyChangesAsync(new[] { oldVideo }, new[] { video });
                }, ex => Log.Error(ex, "更新视频及统计失败：VideoId={VideoId}", video.Id));
            });
        }

        public async Task<VideoStaticsDto> GetStatics()
        {
            return await videoStatisticsService.GetStaticsAsync();
        }

        public async Task<(List<VideoStaticsItemDto> list, int totalCount)> GetAuthorStaticsPagedAsync(
            int pageIndex,
            int pageSize)
        {
            pageIndex = Math.Max(1, pageIndex);
            pageSize = Math.Clamp(pageSize, 10, 100);
            return await videoStatisticsService.GetAuthorsPagedAsync(pageIndex, pageSize);
        }

        public async Task<(List<VideoStaticsItemDto> list, int totalCount)> SearchAuthorOptionsAsync(
            string keyword,
            int take = 10)
        {
            take = Math.Clamp(take, 1, 10);
            return await videoStatisticsService.GetAuthorsPagedAsync(1, take, keyword?.Trim());
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="awemeId"></param>
        /// <returns></returns>
        public async Task<DouyinVideo> GetByAwemeId(string awemeId)
        {
            return await _dyCollectVideoRepository.GetFirstAsync(x => x.AwemeId == awemeId);
        }

        internal async Task<List<DouyinVideo>> GetByAwemeIds(IEnumerable<string> awemeIds)
        {
            var ids = awemeIds?
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct()
                .ToList() ?? new List<string>();

            if (!ids.Any())
            {
                return new List<DouyinVideo>();
            }

            return await _dyCollectVideoRepository.GetListAsync(x => ids.Contains(x.AwemeId));
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        public async Task<(List<DouyinVideo> list, int totalCount)> GetPagedAsync(DouyinVideoPageRequestDto dto)
        {
            return await _dyCollectVideoRepository.GetPagedAsync(dto);
        }

        public async Task<(List<DouyinVideo> list, int totalCount)> GetAuthorVideosPagedAsync(
            string authorId,
            string authorName,
            int pageIndex,
            int pageSize,
            string title = null,
            string tag1 = null)
        {
            pageIndex = Math.Max(1, pageIndex);
            pageSize = Math.Clamp(pageSize, 1, 100);
            return await _dyCollectVideoRepository.GetAuthorVideosPagedAsync(
                authorId, authorName, pageIndex, pageSize, title, tag1);
        }

        public async Task<List<AuthorVideoTagDto>> GetAuthorVideoTagsAsync(string authorId, string authorName)
        {
            return await _dyCollectVideoRepository.GetAuthorVideoTagsAsync(authorId, authorName);
        }

        public async Task<List<DouyinVideo>> GetAllAsync()
        {
            return await _dyCollectVideoRepository.GetAllAsync();
        }

        /// <summary>
        /// 「我的抖音」信息流
        /// </summary>
        public async Task<(List<DouyinFeedItemDto> list, int totalCount)> GetFeedAsync(DouyinFeedRequestDto dto)
        {
            dto ??= new DouyinFeedRequestDto();
            dto.PageIndex = Math.Max(1, dto.PageIndex);
            dto.PageSize = Math.Clamp(dto.PageSize, 1, 60);
            dto.Keyword = dto.Keyword?.Trim();

            var (videos, totalCount) = await _dyCollectVideoRepository.GetFeedPagedAsync(dto);
            var list = videos.Select(video =>
            {
                var type = DouyinFeedTypes.FromVideoType(video.ViedoType);
                return new DouyinFeedItemDto
                {
                    Id = video.Id,
                    Title = video.VideoTitle,
                    Author = video.Author,
                    AuthorId = video.AuthorId,
                    Type = type,
                    TypeName = DouyinFeedTypes.GetName(type),
                    CreateTime = video.CreateTime,
                    SyncTime = video.SyncTime,
                    Resolution = video.Resolution,
                    FileSize = video.FileSize,
                    IsImagePost = video.IsMergeVideo == 1
                };
            }).ToList();
            return (list, totalCount);
        }

        /// <summary>
        /// 「我的抖音」页头部的账号列表和各分类数量
        /// </summary>
        public async Task<DouyinFeedSummaryDto> GetFeedSummaryAsync(string cookieId, string authorId = null)
        {
            var counts = await _dyCollectVideoRepository.GetFeedTypeCountsAsync(cookieId, authorId);
            int Count(string type) => counts
                .Where(x => DouyinFeedTypes.FromVideoType(x.Key) == type)
                .Sum(x => x.Value);

            var cookies = await douyinCookieRepository.GetAllAsync();
            return new DouyinFeedSummaryDto
            {
                Accounts = cookies
                    .Select(x => new DouyinFeedAccountDto { Id = x.Id, Name = x.UserName })
                    .ToList(),
                Total = counts.Values.Sum(),
                Favorite = Count(DouyinFeedTypes.Favorite),
                Collect = Count(DouyinFeedTypes.Collect),
                Follow = Count(DouyinFeedTypes.Follow),
                Mix = Count(DouyinFeedTypes.Mix),
                Series = Count(DouyinFeedTypes.Series),
                Authors = await _dyCollectVideoRepository.GetFeedAuthorCountAsync(cookieId)
            };
        }

        /// <summary>
        /// 「我的抖音」博主列表：每个博主本地有多少个可播放的视频
        /// </summary>
        public async Task<(List<DouyinFeedAuthorDto> list, int totalCount)> GetFeedAuthorsAsync(DouyinFeedAuthorRequestDto dto)
        {
            dto ??= new DouyinFeedAuthorRequestDto();
            dto.PageIndex = Math.Max(1, dto.PageIndex);
            dto.PageSize = Math.Clamp(dto.PageSize, 1, 60);

            IEnumerable<DouyinFeedAuthorDto> authors = await _dyCollectVideoRepository.GetFeedAuthorsAsync(dto.CookieId);

            var keyword = dto.Keyword?.Trim();
            if (!string.IsNullOrEmpty(keyword))
            {
                authors = authors.Where(x =>
                    x.Name != null && x.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            }

            switch ((dto.Order ?? string.Empty).ToLowerInvariant())
            {
                case "latest":
                    authors = authors.OrderByDescending(x => x.LatestSyncTime).ThenBy(x => x.AuthorId, StringComparer.Ordinal);
                    break;
                case "name":
                    authors = authors.OrderBy(x => x.Name ?? string.Empty, StringComparer.CurrentCulture).ThenBy(x => x.AuthorId, StringComparer.Ordinal);
                    break;
                default:
                    authors = authors.OrderByDescending(x => x.Count).ThenBy(x => x.AuthorId, StringComparer.Ordinal);
                    break;
            }

            var all = authors.ToList();
            var page = all.Skip((dto.PageIndex - 1) * dto.PageSize).Take(dto.PageSize).ToList();
            return (page, all.Count);
        }

        /// <summary>
        /// 关注的博主的视频如果配置为视频标题作为文件名，生成文件名
        /// </summary>
        /// <param name="AuthorId"></param>
        /// <param name="ViedoNameSimplify"></param>
        /// <returns></returns>
        public (string, string) GetUperLastViedoFileName(string AuthorId, string ViedoNameSimplify)
        {

            return _dyCollectVideoRepository.GetUperLastViedoFileName(AuthorId, ViedoNameSimplify);
        }

        /// <summary>
        /// 根据ID获取视频信息
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        public async Task<DouyinVideo> GetById(string id)
        {
            return await _dyCollectVideoRepository.GetByIdAsync(id);
        }

        /// <summary>
        /// 重新下载选中的视频
        /// </summary>
        /// <param name="dto">重新下载请求DTO（包含待处理视频ID列表）</param>
        /// <returns>是否执行成功（true=流程执行完成，false=无有效数据或执行失败）</returns>
        /// <exception cref="ArgumentNullException">DTO或ID列表为空时抛出</exception>
        /// <exception cref="IOException">文件操作失败时抛出（可根据业务调整处理方式）</exception>
        public async Task<bool> ReDownloadViedoAsync(ReDownViedoDto dto, bool forever = false)
        {
            // 1. 严格参数校验（避免无效流程）
            if (dto == null)
                throw new ArgumentNullException(nameof(dto), "重新下载请求DTO不能为空");
            if (dto.Ids == null || !dto.Ids.Any())
            {
                Serilog.Log.Error("重新下载视频失败：待处理视频ID列表为空");
                return false;
            }

            // 2. 查询有效视频记录（去重+非空校验，避免无效处理）
            var videoIds = dto.Ids.Distinct().ToList(); // 去重，减少数据库查询和操作
            var videos = await _dyCollectVideoRepository.GetByIds(videoIds);
            if (videos == null || !videos.Any())
            {
                Serilog.Log.Information("未查询到有效视频记录：Ids={0}", string.Join(",", videoIds));
                return false;
            }

            // 3. 构建重新下载记录（提前准备数据，避免事务内耗时操作）
            var reDownList = new List<DouyinReDownload>();
            var filePathsToDelete = new List<(string path, bool onlyImgOrMp3)>(); // 收集待删除文件路径，统一处理

            foreach (var video in videos)
            {
                // 跳过无保存路径的视频（避免无效文件操作）
                if (string.IsNullOrWhiteSpace(video.VideoSavePath))
                {
                    Serilog.Log.Information("视频无保存路径，跳过文件删除：VideoId={0}", video.Id);
                    continue;
                }

                // 构建重新下载记录
                reDownList.Add(new DouyinReDownload
                {
                    Id = IdGener.GetLong().ToString(),
                    CreateTime = DateTime.UtcNow, // 统一使用UTC时间，避免时区问题
                    Status = 0, // 0=待下载（建议用枚举替代魔法值）
                    SavePath = video.VideoSavePath,
                    ViedoId = video.AwemeId,
                    CookieId = video.CookieId
                });

                filePathsToDelete.Add((video.VideoSavePath, video.OnlyImgOrOnlyMp3));
            }

            // 无有效重新下载记录时直接返回
            if (!reDownList.Any())
            {
                Serilog.Log.Information("无有效重新下载记录需要创建：VideoIds={0}", string.Join(",", videoIds));
                return false;
            }

            try
            {
                // 4. 数据库操作（事务保证一致性：创建重新下载记录 + 删除原视频记录必须同时成功/失败）
                var transactionResult = await WithVideoMutationLockAsync(() =>
                    _dyCollectVideoRepository.UseTranAsync(async () =>
                    {
                        // 4.1 批量插入重新下载记录（SqlSugar批量插入效率更高）
                        _dyCollectVideoRepository.InsertReDowns(reDownList);
                        // 4.2 批量删除原视频记录并同步扣减统计
                        var actualDeleteIds = videos.Select(v => v.Id).ToList();
                        var deletedCount = await _dyCollectVideoRepository.DeleteByIdsAsync(actualDeleteIds);
                        if (deletedCount != videos.Count)
                            throw new InvalidOperationException($"视频批量删除数量不一致：期望 {videos.Count}，实际 {deletedCount}");
                        await videoStatisticsService.ApplyChangesAsync(videos, Array.Empty<DouyinVideo>());
                        if (!forever)
                        {
                            // Re-download must invalidate category boundaries, otherwise historical
                            // items are invisible to custom folders and get picked up by default collection.
                            var categoryIds = videos.Select(x => x.CateId).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
                            var accountIds = videos.Where(x => x.ViedoType is VideoTypeEnum.dy_collects or VideoTypeEnum.dy_custom_collect)
                                .Select(x => x.CookieId).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
                            if (accountIds.Count > 0)
                            {
                                var customIds = await sqlSugarClient.Queryable<DouyinCollectCate>()
                                    .Where(x => accountIds.Contains(x.CookieId) && x.CateType == VideoTypeEnum.dy_custom_collect && x.Sync)
                                    .Select(x => x.Id).ToListAsync();
                                categoryIds.AddRange(customIds);
                            }
                            await new DouyinCollectCateRepository(sqlSugarClient).RestartSyncScanAsync(categoryIds.Distinct().ToList());
                        }
                    }, e =>
                    {
                        Serilog.Log.Error(e, "数据库事务执行失败：Ids={0}", string.Join(",", videoIds));
                    }));


                if (!transactionResult)
                {
                    Serilog.Log.Error(
                        "数据库事务失败，取消删除磁盘文件"
                    );

                    return false;
                }
                // 5. 文件删除（非事务操作，失败不回滚数据库，可根据业务调整）
                // 采用异步文件操作，避免同步IO阻塞线程（需.NET 5+支持）
                foreach (var video in filePathsToDelete)
                {
                    try
                    {
                        // 数据库中的路径可能来自升级前的旧配置，删除前必须重新校验。
                        var safePath = UserPathGuard.ValidateFile(video.path, "视频保存路径", mustExist: false);

                        if (File.Exists(safePath))
                        {
                            File.Delete(safePath);
                            Serilog.Log.Information("视频文件删除成功：Path={0}", safePath);

                            if (!video.onlyImgOrMp3)//如果是纯图片或纯音频文件，则不删除所在文件夹
                            {
                                //检查这个路径所在文件夹是否还有其他视频文件，如果没有则删除这个文件夹
                                var dir = Path.GetDirectoryName(safePath);

                                if (!string.IsNullOrWhiteSpace(dir) &&
                                   Directory.Exists(dir) &&
                                   !Directory
                                       .EnumerateFileSystemEntries(dir)
                                       .Any())
                                {
                                    Directory.Delete(
                                        dir,
                                        recursive: false
                                    );
                                }
                            }
                        }
                        else
                        {
                            Serilog.Log.Error("视频文件不存在，跳过删除：Path={0}", video);
                        }
                    }
                    catch (UserPathException ex)
                    {
                        Serilog.Log.Warning("跳过不在授权目录内的视频文件删除：{Reason}", ex.Message);
                    }
                    catch (IOException ex)
                    {
                        Serilog.Log.Error(ex, "视频文件删除失败：Path={0}", video);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        Serilog.Log.Error(ex, "没有权限删除视频文件：Path={0}", video);
                    }
                }

                //var CookieIds = reDownList.Select(x => x.CookieId).Distinct();
                //foreach (var ck in CookieIds)
                //{
                //    var cookie = douyinCookieRepository.GetById(ck);
                //    if (cookie == null)
                //        continue;
                //    var viedoTypes = videos.Where(x => x.CookieId == ck).Select(x => x.ViedoType).Distinct();

                //    //if (viedoTypes != null && viedoTypes.Any())
                //    //{
                //    //    foreach (VideoTypeEnum item in viedoTypes)
                //    //    {
                //    //        switch (item)
                //    //        {
                //    //            case VideoTypeEnum.dy_favorite:
                //    //                cookie.FavHasSyncd = 0;
                //    //                break;
                //    //            case VideoTypeEnum.dy_collects:
                //    //                cookie.CollHasSyncd = 0;
                //    //                break;
                //    //            case VideoTypeEnum.dy_follows:
                //    //                cookie.UperSyncd = 0;
                //    //                break;
                //    //            case VideoTypeEnum.ImageVideo:
                //    //                break;
                //    //            default:
                //    //                break;
                //    //        }
                //    //    }
                //    //}
                //    await douyinCookieRepository.UpdateAsync(cookie);

                //}
                if (!forever)
                    Serilog.Log.Information("重新下载视频流程执行完成：成功创建{0}条重新下载记录，删除{1}个文件,等待重新下载...", reDownList.Count, filePathsToDelete.Count);
                return true;
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "重新下载视频执行失败：Ids={0}", string.Join(",", videoIds));
                return false;
            }
        }



        public async Task<List<DouyinVideoTopDto>> GetLastSyncTop(int top = 5)
        {
            return await _dyCollectVideoRepository.GetTopsOrderBySyncTime(top);
        }
        /// <summary>
        /// 
        /// </summary>
        /// <returns></returns>
        public async Task<List<VideoChartItemDto>> GetChartData(int day = 7)
        {

            var date = DateTime.Now.AddDays(-day);
            var list = await _dyCollectVideoRepository.GetListAsync(x => x.SyncTime > date);

            var resultData = list.GroupBy(x => x.SyncTime.ToString("yyyyMMdd")).Select(g => new VideoChartItemDto
            {
                Date = g.Key,
                Collect = g.Count(x => x.ViedoType == VideoTypeEnum.dy_collects || x.ViedoType == VideoTypeEnum.dy_custom_collect),
                Favorite = g.Count(x => x.ViedoType == VideoTypeEnum.dy_favorite),
                Follow = g.Count(x => x.ViedoType == VideoTypeEnum.dy_follows),
                Graphic = g.Count(x => string.IsNullOrEmpty(x.FileHash)),
                Mix = g.Count(x => x.ViedoType == VideoTypeEnum.dy_mix),
                Series = g.Count(x => x.ViedoType == VideoTypeEnum.dy_series),
            }).OrderBy(x=>x.Date)
              .ToList();
            return resultData;
        }

        /// <summary>
        /// 删除无效记录（记录存在，用户手动把目录下的视频删了的情况，视频记录依然存在）
        /// </summary>
        /// <returns></returns>
        public async Task<List<DeleteInvalidVideoDto>> DeleteInvalidVideo()
        {
            var videos = await _dyCollectVideoRepository.GetAllAsync();
            List<DeleteInvalidVideoDto> vList = new List<DeleteInvalidVideoDto>();

            List<string> douyinVideoIds = new List<string>();
            List<DouyinVideo> videosToDelete = new List<DouyinVideo>();
            foreach (var v in videos)
            {
                if (!File.Exists(v.VideoSavePath))
                {
                    douyinVideoIds.Add(v.Id);
                    videosToDelete.Add(v);
                    vList.Add(new DeleteInvalidVideoDto { AwId = v.AwemeId, Title = v.VideoTitle, Path = v.VideoSavePath });
                }
            }

            if (douyinVideoIds.Any())
            {
                await WithVideoMutationLockAsync(() =>
                    _dyCollectVideoRepository.UseTranAsync(async () =>
                    {
                        var deletedCount = await _dyCollectVideoRepository.DeleteByIdsAsync(douyinVideoIds);
                        if (deletedCount != videosToDelete.Count)
                            throw new InvalidOperationException($"无效视频删除数量不一致：期望 {videosToDelete.Count}，实际 {deletedCount}");
                        await videoStatisticsService.ApplyChangesAsync(videosToDelete, Array.Empty<DouyinVideo>());
                    }, ex => Log.Error(ex, "删除无效视频及更新统计失败，数量={Count}", videosToDelete.Count)));
            }

            return vList;
        }

        /// <summary>
        /// 根据博主ID获取视频列表
        /// </summary>
        /// <param name="uperUid"></param>
        /// <returns></returns>
        internal async Task<List<DouyinVideo>> GetByAuthorId(string uperUid)
        {
            return await _dyCollectVideoRepository.GetListAsync(x => x.DyUserId == uperUid);
        }


        internal async Task<int> AddDeleteVideo(List<DouyinVideo> videos)
        {
            var deletes = videos.Select(video => new DouyinVideoDelete
            {
                ViedoId = video.AwemeId,
                VideoTitle = video.VideoTitle,
                VideoSavePath = video.VideoSavePath,
                Id = IdGener.GetLong().ToString(),
                DeleteTime = DateTime.Now
            })?.ToList();

            return await sqlSugarClient.Insertable<DouyinVideoDelete>(deletes).ExecuteCommandAsync();
        }

        /// <summary>
        /// 彻底删除视频
        /// </summary>
        /// <param name="Ids"></param>
        /// <returns></returns>
        public async Task<bool> RealDeleteVideos(List<string> Ids)
        {
            if (Ids == null || !Ids.Any())
                return false;
            var videos = await _dyCollectVideoRepository.GetListAsync(x => Ids.Contains(x.Id));

            if (videos != null && videos.Count > 0)
            {
                if (videos.Count <= 30)
                {
                    var result = await ReDownloadViedoAsync(new ReDownViedoDto { Ids = videos.Select(x => x.Id)?.ToList() }, true);
                    if (result)
                    {
                        //加入删除逻辑
                        var deletes = await AddDeleteVideo(videos);
                        Serilog.Log.Information($"批量永久删除博主{videos.FirstOrDefault()?.Author}，共{deletes}条记录");
                        return true;
                    }
                    else
                    {
                        Serilog.Log.Error($"批量删除{videos.FirstOrDefault()?.Author}视频失败");
                        return false;
                    }
                }
                else
                {
                    Task.Run(async () =>
                    {
                        var result = await ReDownloadViedoAsync(new ReDownViedoDto { Ids = videos.Select(x => x.Id)?.ToList() }, true);
                        if (result)
                        {
                            //加入删除逻辑
                            var deletes = await AddDeleteVideo(videos);
                            Serilog.Log.Information($"批量永久删除博主{videos.FirstOrDefault()?.Author}，{deletes}条记录");
                        }
                        else
                        {
                            Serilog.Log.Error($"批量删除{videos.FirstOrDefault()?.Author}视频失败");
                        }
                    });
                    return true;
                }
            }
            else
            {
                Serilog.Log.Error($"没有查询到可删除的视频");
                return false;
            }

        }

        /// <summary>
        /// 
        /// </summary>
        /// <returns></returns>
        public async Task<bool> HandOldFolderVideos()
        {
            // 1. 查询目标数据
            var list = await _dyCollectVideoRepository.GetListAsync(x => x.ViedoType == VideoTypeEnum.dy_favorite || x.ViedoType == VideoTypeEnum.dy_collects);
            // 缓存已处理的「Tag1+下一级文件夹」组合（避免重复移动）
            var processedFolderPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in list)
            {
                // 跳过空值（Tag1/Author为空）
                if (string.IsNullOrEmpty(item.Tag1) || string.IsNullOrEmpty(item.Author))
                {
                    Log.Information($"跳过：Tag1/Author为空，ItemId={item.Id}");
                    continue;
                }

                try
                {
                    // 2. 标准化路径 + 拆分路径层级（核心：精准定位Tag1和其下一级文件夹）
                    string oldVideoPath;
                    try
                    {
                        oldVideoPath = UserPathGuard.ValidateFile(
                            item.VideoSavePath, "视频保存路径", mustExist: false);
                    }
                    catch (UserPathException ex)
                    {
                        Log.Warning("跳过不安全的旧目录整理：{Reason}", ex.Message);
                        continue;
                    }
                    // 统一分隔符为/，方便拆分层级
                    string standardPath = oldVideoPath.Replace('\\', '/').Trim('/');
                    string[] pathSegments = standardPath.Split('/'); // 拆分结果：["app","collect","校园教育","期末复习xxx","文件.mp4"]

                    // 2.1 找到Tag1在路径中的索引（比如"校园教育"的索引是2）
                    int tag1Index = Array.IndexOf(pathSegments, item.Tag1);
                    if (tag1Index == -1 || tag1Index + 1 >= pathSegments.Length - 1)
                    {
                        Log.Information($"跳过：无Tag1下一级文件夹，Path={oldVideoPath}，Tag1={item.Tag1}");
                        continue;
                    }

                    // 2.2 解析核心路径（关键！）
                    string tag1FolderRelative = string.Join("/", pathSegments.Take(tag1Index + 1)); // Tag1根目录（相对）：app/collect/校园教育
                                                                                                    // Tag1根目录完整路径（如 D:/app/collect/校园教育 或 /app/collect/校园教育）
                    string tag1RootFolderFull = Path.GetFullPath(
                        Path.Combine(Path.GetPathRoot(oldVideoPath) ?? "",
                        tag1FolderRelative.Replace('/', Path.DirectorySeparatorChar))
                    );
                    string tag1NextLevelFolderName = pathSegments[tag1Index + 1]; // Tag1下一级文件夹名：期末复习xxx
                                                                                  // Tag1下一级文件夹完整路径：app/collect/校园教育/期末复习xxx
                    string tag1NextLevelFolderFull = Path.GetFullPath(
                        Path.Combine(tag1RootFolderFull, tag1NextLevelFolderName)
                    );

                    // 2.3 拼接新路径（替换Tag1为Author，保留下一级文件夹名）
                    // 新Author根目录完整路径：app/collect/张三
                    string authorRootFolderFull = tag1RootFolderFull.Replace(item.Tag1, item.Author);
                    // 新的下一级文件夹完整路径：app/collect/张三/期末复习xxx
                    string authorNextLevelFolderFull = Path.GetFullPath(
                        Path.Combine(authorRootFolderFull, tag1NextLevelFolderName)
                    );

                    try
                    {
                        // Tag1 和 Author 来自抖音数据，拼接后必须确认仍在应用授权目录内。
                        tag1RootFolderFull = UserPathGuard.ValidateDirectory(
                            tag1RootFolderFull, "Tag1目录", mustExist: false);
                        authorNextLevelFolderFull = UserPathGuard.ValidateDirectory(
                            authorNextLevelFolderFull, "目标目录", mustExist: false);
                    }
                    catch (UserPathException ex)
                    {
                        Log.Warning("跳过不安全的旧目录整理：{Reason}", ex.Message);
                        continue;
                    }

                    // 2.4 防重复处理（Tag1下一级文件夹已处理则跳过）
                    string folderPairKey = $"{tag1NextLevelFolderFull}|{authorNextLevelFolderFull}";
                    if (processedFolderPairs.Contains(folderPairKey))
                    {
                        Log.Information($"跳过：下一级文件夹已处理，Key={folderPairKey}");
                        continue;
                    }

                    // 3. 核心判断：检查Tag1的下一级文件夹是否有文件（而非Tag1根目录）
                    if (!Directory.Exists(tag1NextLevelFolderFull))
                    {
                        Log.Warning($"跳过：Tag1下一级文件夹不存在，Path={tag1NextLevelFolderFull}");
                        continue;
                    }
                    string[] nextLevelFiles = Directory.GetFiles(tag1NextLevelFolderFull); // 非递归，只查该文件夹下的文件
                    if (nextLevelFiles.Length == 0)
                    {
                        Log.Information($"跳过：Tag1下一级文件夹无文件，Path={tag1NextLevelFolderFull}");
                        processedFolderPairs.Add(folderPairKey);
                        continue;
                    }

                    // 4. 移动Tag1的下一级文件夹（保留文件夹名，整体移动到Author目录下）
                    // 4.1 确保新Author目录存在
                    Directory.CreateDirectory(authorRootFolderFull);

                    // 4.2 目标文件夹已存在则跳过（如需覆盖，可删除此行+添加Directory.Delete(authorNextLevelFolderFull, true)）
                    if (Directory.Exists(authorNextLevelFolderFull))
                    {
                        Log.Information($"跳过：目标下一级文件夹已存在，Path={authorNextLevelFolderFull}");
                        processedFolderPairs.Add(folderPairKey);
                        continue;
                    }

                    // 4.3 移动整个下一级文件夹（保留名称和内部所有文件）
                    Directory.Move(tag1NextLevelFolderFull, authorNextLevelFolderFull);
                    Log.Information($"移动Tag1下一级文件夹成功：{tag1NextLevelFolderFull} → {authorNextLevelFolderFull}");

                    // 5. 关键新增：检查Tag1根目录是否为空，为空则删除
                    if (Directory.Exists(tag1RootFolderFull))
                    {
                        // 检查Tag1根目录下是否还有任何文件/文件夹
                        bool isTag1RootEmpty = !Directory.EnumerateFileSystemEntries(tag1RootFolderFull).Any();
                        if (isTag1RootEmpty)
                        {
                            Directory.Delete(tag1RootFolderFull, false); // false=仅删除空目录，避免误删
                            Log.Information($"删除空Tag1根目录：{tag1RootFolderFull}");
                        }
                        else
                        {
                            Log.Information($"Tag1根目录非空，不删除：{tag1RootFolderFull}");
                        }
                    }

                    // 标记已处理
                    processedFolderPairs.Add(folderPairKey);

                    // 6. 更新当前Item的视频路径（替换Tag1为Author，保留后续层级）
                    string newVideoPath = oldVideoPath.Replace(item.Tag1, item.Author);
                    item.VideoSavePath = newVideoPath;
                    Log.Information($"更新Item路径：{oldVideoPath} → {newVideoPath}");
                }
                catch (IOException ex)
                {
                    Log.Error(ex, $"移动失败（IO异常），ItemId={item.Id}，Path={item.VideoSavePath}");
                }
                catch (UnauthorizedAccessException ex)
                {
                    Log.Error(ex, $"删除/移动失败（权限不足），ItemId={item.Id}，Path={item.VideoSavePath}");
                }
                catch (Exception ex)
                {
                    Log.Error(ex, $"处理失败（未知错误），ItemId={item.Id}，Path={item.VideoSavePath}");
                }
            }

            // 批量更新数据库
            if (list.Any())
            {
                var updated = await BatchInsertOrUpdate(list);
                if (updated)
                {
                    Log.Information($"批量更新数据库完成，共处理{list.Count}条数据");
                }
                else
                {
                    // 事务已回滚：文件已移动而数据库路径未更新，会出现库/盘不一致，
                    // 必须让失败对调用方可见（#33）
                    Log.Error($"批量更新数据库失败（事务回滚），共{list.Count}条待更新；常见原因：视频增量统计未初始化");
                    return false;
                }
            }

            return true;
        }

        private static DouyinVideo CloneStatisticFields(DouyinVideo video)
        {
            return new DouyinVideo
            {
                Id = video.Id,
                AuthorId = video.AuthorId,
                Author = video.Author,
                AuthorAvatarUrl = video.AuthorAvatarUrl,
                Tag1 = video.Tag1,
                ViedoType = video.ViedoType,
                IsMergeVideo = video.IsMergeVideo,
                FileSize = video.FileSize
            };
        }

        private static async Task<T> WithVideoMutationLockAsync<T>(Func<Task<T>> action)
        {
            await VideoMutationLock.WaitAsync();
            try
            {
                return await action();
            }
            finally
            {
                VideoMutationLock.Release();
            }
        }

    }
}
