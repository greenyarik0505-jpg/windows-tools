using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace WindowsTools.Modules.Agents.Sqlite;

/// <summary>
/// Shared read-only SQLite helpers for agent providers using Windows' built-in <c>winsqlite3.dll</c>.
/// Designed to tolerate missing tables, schema drift across agent versions, and active WAL writers.
/// </summary>
internal static partial class SqliteReadOnlyDatabase
{
    private static readonly Lazy<bool> _providerInitialized = new(() =>
    {
        // Use the SQLite runtime that ships with Windows 11 instead of bundling native binaries.
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
        return true;
    });

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierPattern();

    /// <summary>
    /// Selects the Windows SQLite native provider once per process.
    /// </summary>
    public static void EnsureProvider() => _ = _providerInitialized.Value;

    /// <summary>
    /// Opens an existing SQLite database strictly read-only with pooling disabled and a short lock timeout.
    /// </summary>
    public static SqliteConnection OpenReadOnly(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        EnsureProvider();

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 1,
        };

        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>
    /// Checks whether a table exists in the connected SQLite database.
    /// </summary>
    public static bool TableExists(SqliteConnection connection, string tableName)
    {
        if (!IdentifierPattern().IsMatch(tableName))
        {
            return false;
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1";
        command.Parameters.AddWithValue("$name", tableName);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>
    /// Returns the case-insensitive column set of a table via <c>PRAGMA table_info</c>.
    /// </summary>
    public static HashSet<string> GetColumns(SqliteConnection connection, string tableName)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!IdentifierPattern().IsMatch(tableName))
        {
            return columns;
        }

        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({tableName})";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.FieldCount > 1 && !reader.IsDBNull(1))
            {
                columns.Add(reader.GetString(1));
            }
        }

        return columns;
    }

    /// <summary>
    /// Builds a name-to-ordinal map for the active result row.
    /// </summary>
    public static Dictionary<string, int> GetOrdinalMap(SqliteDataReader reader)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            map[reader.GetName(i)] = i;
        }

        return map;
    }

    /// <summary>
    /// Safely reads a nullable string column by name.
    /// </summary>
    public static string? ReadString(SqliteDataReader reader, IReadOnlyDictionary<string, int> ordinals, string column)
    {
        if (!ordinals.TryGetValue(column, out var index) || reader.IsDBNull(index))
        {
            return null;
        }

        return Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Safely reads a 64-bit integer column by name, returning <c>null</c> on missing/invalid values.
    /// </summary>
    public static long? ReadInt64(SqliteDataReader reader, IReadOnlyDictionary<string, int> ordinals, string column)
    {
        if (!ordinals.TryGetValue(column, out var index) || reader.IsDBNull(index))
        {
            return null;
        }

        var value = reader.GetValue(index);
        return value switch
        {
            long l => l,
            int i => i,
            double d => (long)d,
            float f => (long)f,
            string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    /// <summary>
    /// Reads a raw object value from a named column or <c>null</c> if missing or SQL NULL.
    /// </summary>
    public static object? ReadObject(SqliteDataReader reader, IReadOnlyDictionary<string, int> ordinals, string column)
    {
        if (!ordinals.TryGetValue(column, out var index) || reader.IsDBNull(index))
        {
            return null;
        }

        return reader.GetValue(index);
    }

    /// <summary>
    /// Parses Unix seconds, Unix milliseconds, or ISO-8601 timestamp strings into UTC <see cref="DateTimeOffset"/>.
    /// </summary>
    public static DateTimeOffset? ParseTimestamp(object? raw)
    {
        if (raw is null or DBNull)
        {
            return null;
        }

        switch (raw)
        {
            case long unix:
                return FromUnixNumber(unix);
            case int unixInt:
                return FromUnixNumber(unixInt);
            case double unixDouble:
                return FromUnixNumber((long)unixDouble);
            case string text when !string.IsNullOrWhiteSpace(text):
                var trimmed = text.Trim();
                if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
                {
                    return FromUnixNumber(numeric);
                }

                if (DateTimeOffset.TryParse(
                        trimmed,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var parsed))
                {
                    return parsed;
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Converts a Windows path or <c>file:///</c> URI into a clean local directory path.
    /// </summary>
    public static string NormalizeProjectPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            return uri.LocalPath;
        }

        return trimmed.Replace('/', Path.DirectorySeparatorChar);
    }

    /// <summary>
    /// Returns the last directory segment of <paramref name="projectPath"/>, or <paramref name="fallback"/> when empty.
    /// </summary>
    public static string FolderName(string? projectPath, string fallback)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            return fallback;
        }

        var trimmed = projectPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    /// <summary>
    /// Returns <c>true</c> if any local process matches one of the supplied process name fragments (case-insensitive).
    /// </summary>
    public static bool HasLiveProcess(IReadOnlyList<string> processFragments)
    {
        if (processFragments.Count == 0)
        {
            return false;
        }

        Process[]? processes = null;
        try
        {
            processes = Process.GetProcesses();
            foreach (var process in processes)
            {
                string? name;
                try
                {
                    name = process.ProcessName;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    continue;
                }

                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                foreach (var fragment in processFragments)
                {
                    if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        finally
        {
            if (processes is not null)
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Returns <c>true</c> if a process with the exact <paramref name="pid"/> is currently running.
    /// </summary>
    public static bool IsPidAlive(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            // Access denied (Error 5) means the PID exists under higher integrity or protected privilege.
            return true;
        }
    }

    private static DateTimeOffset? FromUnixNumber(long value)
    {
        if (value <= 0)
        {
            return null;
        }

        try
        {
            // Threshold ~ 1e11 distinguishes seconds (up to year ~5138) from milliseconds (year > 1973).
            return value >= 100_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(value)
                : DateTimeOffset.FromUnixTimeSeconds(value);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
