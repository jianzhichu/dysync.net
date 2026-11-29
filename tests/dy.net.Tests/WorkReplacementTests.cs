using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;
using dy.net.service;
using dy.net.storage;
using dy.net.utils;
using Newtonsoft.Json;
using dy.net.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using StorageType = dy.net.model.dto.StorageType;
using Host = dy.net.Tests.VideoTaskServiceTests.VideoTaskTestHost;

namespace dy.net.Tests;

public class WorkReplacementTests
{
    private static Aweme Work() => new()
    {
        AwemeId = "aweme",
        Video = new Video { PlayAddr = new PlayAddr { UrlList = new() { "https://cdn.test/video.mp4" } } }
    };

    [Fact]
    public void MixedMedia_UsesOneSourcePerPositionAndAcceptsCdnAndDirectAddresses()
    {
        var work = Work();
        work.Images = new()
        {
            new ImageItemInfo { UrlList = new() { "https://cdn.test/one.jpg" } },
            new ImageItemInfo { UrlList = new() { "https://cdn.test/poster.jpg" }, DynamicVideo = new Video
            {
                BitRate = new()
                {
                    new VideoBitRate { BitRateValue = 100, PlayAddr = new PlayAddr { UrlList = new() { "https://cdn.test/live.mp4", "https://cdn.test/backup.mp4" } } },
                    new VideoBitRate { BitRateValue = 50, PlayAddr = new PlayAddr { UrlList = new() { "https://cdn.test/live.mp4" } } }
                }
            } },
            new ImageItemInfo { DynamicVideo = new Video { PlayAddr = new PlayAddr { UrlList = new() { "https://other.test/live.mp4" } } } }
        };
        var sources = WorkReplacementMediaService.BuildSources(work);
        Assert.Equal(3, sources.Count);
        Assert.True(sources[0].IsImage);
        Assert.False(sources[1].IsImage);
        Assert.Equal(2, sources[1].Urls.Count);
        Assert.Single(sources[1].PosterUrls);
        Assert.Equal("https://other.test/live.mp4", Assert.Single(sources[2].Urls));
    }

    [Fact]
    public void UnavailableDynamicPart_CannotSilentlyFallBackToPoster()
    {
        var work = Work();
        work.Images = new() { new ImageItemInfo { DynamicVideo = new Video(), UrlList = new() { "https://cdn.test/poster.jpg" } } };
        Assert.Throws<InvalidOperationException>(() => WorkReplacementMediaService.BuildSources(work));
    }

