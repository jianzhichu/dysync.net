using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.utils;
using SqlSugar;

namespace dy.net.service;

public partial class StorageRepairService
{
    // Protect both current records and proposed repair targets. Use the disk index and bounded batches.
    private async Task PlanUnreferencedMediaAsync(StorageRepairProgress state, CancellationToken token)
    {
        if (state.DeletionBlocked || state.Errors > 0) return;
        physicalReferenceMounts = MountLines().ToArray();
        string cursor = "";
        while (true)
        {
            var videos = await db.Queryable<DouyinVideo>().WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
            if (videos.Count == 0) break;
            referenceBuffer = new(); logBuffer = new();
            try
            {
                foreach (var video in videos) { token.ThrowIfCancellationRequested(); await CaptureReferencesAsync(video); }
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
            foreach (var audio in exports)
                if (!string.IsNullOrWhiteSpace(audio.OutputPath)) await AddReferenceAsync("audio:" + audio.Id, audio.OutputPath);
            cursor = exports[^1].Id;
        }
        cursor = "";
        while (true)
        {
            var files = await db.Queryable<StorageRepairFile>().Where(x => !x.Deleted && !x.Deduplicate && x.Kind != "cover" && x.Kind != "image")
                .WhereIF(cursor != "", x => SqlFunc.GreaterThan(x.Id, cursor)).OrderBy(x => x.Id).Take(100).ToListAsync();
            if (files.Count == 0) break;
            var keys = files.SelectMany(x => new[] { x.Id, Key("physical:" + PhysicalIdentity(x.Path, physicalReferenceMounts)) }).ToArray();
            var referenced = (await db.Queryable<StorageFileReference>().Where(x => keys.Contains(x.PathKey)).Select(x => x.PathKey).ToListAsync()).ToHashSet();
            logBuffer = new();
            try
            {
                foreach (var file in files)
                {
                    token.ThrowIfCancellationRequested();
                    var physical = Key("physical:" + PhysicalIdentity(file.Path, physicalReferenceMounts));
                    if (!referenced.Contains(file.Id) && !referenced.Contains(physical))
                        await LogAsync(state, "plan_orphan", physical,
                            $"待确认：当前数据库未引用此媒体，永久删除后无法恢复；{file.Bytes:N0} 字节。缩略图、NFO 及其他文件不删除。",
                            file.Path, title: Path.GetFileName(file.Path));
                }
                if (logBuffer.Count > 0) await db.Storageable(logBuffer.DistinctBy(x => x.Id).ToList()).ExecuteCommandAsync();
            }
            finally { logBuffer = null; }
            cursor = files[^1].Id;
            await PulseAsync(state);
        }
    }

    private async Task DeleteUnreferencedMediaAsync(StorageRepairProgress state, CancellationToken token)
    {
        var mounts = MountLines().ToArray();
        var total = await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && x.Confirmed && !x.Done && x.Action == "plan_orphan").CountAsync();
        if (total == 0) return;
        long processed = 0;
        state.Message = "逐项复核并删除已确认的未引用媒体"; state.Percent = 85; await SaveAsync(state);
        while (true)
        {
            var plans = await db.Queryable<StorageRepairLog>().Where(x => x.RunId == state.RunId && x.Confirmed && !x.Done && x.Action == "plan_orphan").OrderBy(x => x.Id).Take(100).ToListAsync();
            if (plans.Count == 0) break;
            var keys = plans.SelectMany(x => new[] { Key(Path.GetFullPath(x.Before)), Key("physical:" + PhysicalIdentity(x.Before, mounts)) }).ToArray();
            var referenced = (await db.Queryable<StorageFileReference>().Where(x => keys.Contains(x.PathKey)).Select(x => x.PathKey).ToListAsync()).ToHashSet();
            foreach (var plan in plans)
            {
                token.ThrowIfCancellationRequested();
                state.Percent = 85 + (int)(14 * ++processed / total);
                try
                {
                    if (state.DeletionBlocked) throw new IOException("扫描或引用核对不完整，已保留文件");
                    var indexed = await db.Queryable<StorageRepairFile>().InSingleAsync(Key(Path.GetFullPath(plan.Before)));
                    if (indexed == null || !Media.Contains(indexed.Kind)) throw new IOException("媒体索引已失效，请重新扫描");
                    if (referenced.Contains(indexed.Id) || referenced.Contains(Key("physical:" + PhysicalIdentity(plan.Before, mounts))))
                        throw new IOException("文件仍被数据库引用（包含其他挂载路径），已保留");
                    // Persist intent before deletion, so a restart can finish recording an already removed file.
                    if (!(indexed.DeletePending && !File.Exists(indexed.Path) && !Directory.Exists(indexed.Path)))
                    {
                        var path = ValidateDeletePath(indexed.Path, state.Roots);
                        if (IsReadOnlyMount(path, mounts)) throw new IOException("文件位于只读挂载，已保留");
                        CheckUnchanged(indexed);
                        indexed.DeletePending = true;
                        await db.Updateable(indexed).UpdateColumns(x => x.DeletePending).ExecuteCommandAsync();
                        File.Delete(path);
                    }
                    plan.Action = "orphan_deleted"; plan.Message = $"已按用户确认永久删除未引用媒体，{indexed.Bytes:N0} 字节";
                    plan.Done = true; indexed.Deleted = true; indexed.DeletePending = false;
                    state.UnreferencedDeleted++; state.UnreferencedDeletedBytes += indexed.Bytes;
                    var committed = await db.Ado.UseTranAsync(async () =>
                    {
                        await db.Updateable(indexed).UpdateColumns(x => new { x.Deleted, x.DeletePending }).ExecuteCommandAsync();
                        await db.Updateable(plan).ExecuteCommandAsync();
                        await SaveAsync(state);
                    });
                    if (!committed.IsSuccess) throw committed.ErrorException ?? new InvalidOperationException(committed.ErrorMessage);
                    continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                { plan.Action = "orphan_retained"; plan.Message = ex.Message; state.Errors++; }
                plan.Done = true;
                await db.Updateable(plan).ExecuteCommandAsync();
                await SaveAsync(state);
            }
        }
    }
}
