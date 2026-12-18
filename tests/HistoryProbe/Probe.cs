using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace CalcPaper;

/// <summary>与 Program.cs 中的 Logger 保持一致（测试项目不引入 WinForms 入口）。</summary>
internal static class Logger
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        try
        {
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  [{level}] {message}";
            lock (Gate)
            {
                string? dir = Path.GetDirectoryName(AppPaths.LogFile);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.AppendAllText(AppPaths.LogFile, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志写入失败不应影响运行
        }
    }
}

/// <summary>
/// SQLite 存储的离线探针：直接调真实源码（Storage.cs / History.cs / PaperIo.cs / AppPaths.cs），
/// 不依赖 WebView2 与 WinForms。运行：dotnet run -c Release
/// </summary>
internal static class Probe
{
    private static int _failed;

    private static void Check(bool condition, string name)
    {
        if (condition)
        {
            Console.WriteLine($"  [PASS] {name}");
        }
        else
        {
            _failed++;
            Console.WriteLine($"  [FAIL] {name}");
        }
    }

    private static List<PaperRow> Rows(params string[] exprs)
    {
        var list = new List<PaperRow>();
        foreach (string expr in exprs)
        {
            list.Add(new PaperRow { Expr = expr, Note = string.Empty });
        }

        return list;
    }

    private static object? CallStatic(Type type, string methodName, params object?[] args)
    {
        MethodInfo? method = type
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(m => m.Name == methodName && m.GetParameters().Length == args.Length);
        return method?.Invoke(null, args);
    }