    [Fact]
    public async Task PosterOnlyOnlineResponse_CannotDowngradeAnExistingVideo()
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host);
        var work = Work();
        work.Video = null;
        work.Images = new() { new ImageItemInfo { UrlList = new() { "https://cdn.test/poster.jpg" } } };
        var media = new Media();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(host, new Source { Work = work }, media).ReplaceAsync(job, default));
        Assert.Equal(0, media.Calls);
        await AssertOriginalAsync(host, video);
    }

    [Fact]
    public async Task OnlineResolver_RequiresAMatchingWorkAndRejectsAbnormalResponses()
    {
        using var host = Host.Create();
        var video = new DouyinVideo { Id = "record", AwemeId = "aweme" };
        var cookie = new DouyinCookie { Cookies = "test" };
        var resolver = new ListSource(host.Database, new()
        {
            new DouyinVideoInfoResponse { StatusCode = 0, HasMore = 1, Cursor = "next", AwemeList = new() { new Aweme { AwemeId = "different" } } },
            new DouyinVideoInfoResponse { StatusCode = 0, HasMore = 0, AwemeList = new() { Work() } }
        });
        Assert.Equal(video.AwemeId, (await resolver.ResolveWorkAsync(video, cookie, default)).AwemeId);
        var denied = new ListSource(host.Database, new() { new DouyinVideoInfoResponse { StatusCode = 8 } });
        await Assert.ThrowsAsync<InvalidOperationException>(() => denied.ResolveWorkAsync(video, cookie, default));
        var empty = new ListSource(host.Database, new() { new DouyinVideoInfoResponse { StatusCode = 0, AwemeList = new() } });
        Assert.Null(await empty.ResolveWorkAsync(video, cookie, default));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("wrong-id")]
    [InlineData("unauthorized")]
    public async Task UnavailableOnlineWork_PreservesRecordAndBytesWithoutDownloading(string failure)
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host);
        var resolver = new Source { Work = failure == "missing" ? null : Work() };
        if (failure == "empty") resolver.Work.Video = null;
        if (failure == "wrong-id") resolver.Work.AwemeId = "other";
        if (failure == "unauthorized") resolver.Error = new InvalidOperationException("授权失效");
        var media = new Media();
        await Assert.ThrowsAnyAsync<Exception>(() => Service(host, resolver, media).ReplaceAsync(job, default));
        Assert.Equal(0, media.Calls);
        await AssertOriginalAsync(host, video);
    }

    [Theory]
    [InlineData(StorageType.Local)]
    [InlineData(StorageType.WebDav)]
    public async Task SuccessfulReplacement_SwitchesPointerAndRetainsOldMediaAndShareKey(StorageType storage)
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host, storage);
        var result = await Service(host, new Source { Work = Work() }, new Media()).ReplaceAsync(job, default);
        Assert.NotEqual(video.VideoSavePath, result.VideoSavePath);
        Assert.Equal(video.Id, result.Id);
        Assert.Equal((video.FileHash + video.AuthorId).Md5(), result.ShareKey);
        Assert.False(result.OnlyImgOrOnlyMp3);
        var provider = new MediaStorageRouter(new LocalMediaStorage(), host.WebDav, host.OpenList).Resolve(storage);
        await using var old = await provider.OpenReadAsync(video.VideoSavePath);
        using var oldBytes = new MemoryStream();
        await old.Stream.CopyToAsync(oldBytes);
        Assert.Equal(new byte[] { 1, 2, 3 }, oldBytes.ToArray());
        await using var replacement = await provider.OpenReadAsync(result.VideoSavePath);
        using var newBytes = new MemoryStream();
        await replacement.Stream.CopyToAsync(newBytes);
        Assert.Equal(new byte[] { 4, 5, 6, 7 }, newBytes.ToArray());
        Assert.Equal(1, (await host.Database.Queryable<DouyinReDownload>().InSingleAsync(job.Id)).Status);
        if (storage == StorageType.Local)
        {
            var controller = new VideoController(host.CreateVideoService(), new DouyinCommonService(host.Database),
                new MediaStorageRouter(new LocalMediaStorage(), host.WebDav, host.OpenList))
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
            Assert.IsType<PhysicalFileResult>(await controller.Share(video.Id, (video.FileHash + video.AuthorId).Md5()));
        }
    }

    [Fact]
    public async Task ReplacementCommit_UpdatesUpstreamStatisticsInTheSameTransaction()
    {
        using var host = Host.Create();
        host.Database.CodeFirst.InitTables(typeof(DouyinVideoStatistic), typeof(DouyinVideoCategoryStatistic), typeof(DouyinVideoAuthorStatistic));
        var (video, job) = await SeedAsync(host);
        var statistics = new DouyinVideoStatisticsService(host.Database);
        await statistics.EnsureInitializedAsync();
        var before = await statistics.GetStaticsAsync();
        var service = new WorkReplacementService(host.Database, new Source { Work = Work() }, new Media(),
            new MediaStorageRouter(new LocalMediaStorage(), host.WebDav, host.OpenList), new DouyinCommonService(host.Database), statistics: statistics);
        var result = await service.ReplaceAsync(job, default);
        var after = await statistics.GetStaticsAsync();
        Assert.Equal(before.VideoCount, after.VideoCount);
        Assert.Equal(before.AuthorCount, after.AuthorCount);
        Assert.Equal(result.FileSize, (await host.Database.Queryable<DouyinVideoStatistic>().SingleAsync()).TotalFileSize);
        Assert.True(File.Exists(video.VideoSavePath));
    }

    [Fact]
    public async Task DatabaseCommitFailure_RollsBackRecordAndJobAndRetainsOldBytes()
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host);
        await host.Database.Ado.ExecuteCommandAsync("CREATE TRIGGER reject_replacement BEFORE UPDATE ON dy_collect_video BEGIN SELECT RAISE(ABORT, 'injected failure'); END");
        await Assert.ThrowsAsync<IOException>(() => Service(host, new Source { Work = Work() }, new Media()).ReplaceAsync(job, default));
        await AssertOriginalAsync(host, video);
        Assert.Equal(0, (await host.Database.Queryable<DouyinReDownload>().InSingleAsync(job.Id)).Status);
    }

    [Fact]
    public async Task MediaFailure_DoesNotChangeRecordOrOldBytes()
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host);
        await Assert.ThrowsAsync<IOException>(() => Service(host, new Source { Work = Work() },
            new Media { Error = new IOException("合成失败") }).ReplaceAsync(job, default));
        await AssertOriginalAsync(host, video);
    }

    [Fact]
    public async Task ConcurrentChange_AbortsCommitRatherThanOverwritingOtherOperation()
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host);
        var media = new Media { BeforePrepare = async () =>
        {
            await host.Database.Updateable<DouyinVideo>().SetColumns(x => x.SyncTime == video.SyncTime.AddSeconds(1))
                .Where(x => x.Id == video.Id).ExecuteCommandAsync();
        } };
        await Assert.ThrowsAsync<IOException>(() => Service(host, new Source { Work = Work() }, media).ReplaceAsync(job, default));
        var current = await host.Database.Queryable<DouyinVideo>().InSingleAsync(video.Id);
        Assert.Equal(video.VideoSavePath, current.VideoSavePath);
        Assert.Equal(video.SyncTime.AddSeconds(1), current.SyncTime);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(video.VideoSavePath));
    }

    [Fact]
    public async Task CancelDuringPreparation_PreventsPointerCommit()
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host);
        using var cancellation = new CancellationTokenSource();
        var media = new Media { BeforePrepare = () => { cancellation.Cancel(); return Task.CompletedTask; } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(host, new Source { Work = Work() }, media).ReplaceAsync(job, cancellation.Token));
        await AssertOriginalAsync(host, video);
    }

    [Fact]
    public async Task RestartAfterCommit_DoesNotFetchOrReplaceAgain()
    {
        using var host = Host.Create();
        var (_, job) = await SeedAsync(host);
        var result = await Service(host, new Source { Work = Work() }, new Media()).ReplaceAsync(job, default);
        var recoveredJob = await host.Database.Queryable<DouyinReDownload>().InSingleAsync(job.Id);
        var media = new Media();
        var recovered = await Service(host, new Source { Error = new Exception("must not fetch") }, media).ReplaceAsync(recoveredJob, default);
        Assert.Equal(result.VideoSavePath, recovered.VideoSavePath);
        Assert.Equal(0, media.Calls);
    }

    [Fact]
    public async Task RepeatedClick_ReusesActiveQueueWithoutDeletingExistingFiles()
    {
        using var host = Host.Create();
        var (video, seededJob) = await SeedAsync(host);
        await host.Database.Deleteable<DouyinReDownload>().In(seededJob.Id).ExecuteCommandAsync();
        var service = host.CreateVideoService();
        Assert.True(await service.ReDownloadViedoAsync(new() { Ids = new() { video.Id } }));
        Assert.True(await service.ReDownloadViedoAsync(new() { Ids = new() { video.Id } }));
        Assert.Equal(1, await host.Database.Queryable<DouyinReDownload>().CountAsync());
        await AssertOriginalAsync(host, video);
    }

    [Fact]
    public void RepeatedReplacement_DoesNotNestGenerationDirectories()
    {
        var video = new DouyinVideo { StorageType = StorageType.OpenList, VideoSavePath = "/follow/work/old.mp4" };
        video.VideoSavePath = WorkReplacementService.VersionPath(video, Guid.NewGuid().ToString("N"), "video.mp4");
        var next = WorkReplacementService.VersionPath(video, Guid.NewGuid().ToString("N"), "video.mp4");
        Assert.Equal(1, next.Split('/').Count(x => x.StartsWith(".replacement-")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task OpenListGeneration_VerifiesReadbackBeforeSwitching(bool failWrite, bool corruptRead)
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host);
        video.StorageType = StorageType.OpenList;
        video.VideoSavePath = "/work/old.mp4";
        await host.Database.Updateable(video).ExecuteCommandAsync();
        var storage = new MemoryOpenList { FailWrite = failWrite, CorruptRead = corruptRead };
        storage.Files[video.VideoSavePath] = new byte[] { 1, 2, 3 };
        var service = new WorkReplacementService(host.Database, new Source { Work = Work() }, new Media(),
            new Router(storage), new DouyinCommonService(host.Database));
        if (failWrite || corruptRead)
        {
            await Assert.ThrowsAsync<MediaStorageException>(() => service.ReplaceAsync(job, default));
            Assert.Equal(video.VideoSavePath, (await host.Database.Queryable<DouyinVideo>().InSingleAsync(video.Id)).VideoSavePath);
        }
        else
        {
            var result = await service.ReplaceAsync(job, default);
            Assert.NotEqual(video.VideoSavePath, result.VideoSavePath);
            Assert.Equal(new byte[] { 4, 5, 6, 7 }, storage.Files[result.VideoSavePath]);
        }
        Assert.Equal(new byte[] { 1, 2, 3 }, storage.Files[video.VideoSavePath]);
    }

    [Fact]
    public async Task RestartAfterCommittedItem_CompletesParentInsteadOfMarkingInterrupted()
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host);
        var task = await host.Tasks.CreateTaskAsync(VideoTaskType.Redownload, VideoTaskTrigger.UserAction, "替换");
        var item = await host.Tasks.AddItemAsync(task.Id, video.AwemeId, video.CookieId, "账号", video.ViedoType, video.VideoTitle, video.Author);
        job.TaskId = task.Id;
        job.TaskItemId = item.Id;
        await host.Database.Updateable(job).ExecuteCommandAsync();
        await host.Tasks.StartTaskAsync(task.Id);
        await Service(host, new Source { Work = Work() }, new Media()).ReplaceAsync(job, default);
        await host.Tasks.RecoverInterruptedAsync();
        Assert.Equal(VideoTaskStatus.Completed, (await host.Database.Queryable<VideoDownloadTask>().InSingleAsync(task.Id)).Status);
        Assert.Equal(VideoTaskItemStage.Succeeded, (await host.Database.Queryable<VideoDownloadTaskItem>().InSingleAsync(item.Id)).Stage);
    }

    [Fact]
    public async Task ProductionTaskCoordinator_CompletesPointerJournalItemAndParentTogether()
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host);
        var task = await host.Tasks.CreateTaskAsync(VideoTaskType.Redownload, VideoTaskTrigger.UserAction, "替换");
        var item = await host.Tasks.AddItemAsync(task.Id, video.AwemeId, video.CookieId, "账号", video.ViedoType, video.VideoTitle, video.Author);
        job.TaskId = task.Id;
        job.TaskItemId = item.Id;
        await host.Database.Updateable(job).ExecuteCommandAsync();
        await host.Tasks.StartTaskAsync(task.Id);
        var service = new WorkReplacementService(host.Database, new Source { Work = Work() }, new Media(),
            new MediaStorageRouter(new LocalMediaStorage(), host.WebDav, host.OpenList), new DouyinCommonService(host.Database), host.Tasks);
        await service.ReplaceAsync(job, default);
        var completed = await host.Database.Queryable<VideoDownloadTask>().InSingleAsync(task.Id);
        Assert.Equal(VideoTaskStatus.Completed, completed.Status);
        Assert.Equal(1, completed.SuccessCount);
        Assert.Equal(1, (await host.Database.Queryable<DouyinReDownload>().InSingleAsync(job.Id)).Status);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("cancel")]
    public async Task StopDuringPreparation_CannotCommitOrResurrectCancelledJob(string action)
    {
        using var host = Host.Create();
        var (video, job) = await SeedAsync(host);
        var task = await host.Tasks.CreateTaskAsync(VideoTaskType.Redownload, VideoTaskTrigger.UserAction, "替换");
        var item = await host.Tasks.AddItemAsync(task.Id, video.AwemeId, video.CookieId, "账号", video.ViedoType, video.VideoTitle, video.Author);
        job.TaskId = task.Id;
        job.TaskItemId = item.Id;
        await host.Database.Updateable(job).ExecuteCommandAsync();
        await host.Tasks.StartTaskAsync(task.Id);
        var media = new Media { BeforePrepare = () => host.Tasks.ExecuteTaskActionAsync(VideoTaskType.Redownload, task.Id, action, default) };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(host, new Source { Work = Work() }, media).ReplaceAsync(job, default));
        await AssertOriginalAsync(host, video);
        var saved = await host.Database.Queryable<DouyinReDownload>().InSingleAsync(job.Id);
        Assert.Equal(action == "cancel" ? 2 : 0, saved.Status);
        if (action == "cancel")
            Assert.Equal(VideoTaskItemStage.Cancelled, (await host.Database.Queryable<VideoDownloadTaskItem>().InSingleAsync(item.Id)).Stage);
        else
        {
            await host.Tasks.ExecuteTaskActionAsync(VideoTaskType.Redownload, task.Id, "resume", default);
            var result = await Service(host, new Source { Work = Work() }, new Media()).ReplaceAsync(saved, default);
            Assert.NotEqual(video.VideoSavePath, result.VideoSavePath);
        }
    }

    private sealed class Router : MediaStorageRouter
    {
        private readonly IMediaStorage _provider;
        public Router(IMediaStorage provider) : base(null, null, null) => _provider = provider;
        public override IMediaStorage Resolve(StorageType storageType) => _provider;
    }

    [Fact]
    public async Task RetryFailed_DoesNotReactivateTheCancelledRemainderOfABatch()
    {
        using var host = Host.Create();
        var (video, cancelledJob) = await SeedAsync(host);
        var task = await host.Tasks.CreateTaskAsync(VideoTaskType.Redownload, VideoTaskTrigger.UserAction, "替换");
        var cancelledItem = await host.Tasks.AddItemAsync(task.Id, video.AwemeId, video.CookieId, "账号", video.ViedoType, video.VideoTitle, video.Author);
        var failedItem = await host.Tasks.AddItemAsync(task.Id, "other", video.CookieId, "账号", video.ViedoType, "失败作品", video.Author);
        cancelledJob.TaskId = task.Id;
        cancelledJob.TaskItemId = cancelledItem.Id;
        await host.Database.Updateable(cancelledJob).ExecuteCommandAsync();
        var failedJob = new DouyinReDownload
        {
            Id = Guid.NewGuid().ToString("N"), TaskId = task.Id, TaskItemId = failedItem.Id,
            VideoRecordId = "other", ViedoId = "other", CookieId = video.CookieId, Status = 2,
            SavePath = video.VideoSavePath, CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow
        };
        await host.Database.Insertable(failedJob).ExecuteCommandAsync();
        await host.Tasks.MarkFailedAsync(failedItem.Id, new IOException("失败"), VideoTaskErrorType.SourceUnavailable);
        await host.Tasks.ExecuteTaskActionAsync(VideoTaskType.Redownload, task.Id, "cancel", default);
        await host.Tasks.RetryFailedAsync(VideoTaskType.Redownload, task.Id);
        Assert.Equal(2, (await host.Database.Queryable<DouyinReDownload>().InSingleAsync(cancelledJob.Id)).Status);
        Assert.Equal(0, (await host.Database.Queryable<DouyinReDownload>().InSingleAsync(failedJob.Id)).Status);
        Assert.Equal(VideoTaskItemStage.Cancelled, (await host.Database.Queryable<VideoDownloadTaskItem>().InSingleAsync(cancelledItem.Id)).Stage);
    }

    private sealed class MemoryOpenList : IMediaStorage
    {
        public StorageType StorageType => StorageType.OpenList;
        public Dictionary<string, byte[]> Files { get; } = new();
        public bool FailWrite { get; init; }
        public bool CorruptRead { get; init; }
        public Task EnsureDirectoryAsync(string path, CancellationToken token = default) => Task.CompletedTask;
        public Task<bool> ExistsAsync(string path, CancellationToken token = default) => Task.FromResult(Files.ContainsKey(path));
        public Task<long?> GetLengthAsync(string path, CancellationToken token = default) => Task.FromResult<long?>(Files[path].Length);
        public Task DeleteAsync(string path, CancellationToken token = default) { Files.Remove(path); return Task.CompletedTask; }
        public async Task WriteAsync(string path, Stream source, long? length = null, string contentType = null, CancellationToken cancellationToken = default)
        {
            if (FailWrite) throw new IOException("injected upload failure");
            using var bytes = new MemoryStream();
            await source.CopyToAsync(bytes, cancellationToken);
            Files[path] = bytes.ToArray();
        }
        public Task<StorageReadResult> OpenReadAsync(string path, long? from = null, long? to = null, CancellationToken cancellationToken = default)
        {
            var bytes = Files[path].ToArray();
            if (CorruptRead) bytes[0] ^= 255;
            return Task.FromResult(new StorageReadResult { Stream = new MemoryStream(bytes), ContentLength = bytes.Length });
        }
    }

    private static WorkReplacementService Service(Host host, Source source, Media media) => new(host.Database,
        source, media, new MediaStorageRouter(new LocalMediaStorage(), host.WebDav, host.OpenList), new DouyinCommonService(host.Database));

    private static async Task<(DouyinVideo, DouyinReDownload)> SeedAsync(Host host, StorageType storage = StorageType.Local)
    {
        if (storage == StorageType.WebDav)
        {
            var settings = await host.Settings.BuildCandidateAsync(new WebDavTestRequest
            { Endpoint = "https://dav.test/dav", BasePath = "/media", UserName = "user", Password = "password" });
            await host.Settings.SaveAsync(settings, false, "test");
        }
        var video = new DouyinVideo
        {
            Id = "record", AwemeId = "aweme", CookieId = "cookie", AuthorId = "author", Author = "作者", VideoTitle = "原作品",
            FileHash = "old-hash", FileSize = 3, StorageType = storage,
            VideoSavePath = storage == StorageType.Local ? Path.Combine(host.Temporary.Path, "old.mp4") : "/work/old.mp4",
            SyncTime = new DateTime(2026, 11, 1), CreateTime = new DateTime(2026, 10, 1), VideoUrl = "https://obsolete.test/video.mp4"
        };
        await host.Database.Insertable(video).ExecuteCommandAsync();
        await host.Database.Insertable(new DouyinCookie { Id = "cookie", UserName = "账号", Cookies = "test" }).ExecuteCommandAsync();
        var provider = new MediaStorageRouter(new LocalMediaStorage(), host.WebDav, host.OpenList).Resolve(storage);
        await using var bytes = new MemoryStream(new byte[] { 1, 2, 3 });
        await provider.WriteAsync(video.VideoSavePath, bytes, 3);
        var job = new DouyinReDownload
        {
            Id = Guid.NewGuid().ToString("N"), VideoRecordId = video.Id, ViedoId = video.AwemeId,
            CookieId = "cookie", SavePath = video.VideoSavePath, CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow
        };
        await host.Database.Insertable(job).ExecuteCommandAsync();
        return (video, job);
    }

    private static async Task AssertOriginalAsync(Host host, DouyinVideo video)
    {
        var current = await host.Database.Queryable<DouyinVideo>().InSingleAsync(video.Id);
        Assert.Equal(video.VideoSavePath, current.VideoSavePath);
        Assert.Equal(video.FileHash, current.FileHash);
        Assert.Equal(video.SyncTime, current.SyncTime);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(video.VideoSavePath));
    }

    private sealed class Source : DouyinMigrationSourceResolver
    {
        public Aweme Work { get; set; }
        public Exception Error { get; set; }
        public Source() : base(null, null) { }
        public override Task<Aweme> ResolveWorkAsync(DouyinVideo video, DouyinCookie cookie, CancellationToken token)
        { if (Error != null) throw Error; return Task.FromResult(Work); }
    }

    private sealed class ListSource : DouyinMigrationSourceResolver
    {
        private readonly Queue<DouyinVideoInfoResponse> _responses;
        public ListSource(SqlSugar.ISqlSugarClient db, List<DouyinVideoInfoResponse> responses) : base(null, db) => _responses = new(responses);
        protected override Task<DouyinVideoInfoResponse> FetchAsync(DouyinVideo video, DouyinCookie cookie,
            DouyinCollectCate category, DouyinFollowed followed, string cursor) => Task.FromResult(_responses.Dequeue());
    }

    private sealed class Media : WorkReplacementMediaService
    {
        public int Calls { get; private set; }
        public Exception Error { get; set; }
        public Func<Task> BeforePrepare { get; set; }
        public Media() : base(null) { }
        public override async Task<PreparedWorkReplacement> PrepareAsync(Aweme work, DouyinCookie cookie, AppConfig config, string directory, CancellationToken token)
        {
            Calls++;
            if (BeforePrepare != null) await BeforePrepare();
            token.ThrowIfCancellationRequested();
            if (Error != null) throw Error;
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "video.mp4");
            await File.WriteAllBytesAsync(path, new byte[] { 4, 5, 6, 7 }, token);
            return new PreparedWorkReplacement { LocalDirectory = directory, LocalVideoPath = path,
                FileSize = 4, FileHash = "new-hash", Resolution = "720×1280" };
        }
    }
}
