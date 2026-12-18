using System.Text.RegularExpressions;

namespace CalcPaper;

/// <summary>全局检索：同时搜索稿纸（算式/备注/名称）与记事本（正文/名称）。</summary>
internal static class SearchStore
{
    public const int MaxResults = 200;

    public static bool IsValid(string? query) => SearchPattern.TryBuild(query, out _);

    public static List<SearchHit> Search(string? query, int limit = MaxResults)
    {
        var hits = new List<SearchHit>();
        if (!SearchPattern.TryBuild(query, out Regex? regex) || regex == null) return hits;

        int cap = Math.Max(1, Math.Min(limit, MaxResults));

        foreach (HistoryItem item in HistoryStore.Load().Items)
        {
            if (!regex.IsMatch(item.SearchText) && !regex.IsMatch(item.Name)) continue;

            hits.Add(new SearchHit
            {
                Kind = "paper",
                Id = item.Id,
                Title = string.IsNullOrWhiteSpace(item.Name)
                    ? item.At.ToString("yyyy/MM/dd HH:mm")
                    : item.Name,
                Snippet = MakeSnippet(item.SearchText, regex),
                Match = FirstMatch(item.SearchText, regex),
                At = Storage.FormatTime(item.At)
            });

            if (hits.Count >= cap) return hits.OrderByDescending(h => h.At).ToList();
        }

        hits.AddRange(NoteStore.Search(query, cap - hits.Count));
        return hits.OrderByDescending(h => h.At).ToList();
    }

    private static string FirstMatch(string text, Regex regex)
    {
        Match match = regex.Match(text ?? string.Empty);
        return match.Success ? match.Value : string.Empty;
    }

    /// <summary>截取命中附近的纯文本摘要（最多 60 字）。</summary>
    private static string MakeSnippet(string text, Regex regex)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        Match match = regex.Match(text);
        if (!match.Success) return text.Length <= 60 ? text : text.Substring(0, 60) + "…";

        int start = Math.Max(0, match.Index - 20);
        int length = Math.Min(60, text.Length - start);
        string snippet = text.Substring(start, length).Trim();
        return (start > 0 ? "…" : string.Empty) + snippet + (start + length < text.Length ? "…" : string.Empty);
    }
}
