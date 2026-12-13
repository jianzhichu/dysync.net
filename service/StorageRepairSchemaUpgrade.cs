using SqlSugar;

namespace dy.net.service;

/// <summary>Upgrade populated repair logs before CodeFirst adds non-null confirmation flags.</summary>
public static class StorageRepairSchemaUpgrade
{
    public static void EnsureConfirmationColumns(ISqlSugarClient db)
    {
        const string table = "dy_storage_repair_log";
        if (!db.DbMaintenance.IsAnyTable(table, false)) return;
        var columns = db.DbMaintenance.GetColumnInfosByTableName(table, false)
            .Select(x => x.DbColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "confirmed", "done" })
        {
            if (columns.Contains(name)) continue;
            // Identifiers are fixed constants, never supplied by an HTTP request.
            var sql = db.CurrentConnectionConfig.DbType switch
            {
                DbType.PostgreSQL => $"ALTER TABLE \"{table}\" ADD COLUMN IF NOT EXISTS \"{name}\" boolean NOT NULL DEFAULT false",
                DbType.MySql => $"ALTER TABLE `{table}` ADD COLUMN `{name}` boolean NOT NULL DEFAULT 0",
                DbType.Sqlite => $"ALTER TABLE \"{table}\" ADD COLUMN \"{name}\" boolean NOT NULL DEFAULT false",
                _ => throw new NotSupportedException("Unsupported storage repair database type")
            };
            db.Ado.ExecuteCommand(sql);
        }
    }
}
