using dy.net.model.entity;
using dy.net.model.dto;
using dy.net.utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SqlSugar;
using System.Reflection;
using System.Text.Json;

namespace dy.net.service;

/// <summary>Versioned configuration backup. Imports merge supplied fields, never delete unrelated rows.</summary>
public sealed class ConfigurationBackupService
{
    private readonly ISqlSugarClient db;
    public ConfigurationBackupService(ISqlSugarClient db) { this.db = db; }

    private static bool IsSetting(PropertyInfo property) => property.CanWrite
        && property.GetCustomAttribute<Newtonsoft.Json.JsonIgnoreAttribute>() == null
        && property.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() == null
        && !(property.DeclaringType == typeof(DouyinCollectCate) && property.Name.StartsWith("Sync") && property.Name != "Sync")
        && !(property.DeclaringType == typeof(DouyinCookie) && new[] { "CollHasSyncd", "FavHasSyncd", "UperSyncd" }.Contains(property.Name));

    private static JObject Settings<T>(T value)
    {
        var result = JObject.FromObject(value);
        var names = typeof(T).GetProperties().Where(IsSetting).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var property in result.Properties().ToList())
            if (!names.Contains(property.Name)) property.Remove();
        return result;
    }

    public async Task<JsonElement> ExportAsync()
    {
        var backup = new JObject
        {
            ["schemaVersion"] = 2,
            ["exportedAt"] = DateTimeOffset.UtcNow,
            ["conf"] = await db.Queryable<AppConfig>().FirstAsync() is { } config ? Settings(config) : JValue.CreateNull(),
            ["cookies"] = new JArray((await db.Queryable<DouyinCookie>().ToListAsync()).Select(Settings)),
            ["follows"] = new JArray((await db.Queryable<DouyinFollowed>().ToListAsync()).Select(Settings)),
            ["categories"] = new JArray((await db.Queryable<DouyinCollectCate>().ToListAsync()).Select(Settings))
        };
        using var document = JsonDocument.Parse(backup.ToString(Formatting.None));
        return document.RootElement.Clone();
    }

    private static JToken Field(JObject obj, string name) => obj.GetValue(name, StringComparison.OrdinalIgnoreCase);
    private static string Text(JObject obj, string name) => Field(obj, name)?.Value<string>();
    private static void Merge<T>(T target, JObject source, params string[] protectedNames)
    {
        foreach (var property in typeof(T).GetProperties().Where(IsSetting))
        {
            if (protectedNames.Contains(property.Name)) continue;
            var value = Field(source, property.Name);
            if (value != null) property.SetValue(target, value.ToObject(property.PropertyType));
        }
    }
    private static List<JObject> Rows(JObject root, string name)
    {
        var value = Field(root, name);
        if (value == null || value.Type == JTokenType.Null) return new();
        if (value is not JArray array || array.Any(x => x is not JObject))
            throw new InvalidOperationException($"{name} 必须是对象数组");
        return array.Cast<JObject>().ToList();
    }
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private async Task Save<T>(T value, bool exists) where T : class, new()
    {
        if (exists) await db.Updateable(value).ExecuteCommandAsync();
        else await db.Insertable(value).ExecuteCommandAsync();
    }

    /// <summary>导入的配置同样包含用户可提交的路径，写入数据库前必须校验。</summary>
    private static void ValidateUserPaths(AppConfig config)
    {
        if (config == null) return;

        try
        {
            config.StorageExpansionRoots = UserPathGuard.NormalizeStorageExpansionRoots(config.StorageExpansionRoots);

            if (UserPathGuard.IsFnos && !string.IsNullOrWhiteSpace(config.AudioExportPath))
            {
                config.AudioExportPath = UserPathGuard.ValidateDirectory(
                    config.AudioExportPath, "音频导出路径", mustExist: false);
            }
        }
        catch (UserPathException ex)
        {
            throw new InvalidOperationException(ex.Message);
        }
    }

    private static void ValidateUserPaths(DouyinCookie cookie)
    {
        if (cookie == null || !UserPathGuard.IsFnos) return;

        try
        {
            cookie.SavePath = ValidateOptionalDirectory(cookie.SavePath, "收藏存储路径");
            cookie.FavSavePath = ValidateOptionalDirectory(cookie.FavSavePath, "喜欢视频存储路径");
            cookie.UpSavePath = ValidateOptionalDirectory(cookie.UpSavePath, "上传视频存储路径");
            cookie.MixPath = ValidateOptionalDirectory(cookie.MixPath, "合集存储路径");
            cookie.SeriesPath = ValidateOptionalDirectory(cookie.SeriesPath, "短剧存储路径");
        }
        catch (UserPathException ex)
        {
            throw new InvalidOperationException(ex.Message);
        }
    }

    private static string ValidateOptionalDirectory(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        return UserPathGuard.ValidateDirectory(path, label, mustExist: false);
    }

    /// <summary>只拦截路径分隔符和 . / ..，兼容历史备份里的普通文件夹名（含空格、短横线等）。</summary>
    private static bool IsSingleFolderName(string name)
        => name != "."
           && name != ".."
           && name.IndexOf('\0') < 0
           && name.IndexOf('/') < 0
           && name.IndexOf('\\') < 0;

    public async Task ImportAsync(JsonElement data)
    {
        Require(data.ValueKind == JsonValueKind.Object, "备份必须是 JSON 对象");
        var root = JObject.Parse(data.GetRawText());
        var version = Field(root, "schemaVersion");
        Require(version == null || version.Type == JTokenType.Integer && version.Value<int>() is >= 1 and <= 2, "不支持此备份格式版本");
        Require(new[] { "conf", "cookies", "follows", "categories" }.Any(x => Field(root, x) is { Type: not JTokenType.Null }), "文件中没有可导入的配置");
        var conf = Field(root, "conf");
        Require(conf == null || conf.Type == JTokenType.Null || conf is JObject, "conf 必须是配置对象");
        var cookies = Rows(root, "cookies");
        var follows = Rows(root, "follows");
        var categories = Rows(root, "categories");
        db.Ado.BeginTran();
        try
        {
            if (conf is JObject settings)
            {
                var current = await db.Queryable<AppConfig>().FirstAsync();
                var merged = current ?? new AppConfig { Id = Guid.NewGuid().ToString("N") };
                Merge(merged, settings, "Id", "IsFirstRunning");
                Require(merged.Cron >= 15, "同步周期不能少于 15 分钟");
                Require(merged.BatchCount is >= 1 and <= 40, "单次同步数量必须在 1–40 之间");
                ValidateUserPaths(merged);
                await Save(merged, current != null);
            }
            var accountMap = new Dictionary<string, string>();
            var accounts = await db.Queryable<DouyinCookie>().ToListAsync();
            foreach (var row in cookies)
            {
                var id = Text(row, "Id");
                Require(!string.IsNullOrWhiteSpace(id), "账号缺少 Id");
                Require(!accountMap.ContainsKey(id), "备份中存在重复账号 Id");
                var userId = Text(row, "MyUserId");
                var existing = accounts.FirstOrDefault(x => !string.IsNullOrWhiteSpace(userId) && x.MyUserId == userId)
                    ?? accounts.FirstOrDefault(x => x.Id == id);
                Require(existing == null || string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(existing.MyUserId) || existing.MyUserId == userId, "账号 Id 与现有账号冲突");
                var account = existing ?? new DouyinCookie { Id = id };
                Merge(account, row, "Id");
                ValidateUserPaths(account);
                await Save(account, existing != null);
                if (existing == null) accounts.Add(account);
                accountMap.Add(id, account.Id);
            }
            foreach (var row in follows)
            {
                var secUid = Text(row, "SecUid");
                var owner = Text(row, "mySelfId");
                Require(!string.IsNullOrWhiteSpace(secUid) && !string.IsNullOrWhiteSpace(owner), "关注记录缺少博主或账号标识");
                var existing = await db.Queryable<DouyinFollowed>().FirstAsync(x => x.SecUid == secUid && x.mySelfId == owner);
                var followed = existing ?? new DouyinFollowed { Id = Guid.NewGuid().ToString("N") };
                Merge(followed, row, "Id", "LastSyncTime");
                Require(!string.IsNullOrWhiteSpace(followed.UperName), "关注记录缺少博主名称");
                Require(string.IsNullOrWhiteSpace(followed.SavePath) || IsSingleFolderName(followed.SavePath),
                    "关注记录的保存文件夹名称无效");
                await Save(followed, existing != null);
            }
            foreach (var row in categories)
            {
                var cookieId = Text(row, "CookieId");
                Require(!string.IsNullOrWhiteSpace(cookieId), "分类缺少账号标识");
                cookieId = accountMap.TryGetValue(cookieId, out var mapped) ? mapped : cookieId;
                Require(accounts.Any(x => x.Id == cookieId), "分类关联的账号不存在");
                var xid = Text(row, "XId");
                var type = Field(row, "CateType")?.ToObject<VideoTypeEnum>();
                Require(!string.IsNullOrWhiteSpace(xid) && type is VideoTypeEnum.dy_custom_collect or VideoTypeEnum.dy_mix or VideoTypeEnum.dy_series, "分类标识或类型无效");
                var existing = await db.Queryable<DouyinCollectCate>().FirstAsync(x => x.CookieId == cookieId && x.XId == xid && x.CateType == type.Value);
                var category = existing ?? new DouyinCollectCate { Id = Guid.NewGuid().ToString("N"), CreateTime = DateTime.UtcNow };
                Merge(category, row, "Id", "CookieId", "CreateTime", "UpdateTime");
                category.CookieId = cookieId;
                Require(!string.IsNullOrWhiteSpace(category.Name), "分类缺少名称");
                await Save(category, existing != null);
            }
            db.Ado.CommitTran();
        }
        catch
        {
            db.Ado.RollbackTran();
            throw;
        }
    }
}
