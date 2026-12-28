using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.repository;
using dy.net.service;
using Newtonsoft.Json;
using SqlSugar;
using Xunit;

namespace dy.net.tests.Integration;

public class LibraryServiceTests : SqliteTestBase
{
    private readonly string _mediaRoot;

    public LibraryServiceTests()
    {
        _mediaRoot = Path.Combine(Path.GetTempPath(), "dy-library-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_mediaRoot);
        Db.Insertable(new AppConfig
        {
            Id = "cfg",
            StorageExpansionRoots = "[]",
            FollowedTitleTemplate = "",
            FollowedTitleSeparator = "",
            FullFollowedTitleTemplate = "",
            AudioExportPath = "",
            PriorityLevel = ""
        }).ExecuteCommand();
        Db.Insertable(new DouyinCookie
        {
            Id = "ck1",
            MyUserId = "uid",
            UserName = "tester",
            Cookies = "",
            SecUserId = "sec",
            SavePath = Path.Combine(_mediaRoot, "collect"),
            FavSavePath = Path.Combine(_mediaRoot, "favorite"),
            UpSavePath = Path.Combine(_mediaRoot, "followed"),
            MixPath = Path.Combine(_mediaRoot, "mix"),
            SeriesPath = Path.Combine(_mediaRoot, "series"),
            FavoritePageCursor = "",
            FavoriteBoundaryAwemeId = "",
            CollectPageCursor = "",
            CollectBoundaryAwemeId = "",
            StatusMsg = ""
        }).ExecuteCommand();
    }

    private LibraryService CreateService()
    {
        return new LibraryService(Db, new DouyinCookieService(new DouyinCookieRepository(Db)));
    }

    private DouyinVideo AddVideo(string awemeId, string author, string authorId, VideoTypeEnum type, string relativeFolder, string stem, string content, long fileSize = 0, string resolution = null, DateTime? createTime = null)
    {
        var root = type switch
        {
            VideoTypeEnum.dy_favorite => Path.Combine(_mediaRoot, "favorite"),
            VideoTypeEnum.dy_follows => Path.Combine(_mediaRoot, "followed"),
            _ => Path.Combine(_mediaRoot, "collect")
        };
        var folder = Path.Combine(root, relativeFolder);
        Directory.CreateDirectory(folder);
        var videoPath = Path.Combine(folder, stem + ".mp4");
        File.WriteAllText(videoPath, content);
        File.WriteAllText(Path.Combine(folder, stem + ".nfo"), "<movie/>");

        var video = new DouyinVideo
        {
            Id = Guid.NewGuid().ToString("N"),
            AwemeId = awemeId,
            CookieId = "ck1",
            Author = author,
            AuthorId = authorId,
            VideoTitle = "标题" + awemeId,
            ViedoType = type,
            VideoSavePath = videoPath,
            VideoCoverSavePath = Path.Combine(folder, stem + ".jpg"),
            FileSize = fileSize > 0 ? fileSize : content.Length,
            Resolution = resolution,
            CreateTime = createTime ?? new DateTime(2025, 3, 5),
            SyncTime = new DateTime(2026, 1, 1)
        };
        Db.Insertable(video).ExecuteCommand();
        return video;
    }

    [Fact]
    public async Task AuthorRenames_DetectsNicknameChangedForSameAuthorId()
    {
        var old = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", "aaa");
        old.SyncTime = new DateTime(2025, 1, 1);
        Db.Updateable(old).ExecuteCommand();
        AddVideo("aw2", "李四", "uid1", VideoTypeEnum.dy_collects, Path.Combine("李四", "作品2"), "作品2", "bbb");

        var renames = await CreateService().GetAuthorRenamesAsync();

        var rename = Assert.Single(renames);
        Assert.Equal("uid1", rename.AuthorId);
        Assert.Equal("李四", rename.CurrentName);
        Assert.Contains("张三", rename.PreviousNames);
        Assert.Equal(2, rename.VideoCount);
    }

    [Fact]
    public async Task PlanAndApply_ByMonth_MovesFolderAndUpdatesRecord()
    {
        var video = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", "aaa", createTime: new DateTime(2025, 3, 5));
        var service = CreateService();

        var plan = await service.BuildPlanAsync(new LibraryPlanRequest { Mode = "month" });

        var item = Assert.Single(plan.Items);
        Assert.Equal("ready", item.Status);
        // 默认文件夹模板 {title}，作品目录按视频标题重排
        var expectedFolder = Path.Combine(_mediaRoot, "collect", "2025-03", "标题aw1");
        Assert.Equal(expectedFolder, item.NewFolder);

        var result = await service.ApplyPlanAsync(new LibraryPlanRequest { Mode = "month" });

        Assert.Equal(1, result.Succeeded);
        Assert.True(Directory.Exists(expectedFolder));
        Assert.False(Directory.Exists(Path.Combine(_mediaRoot, "collect", "张三", "作品1")));
        var updated = Db.Queryable<DouyinVideo>().Where(x => x.Id == video.Id).First();
        Assert.Equal(Path.Combine(expectedFolder, "作品1.mp4"), updated.VideoSavePath);
        var saved = JsonConvert.DeserializeObject<List<string>>(updated.SavedFiles) ?? new List<string>();
        Assert.Contains(Path.Combine(expectedFolder, "作品1.mp4"), saved);
        Assert.DoesNotContain(Path.Combine(_mediaRoot, "collect", "张三", "作品1", "作品1.mp4"), saved);
    }

    [Fact]
    public async Task Plan_FileNameTemplate_RenamesVideoAndSidecars()
    {
        var video = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", "aaa");
        var service = CreateService();

        var result = await service.ApplyPlanAsync(new LibraryPlanRequest
        {
            Mode = "author",
            FileNameTemplate = "{author}-{title}"
        });

        Assert.Equal(1, result.Succeeded);
        var folder = Path.Combine(_mediaRoot, "collect", "张三", "标题aw1");
        var expectedVideo = Path.Combine(folder, "张三-标题aw1.mp4");
        Assert.True(File.Exists(expectedVideo));
        Assert.True(File.Exists(Path.Combine(folder, "张三-标题aw1.nfo")));
        Assert.False(File.Exists(Path.Combine(folder, "作品1.mp4")));
        var updated = Db.Queryable<DouyinVideo>().Where(x => x.Id == video.Id).First();
        Assert.Equal(expectedVideo, updated.VideoSavePath);
    }

    [Fact]
    public async Task ApplyAuthorRename_UpdatesRecordsAndRenamesAuthorFolder()
    {
        var video = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", "aaa");
        var service = CreateService();

        var result = await service.ApplyAuthorRenameAsync(new LibraryAuthorApplyRequest { AuthorId = "uid1", NewName = "李四" });

        Assert.Equal(1, result.UpdatedVideos);
        Assert.Equal(1, result.MovedFolders);
        var expectedFolder = Path.Combine(_mediaRoot, "collect", "李四", "作品1");
        Assert.True(Directory.Exists(expectedFolder));
        Assert.False(Directory.Exists(Path.Combine(_mediaRoot, "collect", "张三")));
        var updated = Db.Queryable<DouyinVideo>().Where(x => x.Id == video.Id).First();
        Assert.Equal("李四", updated.Author);
        Assert.Equal(Path.Combine(expectedFolder, "作品1.mp4"), updated.VideoSavePath);
    }

    [Fact]
    public async Task Plan_SkipsCustomAuthorFolder()
    {
        AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("我的收藏夹", "作品1"), "作品1", "aaa");

        var plan = await CreateService().BuildPlanAsync(new LibraryPlanRequest { Mode = "author" });

        var item = Assert.Single(plan.Items);
        Assert.Equal("skip", item.Status);
        Assert.Contains("自定义", item.Reason);
    }

