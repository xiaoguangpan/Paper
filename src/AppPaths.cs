using System.Text;

namespace CalcPaper;

/// <summary>
/// 路径约定（SQLite 单文件存储 + exe 旁零文件的布局）：
///
///   exe 所在目录：只有 CalcPaper.exe 一个程序文件，不产生任何附带文件。
///
///   用户数据与运行时文件全部放在 %LOCALAPPDATA%\CalcPaper\：
///       · CalcPaper.db  SQLite 数据库：设置、自动保存、计算历史
///       · WebView2\     WebView2 用户数据（浏览器缓存，约几十 MB）
///       · web\          单文件 exe 释放的内嵌页面（每次启动覆盖写）
///       · app.log       运行日志
///
/// 兼容：
///   · 上一版放在 exe 旁的 CalcPaper.db → 首次启动时自动搬到 %LOCALAPPDATA%\CalcPaper\；
///   · 旧版 data\ 目录（settings.json / autosave.json / history.json）→ 自动导入数据库后清理；
///   · %LOCALAPPDATA% 不可写时数据库回退到 exe 旁（兜底，保证程序仍能运行）。
/// </summary>
internal static class AppPaths
{
    /// <summary>程序目录（exe 所在目录；dotnet run 时是 bin\&lt;配置&gt;\net8.0-windows\）。</summary>
    public static string BaseDir { get; } = AppContext.BaseDirectory;

    /// <summary>数据库文件（默认位置）：%LOCALAPPDATA%\CalcPaper\CalcPaper.db。</summary>
    public static string DbFile => Path.Combine(CacheDir, "CalcPaper.db");

    /// <summary>数据库备选位置：&lt;程序目录&gt;\CalcPaper.db（%LOCALAPPDATA% 不可写时回退；也是上一版的默认位置）。</summary>
    public static string FallbackDbFile => Path.Combine(BaseDir, "CalcPaper.db");

    /// <summary>应用数据目录：%LOCALAPPDATA%\CalcPaper（数据库 + 缓存 + 日志 + 释放的页面）。</summary>
    public static string CacheDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CalcPaper");

    /// <summary>日志文件（放在缓存目录，不再占用 exe 同目录）。</summary>
    public static string LogFile => Path.Combine(CacheDir, "app.log");

    /// <summary>内嵌页面资源的释放目录（单文件 exe 没有旁置 wwwroot 时使用）。</summary>
    public static string WebDir => Path.Combine(CacheDir, "web");

    /// <summary>WebView2 用户数据目录。</summary>
    public static string WebView2DataDir => Path.Combine(CacheDir, "WebView2");

    /// <summary>旧版数据目录（&lt;程序目录&gt;\data\，仅用于一次性迁移）。</summary>
    public static string LegacyDataDir => Path.Combine(BaseDir, "data");

    /// <summary>更早的旧版数据目录：%APPDATA%\CalculationPad（仅用于一次性迁移）。</summary>
    public static string LegacyAppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CalculationPad");

    // ======================================================================
    // 启动准备
    // ======================================================================

    /// <summary>
    /// 存储可用性检查（必须在创建 WebView2 之前）：
    /// 创建数据目录 → 搬迁 exe 旁旧数据库 → 初始化 SQLite → 迁移旧版 data\ 数据。
    /// 成功返回 true；失败返回 false 并给出面向用户的中文提示。
    /// </summary>
    public static bool TryPrepareStorage(out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(CacheDir);
        }
        catch (Exception ex)
        {
            Logger.Error("创建缓存目录失败: " + ex.Message);
        }

        TryMoveLegacyDb();

        string? dbError = Storage.Init();
        if (dbError != null)
        {
            error = dbError;
            return false;
        }

