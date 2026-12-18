using System.Text.Json;

namespace CalcPaper;

/// <summary>
/// 一条计算历史（一次「编辑会话」的内容快照）。
/// 存在 SQLite 的 history 表（CalcPaper.db）；At 为该会话最后一次编辑的时间，列表按 At 倒序。
/// </summary>
internal sealed class HistoryItem
{
    public string Id { get; set; } = string.Empty;

    /// <summary>最后编辑时间（本地时间）。</summary>
    public DateTime At { get; set; } = DateTime.Now;

    /// <summary>首行摘要（冗余字段，列表展示用，避免渲染时扫描全部行）。</summary>
    public string Preview { get; set; } = string.Empty;

    /// <summary>用户自定义的稿纸名称（空串表示未命名）。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>是否锁定（锁定后界面禁止编辑）。</summary>
    public bool Locked { get; set; }

    /// <summary>检索用纯文本（算式 + 备注 + 名称），与正文分离保存。</summary>
    public string SearchText { get; set; } = string.Empty;

    public List<PaperRow> Rows { get; set; } = new();
}

/// <summary>history.json 的磁盘结构：{ version, items: [{ id, at, preview, rows }] }。</summary>
internal sealed class HistoryDocument
{
    public int Version { get; set; } = 1;

    public List<HistoryItem> Items { get; set; } = new();
}

/// <summary>
/// 计算历史的纯 IO 与校验（不依赖任何 UI 类型，可独立测试）。
/// 设计取舍：
/// · 历史按「编辑会话」聚合 —— 同一会话内反复修改只更新时间，不刷屏；
/// · 空白稿纸不入历史；
/// · 条数上限 500，超出后丢弃最旧的；
/// · 所有方法都不抛异常，失败以返回值 / null 表达，并写日志。
/// </summary>
internal static class HistoryStore
{
    /// <summary>历史条数上限（超出后丢弃最旧的）。</summary>
    public const int MaxItems = 500;

    /// <summary>摘要最大长度（字符数，超出以省略号收尾）。</summary>
    private const int PreviewLength = 42;

    // ======================================================================
    // 读取 / 写入（SQLite 的 history 表）
    // ======================================================================

