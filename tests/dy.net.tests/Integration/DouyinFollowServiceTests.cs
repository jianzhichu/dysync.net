using dy.net.model.entity;
using dy.net.repository;
using dy.net.service;
using dy.net.model.dto;
using Xunit;

namespace dy.net.tests.Integration;

public class DouyinFollowServiceTests : SqliteTestBase
{
    [Fact]
    public async Task PagedListHasStableDistinctPagesWhenSyncTimesAreEqual()
    {
        var timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var rows = Enumerable.Range(1, 25).Select(index => new DouyinFollowed
        {
            Id = index.ToString("D3"), SecUid = "author-" + index,
            mySelfId = "ME-1", UperName = "author", LastSyncTime = timestamp
        }).ToList();
        await Db.Insertable(rows).ExecuteCommandAsync();
        var service = CreateService();
        var first = await service.GetPagedAsync(new FollowRequestDto { MySelfId = "ME-1", PageIndex = 1, PageSize = 10 });
        var second = await service.GetPagedAsync(new FollowRequestDto { MySelfId = "ME-1", PageIndex = 2, PageSize = 10 });
        var last = await service.GetPagedAsync(new FollowRequestDto { MySelfId = "ME-1", PageIndex = 3, PageSize = 10 });
        Assert.Equal(25, first.totalCount);
        Assert.Equal(10, first.list.Count);
        Assert.Equal(10, second.list.Count);
        Assert.Equal(5, last.list.Count);
        Assert.Equal("025", first.list[0].Id);
        Assert.Equal(25, first.list.Concat(second.list).Concat(last.list).Select(row => row.Id).Distinct().Count());
    }

    private DouyinFollowService CreateService() =>
        new(new DouyinFollowRepository(Db));

    private static DouyinFollowed MakeFollow(string secUid = "SU-1") => new()
    {
        SecUid = secUid,
        UperId = secUid, // GetByUperId 经 UperId 列查询，测试数据需与 SecUid 保持一致
        mySelfId = "ME-1",
        UperName = "测试博主"
    };

    [Fact]
    public async Task AddAsync_NewFollow_GeneratesIdAndFlagsAsManual()
    {
        var svc = CreateService();
        var follow = MakeFollow();

        Assert.True(await svc.AddAsync(follow));

        Assert.False(string.IsNullOrWhiteSpace(follow.Id)); // 雪花 ID 已生成
        Assert.True(follow.IsNoFollowed);                    // 手动添加标记
        Assert.True((DateTime.UtcNow - follow.LastSyncTime).Duration() < TimeSpan.FromMinutes(1));

        var persisted = await svc.GetByUperId("SU-1", "ME-1");
        Assert.NotNull(persisted);
    }

    [Fact]
    public async Task AddAsync_DuplicateSecUidAndSelfId_ReturnsFalse()
    {
        var svc = CreateService();
        await svc.AddAsync(MakeFollow("SU-1"));

        Assert.False(await svc.AddAsync(MakeFollow("SU-1"))); // 同 SecUid+mySelfId 防重

        var handFollows = await svc.GetHandFollows();
        Assert.Single(handFollows);
    }
}
