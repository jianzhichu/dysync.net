using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using Newtonsoft.Json;
using SqlSugar;

namespace dy.net.service;

public partial class StorageRepairService
{
    private string[] physicalReferenceMounts;
    private static bool HasUsablePrimary(DouyinVideo video) => video.OnlyImgOrOnlyMp3
        ? WorkFileInventory.Discover(video).Any(x => File.Exists(x) && !WorkFileInventory.PathComparer.Equals(x, video.VideoCoverSavePath))
        : !string.IsNullOrWhiteSpace(video.VideoSavePath) && File.Exists(video.VideoSavePath);

    private static void CleanMissingReferences(DouyinVideo video)
    {
        if (!HasUsablePrimary(video)) throw new InvalidOperationException("主媒体不可用，不能只清理附属引用");
        var paths = WorkFileInventory.Discover(video);
        if (!string.IsNullOrWhiteSpace(video.VideoCoverSavePath) && !File.Exists(video.VideoCoverSavePath)) video.VideoCoverSavePath = null;
        if (!string.IsNullOrWhiteSpace(video.DynamicVideos))
        {
            var clips = JsonConvert.DeserializeObject<List<DouyinMergeVideoDto>>(video.DynamicVideos) ?? new();
            video.DynamicVideos = JsonConvert.SerializeObject(clips.Where(x => !string.IsNullOrWhiteSpace(x.Path) && File.Exists(x.Path)));
        }
        video.SavedFiles = JsonConvert.SerializeObject(paths.Where(File.Exists));
        WorkFileInventory.Refresh(video);
    }

    private async Task<bool> CanRemoveMissingRecordAsync(DouyinVideo video)
    {
        if (string.IsNullOrWhiteSpace(video.VideoSavePath) || string.IsNullOrWhiteSpace(video.AwemeId)) return false;
        if (File.Exists(video.VideoSavePath) || Directory.Exists(video.VideoSavePath)) return false;
        var state = await GetAsync();
        if (state.DeletionBlocked || state.Errors > 0 || !StorageDiagnosticsService.IsInsideRoots(Path.GetFullPath(video.VideoSavePath), state.Roots)) return false;
        // A candidate owned by another account is ambiguity, never evidence that the work can be removed.
        if (await db.Queryable<StorageRepairFile>().Where(x => x.AwemeId == video.AwemeId && x.Kind != "cover").AnyAsync()) return false;
        return !WorkFileInventory.Discover(video).Any(x => File.Exists(x) && !Images.Contains(Path.GetExtension(x)))
            && (!video.OnlyImgOrOnlyMp3 || !WorkFileInventory.Discover(video).Any(File.Exists));
    }

