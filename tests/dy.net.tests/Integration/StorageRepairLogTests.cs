using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using Xunit;

namespace dy.net.tests.Integration;

public class StorageRepairLogTests : SqliteTestBase
{
    [Fact]
    public async Task SimpleStatusFiltersIncludeAllOperationTypesBeforePaging()
    {
        await Db.Insertable(new StorageRepairState { Json = JsonConvert.SerializeObject(new StorageRepairProgress { RunId = "current", Phase = "complete" }) }).ExecuteCommandAsync();
        await Db.Insertable(new List<StorageRepairLog>
        {
            new() { Id = "01", RunId = "current", Action = "plan_orphan", Before = "/app/mix/episode.mp4" },
            new() { Id = "02", RunId = "current", Action = "plan_update" },
            new() { Id = "03", RunId = "current", Action = "plan_cleanup", Done = true },
            new() { Id = "04", RunId = "current", Action = "orphan_deleted", Done = true },
            new() { Id = "05", RunId = "current", Action = "apply_error", Done = true },
            new() { Id = "06", RunId = "current", Action = "orphan_retained", Done = true },
            new() { Id = "07", RunId = "current", Action = "unresolved" },
            new() { Id = "08", RunId = "current", Action = "unresolved", Done = true },
            new() { Id = "09", RunId = "previous", Action = "plan_orphan" }
        }).ExecuteCommandAsync();
        var service = new StorageRepairService(Db, new ConfigurationBuilder().Build());
        var pending = await service.LogsAsync(2, 1, "pending");
        Assert.Equal(2, pending.Total); Assert.Equal("02", Assert.Single(pending.Items).Id);
        Assert.Equal(2, (await service.LogsAsync(1, 20, "completed")).Total);
        Assert.Equal(3, (await service.LogsAsync(1, 20, "incomplete")).Total);
        Assert.Equal("01", Assert.Single((await service.LogsAsync(1, 20, "pending", null, true)).Items).Id);
        Assert.Equal("06", Assert.Single((await service.LogsAsync(1, 20, "incomplete", null, true)).Items).Id);
        Assert.Equal(1, (await service.LogsAsync(1, 20, "pending", "episode.mp4")).Total);
    }

    [Fact]
    public async Task LogsFilterBeforePagingAndKeepTotalsAndPageSizesConsistent()
    {
        await Db.Insertable(new StorageRepairState { Json = JsonConvert.SerializeObject(new StorageRepairProgress { RunId = "current", Phase = "complete" }) }).ExecuteCommandAsync();
        await Db.Insertable(new List<StorageRepairLog>
        {
            new() { Id = "01", RunId = "current", Action = "unresolved", VideoId = "video-1", Title = "未解决作品", Before = "/app/favorite/old.mp4" },
            new() { Id = "02", RunId = "current", Action = "unresolved", VideoId = "video-2", After = "/app/collect/new.mp4" },
            new() { Id = "03", RunId = "current", Action = "unresolved", VideoId = "video-3", Message = "候选含 O'Brien" },
            new() { Id = "04", RunId = "current", Action = "deleted", VideoId = "file-1", Title = "未解决作品" },
            new() { Id = "05", RunId = "previous", Action = "unresolved", VideoId = "video-1", Title = "未解决作品" }
        }).ExecuteCommandAsync();
        var service = new StorageRepairService(Db, new ConfigurationBuilder().Build());
        var first = await service.LogsAsync(1, 2, "unresolved");
        Assert.Equal(3, first.Total); Assert.Equal(2, first.Items.Count); Assert.All(first.Items, x => Assert.Equal("unresolved", x.Action));
        var last = await service.LogsAsync(99, 2, "unresolved");
        Assert.Equal(2, last.PageIndex); Assert.Single(last.Items); Assert.Equal("03", last.Items[0].Id);
        Assert.Equal(1, (await service.LogsAsync(1, 20, "unresolved", " 未解决作品 ")).Total);
        Assert.Equal(1, (await service.LogsAsync(1, 20, null, "/app/favorite")).Total);
        Assert.Equal(1, (await service.LogsAsync(1, 20, null, "new.mp4")).Total);
        Assert.Equal(1, (await service.LogsAsync(1, 20, "unresolved", "O'Brien")).Total);
        Assert.Equal("02", (await service.LogsAsync(1, 20, null, "video-2")).Items[0].Id);
        var empty = await service.LogsAsync(10, 20, "deleted", "not-found");
        Assert.Equal(0, empty.Total); Assert.Equal(1, empty.PageIndex); Assert.Empty(empty.Items);
        Assert.Equal(100, (await service.LogsAsync(1, 10000)).PageSize);
        Assert.Equal(1, (await service.LogsAsync(0, 0)).PageSize);
        Assert.Equal(4, (await service.LogsAsync(1, 100)).Total);
    }
}
