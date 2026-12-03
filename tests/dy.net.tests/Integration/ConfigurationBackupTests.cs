using dy.net.model.entity;
using dy.net.model.dto;
using dy.net.service;
using System.Text.Json;
using Xunit;

namespace dy.net.tests.Integration;

public class ConfigurationBackupTests : SqliteTestBase
{
    private ConfigurationBackupService Service => new(Db);
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
    private async Task Seed()
    {
        await Db.Insertable(new AppConfig { Id = "local", Cron = 30, BatchCount = 18, AudioExportPath = "/audio", SkipFileExistenceCheck = true, FollowedTitleTemplate = "{id}", FollowedTitleSeparator = "_", FullFollowedTitleTemplate = "{id}" }).ExecuteCommandAsync();
        await Db.Insertable(new DouyinCookie { Id = "account", MyUserId = "owner", UserName = "user", FavoritePageCursor = "cursor" }).ExecuteCommandAsync();
    }

    [Fact]
    public async Task LegacyBackupPreservesNewFieldsProgressAndUnrelatedAccounts()
    {
        await Seed();
        await Service.ImportAsync(Json("""
            {"conf":{"id":"foreign","cron":45,"batchCount":40},"cookies":[{"id":"account","userName":"updated"}]}
            """));
        var config = await Db.Queryable<AppConfig>().SingleAsync();
        Assert.Equal("local", config.Id);
        Assert.Equal(45, config.Cron);
        Assert.Equal(40, config.BatchCount);
        Assert.Equal("/audio", config.AudioExportPath);
        Assert.True(config.SkipFileExistenceCheck);
        Assert.Equal("cursor", (await Db.Queryable<DouyinCookie>().SingleAsync()).FavoritePageCursor);
        await Service.ImportAsync(Json("""{"cookies":[{"id":"new","userName":"new"}]}"""));
        Assert.Equal(2, await Db.Queryable<DouyinCookie>().CountAsync());
    }

    [Fact]
    public async Task ExportAndRestoreIncludesCategoryAudioSettingsAndAllFollows()
    {
        await Seed();
        await Db.Insertable(new DouyinCollectCate { Id = "category", CookieId = "account", XId = "folder", Name = "folder", CateType = VideoTypeEnum.dy_custom_collect, Sync = true, AutoExportAudio = true, SaveFolder = "/folder", SyncHistoryCursor = "internal" }).ExecuteCommandAsync();
        await Db.Insertable(new DouyinFollowed { Id = "follow", SecUid = "author", UperName = "author", mySelfId = "owner", OpenSync = true, DownloadOriginalQuality = true }).ExecuteCommandAsync();
        var backup = await Service.ExportAsync();
        Assert.Equal(2, backup.GetProperty("schemaVersion").GetInt32());
        Assert.DoesNotContain("SyncHistoryCursor", backup.GetRawText());
        Assert.DoesNotContain("FavoritePageCursor", backup.GetRawText());
        await Db.Deleteable<DouyinCollectCate>().ExecuteCommandAsync();
        await Db.Deleteable<DouyinFollowed>().ExecuteCommandAsync();
        await Service.ImportAsync(backup);
        var category = await Db.Queryable<DouyinCollectCate>().SingleAsync();
        Assert.True(category.AutoExportAudio);
        Assert.True(category.Sync);
        Assert.Equal("/folder", category.SaveFolder);
        Assert.Null(category.SyncHistoryCursor);
        Assert.True((await Db.Queryable<DouyinFollowed>().SingleAsync()).DownloadOriginalQuality);
        await Service.ImportAsync(backup);
        Assert.Equal(1, await Db.Queryable<DouyinCollectCate>().CountAsync());
        Assert.Equal(1, await Db.Queryable<DouyinFollowed>().CountAsync());
    }

    [Fact]
    public async Task AccountNaturalKeyRemapsCategoriesAndPreservesExistingProgress()
    {
        await Seed();
        await Db.Insertable(new DouyinCollectCate { Id = "existing", CookieId = "account", XId = "folder", Name = "folder", CateType = VideoTypeEnum.dy_custom_collect, SyncHistoryCursor = "history" }).ExecuteCommandAsync();
        await Service.ImportAsync(Json("""
            {"cookies":[{"Id":"foreign","MyUserId":"owner"}],"categories":[{"CookieId":"foreign","XId":"folder","CateType":5,"Name":"renamed","Sync":true,"AutoExportAudio":true,"SyncHistoryCursor":"overwrite"}]}
            """));
        Assert.Equal(1, await Db.Queryable<DouyinCookie>().CountAsync());
        var category = await Db.Queryable<DouyinCollectCate>().SingleAsync();
        Assert.Equal("account", category.CookieId);
        Assert.Equal("history", category.SyncHistoryCursor);
        Assert.True(category.AutoExportAudio);
        await Service.ImportAsync(Json("""
            {"categories":[{"CookieId":"account","XId":"folder","CateType":5,"Sync":false}]}
            """));
        category = await Db.Queryable<DouyinCollectCate>().SingleAsync();
        Assert.False(category.Sync);
        Assert.True(category.AutoExportAudio);
        Assert.Equal("renamed", category.Name);
    }

    [Fact]
    public async Task InvalidCategoryRollsBackEarlierConfigAndAccountWrites()
    {
        await Seed();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service.ImportAsync(Json("""
            {"conf":{"Cron":60},"cookies":[{"Id":"new","UserName":"new"}],"categories":[{"CookieId":"missing","XId":"folder","CateType":5}]}
            """)));
        Assert.Equal(30, (await Db.Queryable<AppConfig>().SingleAsync()).Cron);
        Assert.Equal(1, await Db.Queryable<DouyinCookie>().CountAsync());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"schemaVersion\":99,\"cookies\":[]}")]
    [InlineData("{\"cookies\":{}}")]
    public async Task RejectsInvalidBackup(string text)
    {
        await Seed();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service.ImportAsync(Json(text)));
        Assert.Equal(1, await Db.Queryable<DouyinCookie>().CountAsync());
    }
}
