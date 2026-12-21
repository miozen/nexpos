using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace NexPOS.Infrastructure.Persistence;

/// <summary>
/// 每次物理 SQLite 连接打开时统一执行 WAL + synchronous=FULL + busy_timeout + foreign_keys。
/// 对 EF Core 只读探测连接（Mode=ReadOnly）仅设置 busy_timeout 与 foreign_keys，避免触发 readonly 异常。
/// </summary>
public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
{
    private const string ReadWritePragmaSql = """
        PRAGMA journal_mode = WAL;
        PRAGMA synchronous = FULL;
        PRAGMA busy_timeout = 5000;
        PRAGMA foreign_keys = ON;
        """;

    private const string ReadOnlyPragmaSql = """
        PRAGMA busy_timeout = 5000;
        PRAGMA foreign_keys = ON;
        """;

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = ResolvePragmaSql(connection);
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = ResolvePragmaSql(connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string ResolvePragmaSql(DbConnection connection)
    {
        if (!string.IsNullOrWhiteSpace(connection.ConnectionString))
        {
            var builder = new SqliteConnectionStringBuilder(connection.ConnectionString);
            if (builder.Mode == SqliteOpenMode.ReadOnly)
            {
                return ReadOnlyPragmaSql;
            }
        }

        return ReadWritePragmaSql;
    }
}
