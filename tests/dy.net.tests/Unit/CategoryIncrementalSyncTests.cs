using dy.net.job;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;
using Xunit;

namespace dy.net.tests.Unit;

public class CategoryIncrementalSyncTests
{
    [Theory]
    [InlineData(VideoTypeEnum.dy_mix, true, false, true)]
    [InlineData(VideoTypeEnum.dy_series, true, false, true)]
    [InlineData(VideoTypeEnum.dy_mix, true, true, false)]
    [InlineData(VideoTypeEnum.dy_mix, false, false, false)]
    public async Task EpisodeScanReportsActualCompletion(VideoTypeEnum type, bool success, bool hasMore, bool expected)
    {
        // A previous completed sweep must not make a failed new sweep look successful.
        var category = new DouyinCollectCate { CateType = type, SyncHistoryComplete = true };
        bool? complete = null;
        await CategoryIncrementalSync.RunAsync(category, new(100, 1),
            _ => Task.FromResult(Page("next", hasMore, "known")),
            _ => Task.FromResult(new CategoryIncrementalSync.PageResult(success, 0)),
            () => Task.CompletedTask, x => x.Cursor, () => Task.CompletedTask, default,
            result => complete = result);
        Assert.Equal(expected, complete);
    }

    [Theory]
    [InlineData(1, true, false, false)]
    [InlineData(2, true, false, true)]
    [InlineData(2, false, false, false)]
    [InlineData(2, false, true, false)]
    public async Task DefaultCollectMustWaitForSuccessfulHeadAndHistory(int pages, bool success, bool previouslyComplete, bool expected)
    {
        var category = new DouyinCollectCate
        {
            CateType = VideoTypeEnum.dy_custom_collect,
            SyncBoundaryAwemeId = previouslyComplete ? "head" : null,
            SyncHistoryComplete = previouslyComplete
        };
        var complete = false;
        await CategoryIncrementalSync.RunAsync(category, new(100, pages),
            cursor => Task.FromResult(cursor == "0" ? Page("history", true, "head") : Page("end", false, "older")),
            _ => Task.FromResult(new CategoryIncrementalSync.PageResult(success, 0)),
            () => Task.CompletedTask, x => x.Cursor, () => Task.CompletedTask, default,
            result => complete = result);
        Assert.Equal(expected, complete);
    }

    private static DouyinVideoInfoResponse Page(string next, bool more, params string[] ids) => new()
    { Cursor = next, HasMore = more ? 1 : 0, AwemeList = ids.Select(id => new Aweme { AwemeId = id }).ToList() };

    private static Task<int> Run(DouyinCollectCate category, CategoryScanBudget budget,
        Func<string, Task<DouyinVideoInfoResponse>> fetch,
        Func<DouyinVideoInfoResponse, Task<CategoryIncrementalSync.PageResult>> process = null,
        Func<Task> save = null) => CategoryIncrementalSync.RunAsync(category, budget, fetch,
            process ?? (_ => Task.FromResult(new CategoryIncrementalSync.PageResult(true, 0))),
            save ?? (() => Task.CompletedTask), x => x.Cursor, () => Task.CompletedTask, default);

    [Fact]
    public async Task HistoryResumesAcrossRoundsWhileHeadDetectsNewItems()
    {
        var category = new DouyinCollectCate();
        await Run(category, new(100, 1), _ => Task.FromResult(Page("older", true, "head")));
        Assert.Equal("head", category.SyncBoundaryAwemeId);
        Assert.Equal("older", category.SyncHistoryCursor);
        var seen = new List<string>();
        await Run(category, new(100, 3), cursor => Task.FromResult(cursor == "0"
            ? Page("older", true, "new", "head") : Page("end", false, "old")), data =>
            { seen.AddRange(data.AwemeList.Select(x => x.AwemeId)); return Task.FromResult(new CategoryIncrementalSync.PageResult(true, 0)); });
        Assert.Equal(new[] { "new", "old" }, seen);
        Assert.Equal("new", category.SyncBoundaryAwemeId);
        Assert.True(category.SyncHistoryComplete);
    }

    [Fact]
    public async Task InterruptedHeadKeepsOriginalBoundaryUntilItIsReached()
    {
        var category = new DouyinCollectCate { SyncBoundaryAwemeId = "old", SyncHistoryComplete = true };
        await Run(category, new(100, 1), _ => Task.FromResult(Page("p2", true, "new")));
        Assert.Equal("old", category.SyncBoundaryAwemeId);
        Assert.Equal("new", category.SyncPendingBoundaryAwemeId);
        await Run(category, new(100, 1), cursor =>
        { Assert.Equal("p2", cursor); return Task.FromResult(Page("end", false, "middle", "old")); });
        Assert.Equal("new", category.SyncBoundaryAwemeId);
        Assert.Null(category.SyncHeadCursor);
    }

    [Fact]
    public async Task FailedPageDoesNotAdvanceOrSaveCursor()
    {
        var category = new DouyinCollectCate { CateType = VideoTypeEnum.dy_mix, SyncHistoryCursor = "p2" };
        var saves = 0;
        await Run(category, new(100), _ => Task.FromResult(Page("p3", true, "video")),
            _ => Task.FromResult(new CategoryIncrementalSync.PageResult(false, 1)), () => { saves++; return Task.CompletedTask; });
        Assert.Equal("p2", category.SyncHistoryCursor);
        Assert.Equal(0, saves);
    }

    [Theory]
    [InlineData(VideoTypeEnum.dy_mix)]
    [InlineData(VideoTypeEnum.dy_series)]
    public async Task EpisodeSweepResumesAndFindsAppendedEpisodes(VideoTypeEnum type)
    {
        var category = new DouyinCollectCate { CateType = type };
        var requests = new List<string>();
        Task<DouyinVideoInfoResponse> Fetch(string cursor)
        { requests.Add(cursor); return Task.FromResult(cursor == "0" ? Page("tail", true, "old") : Page("end", false, "new-episode")); }
        await Run(category, new(100, 1), Fetch);
        Assert.Equal("tail", category.SyncHistoryCursor);
        await Run(category, new(100, 1), Fetch);
        Assert.True(category.SyncHistoryComplete);
        await Run(category, new(100, 1), Fetch);
        Assert.Equal(new[] { "0", "tail", "0" }, requests);
    }

    [Fact]
    public async Task DuplicateOnlyPagesStillConsumeSharedBudget()
    {
        var budget = new CategoryScanBudget(100, 2);
        await Run(new() { CateType = VideoTypeEnum.dy_mix }, budget,
            cursor => Task.FromResult(Page(cursor + "x", true, "known")));
        var fetched = false;
        await Run(new(), budget, _ => { fetched = true; return Task.FromResult(Page("end", false)); });
        Assert.False(fetched);
        Assert.Equal(2, budget.Pages);
        Assert.Equal(0, budget.Downloads);
    }

    [Fact]
    public async Task InvalidResponseAndRepeatedCursorRetainProgress()
    {
        var category = new DouyinCollectCate { CateType = VideoTypeEnum.dy_mix, SyncHistoryCursor = "p2" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(category, new(100), _ => Task.FromResult(Page("p2", true, "known"))));
        Assert.Equal("p2", category.SyncHistoryCursor);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(category, new(100), _ => Task.FromResult(new DouyinVideoInfoResponse { StatusCode = 5 })));
        Assert.Equal("p2", category.SyncHistoryCursor);
    }
}