    [Fact]
    public async Task Apply_RollbackRestoresFolderAndRecord()
    {
        var video = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", "aaa");
        var service = CreateService();
        var applied = await service.ApplyPlanAsync(new LibraryPlanRequest { Mode = "flat" });
        Assert.Equal(1, applied.Succeeded);

        var rolled = await service.RollbackAsync(applied.BatchId);

        Assert.Equal(1, rolled.Succeeded);
        var originalFolder = Path.Combine(_mediaRoot, "collect", "张三", "作品1");
        Assert.True(Directory.Exists(originalFolder));
        var updated = Db.Queryable<DouyinVideo>().Where(x => x.Id == video.Id).First();
        Assert.Equal(Path.Combine(originalFolder, "作品1.mp4"), updated.VideoSavePath);
    }

    [Fact]
    public async Task ScanDuplicates_FindsSameAwemeIdAndSameContentGroups()
    {
        AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", new string('a', 20));
        AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_favorite, Path.Combine("张三", "作品1副本"), "作品1副本", new string('a', 20));
        AddVideo("aw2", "王五", "uid2", VideoTypeEnum.dy_collects, Path.Combine("王五", "作品2"), "作品2", new string('b', 30));
        AddVideo("aw3", "赵六", "uid3", VideoTypeEnum.dy_collects, Path.Combine("赵六", "作品3"), "作品3", new string('b', 30));

        var scan = await CreateService().ScanDuplicatesAsync();

        Assert.Contains(scan.Groups, g => g.Level == "aweme_id" && g.Items.Count == 2);
        Assert.Contains(scan.Groups, g => g.Level == "sha256" && g.Items.Count == 2);
        Assert.True(scan.GroupCount >= 2);
        Assert.All(scan.Groups, g => Assert.False(string.IsNullOrWhiteSpace(g.RecommendKeepVideoId)));
    }

    [Fact]
    public async Task CleanDuplicates_MovesFolderDeletesRecordAndWritesTombstone()
    {
        var keep = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", new string('a', 20));
        var remove = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1旧"), "作品1旧", new string('a', 20));

        var result = await CreateService().CleanDuplicatesAsync(new LibraryCleanRequest
        {
            Groups = new List<LibraryCleanGroupInput>
            {
                new() { KeepVideoId = keep.Id, RemoveVideoIds = new List<string> { remove.Id } }
            }
        });

        Assert.True(result.Cleaned == 1, string.Join(" | ", result.Items.Select(x => x.Action + ":" + x.Message)));
        Assert.Equal(0, result.Failed);
        Assert.NotNull(Db.Queryable<DouyinVideo>().Where(x => x.Id == keep.Id).First());
        Assert.Null(Db.Queryable<DouyinVideo>().Where(x => x.Id == remove.Id).First());
        Assert.False(Directory.Exists(Path.Combine(_mediaRoot, "collect", "张三", "作品1旧")));

        var tombstone = Db.Queryable<LibraryTombstone>().Where(x => x.AwemeId == "aw1").First();
        Assert.NotNull(tombstone);
        Assert.Equal("ck1", tombstone.CookieId);
        Assert.Equal((int)VideoTypeEnum.dy_collects, tombstone.ViedoType);

        var operation = Db.Queryable<LibraryOperation>().Where(x => x.BatchId == result.BatchId && x.Action == "cleanup").First();
        Assert.NotNull(operation);
        Assert.True(Directory.Exists(operation.NewPath));
    }
}
