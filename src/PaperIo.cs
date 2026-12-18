using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CalcPaper;

/// <summary>稿纸中的一行（纯数据）。</summary>
internal sealed class PaperRow
{
    public string Expr { get; set; } = string.Empty;

    public string Note { get; set; } = string.Empty;
}

/// <summary>稿纸文档（写入磁盘的结构）：{ version, rows: [{ expr, note }] }。</summary>
internal sealed class PaperDocument
{
    public int Version { get; set; } = 1;

    public List<PaperRow> Rows { get; set; } = new();
}

/// <summary>
/// 应用级设置（settings.json）：
/// { angleMode, useGrouping, lastFilePath, globalHotkey, language }。
/// globalHotkey 为**唯一**的全局快捷键设置值：组合键串（如 "Alt+C"）、
/// 双击键串（如 "双击 Alt"），空串表示「未设置」（不注册热键、不启用双击键）。
///   ⚠ globalHotkey 的**存储格式恒为中文规范**（双击键前缀「双击 」是宿主的解析依据），
///     界面按当前语言本地化显示（见 wwwroot/settings.js 的 displayHotkey）。
/// language 为界面语言（zh-CN / en / ja / ko）；null/缺失表示「未显式选择」，
/// 启动时由 Strings.ResolveStartupLanguage 按系统显示语言推断。
/// 注意：startOnBoot 不写入本文件，以注册表为唯一来源。
/// </summary>
internal sealed class AppSettings
{
    /// <summary>
    /// 默认全局快捷键：Alt+C（软件内置默认值）。
    /// </summary>
    public const string DefaultGlobalHotkey = "Alt+C";

    /// <summary>双击键取值前缀（如 "双击 F5"；**存储格式恒为中文规范**）。</summary>
    public const string DoubleKeyPrefix = "双击 ";

    public string AngleMode { get; set; } = "deg";

    public bool UseGrouping { get; set; } = true;

    public string? LastFilePath { get; set; }

    /// <summary>唤醒窗口的全局快捷键（组合键串 / "双击 XXX" / 空串表示未设置）。</summary>
    public string GlobalHotkey { get; set; } = DefaultGlobalHotkey;

    /// <summary>界面语言（zh-CN / en / ja / ko）；null 表示未显式选择（跟随系统）。</summary>
    public string? Language { get; set; }

    /// <summary>数字字体族（空串 = 默认 Bahnschrift/Segoe UI 栈；否则为系统字体名）。</summary>
    public string FontFamily { get; set; } = string.Empty;

    /// <summary>界面字号档位：sm / md / lg / xl（统一作用于算式、结果与稿纸列表）。</summary>
    public string FontSize { get; set; } = "md";

    /// <summary>保留小数位数：-1 表示不处理（默认），0~6 表示固定位数。</summary>
    public int Decimals { get; set; } = -1;

    /// <summary>舍入方式：round 四舍五入 / ceil 向上取整 / floor 向下取整。</summary>
    public string RoundMode { get; set; } = "round";
}

/// <summary>
/// 稿纸 / 设置的纯 IO 与校验逻辑：不依赖任何 UI 与宿主类型（仅依赖 BCL），
/// 因此可以单独抽出来做独立测试。约定：所有方法都不向调用方抛异常，
/// 失败一律以返回值中的中文错误信息表达。
/// </summary>
internal static class PaperIo
{
    /// <summary>结构非法时统一使用的错误文案（随界面语言取词）。</summary>
    public static string InvalidPaperMessage => Strings.Get("err.invalidPaper");

    /// <summary>写盘用 JSON 选项：缩进 + 中文不转义 + camelCase 属性名 + 反序列化大小写不敏感。</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>UTF-8 不带 BOM。</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // ======================================================================
    // 稿纸
    // ======================================================================

    /// <summary>
    /// 读取并校验稿纸文件。成功时 Error 为 null；失败时 Rows 为 null 且 Error 为中文文案。
    /// Warning 用于「版本缺失或非 1」这类可接受但需知会调用方（记日志）的情况。
    /// </summary>
    public static (List<PaperRow>? Rows, string? Error, string? Warning) LoadPaper(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return (null, Strings.Get("err.pathEmpty"), null);
        }

        if (!File.Exists(path))
        {
            return (null, Strings.Get("err.fileNotFound"), null);
        }

