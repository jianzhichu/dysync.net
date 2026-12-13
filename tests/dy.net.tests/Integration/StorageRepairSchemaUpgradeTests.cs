using dy.net.model.entity;
using dy.net.service;
using Xunit;

namespace dy.net.tests.Integration;

public class StorageRepairSchemaUpgradeTests : SqliteTestBase
{
    [Theory]
    [InlineData("MySql", null)]
    [InlineData("PostgreSQL", null)]
    [InlineData("Sqlite", null)]
    public void CodeFirstUsesProviderAppropriateBooleanDefaults(string provider, string expected)
    {
        var configuration = new DatabaseConfigurationService(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), Path.GetTempPath());
        using var client = new SqlSugar.SqlSugarClient(configuration.CreateConnectionConfig(new dy.net.model.dto.DatabaseSettings
        { DbType = provider, ConnectionString = provider == "Sqlite" ? "DataSource=:memory:" : "Host=127.0.0.1;Database=unused;Username=unused;Password=unused" }));
        // Metadata resolution uses the real production connection factory, without connecting to a server.
        var columns = client.EntityMaintenance.GetEntityInfo<StorageRepairLog>().Columns;
        Assert.Equal(expected, columns.Single(x => x.PropertyName == nameof(StorageRepairLog.Confirmed)).DefaultValue);
        Assert.Equal(expected, columns.Single(x => x.PropertyName == nameof(StorageRepairLog.Done)).DefaultValue);
    }

    [Fact]
    public async Task PartiallyUpgradedTableKeepsExistingConfirmationValues()
    {
        await Db.Insertable(new StorageRepairLog { Id = "confirmed-log", RunId = "run", Action = "plan_update", Confirmed = true }).ExecuteCommandAsync();
        await Db.Ado.ExecuteCommandAsync("ALTER TABLE dy_storage_repair_log DROP COLUMN Done");
        StorageRepairSchemaUpgrade.EnsureConfirmationColumns(Db);
        Db.CodeFirst.InitTables<StorageRepairLog>();
        var row = await Db.Queryable<StorageRepairLog>().InSingleAsync("confirmed-log");
        Assert.True(row.Confirmed); Assert.False(row.Done);
    }

    [Fact]
    public async Task PopulatedLegacyLogTableUpgradesWithUnconfirmedDefaultsAndPreservesRows()
    {
        // Reproduce the deployed schema before confirmation fields were introduced.
        await Db.Ado.ExecuteCommandAsync("ALTER TABLE dy_storage_repair_log DROP COLUMN Confirmed");
        await Db.Ado.ExecuteCommandAsync("ALTER TABLE dy_storage_repair_log DROP COLUMN Done");
        await Db.Ado.ExecuteCommandAsync(@"INSERT INTO dy_storage_repair_log (Id, RunId, Action, Message)
            VALUES ('old-log', 'old-run', 'deleted', 'preserve history')");

        StorageRepairSchemaUpgrade.EnsureConfirmationColumns(Db);
        Db.CodeFirst.InitTables<StorageRepairLog>();
        StorageRepairSchemaUpgrade.EnsureConfirmationColumns(Db);
        Db.CodeFirst.InitTables<StorageRepairLog>(); // Repeated startup remains safe.

        var old = await Db.Queryable<StorageRepairLog>().InSingleAsync("old-log");
        Assert.NotNull(old); Assert.False(old.Confirmed); Assert.False(old.Done);
        Assert.Equal("preserve history", old.Message); Assert.Equal("deleted", old.Action);
        await Db.Ado.ExecuteCommandAsync(@"INSERT INTO dy_storage_repair_log (Id, RunId, Action)
            VALUES ('default-log', 'new-run', 'plan_update')");
        var added = await Db.Queryable<StorageRepairLog>().InSingleAsync("default-log");
        Assert.False(added.Confirmed); Assert.False(added.Done);
        Assert.Equal(2, await Db.Queryable<StorageRepairLog>().CountAsync());
    }
}