    /// <summary>读取全部历史（按 at 倒序）；数据库异常时返回空文档（不抛异常）。</summary>
    public static HistoryDocument Load()
    {
        var document = new HistoryDocument();
        try
        {
            using Microsoft.Data.Sqlite.SqliteConnection connection = Storage.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT id, at, preview, rows, name, locked, search_text FROM history ORDER BY at DESC";
            using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();

            while (reader.Read())
            {
                string id = reader.GetString(0);
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var item = new HistoryItem
                {
                    Id = id,
                    At = Storage.ParseTime(reader.GetString(1)),
                    Preview = reader.GetString(2),
                    Name = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                    Locked = !reader.IsDBNull(5) && reader.GetInt64(5) != 0,
                    SearchText = reader.IsDBNull(6) ? string.Empty : reader.GetString(6)
                };

                // 单条 rows 损坏时只丢弃该条的行内容，不影响其余历史
                try
                {
                    item.Rows = JsonSerializer.Deserialize<List<PaperRow>>(reader.GetString(3), PaperIo.JsonOptions)
                                ?? new List<PaperRow>();
                }
                catch
                {
                    item.Rows = new List<PaperRow>();
                }

                foreach (PaperRow row in item.Rows)
                {
                    row.Expr ??= string.Empty;
                    row.Note ??= string.Empty;
                }

                // 旧库升级：search_text 为空时按当前行内容与名称即时补齐，
                // 使历史记录中的数字/算式也能被全文查找命中（不必等下一次快照）。
                if (string.IsNullOrEmpty(item.SearchText))
                {
                    item.SearchText = BuildSearchText(item.Rows, item.Name);
                }

                document.Items.Add(item);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("读取历史记录失败: " + ex.Message);
        }

        document.Items.Sort((a, b) => b.At.CompareTo(a.At));
        return document;
    }

    /// <summary>排序 → 截断 → 整表重写（事务内）。返回中文错误信息，成功为 null。</summary>
    private static string? Save(HistoryDocument document)
    {
        try
        {
            document.Version = 1;
            document.Items.Sort((a, b) => b.At.CompareTo(a.At));
            if (document.Items.Count > MaxItems)
            {
                document.Items.RemoveRange(MaxItems, document.Items.Count - MaxItems);
            }

            using Microsoft.Data.Sqlite.SqliteConnection connection = Storage.Open();
            using Microsoft.Data.Sqlite.SqliteTransaction transaction = connection.BeginTransaction();

            using (Microsoft.Data.Sqlite.SqliteCommand clear = connection.CreateCommand())
            {
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM history";
                clear.ExecuteNonQuery();
            }

            foreach (HistoryItem item in document.Items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Id))
                {
                    continue;
                }

                using Microsoft.Data.Sqlite.SqliteCommand insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText =
                    "INSERT OR REPLACE INTO history(id, at, preview, rows, name, locked, search_text) " +
                    "VALUES($id, $at, $preview, $rows, $name, $locked, $search)";
                insert.Parameters.AddWithValue("$id", item.Id);
                insert.Parameters.AddWithValue("$at", Storage.FormatTime(item.At));
                insert.Parameters.AddWithValue("$preview", item.Preview ?? string.Empty);
                insert.Parameters.AddWithValue(
                    "$rows",
                    JsonSerializer.Serialize(item.Rows ?? new List<PaperRow>(), PaperIo.JsonOptions));
                insert.Parameters.AddWithValue("$name", item.Name ?? string.Empty);
                insert.Parameters.AddWithValue("$locked", item.Locked ? 1 : 0);
                insert.Parameters.AddWithValue("$search", item.SearchText ?? string.Empty);
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
            return null;
        }
        catch (Exception ex)
        {
            return Strings.Fmt("err.writeFailed", ex.Message);
        }
    }

    // ======================================================================
    // 增 / 改 / 查 / 删
    // ======================================================================

