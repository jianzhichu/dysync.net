using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using dy.net.utils;
using Newtonsoft.Json;
using Xunit;

namespace dy.net.tests.Integration;

public class StorageMaintenanceTests : SqliteTestBase
{
    [Fact]
    public void CountsActualFilesAndNumberedImageSidecarsWithoutOtherWorks()
    {
        var folder = Path.Combine(Path.GetTempPath(), "inventory-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            void Write(string name, int size) => File.WriteAllBytes(Path.Combine(folder, name), new byte[size]);
            Write("work.mp4", 10); Write("work001.webp", 20); Write("work001.mp3", 30);
            Write("work-poster.jpg", 4); Write("work-other.mp4", 99); Write("work2001extra.jpg", 99);
            var video = new DouyinVideo { VideoSavePath = Path.Combine(folder, "work.mp4"), VideoCoverSavePath = Path.Combine(folder, "work-poster.jpg"), IsMergeVideo = 1 };
            WorkFileInventory.Refresh(video);
            Assert.Equal(64, video.FileSize);
            Assert.Equal("ok", video.FileSizeStatus);
            video.OnlyImgOrOnlyMp3 = true;
            video.SavedFiles = null;
            File.Delete(video.VideoSavePath);
            WorkFileInventory.Refresh(video);
            Assert.Equal(54, video.FileSize);
            Assert.Equal("ok", video.FileSizeStatus);
            video.SavedFiles = JsonConvert.SerializeObject(new[] { video.VideoCoverSavePath, Path.Combine(folder, "work001.webp"), Path.Combine(folder, "work001.mp3"), Path.Combine(folder, "missing.jpg") });
            WorkFileInventory.Refresh(video);
            Assert.Equal(54, video.FileSize);
            Assert.Equal("missing", video.FileSizeStatus);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task RepairsPersistedSizesAndAggregatesAndScansOverlappingRootsOnce()
    {
        var folder = Path.Combine(Path.GetTempPath(), "storage-" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(folder, "child"));
        try
        {
            var path = Path.Combine(folder, "video.mp4");
            File.WriteAllBytes(path, new byte[123]);
            File.WriteAllBytes(Path.Combine(folder, "child", "untracked.bin"), new byte[77]);
            await Db.Insertable(new DouyinCookie { Id = "cookie", UserName = "test", Cookies = "", SavePath = folder, UpSavePath = Path.Combine(folder, "child") }).ExecuteCommandAsync();
            await Db.Insertable(new DouyinVideo { Id = "a", VideoSavePath = path, FileSize = 999, ViedoType = VideoTypeEnum.dy_follows, SyncTime = DateTime.Now }).ExecuteCommandAsync();
            await Db.Insertable(new DouyinVideo { Id = "b", VideoSavePath = Path.Combine(folder, "gone.mp4"), FileSize = 999, ViedoType = VideoTypeEnum.dy_follows, SyncTime = DateTime.Now }).ExecuteCommandAsync();
            await new DouyinVideoStatisticsService(Db).EnsureInitializedAsync();
            var service = new StorageMaintenanceService(Db);
            Assert.Equal("repair", (await service.StartAsync(false)).Phase);
            await service.StepAsync(default);
            Assert.Equal(2, (await service.GetAsync()).Processed);
            // Resume using a fresh service instance, as after a restart.
            service = new StorageMaintenanceService(Db);
            for (int step = 0; step < 10 && (await service.GetAsync()).Phase != "complete"; step++)
                await service.StepAsync(default);
            var result = await service.GetAsync();
            Assert.Equal("complete", result.Phase);
            Assert.Equal(200, result.DirectoryBytes);
            Assert.Single(result.Directories);
            Assert.Equal(1, result.MissingWorks);
            Assert.True(result.DiagnosticsReady);
            Assert.Equal(123, result.ReferencedBytes);
            Assert.Equal(123, result.UniqueFileBytes);
            Assert.Equal(0, result.DuplicateBytes);
            Assert.Equal(1, result.MissingPrimaryFiles);
            var video = await Db.Queryable<DouyinVideo>().InSingleAsync("a");
            Assert.Equal(123, video.FileSize);
            Assert.Equal("ok", video.FileSizeStatus);
            var aggregate = await Db.Queryable<DouyinVideoStatistic>().InSingleAsync("global");
            Assert.Equal(123, aggregate.TotalFileSize);
            // Completed scans may be explicitly run again.
            Assert.Equal("repair", (await service.StartAsync(false)).Phase);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task DiagnosticsExplainDuplicateReferencesOutsideRootsAndCoverOnlyMissing()
    {
        var folder = Path.Combine(Path.GetTempPath(), "diagnostics-" + Guid.NewGuid());
        var inside = Path.Combine(folder, "media");
        Directory.CreateDirectory(inside);
        try
        {
            var source = Path.Combine(inside, "shared.mp4");
            var external = Path.Combine(folder, "external.mp4");
            File.WriteAllBytes(source, new byte[50]);
            File.WriteAllBytes(external, new byte[80]);
            var videos = new[]
            {
                new DouyinVideo { Id = "a", VideoTitle = "first", Author = "author", VideoSavePath = source, VideoCoverSavePath = Path.Combine(inside, "missing-cover.jpg") },
                new DouyinVideo { Id = "b", VideoTitle = "second", VideoSavePath = source },
                new DouyinVideo { Id = "c", VideoTitle = "external", VideoSavePath = external },
                new DouyinVideo { Id = "d", VideoTitle = "unknown" }
            };
            await Db.Insertable(videos).ExecuteCommandAsync();
            await Db.Insertable(new DouyinCookie { Id = "cookie", UserName = "test", SavePath = inside }).ExecuteCommandAsync();
            await new DouyinVideoStatisticsService(Db).EnsureInitializedAsync();
            var maintenance = new StorageMaintenanceService(Db);
            await maintenance.StartAsync(false);
            for (int step = 0; step < 12 && (await maintenance.GetAsync()).Phase != "complete"; step++)
                await maintenance.StepAsync(default);
            var state = await maintenance.GetAsync();
            Assert.Equal("complete", state.Phase);
            Assert.Equal(180, state.ReferencedBytes);
            Assert.Equal(130, state.UniqueFileBytes);
            Assert.Equal(50, state.DuplicateBytes);
            Assert.Equal(1, state.DuplicatePaths);
            Assert.Equal(80, state.OutsideRootBytes);
            Assert.Equal(1, state.OutsideRootFiles);
            Assert.Equal(1, state.MissingFiles);
            Assert.Equal(0, state.MissingPrimaryFiles);
            Assert.Equal(1, state.MissingCovers);
            Assert.Equal(1, state.UnresolvedWorks);
            Assert.Equal(2, state.MissingWorks);
            Assert.Equal(state.DirectoryBytes, state.UniqueFileBytes - state.OutsideRootBytes);

            var diagnostics = new StorageDiagnosticsService(Db);
            var missing = await diagnostics.GetDetailsAsync("missing", 1, 1);
            Assert.Equal(2, missing.Total);
            Assert.Single(missing.Items);
            Assert.Equal("first", missing.Items[0].Title);
            Assert.Equal("author", missing.Items[0].Author);
            Assert.Equal("cover", missing.Items[0].Role);
            Assert.Equal("unresolved", (await diagnostics.GetDetailsAsync("missing", 2, 1)).Items[0].Status);
            var duplicates = await diagnostics.GetDetailsAsync("duplicates", 1, 20);
            Assert.Single(duplicates.Items);
            Assert.Equal(2, duplicates.Items[0].References);
            Assert.Equal(50, duplicates.Items[0].ExtraBytes);
            var references = await diagnostics.GetDetailsAsync("references", 1, 20, duplicates.Items[0].PathKey);
            Assert.Equal(2, references.Total);
            Assert.Equal(new[] { "a", "b" }, references.Items.Select(x => x.VideoId));
            var outside = await diagnostics.GetDetailsAsync("outside", 1, 20);
            Assert.Single(outside.Items);
            Assert.Equal(external, outside.Items[0].Path);
            // Batch replay remains idempotent and survives service recreation.
            await diagnostics.CaptureAsync(videos[0], new() { inside });
            await new StorageDiagnosticsService(Db).SummarizeAsync(state);
            Assert.Equal(50, state.DuplicateBytes);
            Assert.Equal(1, state.MissingCovers);
            await maintenance.StartAsync(false);
            Assert.Equal(0, await Db.Queryable<StorageFileReference>().CountAsync());
            Assert.Empty((await diagnostics.GetDetailsAsync("missing", 1, 20)).Items);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void RootsUseDirectoryBoundaries()
    {
        var root = Path.Combine(Path.GetTempPath(), "roots");
        var result = StorageMaintenanceService.CollapseRoots(new[] { root, Path.Combine(root, "child"), root + "-other", root });
        Assert.Equal(2, result.Count);
        Assert.True(StorageDiagnosticsService.IsInsideRoots(Path.Combine(root, "child", "file.mp4"), new[] { root }));
        Assert.False(StorageDiagnosticsService.IsInsideRoots(root + "-other" + Path.DirectorySeparatorChar + "file.mp4", new[] { root }));
    }

    [Fact]
    public async Task DiagnosticsKeepReadFailuresSeparateFromMissingFiles()
    {
        var folder = Path.Combine(Path.GetTempPath(), "diagnostic-error-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            var diagnostics = new StorageDiagnosticsService(Db);
            await diagnostics.CaptureAsync(new DouyinVideo { Id = "bad", VideoSavePath = folder }, new() { folder });
            var state = new StorageProgress();
            await diagnostics.SummarizeAsync(state);
            Assert.Equal(1, state.DiagnosticErrors);
            Assert.Equal(0, state.MissingFiles);
            Assert.Equal(0, state.ReferencedBytes);
            var reference = await Db.Queryable<StorageFileReference>().FirstAsync();
            Assert.Equal("error", reference.Status);
            Assert.Contains("目录", reference.Message);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void NfoUsesLocalActorImageAndActualVideoLength()
    {
        var folder = Path.Combine(Path.GetTempPath(), "nfo-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            var video = new DouyinVideo
            {
                VideoSavePath = Path.Combine(folder, "work.mp4"),
                AuthorAvatar = Path.Combine(folder, "avatar.jpg"),
                Author = "author", VideoTitle = "work", FileSize = 999
            };
            File.WriteAllBytes(video.VideoSavePath, new byte[17]);
            File.WriteAllBytes(video.AuthorAvatar, new byte[3]);
            WorkFileInventory.Refresh(video);
            Assert.Equal(17, video.FileSize);
            NfoFileGenerator.GenerateVideoNfoFile(false, video);
            var xml = System.Xml.Linq.XDocument.Load(Path.ChangeExtension(video.VideoSavePath, ".nfo"));
            Assert.Equal(".actors/author.jpg", xml.Root.Element("actor").Element("thumb").Value);
            Assert.True(File.Exists(Path.Combine(folder, ".actors", "author.jpg")));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void ActorArtworkKeepsLocalCompatibilityAndExistingImages()
    {
        var folder = Path.Combine(Path.GetTempPath(), "actors-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        try
        {
            var source = Path.Combine(folder, "avatar.jpg");
            var destination = Path.Combine(folder, ".actors", "author.jpg");
            File.WriteAllBytes(source, new byte[] { 1, 2, 3 });
            ActorArtwork.EnsureLocalImage(source, destination);
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(destination));
            ActorArtwork.EnsureLocalImage(source, destination);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(destination));
            if (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(source)).DriveFormat == "NTFS")
            {
                // Modifying the same source file must be visible through the local .actors entry.
                File.WriteAllBytes(source, new byte[] { 4, 5, 6 });
                Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(destination));
            }
        }
        finally { Directory.Delete(folder, true); }
    }
}
