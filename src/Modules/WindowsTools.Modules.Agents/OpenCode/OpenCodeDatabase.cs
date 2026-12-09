using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace WindowsTools.Modules.Agents.OpenCode;

/// <summary>Metadata of one OpenCode session row. Holds no conversation text.</summary>
internal sealed record OpenCodeSessionRow(
    string Id,
    string Directory,
    string? Model,
    TokenUsage Tokens,
    bool IsBusy,
    string? RunningTool,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Read-only queries against OpenCode's SQLite store (<c>opencode.db</c>). Only metadata columns are selected;
/// from JSON parts only the tool name and status are extracted inside SQLite, so tool input and output never
/// reach this process. The <c>account</c>, <c>credential</c> and <c>control_account</c> tables are never touched.
/// </summary>
internal static class OpenCodeDatabase
{
    private static readonly Lazy<bool> _provider = new(() =>
    {
        // Use the SQLite that ships with Windows instead of bundling a native library.
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
        return true;
    });

    /// <summary>Selects the Windows SQLite library once per process, before the first connection.</summary>
    public static void EnsureProvider() => _ = _provider.Value;

    /// <summary>
    /// Returns sessions updated at or after <paramref name="since"/> or still busy, newest first, without sub-agents
    /// and archived sessions. Supports the current <c>session_v2</c> schema and the older <c>session</c> schema.
    /// </summary>
    public static List<OpenCodeSessionRow> ReadSessions(string databasePath, DateTimeOffset since, int limit)
    {
        EnsureProvider();
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 1,
        };

        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();

        var v2 = TableExists(connection, "session_v2");
        if (!v2 && !TableExists(connection, "session"))
        {
            return [];
        }

        // The v1 schema has no busy marker; a running tool part is the only sign of work there.
        var table = v2 ? "session_v2" : "session";
        var busy = v2 ? "time_busy is not null and time_busy > coalesce(time_idle, -1)" : "0";
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            select id, directory, model, tokens_input, tokens_output, tokens_reasoning, tokens_cache_read,
                   tokens_cache_write, time_created, time_updated, {busy} as busy
            from {table}
            where parent_id is null and time_archived is null and (time_updated >= $since or {busy})
            order by time_updated desc
            limit $limit
            """;
        command.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$limit", limit);

        var rows = new List<OpenCodeSessionRow>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(new OpenCodeSessionRow(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    reader.IsDBNull(2) ? null : ParseModel(reader.GetString(2)),
                    new TokenUsage(
                        Input: reader.GetInt64(3),
                        Output: reader.GetInt64(4) + reader.GetInt64(5),
                        CacheCreation: reader.GetInt64(7),
                        CacheRead: reader.GetInt64(6)),
                    reader.GetInt64(10) != 0,
                    RunningTool: null,
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9))));
            }
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var tool = RunningTool(connection, v2, rows[i].Id);
            if (tool is not null)
            {
                rows[i] = rows[i] with { RunningTool = tool, IsBusy = true };
            }
        }

        return rows;
    }

    /// <summary>
    /// Formats the stored model (<c>{"id":"…","providerID":"…"}</c>) as <c>provider/model</c>. Plain strings are kept.
    /// </summary>
    internal static string? ParseModel(string value)
    {
        if (!value.StartsWith('{'))
        {
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        try
        {
            using var doc = JsonDocument.Parse(value);
            var root = doc.RootElement;
            var id = GetString(root, "id") ?? GetString(root, "modelID");
            var provider = GetString(root, "providerID");
            return id is null ? null : provider is null ? id : provider + "/" + id;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? RunningTool(SqliteConnection connection, bool v2, string sessionId)
    {
        using var command = connection.CreateCommand();

        // v2 keeps the part kind in a column and the tool name in "name"; v1 has both inside "data".
        command.CommandText = v2
            ? """
              select json_extract(data, '$.name') from session_part
              where session_id = $id and type = 'tool'
                and json_extract(data, '$.state.status') in ('running', 'streaming')
              order by time_created desc limit 1
              """
            : """
              select json_extract(data, '$.tool') from part
              where session_id = $id and json_extract(data, '$.type') = 'tool'
                and json_extract(data, '$.state.status') in ('running', 'pending')
              order by time_created desc limit 1
              """;
        command.Parameters.AddWithValue("$id", sessionId);
        try
        {
            return command.ExecuteScalar() as string;
        }
        catch (SqliteException)
        {
            // The part table changed shape; the session is still worth showing without a current action.
            return null;
        }
    }

    private static bool TableExists(SqliteConnection connection, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "select 1 from sqlite_master where type = 'table' and name = $name";
        command.Parameters.AddWithValue("$name", name);
        return command.ExecuteScalar() is not null;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}