    /// <summary>构造稿纸检索文本：所有算式 + 备注 + 名称，用空格分隔。</summary>
    private static string BuildSearchText(List<PaperRow> rows, string? name)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(name)) parts.Add(name!.Trim());
        foreach (PaperRow row in rows)
        {
            if (!string.IsNullOrWhiteSpace(row.Expr)) parts.Add(row.Expr);
            if (!string.IsNullOrWhiteSpace(row.Note)) parts.Add(row.Note);
        }

        return string.Join(" ", parts);
    }

    /// <summary>
    /// 写入一次快照。<paramref name="id"/> 命中已有条目时更新该条（不新增），
    /// 否则新建。空白内容直接跳过（Skipped = true）。
    /// <paramref name="name"/> / <paramref name="locked"/> 为 null 表示不改动对应字段；
    /// 传入空串 / 布尔值则同步更新（改名、锁定走同一入口）。
    /// </summary>
    public static (HistoryItem? Item, bool IsNew, bool Skipped, string? Error) Upsert(
        string? id, IEnumerable<PaperRow>? rows, string? name = null, bool? locked = null)
    {
        List<PaperRow> list = PaperIo.NormalizeRowsPublic(rows);
        if (IsBlank(list))
        {
            return (null, false, true, null);
        }

        HistoryDocument document = Load();

        HistoryItem? item = null;
        if (!string.IsNullOrWhiteSpace(id))
        {
            item = document.Items.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
        }

        bool isNew = item == null;
        if (item == null)
        {
            item = new HistoryItem
            {
                Id = NewId(),
                At = DateTime.Now,
                Preview = BuildPreview(list),
                Name = (name ?? string.Empty).Trim(),
                Locked = locked ?? false,
                SearchText = BuildSearchText(list, name),
                Rows = CloneRows(list)
            };
            document.Items.Add(item);
        }
        else
        {
            /* 只有真正发生改动才刷新时间（否则点一下列表就会因为时间变化而重新排序） */
            bool changed = false;

            if (!RowsEqual(item.Rows, list))
            {
                item.Rows = CloneRows(list);
                item.Preview = BuildPreview(list);
                item.SearchText = BuildSearchText(list, name ?? item.Name);
                changed = true;
            }

            if (name != null)
            {
                string trimmedName = name.Trim();
                if (!string.Equals(item.Name, trimmedName, StringComparison.Ordinal))
                {
                    item.Name = trimmedName;
                    item.SearchText = BuildSearchText(item.Rows, trimmedName);
                    changed = true;
                }
            }

            if (locked.HasValue && item.Locked != locked.Value)
            {
                item.Locked = locked.Value;
                changed = true;
            }

            if (changed)
            {
                item.At = DateTime.Now;
            }
        }

        string? error = Save(document);
        return (item, isNew, false, error);
    }

    /// <summary>取某条历史的完整信息（含名称/锁定/行内容，行内容为深拷贝）；不存在时返回 null。</summary>
    public static HistoryItem? Get(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        HistoryItem? item = Load().Items.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
        if (item == null)
        {
            return null;
        }

        return new HistoryItem
        {
            Id = item.Id,
            At = item.At,
            Preview = item.Preview,
            Name = item.Name,
            Locked = item.Locked,
            SearchText = item.SearchText,
            Rows = CloneRows(item.Rows)
        };
    }

    /// <summary>取某条历史的行内容（深拷贝）；不存在时返回 null。</summary>
    public static List<PaperRow>? GetRows(string? id)
    {
        HistoryItem? item = Get(id);
        return item == null ? null : item.Rows;
    }

    /// <summary>删除一条历史。返回是否真的删掉了。</summary>
    public static (bool Ok, string? Error) Delete(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return (false, null);
        }

        HistoryDocument document = Load();
        int removed = document.Items.RemoveAll(x => string.Equals(x.Id, id, StringComparison.Ordinal));
        if (removed == 0)
        {
            return (false, null);
        }

        return (true, Save(document));
    }

    /// <summary>清空全部历史。</summary>
    public static string? ClearAll() => Save(new HistoryDocument());

    // ======================================================================
    // 工具
    // ======================================================================

    /// <summary>是否会纳入历史的空内容（任意行的算式与备注都为空 → 空白）。</summary>
    public static bool IsBlank(IEnumerable<PaperRow>? rows)
    {
        if (rows == null)
        {
            return true;
        }

        foreach (PaperRow row in rows)
        {
            if (row == null)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(row.Expr) || !string.IsNullOrWhiteSpace(row.Note))
            {
                return false;
            }
        }

        return true;
    }

    private static string NewId() => "h" + DateTime.Now.ToString("yyyyMMddHHmmssfff");

    private static List<PaperRow> CloneRows(IEnumerable<PaperRow> rows) =>
        rows.Where(r => r != null).Select(r => new PaperRow { Expr = r.Expr, Note = r.Note }).ToList();

    private static bool RowsEqual(List<PaperRow>? a, List<PaperRow> b)
    {
        if (a == null || a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Expr, b[i].Expr, StringComparison.Ordinal) ||
                !string.Equals(a[i].Note, b[i].Note, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>摘要：第一行非空算式（无算式则取第一条非空备注），压成单行并截断。</summary>
    public static string BuildPreview(IEnumerable<PaperRow> rows)
    {
        string candidate = string.Empty;
        foreach (PaperRow row in rows)
        {
            if (row == null)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(row.Expr))
            {
                candidate = row.Expr;
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            foreach (PaperRow row in rows)
            {
                if (row != null && !string.IsNullOrWhiteSpace(row.Note))
                {
                    candidate = row.Note;
                    break;
                }
            }
        }

        candidate = (candidate ?? string.Empty)
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Trim();

        if (candidate.Length > PreviewLength)
        {
            candidate = candidate.Substring(0, PreviewLength) + "…";
        }

        return candidate;
    }
}