        string text;
        try
        {
            text = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            return (null, Strings.Fmt("err.readFailed", ex.Message), null);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch
        {
            return (null, InvalidPaperMessage, null);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, InvalidPaperMessage, null);
            }

            if (!TryGetProperty(root, "rows", out JsonElement rowsElement) ||
                rowsElement.ValueKind != JsonValueKind.Array)
            {
                return (null, InvalidPaperMessage, null);
            }

            var rows = new List<PaperRow>();
            foreach (JsonElement item in rowsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    return (null, InvalidPaperMessage, null);
                }

                rows.Add(new PaperRow
                {
                    Expr = ReadString(item, "expr"),
                    Note = ReadString(item, "note")
                });
            }

            // version 缺失或非 1 也接受，仅以 Warning 形式告知调用方
            bool versionOk =
                TryGetProperty(root, "version", out JsonElement versionElement) &&
                versionElement.ValueKind == JsonValueKind.Number &&
                versionElement.TryGetInt32(out int version) &&
                version == 1;

            string? warning = versionOk ? null : "稿纸版本缺失或非 1，已按当前格式读取";
            return (rows, null, warning);
        }
    }

    /// <summary>原子写入稿纸文件。返回 null 表示成功，否则为中文错误信息。</summary>
    public static string? SavePaper(string? path, IEnumerable<PaperRow>? rows)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Strings.Get("err.pathEmpty");
        }

        var document = new PaperDocument
        {
            Version = 1,
            Rows = NormalizeRows(rows)
        };

        try
        {
            WriteJsonAtomic(path, document);
            return null;
        }
        catch (Exception ex)
        {
            return Strings.Fmt("err.writeFailed", ex.Message);
        }
    }

    // ======================================================================
    // 设置
    // ======================================================================

    /// <summary>
    /// 读取设置（来自 SQLite 的 kv['settings']）；缺失、为空或损坏时一律返回默认值，不抛异常。
    /// 一次性迁移：若 json 中不存在 <c>globalHotkey</c> 字段（旧版双开关格式），则按旧字段
    /// <c>globalHotkeyEnabled</c> / <c>doubleAltEnabled</c> 推导出单值并**回写**
    /// （此后只写 globalHotkey 一个字段）。
    /// </summary>
    public static AppSettings LoadSettings()
    {
        string? text = Storage.GetValue("settings");
        if (string.IsNullOrWhiteSpace(text))
        {
            return new AppSettings();
        }

        AppSettings settings;
        bool migrated = false;
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new AppSettings();
            }

            AppSettings? parsed = JsonSerializer.Deserialize<AppSettings>(text, JsonOptions);
            settings = parsed ?? new AppSettings();

            // 旧格式（无 globalHotkey 字段）→ 由旧的双开关推导单值，并标记需要回写
            if (!TryGetProperty(root, "globalHotkey", out _))
            {
                settings.GlobalHotkey = MigrateGlobalHotkey(root);
                migrated = true;
            }
        }
        catch
        {
            return new AppSettings();
        }

        settings = NormalizeSettings(settings);

        if (migrated)
        {
            WriteMigratedSettings(settings);
        }

        return settings;
    }

    /// <summary>写入设置（存入 SQLite 的 kv['settings']）。返回 null 表示成功，否则为中文错误信息。</summary>
    public static string? SaveSettings(AppSettings? settings)
    {
        try
        {
            string json = JsonSerializer.Serialize(NormalizeSettings(settings), JsonOptions);
            return Storage.SetValue("settings", json)
                ? null
                : Strings.Fmt("err.writeSettingsFailed", "数据库写入失败");
        }
        catch (Exception ex)
        {
            return Strings.Fmt("err.writeSettingsFailed", ex.Message);
        }
    }

    // ======================================================================
    // 自动保存（数据库 kv['autosave']；未绑定稿纸文件时使用）
    // ======================================================================

    /// <summary>把当前稿纸行写入数据库的自动保存槽位。返回 null 表示成功。</summary>
    public static string? SaveAutosave(IEnumerable<PaperRow>? rows)
    {
        try
        {
            var document = new PaperDocument { Version = 1, Rows = NormalizeRows(rows) };
            string json = JsonSerializer.Serialize(document, JsonOptions);
            return Storage.SetValue("autosave", json)
                ? null
                : Strings.Fmt("err.writeFailed", "数据库写入失败");
        }
        catch (Exception ex)
        {
            return Strings.Fmt("err.writeFailed", ex.Message);
        }
    }

    /// <summary>读取数据库里的自动保存。没有数据时返回 (null, null, null)。</summary>
    public static (List<PaperRow>? Rows, string? Error, string? Warning) LoadAutosave()
    {
        string? text = Storage.GetValue("autosave");
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null, null);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("rows", out JsonElement rowsElement) ||
                rowsElement.ValueKind != JsonValueKind.Array)
            {
                return (null, InvalidPaperMessage, null);
            }

            string? warning = null;
            if (!root.TryGetProperty("version", out JsonElement versionElement) ||
                versionElement.ValueKind != JsonValueKind.Number ||
                versionElement.GetInt32() != 1)
            {
                warning = "自动保存的 version 字段缺失或非 1";
            }

            var rows = new List<PaperRow>();
            foreach (JsonElement item in rowsElement.EnumerateArray())
            {
                rows.Add(item.ValueKind == JsonValueKind.Object
                    ? new PaperRow { Expr = ReadString(item, "expr"), Note = ReadString(item, "note") }
                    : new PaperRow());
            }

            return (rows, null, warning);
        }
        catch
        {
            return (null, InvalidPaperMessage, null);
        }
    }

    // ======================================================================
    // 内部实现
    // ======================================================================

    /// <summary>
    /// 把任意行集合规整为「非空引用 + 字符串非 null」的列表（顺带深拷贝）。
    /// 供自动保存与历史快照共用（历史模块经 NormalizeRowsPublic 调用）。
    /// </summary>
    private static List<PaperRow> NormalizeRows(IEnumerable<PaperRow>? rows)
    {
        var list = new List<PaperRow>();
        if (rows == null)
        {
            return list;
        }

        foreach (PaperRow row in rows)
        {
            if (row == null)
            {
                list.Add(new PaperRow());
                continue;
            }

            list.Add(new PaperRow
            {
                Expr = row.Expr ?? string.Empty,
                Note = row.Note ?? string.Empty
            });
        }

        return list;
    }

    /// <summary>供历史模块复用的行规整入口（深拷贝，避免快照与界面共享引用）。</summary>
    internal static List<PaperRow> NormalizeRowsPublic(IEnumerable<PaperRow>? rows) => NormalizeRows(rows);

    /// <summary>
    /// 把设置规整到合法取值：angleMode ∈ {deg, rad}，useGrouping 为布尔，lastFilePath 空即 null，
    /// globalHotkey 去首尾空白（空串表示「未设置」，原样保留，不回落默认值）。
    /// </summary>
    private static AppSettings NormalizeSettings(AppSettings? settings)
    {
        if (settings == null)
        {
            return new AppSettings();
        }

        return new AppSettings
        {
            AngleMode = (settings.AngleMode == "rad") ? "rad" : "deg",
            UseGrouping = settings.UseGrouping,
            LastFilePath = string.IsNullOrWhiteSpace(settings.LastFilePath) ? null : settings.LastFilePath,
            GlobalHotkey = settings.GlobalHotkey?.Trim() ?? string.Empty,
            /* 非法语言一律规整为 null（跟随系统），避免脏值写盘 */
            Language = Strings.Normalize(settings.Language),
            FontFamily = NormalizeFontFamily(settings.FontFamily),
            FontSize = NormalizeFontSize(settings.FontSize),
            Decimals = NormalizeDecimals(settings.Decimals),
            RoundMode = NormalizeRoundMode(settings.RoundMode)
        };
    }

    /// <summary>可选数字字体白名单（空串 = 默认字体栈；其余为 Windows 自带字体）。</summary>
    private static readonly string[] AllowedFontFamilies =
    {
        "", "Bahnschrift", "Segoe UI", "Arial", "Consolas", "Microsoft YaHei UI", "Cascadia Mono"
    };

    private static string NormalizeFontFamily(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        foreach (string allowed in AllowedFontFamilies)
        {
            if (string.Equals(allowed, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return allowed;
            }
        }

        return string.Empty;
    }

    private static string NormalizeFontSize(string? value)
    {
        string v = (value ?? string.Empty).Trim().ToLowerInvariant();
        return (v == "sm" || v == "md" || v == "lg" || v == "xl") ? v : "md";
    }

    private static int NormalizeDecimals(int value) => (value >= 0 && value <= 6) ? value : -1;

    private static string NormalizeRoundMode(string? value)
    {
        string v = (value ?? string.Empty).Trim().ToLowerInvariant();
        return (v == "ceil" || v == "floor" || v == "round") ? v : "round";
    }

    /// <summary>
    /// 旧格式（globalHotkeyEnabled / doubleAltEnabled 双开关）→ 新单值 globalHotkey 的一次性推导：
    /// · 两字段都缺省 → 默认 "Alt+C"；
    /// · globalHotkeyEnabled=true → 旧 globalHotkey（缺失则默认 "Alt+C"）；
    /// · 否则 doubleAltEnabled=true → "双击 Alt"；
    /// · 其余（旧字段都被显式关闭）→ 空串（未设置）。
    /// </summary>
    private static string MigrateGlobalHotkey(JsonElement root)
    {
        bool? hotkeyEnabled = ReadBoolOrNull(root, "globalHotkeyEnabled");
        bool? doubleAltEnabled = ReadBoolOrNull(root, "doubleAltEnabled");

        if (hotkeyEnabled == null && doubleAltEnabled == null)
        {
            return AppSettings.DefaultGlobalHotkey;
        }

        if (hotkeyEnabled == true)
        {
            string old = ReadString(root, "globalHotkey");
            return string.IsNullOrWhiteSpace(old) ? AppSettings.DefaultGlobalHotkey : old.Trim();
        }

        if (doubleAltEnabled == true)
        {
            return AppSettings.DoubleKeyPrefix + "Alt";
        }

        return string.Empty;
    }

    /// <summary>把迁移结果回写设置（只写新字段），并记录日志。</summary>
    private static void WriteMigratedSettings(AppSettings settings)
    {
        string display = settings.GlobalHotkey.Length == 0 ? "未设置" : settings.GlobalHotkey;
        Logger.Info($"设置迁移: 全局快捷键 → {display}");

        string? error = SaveSettings(settings);
        if (error != null)
        {
            Logger.Error("设置迁移回写失败: " + error);
        }
    }

    /// <summary>原子写入：先写 path + ".tmp"，成功后 File.Move 覆盖目标；失败清理临时文件。</summary>
    internal static void WriteJsonAtomic<T>(string path, T value)
    {
        string json = JsonSerializer.Serialize(value, JsonOptions);

        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = path + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 清理临时文件失败不影响错误上报
        }
    }

    /// <summary>读取字符串字段；字段缺失或类型不是字符串时按空串处理。</summary>
    private static string ReadString(JsonElement obj, string name)
    {
        if (TryGetProperty(obj, name, out JsonElement element) && element.ValueKind == JsonValueKind.String)
        {
            return element.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    /// <summary>读取布尔字段；字段缺失或类型不是布尔时返回 null。</summary>
    private static bool? ReadBoolOrNull(JsonElement obj, string name)
    {
        if (TryGetProperty(obj, name, out JsonElement element) &&
            (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False))
        {
            return element.GetBoolean();
        }

        return null;
    }

    /// <summary>大小写不敏感地取属性（兼容手工编辑过的 json）。</summary>
    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (JsonProperty property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}

/// <summary>
/// 把文件送入系统回收站（Shell 的 SHFileOperationW + FOF_ALLOWUNDO）。
/// 不抛异常：成功返回 null，失败返回中文错误信息。
/// </summary>
internal static class RecycleBin
{
    private const uint FO_DELETE = 0x0003;

    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    /// <summary>把 path 指向的文件送入回收站。文件不存在视为成功（返回 null）。</summary>
    public static string? SendToRecycleBin(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Strings.Get("err.pathEmpty");
        }

        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                // pFrom 为双 null 结尾的多字符串（本处仅一个路径）
                pFrom = path + "\0\0",
                fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI)
            };

            int result = SHFileOperation(ref op);
            if (result != 0)
            {
                return Strings.Fmt("err.recycleCode", result);
            }

            if (op.fAnyOperationsAborted)
            {
                return Strings.Get("err.recycleAborted");
            }

            return null;
        }
        catch (Exception ex)
        {
            return Strings.Fmt("err.recycleFailed", ex.Message);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;

        public ushort fFlags;

        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;

        public IntPtr hNameMappings;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}