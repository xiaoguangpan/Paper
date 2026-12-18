using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace CalcPaper;

/// <summary>一条富文本记事本（content_html 为 Quill 生成的 HTML，含图片 base64）。</summary>
internal sealed class NoteItem
{
    public string Id { get; set; } = string.Empty;
    public DateTime At { get; set; } = DateTime.Now;
    public string Name { get; set; } = string.Empty;
    public bool Locked { get; set; }
    public string ContentHtml { get; set; } = string.Empty;
    public string Preview { get; set; } = string.Empty;
    public string SearchText { get; set; } = string.Empty;
}

/// <summary>全局检索命中结果（稿纸或记事本）。</summary>
internal sealed class SearchHit
{
    public string Kind { get; set; } = string.Empty;   // "paper" / "note"
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Snippet { get; set; } = string.Empty;
    public string Match { get; set; } = string.Empty;
    public string At { get; set; } = string.Empty;
}

/// <summary>把用户输入转成检索正则：普通文字子串 / * 通配符 / /正则/。</summary>
internal static class SearchPattern
{
    public static bool TryBuild(string? query, out Regex? regex)
    {
        regex = null;
        string text = (query ?? string.Empty).Trim();
        if (text.Length == 0) return false;

        string pattern;
        try
        {
            if (text.Length >= 3 && text.StartsWith("/", StringComparison.Ordinal) && text.EndsWith("/", StringComparison.Ordinal))
            {
                pattern = text.Substring(1, text.Length - 2);
                regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
                return true;
            }

            pattern = Regex.Escape(text).Replace("\\*", ".*");
            regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>记事本存储（SQLite notes 表）；只做 IO 与校验，不依赖 UI。</summary>
internal static class NoteStore
{
    public const int MaxItems = 500;

    private static readonly Regex TagRegex = new("<[^>]+>", RegexOptions.Compiled);

    /// <summary>从 HTML 提取可检索/预览的纯文本。</summary>
    public static string ToPlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        string text = TagRegex.Replace(html!, " ");
        text = System.Net.WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, "[\\s\\u00a0]+", " ");
        return text.Trim();
    }

    private static string BuildPreview(string plain)
    {
        if (plain.Length <= 60) return plain;
        return plain.Substring(0, 60) + "…";
    }

    private static string NewId() => "n" + DateTime.Now.ToString("yyyyMMddHHmmssfff");

    public static List<NoteItem> Load()
    {
        var items = new List<NoteItem>();
        try
        {
            using SqliteConnection connection = Storage.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT id, at, name, locked, content_html, preview, search_text FROM notes ORDER BY at DESC";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                var note = new NoteItem
                {
                    Id = reader.GetString(0),
                    At = Storage.ParseTime(reader.GetString(1)),
                    Name = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    Locked = !reader.IsDBNull(3) && reader.GetInt64(3) != 0,
                    ContentHtml = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                    Preview = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                    SearchText = reader.IsDBNull(6) ? string.Empty : reader.GetString(6)
                };

                // 旧库升级：search_text 为空时用正文与名称即时补齐。
                if (string.IsNullOrEmpty(note.SearchText))
                {
                    note.SearchText = (ToPlainText(note.ContentHtml) + " " + note.Name).Trim();
                }

                items.Add(note);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("读取记事本失败: " + ex.Message);
        }

        return items;
    }

    /// <summary>新建或更新一条记事本。空白内容（且无名称）返回 null。</summary>
    public static NoteItem? Upsert(string? id, string? name, string contentHtml, bool? locked)
    {
        string html = contentHtml ?? string.Empty;
        string trimmedName = (name ?? string.Empty).Trim();
        string plain = ToPlainText(html);
        if (plain.Length == 0 && trimmedName.Length == 0) return null;

        var document = Load();
        NoteItem? item = null;
        if (!string.IsNullOrWhiteSpace(id))
        {
            item = document.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
        }

        bool isNew = item == null;
        if (item == null)
        {
            item = new NoteItem { Id = NewId() };
            document.Add(item);
        }

        item.Name = trimmedName;
        item.ContentHtml = html;
        item.Preview = BuildPreview(plain);
        item.SearchText = plain;
        if (locked.HasValue) item.Locked = locked.Value;
        item.At = DateTime.Now;

        try
        {
            using SqliteConnection connection = Storage.Open();
            using SqliteTransaction transaction = connection.BeginTransaction();
            using (SqliteCommand clear = connection.CreateCommand())
            {
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM notes";
                clear.ExecuteNonQuery();
            }

            foreach (NoteItem current in document.OrderByDescending(x => x.At).Take(MaxItems))
            {
                using SqliteCommand insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText =
                    "INSERT INTO notes(id, at, name, locked, content_html, preview, search_text) " +
                    "VALUES($id, $at, $name, $locked, $html, $preview, $search)";
                insert.Parameters.AddWithValue("$id", current.Id);
                insert.Parameters.AddWithValue("$at", Storage.FormatTime(current.At));
                insert.Parameters.AddWithValue("$name", current.Name);
                insert.Parameters.AddWithValue("$locked", current.Locked ? 1 : 0);
                insert.Parameters.AddWithValue("$html", current.ContentHtml);
                insert.Parameters.AddWithValue("$preview", current.Preview);
                insert.Parameters.AddWithValue("$search", current.SearchText);
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
            Logger.Info($"{(isNew ? "新建" : "更新")}记事本: {item.Id}");
            return item;
        }
        catch (Exception ex)
        {
            Logger.Error("写入记事本失败: " + ex.Message);
            return null;
        }
    }

    public static NoteItem? Get(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return Load().FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
    }

    public static bool Delete(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        try
        {
            using SqliteConnection connection = Storage.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM notes WHERE id = $id";
            command.Parameters.AddWithValue("$id", id!);
            return command.ExecuteNonQuery() > 0;
        }
        catch (Exception ex)
        {
            Logger.Error("删除记事本失败: " + ex.Message);
            return false;
        }
    }

    public static void ClearAll()
    {
        try
        {
            using SqliteConnection connection = Storage.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM notes";
            command.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            Logger.Error("清空记事本失败: " + ex.Message);
        }
    }

    /// <summary>在记事本正文与名称中检索（供全局检索复用）。</summary>
    public static List<SearchHit> Search(string? query, int limit = 200)
    {
        var hits = new List<SearchHit>();
        if (!SearchPattern.TryBuild(query, out Regex? regex) || regex == null) return hits;

        foreach (NoteItem item in Load())
        {
            if (!regex.IsMatch(item.SearchText) && !regex.IsMatch(item.Name)) continue;

            hits.Add(new SearchHit
            {
                Kind = "note",
                Id = item.Id,
                Title = string.IsNullOrWhiteSpace(item.Name) ? item.At.ToString("yyyy/MM/dd HH:mm") : item.Name,
                Snippet = item.Preview,
                Match = regex.Match(item.SearchText).Success ? regex.Match(item.SearchText).Value : string.Empty,
                At = Storage.FormatTime(item.At)
            });

            if (hits.Count >= limit) break;
        }

        return hits;
    }
}
