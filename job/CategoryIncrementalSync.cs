using System.Diagnostics;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;

namespace dy.net.job;

public sealed class CategoryScanBudget
{
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private readonly int pageLimit;
    private readonly int downloadLimit;
    private readonly TimeSpan timeLimit;
    public int Pages { get; private set; }
    public int Downloads { get; private set; }
    public bool Available => Pages < pageLimit && Downloads < downloadLimit && elapsed.Elapsed < timeLimit;
    public string LimitReason => Pages >= pageLimit ? $"达到扫描页数上限（{pageLimit} 页）"
        : Downloads >= downloadLimit ? $"达到下载数量上限（{downloadLimit} 条）"
        : elapsed.Elapsed >= timeLimit ? $"达到扫描时长上限（{timeLimit.TotalMinutes:0.##} 分钟）" : null;
    public CategoryScanBudget(int downloadLimit, int pageLimit = 20, TimeSpan? timeLimit = null)
    { this.downloadLimit = Math.Max(1, downloadLimit); this.pageLimit = Math.Max(1, pageLimit); this.timeLimit = timeLimit ?? TimeSpan.FromMinutes(3); }
    public bool StartPage() { if (!Available) return false; Pages++; return true; }
    public void AddDownloads(int count) => Downloads += Math.Max(0, count);
}

