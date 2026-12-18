using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace CalcPaper;

/// <summary>
/// 持久化存储：**单个 SQLite 文件**（CalcPaper.db）取代原来 data\ 下的多个 JSON 文件。
///
/// 表结构：
///   kv(k TEXT PRIMARY KEY, v TEXT NOT NULL)          —— settings / autosave（JSON 文本）
///   history(id TEXT PRIMARY KEY, at TEXT, preview TEXT, rows TEXT) —— 计算历史
///
/// 位置：默认 exe 同目录（绿色便携：拷走 exe + db 即带走全部数据）；
/// 该目录不可写时自动回退到 %LOCALAPPDATA%\CalcPaper\CalcPaper.db。
///
/// 不依赖 UI 类型；所有方法都不向调用方抛异常（失败记日志并按约定返回值）。
/// </summary>
internal static class Storage
{
    /// <summary>进程内串行化数据库访问（UI 线程 + 退出流程可能并发调用）。</summary>
    private static readonly object Gate = new();

    private static string _connectionString = string.Empty;

    /// <summary>当前实际使用的数据库文件路径（Init 成功后有效）。</summary>
    public static string DbPath { get; private set; } = string.Empty;

    /// <summary>是否已成功初始化。</summary>
    public static bool Ready => _connectionString.Length > 0;

    private const string SchemaSql = @"
CREATE TABLE IF NOT EXISTS kv (
    k TEXT PRIMARY KEY,
    v TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS history (
    id TEXT PRIMARY KEY,
    at TEXT NOT NULL,
    preview TEXT NOT NULL,
    rows TEXT NOT NULL,
    name TEXT NOT NULL DEFAULT '',
    locked INTEGER NOT NULL DEFAULT 0,
    search_text TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS idx_history_at ON history(at DESC);

CREATE TABLE IF NOT EXISTS notes (
    id TEXT PRIMARY KEY,
    at TEXT NOT NULL,
    name TEXT NOT NULL DEFAULT '',
    locked INTEGER NOT NULL DEFAULT 0,
    content_html TEXT NOT NULL DEFAULT '',
    preview TEXT NOT NULL DEFAULT '',
    search_text TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS idx_notes_at ON notes(at DESC);";

    /// <summary>
    /// 初始化存储：创建数据库文件与表结构。
    /// 依次尝试 %LOCALAPPDATA%\CalcPaper（默认）→ exe 同目录（回退）；全部失败返回中文错误。
    /// <paramref name="dbPathOverride"/> 仅供离线探针指定独立数据库文件（正常启动传 null）。
    /// </summary>
    public static string? Init(string? dbPathOverride = null)
    {
        string[] candidates = dbPathOverride != null
            ? new[] { dbPathOverride }
            : new[] { AppPaths.DbFile, AppPaths.FallbackDbFile };

        foreach (string path in candidates)
        {
            try
            {
                string full = Path.GetFullPath(path);
                string? dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = full,
                    Mode = SqliteOpenMode.ReadWriteCreate
                };

                using (SqliteConnection connection = new(builder.ToString()))
                {
                    connection.Open();
                    using SqliteCommand command = connection.CreateCommand();
                    command.CommandText = SchemaSql;
                    command.ExecuteNonQuery();

                    // 旧库升级：历史表补充 名称 / 锁定 / 搜索文本列（已存在时跳过）
                    EnsureColumn(connection, "history", "name", "TEXT NOT NULL DEFAULT ''");
                    EnsureColumn(connection, "history", "locked", "INTEGER NOT NULL DEFAULT 0");
                    EnsureColumn(connection, "history", "search_text", "TEXT NOT NULL DEFAULT ''");
                }

                DbPath = full;
                _connectionString = builder.ToString();
                return null;
            }
            catch (Exception ex)
            {
                Logger.Error($"打开数据库失败: {path} | {ex.Message}");
            }
        }

        return "无法创建或打开数据库文件（程序目录与 %LOCALAPPDATA% 均不可写）";
    }

    /// <summary>确保表上存在某列（不存在则 ALTER TABLE 添加）。</summary>
    private static void EnsureColumn(SqliteConnection connection, string table, string column, string definition)
    {
        bool exists = false;
        using (SqliteCommand info = connection.CreateCommand())
        {
            info.CommandText = $"PRAGMA table_info({table})";
            using SqliteDataReader reader = info.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }

        if (exists)
        {
            return;
        }

        using SqliteCommand alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
    }

    // ======================================================================
    // kv 键值读写（settings / autosave）
    // ======================================================================

    public static string? GetValue(string key)
    {
        if (!Ready) return null;

        lock (Gate)
        {
            try
            {
                using SqliteConnection connection = Open();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "SELECT v FROM kv WHERE k = $k";
                command.Parameters.AddWithValue("$k", key);
                object? result = command.ExecuteScalar();
                return result == null || result == DBNull.Value ? null : (string)result;
            }
            catch (Exception ex)
            {
                Logger.Error($"读取数据库失败({key}): {ex.Message}");
                return null;
            }
        }
    }

    public static bool SetValue(string key, string value)
    {
        if (!Ready) return false;

        lock (Gate)
        {
            try
            {
                using SqliteConnection connection = Open();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText =
                    "INSERT INTO kv(k, v) VALUES($k, $v) " +
                    "ON CONFLICT(k) DO UPDATE SET v = excluded.v";
                command.Parameters.AddWithValue("$k", key);
                command.Parameters.AddWithValue("$v", value);
                command.ExecuteNonQuery();
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error($"写入数据库失败({key}): {ex.Message}");
                return false;
            }
        }
    }

    // ======================================================================
    // 内部工具
    // ======================================================================

    /// <summary>打开一个新连接（调用方负责 Dispose）。</summary>
    public static SqliteConnection Open()
    {
        SqliteConnection connection = new(_connectionString);
        connection.Open();
        return connection;
    }

    /// <summary>与 JSON 存储一致的序列化选项（camelCase / 中文不转义 / 缩进）。</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>历史时间的存储格式（ISO 8601 round-trip，字符串排序即时间排序）。</summary>
    public const string TimeFormat = "o";

    public static string FormatTime(DateTime value)
        => value.ToString(TimeFormat, CultureInfo.InvariantCulture);

    public static DateTime ParseTime(string? text)
    {
        if (DateTime.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTime parsed))
        {
            return parsed;
        }

        return DateTime.Now;
    }
}