        MigrateLegacyData();
        return true;
    }

    /// <summary>
    /// 上一版把 CalcPaper.db 放在 exe 旁：若目标位置（%LOCALAPPDATA%\CalcPaper）还没有数据库，
    /// 就把 exe 旁这份搬过去，让 exe 所在文件夹变干净且数据不丢。
    /// 目标已存在时不动（避免覆盖新数据）。
    /// </summary>
    private static void TryMoveLegacyDb()
    {
        try
        {
            string legacy = Path.Combine(BaseDir, "CalcPaper.db");
            string target = DbFile;
            if (!File.Exists(legacy) || File.Exists(target))
            {
                return;
            }

            Directory.CreateDirectory(CacheDir);
            File.Move(legacy, target);
            Logger.Info($"已把数据库从 exe 目录迁移到 {target}");
        }
        catch (Exception ex)
        {
            Logger.Error("迁移旧数据库失败: " + ex.Message);
        }
    }

    /// <summary>
    /// 解析页面根目录：
    /// · 目录版（开发 / 多文件发布）：exe 旁存在 wwwroot\index.html → 直接用它；
    /// · 单文件 exe：把程序集内嵌的 wwwroot 释放到 %LOCALAPPDATA%\CalcPaper\web 后使用。
    ///   释放每次覆盖写（页面资源总共百余 KB），保证升级 exe 后页面不残留旧版。
    /// 失败时返回 null 并记日志。
    /// </summary>
    public static string? ResolveWebRoot()
    {
        string local = Path.Combine(BaseDir, "wwwroot");
        if (File.Exists(Path.Combine(local, "index.html")))
        {
            return local;
        }

        try
        {
            string target = WebDir;
            Directory.CreateDirectory(target);

            System.Reflection.Assembly assembly = typeof(AppPaths).Assembly;
            int extracted = 0;

            foreach (string name in assembly.GetManifestResourceNames())
            {
                string normalized = name.Replace('\\', '/');
                if (!normalized.StartsWith("web/", StringComparison.Ordinal))
                {
                    continue;
                }

                string relative = normalized.Substring("web/".Length);
                if (relative.Length == 0 || relative.Contains("..", StringComparison.Ordinal))
                {
                    continue;
                }

                string destination = Path.Combine(target, relative.Replace('/', Path.DirectorySeparatorChar));
                string? directory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                using Stream? stream = assembly.GetManifestResourceStream(name);
                if (stream == null)
                {
                    continue;
                }

                using FileStream file = File.Create(destination);
                stream.CopyTo(file);
                extracted++;
            }

            if (extracted == 0 || !File.Exists(Path.Combine(target, "index.html")))
            {
                Logger.Error("内嵌页面资源缺失或释放不完整");
                return null;
            }

            Logger.Info($"页面资源已释放到 {target}（{extracted} 个文件）");
            return target;
        }
        catch (Exception ex)
        {
            Logger.Error("释放内嵌页面资源失败: " + ex.Message);
            return null;
        }
    }

    // ======================================================================
    // 旧数据迁移
    // ======================================================================

    /// <summary>
    /// 一次性迁移：数据库为空时，把旧版 data\（或 %APPDATA%\CalculationPad）里的
    /// settings.json / autosave.json / history.json 导入数据库；全部导入成功后清理旧 data 目录。
    /// 失败只记日志，不影响启动。
    /// </summary>
    public static void MigrateLegacyData()
    {
        try
        {
            if (!Storage.Ready)
            {
                return;
            }

            // 数据库里已有任何一项用户数据 → 不迁移（避免覆盖新数据）
            if (Storage.GetValue("settings") != null ||
                Storage.GetValue("autosave") != null ||
                HistoryCount() > 0)
            {
                TryRemoveLegacyDataDir();
                return;
            }

            int migrated = 0;
            bool allOk = true;

            foreach (string dir in new[] { LegacyDataDir, LegacyAppDataDir })
            {
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                string settingsPath = Path.Combine(dir, "settings.json");
                if (Storage.GetValue("settings") == null && File.Exists(settingsPath))
                {
                    try
                    {
                        if (Storage.SetValue("settings", File.ReadAllText(settingsPath, Encoding.UTF8)))
                        {
                            migrated++;
                        }
                    }
                    catch (Exception ex)
                    {
                        allOk = false;
                        Logger.Error($"迁移 settings.json 失败: {ex.Message}");
                    }
                }

                string autosavePath = Path.Combine(dir, "autosave.json");
                if (Storage.GetValue("autosave") == null && File.Exists(autosavePath))
                {
                    try
                    {
                        if (Storage.SetValue("autosave", File.ReadAllText(autosavePath, Encoding.UTF8)))
                        {
                            migrated++;
                        }
                    }
                    catch (Exception ex)
                    {
                        allOk = false;
                        Logger.Error($"迁移 autosave.json 失败: {ex.Message}");
                    }
                }

                string historyPath = Path.Combine(dir, "history.json");
                if (File.Exists(historyPath))
                {
                    migrated += ImportLegacyHistory(historyPath, ref allOk);
                }
            }

            if (migrated > 0)
            {
                Logger.Info($"已从旧数据目录迁移 {migrated} 项到 {Storage.DbPath}");
            }

            if (allOk)
            {
                TryRemoveLegacyDataDir();
            }
        }
        catch (Exception ex)
        {
            Logger.Error("迁移旧数据失败: " + ex.Message);
        }
    }

    private static long HistoryCount()
    {
        try
        {
            using var connection = Storage.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM history";
            object? result = command.ExecuteScalar();
            return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
        }
        catch
        {
            return 0;
        }
    }

    private static int ImportLegacyHistory(string path, ref bool allOk)
    {
        try
        {
            string text = File.ReadAllText(path, Encoding.UTF8);
            HistoryDocument? document = System.Text.Json.JsonSerializer.Deserialize<HistoryDocument>(
                text, PaperIo.JsonOptions);
            if (document?.Items == null || document.Items.Count == 0)
            {
                return 0;
            }

            using var connection = Storage.Open();
            using var transaction = connection.BeginTransaction();
            int imported = 0;

            foreach (HistoryItem item in document.Items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Id))
                {
                    continue;
                }

                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    "INSERT OR REPLACE INTO history(id, at, preview, rows) VALUES($id, $at, $preview, $rows)";
                command.Parameters.AddWithValue("$id", item.Id);
                command.Parameters.AddWithValue("$at", Storage.FormatTime(item.At));
                command.Parameters.AddWithValue("$preview", item.Preview ?? string.Empty);
                command.Parameters.AddWithValue(
                    "$rows",
                    System.Text.Json.JsonSerializer.Serialize(item.Rows ?? new List<PaperRow>(), PaperIo.JsonOptions));
                command.ExecuteNonQuery();
                imported++;
            }

            transaction.Commit();
            return imported;
        }
        catch (Exception ex)
        {
            allOk = false;
            Logger.Error($"迁移 history.json 失败: {ex.Message}");
            return 0;
        }
    }

    /// <summary>
    /// 清理旧版 data\ 目录（内容已全部进入数据库 / 属于缓存）。
    /// 放在后台线程做，避免删除 WebView2 缓存拖慢启动；失败只记日志。
    /// </summary>
    private static void TryRemoveLegacyDataDir()
    {
        string dir = LegacyDataDir;
        if (!Directory.Exists(dir))
        {
            return;
        }

        // 若绑定的稿纸文件就在 data 目录里，则不动手（防止误删用户文件）
        AppSettings settings = PaperIo.LoadSettings();
        string? bound = settings.LastFilePath;
        if (!string.IsNullOrWhiteSpace(bound))
        {
            string fullBound = Path.GetFullPath(bound);
            string fullDir = Path.GetFullPath(dir);
            if (fullBound.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        Task.Run(() =>
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                    Logger.Info($"旧版数据目录已清理: {dir}");
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"清理旧版数据目录失败: {ex.Message}");
            }
        });
    }
}
