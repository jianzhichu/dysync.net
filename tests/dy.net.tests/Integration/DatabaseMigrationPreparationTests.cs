using dy.net.model.dto;
using dy.net.service;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace dy.net.tests.Integration;

public class DatabaseMigrationPreparationTests : SqliteTestBase
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "dysync-migration-preparation-" + Guid.NewGuid().ToString("N"));

    private static IConfiguration Config(string type = null, string database = "original")
    {
        var settings = new Dictionary<string, string> { ["deploy"] = "docker" };
        if (type != null)
        {
            settings["DB_TYPE"] = type;
            settings["DB_HOST"] = "localhost";
            settings["DB_NAME"] = database;
            settings["DB_USER"] = "test-user";
            settings["DB_PASSWORD"] = "test-password";
        }
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    [Theory]
    [InlineData("MySql")]
    [InlineData("PostgreSql")]
    [InlineData("Sqlite")]
    public void RemovingComposeOverridesKeepsTheOriginalDatabase(string type)
    {
        try
        {
            var configuration = new DatabaseConfigurationService(Config(type), root);
            var original = configuration.GetActiveSettings();
            // The persisted selection can predate the current Compose deployment.
            configuration.Save(new DatabaseSettings { DbType = "Sqlite", ConnectionString = "DataSource=stale.sqlite" });
            var migration = new DatabaseMigrationService(Db, configuration);
            Assert.False(migration.GetStatus().CanMigrate);
            migration.PrepareMigration();
            Assert.Equal(original.ConnectionString, configuration.GetActiveSettings().ConnectionString);
            var afterRecreate = new DatabaseConfigurationService(Config(), root);
            Assert.Equal(original.DbType, afterRecreate.GetActiveSettings().DbType);
            Assert.Equal(original.ConnectionString, afterRecreate.GetActiveSettings().ConnectionString);
            Assert.True(new DatabaseMigrationService(Db, afterRecreate).GetStatus().CanMigrate);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void ExplicitComposeChangesRemainAuthoritativeAfterPreparation()
    {
        try
        {
            var original = new DatabaseConfigurationService(Config("MySql"), root);
            new DatabaseMigrationService(Db, original).PrepareMigration();
            var changed = new DatabaseConfigurationService(Config("MySql", "replacement"), root);
            Assert.NotEqual(original.GetActiveSettings().ConnectionString, changed.GetActiveSettings().ConnectionString);
            Assert.Contains("replacement", changed.GetActiveSettings().ConnectionString);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