    private async Task PlanDuplicatesAsync(StorageRepairProgress state, CancellationToken token)
    {
        string cursor = "";
        var mounts = MountLines().ToArray();
        while (true)
        {
            var files = await db.Queryable<StorageRepairFile>().Where(x => x.Deduplicate && !x.Deleted)
                .WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
            if (files.Count == 0) break;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                var alias = PhysicalIdentity(file.Path, mounts) == PhysicalIdentity(file.CanonicalPath, mounts);
                await LogAsync(state, alias ? "alias" : "plan_file", file.Id,
                    alias ? "同一底层文件的挂载别名，不删除" : "待确认：完整 SHA-256 相同的重复媒体；执行时再次检查引用与内容", file.Path, file.CanonicalPath);
            }
            cursor = files[^1].Id;
        }
    }

    public async Task<StorageRepairProgress> ConfirmAsync(StorageRepairConfirmation request)
    {
        if (!await StorageRepairRuntime.Gate.WaitAsync(0)) throw new InvalidOperationException("任务正在执行，请等待完成");
        try
        {
            var state = await GetAsync();
            if (request == null || request.RunId != state.RunId || state.SchemaVersion != 3 ||
                (state.Phase is not ("preview" or "complete") && !(state.Phase == "failed" && state.ConfirmedExecution)))
                throw new InvalidOperationException("清单已过期或任务尚未结束，请重新读取扫描结果");
            StorageRepairRuntime.Active = true;
            await EnsureSynchronizationStoppedAsync(CancellationToken.None);
            if (!request.All && (request.Ids == null || request.Ids.Count == 0 || request.Ids.Count > 1000))
                throw new InvalidOperationException("请选择 1 至 1000 项，或选择全部待处理项");
            var selected = request.Ids ?? new();
            var result = await db.Ado.UseTranAsync(async () =>
            {
                await db.Updateable<StorageRepairLog>().SetColumns(x => x.Confirmed == false).Where(x => x.RunId == state.RunId && !x.Done).ExecuteCommandAsync();
                await db.Updateable<StorageRepairLog>().SetColumns(x => x.Confirmed == true)
                    .Where(x => x.RunId == state.RunId && !x.Done && x.Action.StartsWith("plan_")
                        && ((!request.All && selected.Contains(x.Id)) || (request.All && request.OnlyUnreferenced && x.Action == "plan_orphan")
                            || (request.All && !request.OnlyUnreferenced && x.Action != "plan_orphan"))).ExecuteCommandAsync();
                if (!await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && x.Confirmed && !x.Done).AnyAsync()
                    && !(state.Phase == "failed" && state.ConfirmedExecution && request.All))
                    throw new InvalidOperationException("没有可执行的待处理项");
                state.ConfirmedExecution = true; state.Phase = "apply"; state.ResumePhase = "apply"; state.Percent = 0; state.Message = "用户已确认，准备执行所选处理项";
                await SaveAsync(state);
            });
            if (!result.IsSuccess) throw result.ErrorException ?? new InvalidOperationException(result.ErrorMessage);
            return state;
        }
        catch { StorageRepairRuntime.Active = false; throw; }
        finally { StorageRepairRuntime.Gate.Release(); }
    }

    private async Task ApplyConfirmedAsync(StorageRepairProgress state, CancellationToken token)
    {
        // An absent mount or inaccessible scan makes deletion unsafe. Never trust a stale index alone.
        foreach (var root in state.Roots)
            if (!Directory.Exists(root)) throw new InvalidOperationException("扫描目录已不可访问，请重新扫描：" + root);
        await db.Deleteable<StorageFileReference>().ExecuteCommandAsync();
        long processed = 0;
        var total = await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && x.Confirmed && !x.Done && x.Action != "plan_file" && x.Action != "plan_orphan").CountAsync();
        while (true)
        {
            var plans = await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && x.Confirmed && !x.Done && x.Action != "plan_file" && x.Action != "plan_orphan").OrderBy(x => x.Id).Take(100).ToListAsync();
            if (plans.Count == 0) break;
            pathCache.Clear();
            await PreloadPathsAsync(plans.SelectMany(x => new[] { x.Before, x.After }).Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(Newtonsoft.Json.Linq.JObject.Parse).SelectMany(x => x.Descendants().OfType<Newtonsoft.Json.Linq.JValue>())
                .Where(x => x.Type == Newtonsoft.Json.Linq.JTokenType.String).Select(x => (string)x)
                .Where(x => !string.IsNullOrWhiteSpace(x) && Path.IsPathFullyQualified(x)));
            var result = await db.Ado.UseTranAsync(async () =>
            {
              foreach (var plan in plans)
              {
                token.ThrowIfCancellationRequested();
                    try
                    {
                        if (plan.Action == "plan_audio")
                        {
                            var audio = await db.Queryable<AudioExport>().InSingleAsync(plan.VideoId);
                            if (audio == null || JsonConvert.SerializeObject(new { audio.OutputPath, audio.FileSize }) != plan.Before) throw new InvalidOperationException("音频记录已变化，请重新扫描");
                            JsonConvert.PopulateObject(plan.After, audio);
                            if (!File.Exists(audio.OutputPath) || new FileInfo(audio.OutputPath).Length != audio.FileSize) throw new InvalidOperationException("音频文件已变化，请重新扫描");
                            await db.Updateable(audio).UpdateColumns(x => new { x.OutputPath, x.FileSize }).ExecuteCommandAsync();
                        }
                        else
                        {
                            var video = await db.Queryable<DouyinVideo>().InSingleAsync(plan.VideoId);
                            if (video == null || Snapshot(video) != plan.Before) throw new InvalidOperationException("作品记录已变化，请重新扫描");
                            if (plan.Action is "plan_remove" or "plan_drop")
                            {
                                if (plan.Action == "plan_remove" && !await CanRemoveMissingRecordAsync(video)) throw new InvalidOperationException("媒体已出现或存在候选，已取消删除");
                                if (plan.Action == "plan_drop" && (HasUsablePrimary(video) || state.DeletionBlocked)) throw new InvalidOperationException("主媒体已恢复或扫描不完整，已取消删除");
                                await db.Deleteable<DouyinVideo>().Where(x => x.Id == video.Id).ExecuteCommandAsync();
                                state.RemovedRecords++;
                            }
                            else
                            {
                                var beforeFiles = WorkFileInventory.Discover(video);
                                // Populate the snapshot fields without changing ownership or other work metadata.
                                var after = Newtonsoft.Json.Linq.JObject.Parse(plan.After);
                                video.VideoSavePath = (string)after["VideoSavePath"]; video.VideoCoverSavePath = (string)after["VideoCoverSavePath"];
                                video.SavedFiles = after["SavedFiles"]?.Type == Newtonsoft.Json.Linq.JTokenType.Null ? null : after["SavedFiles"]?.ToString(Formatting.None);
                                video.DynamicVideos = after["DynamicVideos"]?.Type == Newtonsoft.Json.Linq.JTokenType.Null ? null : after["DynamicVideos"]?.ToString(Formatting.None);
                                WorkFileInventory.Refresh(video);
                                if (Snapshot(video) != plan.After) throw new InvalidOperationException("文件已变化，请重新扫描");
                                foreach (var path in beforeFiles.Concat(WorkFileInventory.Discover(video)).Distinct(WorkFileInventory.PathComparer))
                                {
                                    var indexed = await LookupPathAsync(path);
                                    if (indexed != null) CheckUnchanged(indexed);
                                    else if (File.Exists(path)) throw new InvalidOperationException("扫描后出现新文件，请重新扫描");
                                }
                                if (plan.Action == "plan_cleanup")
                                {
                                    if (!HasUsablePrimary(video) || video.FileSizeStatus != "ok") throw new InvalidOperationException("清理后仍有缺失，请重新扫描");
                                    foreach (var path in beforeFiles.Except(WorkFileInventory.Discover(video), WorkFileInventory.PathComparer))
                                        if (File.Exists(path)) throw new InvalidOperationException("待清理的文件已恢复，已取消清理");
                                }
                                await db.Updateable(video).UpdateColumns(x => new { x.VideoSavePath, x.VideoCoverSavePath, x.SavedFiles, x.DynamicVideos, x.FileSize, x.FileSizeStatus }).ExecuteCommandAsync();
                                state.Repaired++;
                            }
                        }
                        plan.Message = "已按用户确认执行";
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or JsonException)
                    { plan.Message = ex.Message; plan.Action = "apply_error"; state.Errors++; }
                    plan.Done = true;
                    await db.Updateable(plan).ExecuteCommandAsync();
                    if (plan.Action is "plan_cleanup" or "plan_drop" or "plan_remove")
                        await db.Updateable<StorageRepairLog>().SetColumns(x => x.Done == true)
                            .Where(x => x.RunId == state.RunId && x.VideoId == plan.VideoId && x.Action == "unresolved").ExecuteCommandAsync();
                    state.Percent = (int)(60 * ++processed / Math.Max(1, total));
              }
              await SaveAsync(state);
            });
            if (!result.IsSuccess) throw result.ErrorException ?? new InvalidOperationException(result.ErrorMessage);
        }
        // Rebuild references from actual committed records, including all unselected records.
        physicalReferenceMounts = MountLines().ToArray();
        string cursor = "";
        while (true)
        {
            var videos = await db.Queryable<DouyinVideo>().WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
            if (videos.Count == 0) break;
            referenceBuffer = new(); logBuffer = new();
            try
            {
            foreach (var video in videos)
            {
                token.ThrowIfCancellationRequested();
                try { await CaptureReferencesAsync(video); }
                catch { state.DeletionBlocked = true; }
            }
            await FlushRecordBuffersAsync();
            }
            finally { referenceBuffer = null; logBuffer = null; }
            cursor = videos[^1].Id;
        }
        cursor = "";
        while (true)
        {
            var exports = await db.Queryable<AudioExport>().WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
            if (exports.Count == 0) break;
            referenceBuffer = new(); logBuffer = new();
            try
            {
            foreach (var audio in exports) if (!string.IsNullOrWhiteSpace(audio.OutputPath)) await AddReferenceAsync("audio:" + audio.Id, audio.OutputPath);
            await FlushRecordBuffersAsync();
            }
            finally { referenceBuffer = null; logBuffer = null; }
            cursor = exports[^1].Id;
        }
        // Enable deletion only for explicitly confirmed file plans. Other candidates stay untouched.
        await db.Updateable<StorageRepairFile>().SetColumns(x => x.Deduplicate == false).Where(x => x.Deduplicate).ExecuteCommandAsync();
        cursor = "";
        while (true)
        {
            var plans = await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && x.Confirmed && !x.Done && x.Action == "plan_file")
                .WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
            if (plans.Count == 0) break;
            var ids = plans.Select(x => x.VideoId).ToList();
            await db.Updateable<StorageRepairFile>().SetColumns(x => x.Deduplicate == true).Where(x => ids.Contains(x.Id)).ExecuteCommandAsync();
            cursor = plans[^1].Id;
        }
        state.DeleteCursor = ""; state.DeleteProcessed = 0;
        await DeleteLargeAsync(state, token);
        await db.Updateable<StorageRepairLog>().SetColumns(x => x.Done == true).Where(x => x.RunId == state.RunId && x.Confirmed && x.Action == "plan_file").ExecuteCommandAsync();
        await DeleteUnreferencedMediaAsync(state, token);
        await new DouyinVideoStatisticsService(db).RebuildAsync();
        state.Pending = await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && !x.Done && x.Action.StartsWith("plan_")).CountAsync();
        state.UnreferencedPending = await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && !x.Done && x.Action == "plan_orphan").CountAsync();
        state.Unresolved = await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && !x.Done && (x.Action == "unresolved" || x.Action == "plan_cleanup" || x.Action == "plan_drop")).CountAsync();
        state.ConfirmedExecution = false; state.Phase = "complete"; state.ResumePhase = null; state.Percent = 100; state.Message = "所选处理项执行结束，请查看记录；未选择的项目未执行。";
        await SaveAsync(state);
    }
}
