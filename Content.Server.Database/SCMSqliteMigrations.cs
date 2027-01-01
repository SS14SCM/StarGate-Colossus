using System;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Content.Server.Database;

public static class SCMSqliteMigrations
{
    public static void Apply(DbContextOptions<SqliteServerDbContext> options, string? target = null)
    {
        var builder = new DbContextOptionsBuilder<SqliteServerDbContext>(options);
        builder.ReplaceService<IMigrationsSqlGenerator, SCMTransactionalSqlGenerator>();
        // SQLite's immediate transaction serializes writers in place of EF's migration lock.
        builder.ConfigureWarnings(w => w.Log((RelationalEventId.MigrationsUserTransactionWarning, LogLevel.Debug)));

        using var context = new SqliteServerDbContext(builder.Options);
        var db = context.Database;
        db.OpenConnection();
        try
        {
            if (target == null && !db.GetPendingMigrations().Any())
                return;

            // SQLite cannot change foreign_keys inside a transaction.
            using var command = db.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA foreign_keys;";
            var enabled = Convert.ToInt32(command.ExecuteScalar()) == 1;
            try
            {
                db.ExecuteSqlRaw("PRAGMA foreign_keys = OFF;");
                if (Convert.ToInt32(command.ExecuteScalar()) != 0)
                    throw new InvalidOperationException("Cannot prepare SQLite for table rebuilds.");

                using var transaction = db.BeginTransaction();
                db.Migrate(target);
                command.Transaction = transaction.GetDbTransaction();
                command.CommandText = "PRAGMA foreign_key_check;";
                using (var reader = command.ExecuteReader())
                {
                    if (reader.Read())
                        throw new InvalidOperationException($"Foreign key violation in {reader.GetString(0)} after migration.");
                }

                transaction.Commit();
            }
            finally
            {
                if (enabled)
                    db.ExecuteSqlRaw("PRAGMA foreign_keys = ON;");
            }
        }
        finally
        {
            db.CloseConnection();
        }
    }

    private sealed class SCMTransactionalSqlGenerator(
        MigrationsSqlGeneratorDependencies dependencies,
        IRelationalAnnotationProvider annotations) : SqliteMigrationsSqlGenerator(dependencies, annotations)
    {
        protected override void Generate(SqlOperation operation, IModel? model, MigrationCommandListBuilder builder)
        {
            // Only the provider's table-rebuild toggles are managed by Apply.
            if (operation.SuppressTransaction && operation.Sql is "PRAGMA foreign_keys = 0;" or "PRAGMA foreign_keys = 1;")
                return;

            base.Generate(operation, model, builder);
        }
    }
}
