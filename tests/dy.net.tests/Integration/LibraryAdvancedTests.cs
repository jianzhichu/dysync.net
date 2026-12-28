using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.model.response;
using dy.net.repository;
using dy.net.service;
using Newtonsoft.Json;
using SqlSugar;
using Xunit;

namespace dy.net.tests.Integration;

public class LibraryAdvancedTests : SqliteTestBase
{
    private readonly string _root;

    public LibraryAdvancedTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "dy-library-adv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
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
            SavePath = Path.Combine(_root, "collect"),
            FavSavePath = Path.Combine(_root, "favorite"),
            UpSavePath = Path.Combine(_root, "followed"),
            MixPath = Path.Combine(_root, "mix"),
            SeriesPath = Path.Combine(_root, "series"),
            FavoritePageCursor = "",
            FavoriteBoundaryAwemeId = "",
            CollectPageCursor = "",
            CollectBoundaryAwemeId = "",
            StatusMsg = ""
        }).ExecuteCommand();
        Directory.CreateDirectory(Path.Combine(_root, "collect"));
        Directory.CreateDirectory(Path.Combine(_root, "favorite"));
        Directory.CreateDirectory(Path.Combine(_root, "followed"));
        Directory.CreateDirectory(Path.Combine(_root, "all"));
    }

    private LibraryService CreateService()
    {
        return new LibraryService(Db, new DouyinCookieService(new DouyinCookieRepository(Db)));
    }

    private DouyinVideo AddVideo(string awemeId, string author, string authorId, VideoTypeEnum type, string relativeFolder, string stem, string content)
    {
        var root = type switch
        {
            VideoTypeEnum.dy_favorite => Path.Combine(_root, "favorite"),
            VideoTypeEnum.dy_follows => Path.Combine(_root, "followed"),
            _ => Path.Combine(_root, "collect")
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
            FileSize = content.Length,
            Resolution = "1080x1920",
            CreateTime = new DateTime(2025, 3, 5),
            SyncTime = new DateTime(2026, 1, 1)
        };
        Db.Insertable(video).ExecuteCommand();
        return video;
    }

    private LibrarySettingDto Setting(string layout = "author", string priority = "root", bool enabled = true)
    {
        return new LibrarySettingDto
        {
            UnifiedRootEnabled = enabled,
            UnifiedRootPath = Path.Combine(_root, "all"),
            Layout = layout,
            SavePathPriority = priority
        };
    }

    [Fact]
    public async Task SaveSetting_RejectsMissingUnifiedRoot()
    {
        var service = CreateService();
        var request = Setting();
        request.UnifiedRootPath = Path.Combine(_root, "no-such-dir");
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveSettingAsync(request));
    }

    [Fact]
    public async Task SaveSetting_ThenMigrate_MovesHistoryIntoUnifiedRoot()
    {
        var video = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", "aaa");
        var service = CreateService();

        var saved = await service.SaveSettingAsync(Setting());
        Assert.True(saved.UnifiedRootEnabled);
        Assert.True(saved.RootStatus.Exists);
        Assert.True(saved.RootStatus.Writable);

        var json = await service.MigrateUnifiedAsync(null);
        var result = JsonConvert.DeserializeObject<LibraryApplyResult>(json);

        Assert.Equal(1, result.Succeeded);
        var expectedFolder = Path.Combine(_root, "all", "张三", "标题aw1");
        Assert.True(Directory.Exists(expectedFolder));
        Assert.False(Directory.Exists(Path.Combine(_root, "collect", "张三", "作品1")));
        var updated = Db.Queryable<DouyinVideo>().Where(x => x.Id == video.Id).First();
        Assert.Equal(Path.Combine(expectedFolder, "作品1.mp4"), updated.VideoSavePath);
    }

    [Fact]
    public async Task Migrate_FlatLayout_PutsFoldersDirectlyUnderUnifiedRoot()
    {
        AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", "aaa");
        var service = CreateService();
        await service.SaveSettingAsync(Setting(layout: "flat"));

        var json = await service.MigrateUnifiedAsync(null);
        var result = JsonConvert.DeserializeObject<LibraryApplyResult>(json);

        Assert.Equal(1, result.Succeeded);
        Assert.True(Directory.Exists(Path.Combine(_root, "all", "标题aw1")));
    }

    [Fact]
    public async Task MissingClean_RequiresConfirm_ThenAutoMatchRestores()
    {
        AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "在"), "在", "keep");
        var gone = AddVideo("aw2", "李四", "uid2", VideoTypeEnum.dy_collects, Path.Combine("李四", "丢"), "丢", "lost");
        Directory.Delete(Path.GetDirectoryName(gone.VideoSavePath), true);
        var service = CreateService();

        var scan = await service.ScanMissingAsync();
        Assert.False(scan.Blocked);
        Assert.Equal(1, scan.MissingCount);
        Assert.True(scan.Ratio > 0.3);

        await Assert.ThrowsAsync<ArgumentException>(() => service.CleanMissingAsync(new LibraryCleanMissingRequest { All = true, Confirmed = false }, null));

        var json = await service.CleanMissingAsync(new LibraryCleanMissingRequest { All = true, Confirmed = true }, null);
        var result = JsonConvert.DeserializeObject<LibraryBatchResultDto>(json);
        Assert.True(result.Cleaned == 1, result.Message + " | " + string.Join(" | ", result.Items.Select(x => x.Action + ":" + x.Message)));
        Assert.Null(Db.Queryable<DouyinVideo>().Where(x => x.Id == gone.Id).First());
        var recycle = Db.Queryable<LibraryRecycle>().Where(x => x.VideoId == gone.Id).First();
        Assert.NotNull(recycle);
        Assert.Equal("missing", recycle.Reason);
        Assert.True(string.IsNullOrWhiteSpace(recycle.RecycleFolder));
        Assert.NotNull(Db.Queryable<LibraryTombstone>().Where(x => x.AwemeId == "aw2").First());

        // 模拟挂载盘恢复，原目录文件重新出现后一键匹配恢复
        Directory.CreateDirectory(Path.GetDirectoryName(gone.VideoSavePath));
        File.WriteAllText(gone.VideoSavePath, "lost");
        var restore = await service.AutoMatchRestoreAsync();
        Assert.Equal(1, restore.Restored);
        Assert.NotNull(Db.Queryable<DouyinVideo>().Where(x => x.Id == gone.Id).First());
        Assert.Null(Db.Queryable<LibraryTombstone>().Where(x => x.AwemeId == "aw2").First());
        Assert.True(Db.Queryable<LibraryRecycle>().Where(x => x.Id == recycle.Id).First().Restored);
    }

    [Fact]
    public async Task BatchQuery_And_BatchDelete_ThenRestoreByBatch()
    {
        var v1 = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", "aaa");
        var v2 = AddVideo("aw2", "李四", "uid2", VideoTypeEnum.dy_collects, Path.Combine("李四", "作品2"), "作品2", "bbb");
        var v3 = AddVideo("aw3", "王五", "uid3", VideoTypeEnum.dy_favorite, Path.Combine("王五", "作品3"), "作品3", "ccc");
        var service = CreateService();

        var byType = await service.QueryVideosAsync(new LibraryVideoQueryRequest { Type = "dy_favorite", PageIndex = 1, PageSize = 10 });
        Assert.Equal(1, byType.Total);
        Assert.Equal(v3.Id, byType.Items[0].VideoId);

        var byKeyword = await service.QueryVideosAsync(new LibraryVideoQueryRequest { Keyword = "aw2", PageIndex = 1, PageSize = 10 });
        Assert.Equal(1, byKeyword.Total);
        Assert.Equal(v2.Id, byKeyword.Items[0].VideoId);

        var json = await service.BatchDeleteAsync(new List<string> { v2.Id, v3.Id }, null);
        var result = JsonConvert.DeserializeObject<LibraryBatchResultDto>(json);
        Assert.True(result.Cleaned == 2, result.Message + " | " + string.Join(" | ", result.Items.Select(x => x.Action + ":" + x.Message)));
        Assert.Null(Db.Queryable<DouyinVideo>().Where(x => x.Id == v2.Id).First());
        Assert.False(Directory.Exists(Path.Combine(_root, "collect", "李四", "作品2")));
        Assert.True(File.Exists(Path.Combine(_root, "collect", ".library_recycle", ".nomedia")));

        var restore = await service.RestoreAsync(new LibraryRecycleRestoreRequest { BatchId = result.BatchId });
        Assert.Equal(2, restore.Restored);
        Assert.NotNull(Db.Queryable<DouyinVideo>().Where(x => x.Id == v2.Id).First());
        Assert.NotNull(Db.Queryable<DouyinVideo>().Where(x => x.Id == v3.Id).First());
        Assert.True(Directory.Exists(Path.Combine(_root, "collect", "李四", "作品2")));
        Assert.True(Directory.Exists(Path.Combine(_root, "favorite", "王五", "作品3")));
        Assert.Null(Db.Queryable<LibraryTombstone>().Where(x => x.AwemeId == "aw2").First());
    }

    [Fact]
    public async Task DuplicateClean_UsesHiddenRecycle_AndRestoreBringsFolderBack()
    {
        var keep = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", new string('a', 20));
        var remove = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1旧"), "作品1旧", new string('a', 20));
        var service = CreateService();

        var result = await service.CleanDuplicatesAsync(new LibraryCleanRequest
        {
            Groups = new List<LibraryCleanGroupInput>
            {
                new() { KeepVideoId = keep.Id, RemoveVideoIds = new List<string> { remove.Id } }
            }
        });
        Assert.True(result.Cleaned == 1, string.Join(" | ", result.Items.Select(x => x.Action + ":" + x.Message)));

        var recycleList = await service.GetRecycleAsync();
        var item = Assert.Single(recycleList.Items);
        Assert.Contains(".library_recycle", item.RecycleFolder);
        Assert.True(item.Restorable);
        Assert.Equal("duplicate", item.Reason);
        Assert.True(File.Exists(Path.Combine(_root, "collect", ".library_recycle", ".nomedia")));

        var restore = await service.RestoreAsync(new LibraryRecycleRestoreRequest { Ids = new List<string> { item.Id } });
        Assert.Equal(1, restore.Restored);
        Assert.True(Directory.Exists(Path.Combine(_root, "collect", "张三", "作品1旧")));
        Assert.NotNull(Db.Queryable<DouyinVideo>().Where(x => x.Id == remove.Id).First());
        Assert.Null(Db.Queryable<LibraryTombstone>().Where(x => x.AwemeId == "aw1").First());
    }

    [Fact]
    public async Task FollowRemark_IsAttachedToPageListAndSearchable()
    {
        Db.Insertable(new DouyinFollowed
        {
            Id = "f1",
            SecUid = "sec-u1",
            mySelfId = "ME-1",
            UperId = "u1",
            UperName = "张三",
            DouyinNo = "dy123",
            LastSyncTime = new DateTime(2026, 1, 1)
        }).ExecuteCommand();
        var service = CreateService();

        await service.SetFollowRemarkAsync(new FollowRemarkSetRequest { mySelfId = "ME-1", UperId = "u1", RemarkName = "老王备注" });

        var repository = new DouyinFollowRepository(Db);
        var page = await repository.GetPagedAsync(new FollowRequestDto { MySelfId = "ME-1", FollowUserName = "老王备注", PageIndex = 1, PageSize = 10 });
        Assert.Equal(1, page.totalCount);
        Assert.Equal("老王备注", page.list[0].RemarkName);

        var byName = await repository.GetPagedAsync(new FollowRequestDto { MySelfId = "ME-1", FollowUserName = "张三", PageIndex = 1, PageSize = 10 });
        Assert.Equal(1, byName.totalCount);
        Assert.Equal("老王备注", byName.list[0].RemarkName);

        await service.SetFollowRemarkAsync(new FollowRemarkSetRequest { mySelfId = "ME-1", UperId = "u1", RemarkName = "" });
        Assert.Empty(await service.GetFollowRemarksAsync("ME-1"));
    }

    [Fact]
    public async Task Plan_FolderTemplate_CollisionWithinSamePlanGetsAwemeIdSuffix()
    {
        AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", "aaa");
        AddVideo("aw2", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品2"), "作品2", "bbb");
        var rows = Db.Queryable<DouyinVideo>().Where(x => x.AuthorId == "uid1").ToList();
        rows.ForEach(x => x.VideoTitle = "同名");
        Db.Updateable(rows).ExecuteCommand();

        var plan = await CreateService().BuildPlanAsync(new LibraryPlanRequest { Mode = "author" });

        Assert.Equal(2, plan.ReadyCount);
        var folders = plan.Items.Select(x => x.NewFolder).ToList();
        Assert.Equal(2, folders.Distinct().Count());
        Assert.Contains(folders, f => Path.GetFileName(f) == "同名");
        Assert.Contains(folders, f => Path.GetFileName(f).StartsWith("同名_aw"));
    }

    [Fact]
    public async Task HealthCheck_ReportsMissingFilesAndDatabaseStatus()
    {
        AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "在"), "在", "keep");
        var gone = AddVideo("aw2", "李四", "uid2", VideoTypeEnum.dy_collects, Path.Combine("李四", "丢"), "丢", "lost");
        Directory.Delete(Path.GetDirectoryName(gone.VideoSavePath), true);

        var json = await CreateService().HealthCheckAsync(null);
        var report = JsonConvert.DeserializeObject<LibraryHealthReportDto>(json);

        Assert.NotNull(report);
        Assert.Equal(2, report.VideoCount);
        var missing = Assert.Single(report.Items, x => x.Key == "missing_files");
        Assert.Equal("danger", missing.Severity);
        Assert.Equal(1, missing.Count);
        Assert.True(report.DangerCount >= 1, "DangerCount=" + report.DangerCount);
        var database = Assert.Single(report.Items, x => x.Key == "database");
        Assert.Equal("ok", database.Severity);
        Assert.True(report.DatabaseBytes > 0);
        Assert.Contains(report.Items, x => x.Key == "database");
        Assert.Contains(report.Items, x => x.Key == "storage_roots");
    }

    [Fact]
    public async Task BatchDelete_AutoBacksUpDatabase()
    {
        var video = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "作品1"), "作品1", "aaa");
        var service = CreateService();
        await service.BatchDeleteAsync(new List<string> { video.Id }, null);

        var dbPath = Db.CurrentConnectionConfig.ConnectionString.Split('=', 2)[1];
        var backupDir = Path.Combine(Path.GetDirectoryName(dbPath) ?? ".", "backup");
        Assert.True(Directory.Exists(backupDir));
        Assert.NotEmpty(Directory.GetFiles(backupDir, "dy_*.sqlite"));
    }

    [Fact]
    public async Task Restore_BlocksWhenSameAwemeExists_ButAllowsDuplicateUndo()
    {
        AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "在"), "在", "keep");
        var gone = AddVideo("aw1", "张三", "uid1", VideoTypeEnum.dy_collects, Path.Combine("张三", "丢"), "丢", "lost");
        Directory.Delete(Path.GetDirectoryName(gone.VideoSavePath), true);
        var service = CreateService();
        await service.CleanMissingAsync(new LibraryCleanMissingRequest { All = true, Confirmed = true }, null);
        var recycle = Db.Queryable<LibraryRecycle>().Where(x => x.VideoId == gone.Id).First();

        var restore = await service.RestoreAsync(new LibraryRecycleRestoreRequest { Ids = new List<string> { recycle.Id } });

        Assert.Equal(0, restore.Restored);
        Assert.Equal(1, restore.Skipped);
        Assert.Contains("已有该作品", restore.Items[0].Message);
    }

    [Fact]
    public async Task Setting_GuidePendingOnce_And_PreferencesSaved()
    {
        var service = CreateService();
        var initial = await service.GetSettingAsync();
        Assert.True(initial.GuidePending);

        await service.CompleteGuideAsync();
        var request = Setting();
        request.PlaybackAutoNext = false;
        request.PlaybackMuted = false;
        request.PlaybackSpeed = 1.5;
        request.AuthorRenamePolicy = "auto_name";
        request.FolderNameTemplate = "{date}-{author}-{title}";
        var saved = await service.SaveSettingAsync(request);

        Assert.False(saved.GuidePending);
        Assert.False(saved.PlaybackAutoNext);
        Assert.False(saved.PlaybackMuted);
        Assert.Equal(1.5, saved.PlaybackSpeed);
        Assert.Equal("auto_name", saved.AuthorRenamePolicy);
        Assert.Equal("{date}-{author}-{title}", saved.FolderNameTemplate);
        Assert.False((await service.GetSettingAsync()).GuidePending);
    }

    [Fact]
    public async Task FollowSyncPolicy_AutoName_UpdatesDatabaseOnly()
    {
        var video = AddVideo("aw1", "旧名", "uid1", VideoTypeEnum.dy_collects, Path.Combine("旧名", "作品1"), "作品1", "aaa");
        var service = CreateService();
        var request = Setting();
        request.AuthorRenamePolicy = "auto_name";
        await service.SaveSettingAsync(request);

        var changed = await service.HandleFollowSyncAuthorPolicyAsync(new List<FollowingsItem>
        {
            new() { UperId = "uid1", NickName = "新名" }
        });

        Assert.Equal(1, changed);
        var updated = Db.Queryable<DouyinVideo>().Where(x => x.Id == video.Id).First();
        Assert.Equal("新名", updated.Author);
        Assert.True(Directory.Exists(Path.Combine(_root, "collect", "旧名", "作品1")));
    }

    [Fact]
    public void TaskResultJson_UsesCamelCaseKeys()
    {
        var json = LibraryTaskJson.Serialize(new LibraryHealthReportDto
        {
            VideoCount = 1,
            DangerCount = 2,
            Items = new List<LibraryHealthItemDto>
            {
                new() { Key = "missing_files", Severity = "warn", FixTab = "videos-missing" },
            },
        });

        Assert.Contains("\"videoCount\":", json);
        Assert.Contains("\"dangerCount\":", json);
        Assert.Contains("\"fixTab\":", json);
        Assert.DoesNotContain("\"VideoCount\"", json);
        Assert.DoesNotContain("\"FixTab\"", json);

        var back = JsonConvert.DeserializeObject<LibraryHealthReportDto>(json);
        Assert.Equal(1, back.VideoCount);
        Assert.Equal("videos-missing", back.Items[0].FixTab);
    }
}
