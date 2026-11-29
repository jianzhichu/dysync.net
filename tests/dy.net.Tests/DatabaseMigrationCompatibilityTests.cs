using System.Reflection;
using dy.net.model.dto;
using dy.net.model.entity;
using dy.net.service;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using SqlSugar;

namespace dy.net.Tests;

public class DatabaseMigrationCompatibilityTests
{
    [Fact]
    public Task SqliteRoundTrip_PreservesEveryBusinessTable() => RoundTrip(DatabaseKinds.Sqlite, null);

    [ExternalMigrationFact("DYSYNC_TEST_MYSQL")]
    public Task MySqlRoundTrip_PreservesEveryBusinessTable() => RoundTrip(DatabaseKinds.MySql, Environment.GetEnvironmentVariable("DYSYNC_TEST_MYSQL"));

    [ExternalMigrationFact("DYSYNC_TEST_POSTGRES")]
    public Task PostgreSqlRoundTrip_PreservesEveryBusinessTable() => RoundTrip(DatabaseKinds.PostgreSql, Environment.GetEnvironmentVariable("DYSYNC_TEST_POSTGRES"));

    private static async Task RoundTrip(string kind, string connection)
    {
        var directory = Path.Combine(Path.GetTempPath(), "dysync-db-roundtrip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { ["dbtype"] = "Sqlite" }).Build();
            var settings = new DatabaseConfigurationService(configuration, directory);
            using var source = new SqlSugarClient(settings.CreateConnectionConfig(settings.GetActiveSettings()));
            settings.EnsureDatabaseAvailable(source, settings.GetActiveSettings());
            source.CodeFirst.InitTables(BusinessEntityRegistry.Types);
            foreach (var type in BusinessEntityRegistry.Types)
                typeof(DatabaseMigrationCompatibilityTests).GetMethod(nameof(Seed), BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(type).Invoke(null, new object[] { source });
            var old = source.Queryable<DouyinVideo>().Single();
            old.ShareKey = "stable-share-key";
            old.VideoSavePath = "/archive/old-live.mp4";
            source.Updateable(old).ExecuteCommand();
            var replacement = source.Queryable<DouyinReDownload>().Single();
            replacement.OriginalVideoJson = JsonConvert.SerializeObject(old);
            replacement.ReplacementConfigJson = "{\"DownDynamicVideo\":true}";
            source.Updateable(replacement).ExecuteCommand();
            var transfer = source.Queryable<OpenListTransferJob>().Single();
            transfer.LogicalTargetPath = "/" + new string('路', 1200);
            source.Updateable(transfer).ExecuteCommand();
            var target = kind == DatabaseKinds.Sqlite
                ? settings.CreateTargetSettings(kind, "DataSource=" + Path.Combine(directory, "destination.sqlite"))
                : settings.CreateTargetSettings(kind, connection);
            var result = await new DatabaseMigrationService(source, settings).MigrateAsync(new DatabaseMigrationRequest { DbType = kind, ConnectionString = target.ConnectionString });
            Assert.Equal(BusinessEntityRegistry.Types.Length, result.RowCount);
            using var destination = new SqlSugarClient(settings.CreateConnectionConfig(settings.GetActiveSettings()));
            foreach (var type in BusinessEntityRegistry.Types)
                typeof(DatabaseMigrationCompatibilityTests).GetMethod(nameof(AssertRow), BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(type).Invoke(null, new object[] { destination });
            Assert.Equal(transfer.LogicalTargetPath, destination.Queryable<OpenListTransferJob>().Single().LogicalTargetPath);
            Assert.Equal(old.ShareKey, destination.Queryable<DouyinVideo>().Single().ShareKey);
            Assert.Equal(old.VideoSavePath, destination.Queryable<DouyinVideo>().Single().VideoSavePath);
            Assert.Equal(replacement.OriginalVideoJson, destination.Queryable<DouyinReDownload>().Single().OriginalVideoJson);
            // A nonempty target must fail before changing persisted selection or local source.
            var selection = File.ReadAllText(settings.SettingsFilePath);
            await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseMigrationService(source, settings)
                .MigrateAsync(new DatabaseMigrationRequest { DbType = kind, ConnectionString = target.ConnectionString }));
            Assert.Equal(selection, File.ReadAllText(settings.SettingsFilePath));
            Assert.Equal(old.ShareKey, source.Queryable<DouyinVideo>().Single().ShareKey);
            // Exercise reads/writes in both directions, including external provider -> SQLite.
            var back = "DataSource=" + Path.Combine(directory, "returned.sqlite");
            await new DatabaseMigrationService(destination, settings).MigrateAsync(new DatabaseMigrationRequest { DbType = "Sqlite", ConnectionString = back });
            using var returned = new SqlSugarClient(settings.CreateConnectionConfig(settings.GetActiveSettings()));
            foreach (var type in BusinessEntityRegistry.Types)
                typeof(DatabaseMigrationCompatibilityTests).GetMethod(nameof(AssertRow), BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(type).Invoke(null, new object[] { returned });
            Assert.Equal(replacement.OriginalVideoJson, returned.Queryable<DouyinReDownload>().Single().OriginalVideoJson);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void Seed<T>(ISqlSugarClient db) where T : class, new()
    {
        var row = new T();
        foreach (var property in typeof(T).GetProperties().Where(p => p.CanWrite))
        {
            if (property.PropertyType == typeof(string)) property.SetValue(row, property.Name == "Id" ? "seed" : "");
            if (property.PropertyType == typeof(DateTime)) property.SetValue(row, new DateTime(2026, 11, 29, 0, 0, 0));
        }
        db.Insertable(row).ExecuteCommand();
    }
    private static void AssertRow<T>(ISqlSugarClient db) where T : class, new() => Assert.Single(db.Queryable<T>().ToList());
}

public sealed class ExternalMigrationFactAttribute : FactAttribute
{
    public ExternalMigrationFactAttribute(string variable)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable))) Skip = "未配置临时数据库：" + variable;
    }
}