    private static object? GetProperty(object instance, string name)
    {
        return instance.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance);
    }

    private static bool HasTable(string table)
    {
        try
        {
            using SqliteConnection connection = Storage.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name";
            command.Parameters.AddWithValue("$name", table);
            return Convert.ToInt64(command.ExecuteScalar() ?? 0L) > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasColumn(string table, string column)
    {
        try
        {
            using SqliteConnection connection = Storage.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info({table})";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
            // 表不存在视为缺列
        }

        return false;
    }

    private static void ClearStorage()
    {
        using SqliteConnection connection = Storage.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "DELETE FROM kv; DELETE FROM history;";
        if (HasTable("notes")) command.CommandText += " DELETE FROM notes;";
        command.ExecuteNonQuery();
    }

    private static int Main()
    {
        // 探针使用独立数据库（%TEMP%\CalcPaperProbe.db），避免触碰真实用户数据
        string probeDb = Path.Combine(Path.GetTempPath(), "CalcPaperProbe.db");
        if (File.Exists(probeDb))
        {
            File.Delete(probeDb);
        }

        if (Directory.Exists(AppPaths.LegacyDataDir))
        {
            Directory.Delete(AppPaths.LegacyDataDir, recursive: true);
        }

        Console.WriteLine("== 0. 存储初始化 ==");
        string? initError = Storage.Init(probeDb);
        Check(initError == null && Storage.Ready, "SQLite 初始化成功");
        Check(File.Exists(Storage.DbPath), "数据库文件已创建");
        ClearStorage();

        Console.WriteLine("== 0.1 记事本表与搜索列（新库升级） ==");
        Check(HasTable("notes"), "notes 表已创建");
        Check(HasColumn("notes", "content_html") && HasColumn("notes", "search_text"), "notes 包含正文与搜索列");
        Check(HasColumn("history", "search_text"), "history 增加 search_text 列");

        Console.WriteLine("== 0.2 记事本存储 API ==");
        Type? noteStoreType = typeof(Storage).Assembly.GetType("CalcPaper.NoteStore");
        Check(noteStoreType != null, "NoteStore 类型存在");
        if (noteStoreType != null)
        {
            object? created = CallStatic(noteStoreType, "Upsert", null, "会议记录", "<h1>方案</h1><p>明天评审</p>", true);
            string? createdId = created == null ? null : GetProperty(created, "Id") as string;
            Check(!string.IsNullOrEmpty(createdId) && createdId!.StartsWith("n"), "新建记事本生成 n 前缀 id");

            object? loadedNote = createdId == null ? null : CallStatic(noteStoreType, "Get", createdId);
            Check(loadedNote != null &&
                  GetProperty(loadedNote!, "ContentHtml") as string == "<h1>方案</h1><p>明天评审</p>" &&
                  Equals(GetProperty(loadedNote!, "Locked"), true), "读取记事本保留正文与锁定状态");

            object? hits = CallStatic(noteStoreType, "Search", "明天", 200);
            Check(hits is System.Collections.IEnumerable enumerable && enumerable.Cast<object>().Any(), "记事本正文可被搜索命中");

            if (createdId != null)
            {
                CallStatic(noteStoreType, "Delete", createdId);
                Check(CallStatic(noteStoreType, "Get", createdId) == null, "删除记事本后无法再读取");
            }
        }

        Console.WriteLine("== 0.3 全局检索（稿纸 + 记事本） ==");
        Type? searchStoreType = typeof(Storage).Assembly.GetType("CalcPaper.SearchStore");
        Check(searchStoreType != null, "SearchStore 类型存在");
        if (searchStoreType != null)
        {
            CallStatic(noteStoreType!, "Upsert", null, "", "<p>全局唯一词</p>", false);
            List<PaperRow> searchRows = new() { new PaperRow { Expr = "1+1", Note = "全局唯一词" } };
            HistoryStore.Upsert(null, searchRows);
            object? hits = CallStatic(searchStoreType, "Search", "全局唯一词", 200);
            var hitList = (hits as System.Collections.IEnumerable)?.Cast<object>().ToList() ?? new List<object>();
            Check(hitList.Any(h => Equals(GetProperty(h, "Kind"), "note")), "全局检索命中记事本");
            Check(hitList.Any(h => Equals(GetProperty(h, "Kind"), "paper")), "全局检索命中稿纸备注");
        }

        ClearStorage();

        Console.WriteLine("== 0.4 查找语法（通配符与正则） ==");
        CallStatic(noteStoreType!, "Upsert", null, "", "<p>项目Alpha，金额1234</p>", false);
        object? wildcardHits = CallStatic(searchStoreType!, "Search", "项目*金额", 200);
        Check(((wildcardHits as System.Collections.IEnumerable)?.Cast<object>().Count() ?? 0) > 0, "* 通配符命中");
        object? regexHits = CallStatic(searchStoreType!, "Search", "/金额\\d+/", 200);
        Check(((regexHits as System.Collections.IEnumerable)?.Cast<object>().Count() ?? 0) > 0, "/正则/ 命中");
        Check(!SearchStore.IsValid("/[/"), "非法正则被识别");
        Check(((CallStatic(searchStoreType!, "Search", "/[/", 200) as System.Collections.IEnumerable)?.Cast<object>().Count() ?? 0) == 0,
            "非法正则返回空结果");

        ClearStorage();

        Console.WriteLine("== 1. 空白稿纸不入历史 ==");
        var (item0, isNew0, skipped0, err0) = HistoryStore.Upsert(null, Rows("", "  "));
        Check(item0 == null && !isNew0 && skipped0 && err0 == null, "空白内容被跳过");
        Check(HistoryStore.Load().Items.Count == 0, "空白内容不落库");

        Console.WriteLine("== 2. 首次写入 ==");
        var (item1, isNew1, skipped1, err1) = HistoryStore.Upsert(null, Rows("1+1", "2*3"));
        Check(item1 != null && isNew1 && !skipped1 && err1 == null, "首次写入新建条目");
        Check(item1 != null && item1.Id.StartsWith("h"), "生成 h 前缀 id");
        Check(item1 != null && item1.Preview == "1+1", "摘要取首行算式");
        Check(item1 != null && item1.Rows.Count == 2, "行数正确");
        Check(HistoryStore.Load().Items.Count == 1, "数据库已有 1 条历史");

        string id1 = item1!.Id;

        Console.WriteLine("== 3. 同 id 更新（不新增） ==");
        var (item2, isNew2, _, err2) = HistoryStore.Upsert(id1, Rows("1+1", "2*3", "10/2"));
        Check(item2 != null && !isNew2 && err2 == null, "同 id 走更新分支");
        Check(item2 != null && item2.Id == id1, "id 不变");
        Check(HistoryStore.Load().Items.Count == 1, "条目数仍为 1");
        Check(HistoryStore.Load().Items[0].Rows.Count == 3, "行内容已更新");

        Console.WriteLine("== 4. 内容未变不刷新时间（避免点击列表导致重新排序） ==");
        DateTime before = HistoryStore.Load().Items[0].At;
        Thread.Sleep(30);
        var (_, isNew3, _, _) = HistoryStore.Upsert(id1, Rows("1+1", "2*3", "10/2"));
        DateTime after = HistoryStore.Load().Items[0].At;
        Check(!isNew3 && after == before, "无改动时 At 保持不变");

        Console.WriteLine("== 5. 第二条 + 倒序 ==");
        Thread.Sleep(30);
        var (item4, isNew4, _, _) = HistoryStore.Upsert(null, Rows("5*5"));
        var all = HistoryStore.Load().Items;
        Check(isNew4 && item4 != null && all.Count == 2, "新增第二条");
        Check(all[0].Id == item4!.Id, "最新条目排在最前");
        Check(all[1].Id == id1, "旧条目在后");

        Console.WriteLine("== 6. 读取历史全文 ==");
        List<PaperRow>? rows = HistoryStore.GetRows(id1);
        Check(rows != null && rows.Count == 3 && rows[2].Expr == "10/2", "GetRows 内容正确");
        Check(rows != null && !ReferenceEquals(rows, all[1].Rows), "GetRows 返回深拷贝");
        Check(HistoryStore.GetRows("nope") == null, "不存在的 id 返回 null");

        Console.WriteLine("== 7. 删除 ==");
        var (okDel, errDel) = HistoryStore.Delete(id1);
        Check(okDel && errDel == null, "删除已存在条目");
        Check(HistoryStore.Load().Items.Count == 1, "删除后剩 1 条");
        var (okDel2, _) = HistoryStore.Delete("nope");
        Check(!okDel2, "删除不存在的条目返回 false");

        Console.WriteLine("== 7.1 更新已删除的 id ==");
        var (itemOrphan, isNewOrphan, _, _) = HistoryStore.Upsert(id1, Rows("7+7"));
        Check(itemOrphan != null && isNewOrphan && itemOrphan.Id != id1, "id 失效时回落为新建");

        Console.WriteLine("== 8. 清空 ==");
        Check(HistoryStore.ClearAll() == null, "清空成功");
        Check(HistoryStore.Load().Items.Count == 0, "清空后无条目");

        Console.WriteLine("== 9. 预览截断与换行压平 ==");
        string longExpr = "1+" + new string('9', 80);
        Check(HistoryStore.BuildPreview(Rows(longExpr)).EndsWith("…"), "超长预览以省略号收尾");
        Check(HistoryStore.BuildPreview(Rows("a\nb")).IndexOf('\n') < 0, "换行被压平");
        Check(HistoryStore.BuildPreview(Rows("", "")) == string.Empty, "无内容预览为空");

        Console.WriteLine("== 10. 上限截断 ==");
        using (SqliteConnection connection = Storage.Open())
        {
            using SqliteTransaction transaction = connection.BeginTransaction();
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO history(id, at, preview, rows) VALUES($id, $at, $p, $r)";
            var pid = command.Parameters.Add("$id", SqliteType.Text);
            var pat = command.Parameters.Add("$at", SqliteType.Text);
            var pp = command.Parameters.Add("$p", SqliteType.Text);
            var pr = command.Parameters.Add("$r", SqliteType.Text);

            for (int i = 0; i < HistoryStore.MaxItems + 5; i++)
            {
                pid.Value = "bulk" + i;
                pat.Value = Storage.FormatTime(DateTime.Now.AddSeconds(-(i + 1)));
                pp.Value = "p" + i;
                pr.Value = "[]";
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        var (extra, _, _, errExtra) = HistoryStore.Upsert(null, Rows("final"));
        var trimmed = HistoryStore.Load().Items;
        Check(extra != null && errExtra == null, "超量后仍可写入");
        Check(trimmed.Count == HistoryStore.MaxItems, $"条目数被截到上限 {HistoryStore.MaxItems}");
        Check(trimmed[0].Id == extra!.Id, "最新条目在截断后仍保留在顶部");

        Console.WriteLine("== 11. 设置读写（SQLite） ==");
        var settings = new AppSettings
        {
            AngleMode = "rad",
            UseGrouping = false,
            LastFilePath = @"C:\tmp\a.json",
            GlobalHotkey = "Alt+X",
            Language = "en"
        };
        string? saveErr = PaperIo.SaveSettings(settings);
        AppSettings loaded = PaperIo.LoadSettings();
        Check(saveErr == null, "保存设置成功");
        Check(loaded.AngleMode == "rad" && !loaded.UseGrouping, "角度制/千分位往返一致");
        Check(loaded.LastFilePath == @"C:\tmp\a.json", "绑定路径往返一致");
        Check(loaded.GlobalHotkey == "Alt+X", "快捷键往返一致");
        Check(loaded.Language == "en", "语言往返一致");

        Console.WriteLine("== 12. 自动保存读写（SQLite） ==");
        string? autoErr = PaperIo.SaveAutosave(Rows("1+1", "2+2"));
        var (autoRows, autoErr2, autoWarn) = PaperIo.LoadAutosave();
        Check(autoErr == null, "保存自动保存成功");
        Check(autoRows != null && autoRows.Count == 2 && autoRows[1].Expr == "2+2" && autoErr2 == null && autoWarn == null,
            "自动保存往返一致");

        Console.WriteLine("== 13. 旧版 data\\ 迁移 ==");
        ClearStorage();
        Directory.CreateDirectory(AppPaths.LegacyDataDir);
        File.WriteAllText(
            Path.Combine(AppPaths.LegacyDataDir, "settings.json"),
            "{\"angleMode\":\"rad\",\"useGrouping\":false,\"lastFilePath\":null,\"globalHotkey\":\"Alt+Z\",\"language\":\"ja\"}",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(AppPaths.LegacyDataDir, "autosave.json"),
            "{\"version\":1,\"rows\":[{\"expr\":\"9+9\",\"note\":\"n\"}]}",
            Encoding.UTF8);
        File.WriteAllText(
            Path.Combine(AppPaths.LegacyDataDir, "history.json"),
            JsonSerializer.Serialize(
                new HistoryDocument
                {
                    Version = 1,
                    Items = new List<HistoryItem>
                    {
                        new()
                        {
                            Id = "mig1",
                            At = DateTime.Now.AddMinutes(-5),
                            Preview = "9+9",
                            Rows = Rows("9+9")
                        }
                    }
                },
                PaperIo.JsonOptions),
            Encoding.UTF8);

        AppPaths.MigrateLegacyData();
        AppSettings migratedSettings = PaperIo.LoadSettings();
        Check(migratedSettings.GlobalHotkey == "Alt+Z" && migratedSettings.Language == "ja", "设置已迁移");
        var (migRows, _, _) = PaperIo.LoadAutosave();
        Check(migRows != null && migRows.Count == 1 && migRows[0].Expr == "9+9" && migRows[0].Note == "n", "自动保存已迁移");
        Check(HistoryStore.Load().Items.Count == 1 && HistoryStore.Load().Items[0].Id == "mig1", "历史已迁移");

        for (int i = 0; i < 20 && Directory.Exists(AppPaths.LegacyDataDir); i++)
        {
            Thread.Sleep(100);
        }

        Check(!Directory.Exists(AppPaths.LegacyDataDir), "旧 data\\ 目录已清理");

        Console.WriteLine("== 14. 坏行容错 ==");
        using (SqliteConnection connection = Storage.Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO history(id, at, preview, rows) VALUES('bad', $at, 'bad', '{oops')";
            command.Parameters.AddWithValue("$at", Storage.FormatTime(DateTime.Now));
            command.ExecuteNonQuery();
        }

        var afterBad = HistoryStore.Load();
        Check(afterBad.Items.Count >= 1, "坏行不导致整体加载失败");
        Check(afterBad.Items.Any(item => item.Id == "bad" && item.Rows.Count == 0), "坏行被降级为空行");

        Console.WriteLine("== 15. 数字全文查找（旧库 search_text 为空） ==");
        using (SqliteConnection connection = Storage.Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "INSERT OR REPLACE INTO history(id, at, preview, rows, name, locked, search_text) " +
                "VALUES('num1', $at, '123+456', $rows, '', 0, '')";
            command.Parameters.AddWithValue("$at", Storage.FormatTime(DateTime.Now.AddSeconds(-2)));
            command.Parameters.AddWithValue(
                "$rows",
                JsonSerializer.Serialize(Rows("123+456"), PaperIo.JsonOptions));
            command.ExecuteNonQuery();
        }

        List<SearchHit> numericHits = SearchStore.Search("123");
        Check(numericHits.Any(hit => hit.Id == "num1"), "数字查询能命中旧历史中的算式");

        Console.WriteLine();
        Console.WriteLine(_failed == 0 ? "全部通过" : $"失败 {_failed} 项");
        return _failed == 0 ? 0 : 1;
    }
}