/// <summary>Progress only advances after a complete page is processed and persisted.</summary>
public static class CategoryIncrementalSync
{
    public sealed record PageResult(bool Success, int Downloaded);
    public static async Task<int> RunAsync(DouyinCollectCate category, CategoryScanBudget budget,
        Func<string, Task<DouyinVideoInfoResponse>> fetch,
        Func<DouyinVideoInfoResponse, Task<PageResult>> process,
        Func<Task> saveProgress, Func<DouyinVideoInfoResponse, string> nextCursor,
        Func<Task> delay, CancellationToken token, Action<bool> reportCompletion = null)
    {
        // Episode order is not guaranteed. Keep a bounded resumable sweep instead of
        // stopping at the first known episode, which could hide additions at the tail.
        if (category.CateType is VideoTypeEnum.dy_mix or VideoTypeEnum.dy_series)
            return await SweepAsync(category, budget, fetch, process, saveProgress, nextCursor, delay, token, reportCompletion);
        var downloaded = 0;
        var initialized = !string.IsNullOrWhiteSpace(category.SyncBoundaryAwemeId);
        var headComplete = false;
        while (!headComplete && budget.StartPage())
        {
            token.ThrowIfCancellationRequested();
            var cursor = string.IsNullOrWhiteSpace(category.SyncHeadCursor) ? "0" : category.SyncHeadCursor;
            var data = await fetch(cursor);
            Validate(data, cursor);
            var next = nextCursor(data);
            var hasMore = data.HasMore == 1;
            if (hasMore && (string.IsNullOrWhiteSpace(next) || next == cursor))
                throw new InvalidOperationException($"分类接口游标未前进，保留进度等待重试；{ResponseDetails(data, cursor)}，NextCursor={next ?? "null"}");
            var first = data.AwemeList.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.AwemeId))?.AwemeId;
            var boundaryIndex = initialized ? data.AwemeList.FindIndex(x => x.AwemeId == category.SyncBoundaryAwemeId) : -1;
            var pending = category.SyncPendingBoundaryAwemeId ?? first;
            if (boundaryIndex >= 0) data.AwemeList = data.AwemeList.Take(boundaryIndex).ToList();
            var result = await process(data);
            budget.AddDownloads(result.Downloaded);
            downloaded += result.Downloaded;
            if (!result.Success) return downloaded;
            headComplete = !initialized || boundaryIndex >= 0 || !hasMore;
            if (headComplete)
            {
                category.SyncBoundaryAwemeId = pending ?? category.SyncBoundaryAwemeId;
                category.SyncHeadCursor = null;
                category.SyncPendingBoundaryAwemeId = null;
                if (!initialized)
                {
                    category.SyncHistoryCursor = hasMore ? next : null;
                    category.SyncHistoryComplete = !hasMore;
                }
            }
            else
            {
                category.SyncHeadCursor = next;
                category.SyncPendingBoundaryAwemeId = pending;
            }
            await saveProgress();
            if (!headComplete && budget.Available) await delay();
        }
        while (headComplete && !category.SyncHistoryComplete && !string.IsNullOrWhiteSpace(category.SyncHistoryCursor) && budget.StartPage())
        {
            token.ThrowIfCancellationRequested();
            await delay();
            var cursor = category.SyncHistoryCursor;
            var data = await fetch(cursor);
            Validate(data, cursor);
            var next = nextCursor(data);
            if (data.HasMore == 1 && (string.IsNullOrWhiteSpace(next) || next == cursor))
                throw new InvalidOperationException($"分类历史接口游标未前进，保留进度等待重试；{ResponseDetails(data, cursor)}，NextCursor={next ?? "null"}");
            var result = await process(data);
            budget.AddDownloads(result.Downloaded);
            downloaded += result.Downloaded;
            if (!result.Success) return downloaded;
            category.SyncHistoryComplete = data.HasMore != 1;
            category.SyncHistoryCursor = category.SyncHistoryComplete ? null : next;
            await saveProgress();
        }
        reportCompletion?.Invoke(headComplete && category.SyncHistoryComplete);
        return downloaded;
    }
    private static async Task<int> SweepAsync(DouyinCollectCate category, CategoryScanBudget budget,
        Func<string, Task<DouyinVideoInfoResponse>> fetch,
        Func<DouyinVideoInfoResponse, Task<PageResult>> process, Func<Task> saveProgress,
        Func<DouyinVideoInfoResponse, string> nextCursor, Func<Task> delay, CancellationToken token, Action<bool> reportCompletion)
    {
        var downloaded = 0;
        var firstPage = true;
        var completed = false;
        while (budget.StartPage())
        {
            token.ThrowIfCancellationRequested();
            if (!firstPage) await delay();
            firstPage = false;
            var cursor = category.SyncHistoryCursor ?? "0";
            var data = await fetch(cursor);
            Validate(data, cursor);
            var next = nextCursor(data);
            if (data.HasMore == 1 && (string.IsNullOrWhiteSpace(next) || next == cursor))
                throw new InvalidOperationException($"分类接口游标未前进，保留进度等待重试；{ResponseDetails(data, cursor)}，NextCursor={next ?? "null"}");
            var result = await process(data);
            budget.AddDownloads(result.Downloaded);
            downloaded += result.Downloaded;
            if (!result.Success) break;
            category.SyncHistoryComplete = data.HasMore != 1;
            category.SyncHistoryCursor = category.SyncHistoryComplete ? null : next;
            await saveProgress();
            if (category.SyncHistoryComplete) { completed = true; break; }
        }
        reportCompletion?.Invoke(completed);
        return downloaded;
    }
    private static string ResponseDetails(DouyinVideoInfoResponse data, string requestCursor)
        => data == null
            ? $"RequestCursor={requestCursor ?? "null"}，接口响应为空"
            : $"RequestCursor={requestCursor ?? "null"}，StatusCode={data.StatusCode}，VideoCount={data.AwemeList?.Count.ToString() ?? "null"}，HasMore={data.HasMore}，Cursor={data.Cursor ?? "null"}，MaxCursor={data.MaxCursor ?? "null"}";

    private static void Validate(DouyinVideoInfoResponse data, string requestCursor)
    {
        if (data == null || data.StatusCode != 0 || data.AwemeList == null || (data.AwemeList.Count == 0 && data.HasMore == 1))
            throw new InvalidOperationException($"分类接口响应异常，保留进度等待重试；{ResponseDetails(data, requestCursor)}");
    }
}
