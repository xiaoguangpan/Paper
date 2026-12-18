using System.Globalization;

namespace CalcPaper;

/// <summary>
/// 宿主侧多语言词条（与前端 wwwroot/i18n.js 的机制对应）。
///
/// · 支持四种语言：zh-CN（源语言）/ en / ja / ko；缺词回退中文；再缺回退 key 本身。
/// · 覆盖**用户可见**的宿主文案：窗口标题、托盘菜单、跳转列表、文件对话框、
///   错误弹窗，以及回给页面的错误文案。
/// · 日志（Logger）保持中文（面向开发者），不随语言切换。
/// · 语言来源：settings.json 的 language 字段；缺失时按系统显示语言推断
///   （zh→中文、ja→日语、ko→韩语、其它→英语）；用户在设置面板选择后写盘。
/// · 切换语言后由 Bridge 调用 SetLanguage，并同步刷新窗口标题 / 托盘 / 跳转列表。
/// </summary>
internal static class Strings
{
    public const string ZhCn = "zh-CN";
    public const string En = "en";
    public const string Ja = "ja";
    public const string Ko = "ko";

    /// <summary>支持的语言集合（与前端 I18n.LANGUAGES 一致）。</summary>
    private static readonly string[] Supported = { ZhCn, En, Ja, Ko };

    /// <summary>当前宿主语言（默认中文；启动时由 ResolveStartupLanguage 设定）。</summary>
    public static string Language { get; private set; } = ZhCn;

    /// <summary>语言取值是否受支持。</summary>
    public static bool IsSupported(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        string value = code.Trim();
        foreach (string item in Supported)
        {
            if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>规范化语言取值（非法返回 null）。</summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        string value = code.Trim();
        foreach (string item in Supported)
        {
            if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>设置当前语言（非法取值忽略，返回是否发生变化）。</summary>
    public static bool SetLanguage(string? code)
    {
        string? next = Normalize(code);
        if (next == null || string.Equals(next, Language, StringComparison.Ordinal))
        {
            return false;
        }

        Language = next;
        return true;
    }

    /// <summary>
    /// 启动语言：settings.json 里有合法取值 → 用它；否则按系统显示语言推断
    /// （首次运行跟随系统，之后记住用户选择——未选择时每次都跟随系统）。
    /// </summary>
    public static string ResolveStartupLanguage(string? savedLanguage)
    {
        string? saved = Normalize(savedLanguage);
        return saved ?? DetectSystemLanguage();
    }

    /// <summary>按系统显示语言推断：zh→中文、ja→日语、ko→韩语、其它→英语。</summary>
    public static string DetectSystemLanguage()
    {
        try
        {
            string two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            switch (two.ToLowerInvariant())
            {
                case "zh": return ZhCn;
                case "ja": return Ja;
                case "ko": return Ko;
                default: return En;
            }
        }
        catch
        {
            return En;
        }
    }

    // ======================================================================
    // 取词
    // ======================================================================

    /// <summary>取词（当前语言 → 中文回退 → key 本身）。</summary>
    public static string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        if (Table.TryGetValue(Language, out var table) && table.TryGetValue(key, out string? value))
        {
            return value;
        }

        if (Table.TryGetValue(ZhCn, out var baseTable) && baseTable.TryGetValue(key, out string? baseValue))
        {
            return baseValue;
        }

        return key;
    }

    /// <summary>模板取词：词条中用 {0} / {1} 占位，按参数格式化。</summary>
    public static string Fmt(string key, params object?[] args)
    {
        string template = Get(key);
        try
        {
            return string.Format(template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    // ======================================================================
    // 词条表
    // ======================================================================

    private static readonly Dictionary<string, Dictionary<string, string>> Table = new(StringComparer.Ordinal)
    {
        [ZhCn] = new(StringComparer.Ordinal)
        {
            ["app.name"] = "计算稿纸",
            ["app.versionUnknown"] = "未知",

            /* 托盘 / 跳转列表 */
            ["tray.show"] = "显示主窗口",
            ["tray.exit"] = "完全退出",
            ["jump.desc"] = "完全退出计算稿纸",
            ["jump.noPath"] = "无法确定程序路径，未创建跳转列表任务",
            ["jump.failed"] = "创建跳转列表任务失败：{0}",

            /* 文件对话框 */
            ["dlg.saveTitle"] = "另存稿纸",
            ["dlg.openTitle"] = "加载稿纸",
            ["dlg.paperFilter"] = "计算稿纸 (*.json)|*.json|所有文件 (*.*)|*.*",
            ["dlg.defaultFileName"] = "计算稿纸.json",

            /* 启动期错误弹窗 */
            ["msg.dataDir"] = "当前程序文件夹不可写，请把整个程序文件夹移动到可写位置（如 D 盘）后再运行。\r\n\r\n数据目录：{0}\r\n原因：{1}",
            ["msg.webview2"] = "WebView2 初始化失败：\n{0}\n\n请确认已安装 Microsoft Edge WebView2 运行时。",

            /* 稿纸 / 设置 / 回收站 */
            ["err.pathEmpty"] = "文件路径为空",
            ["err.fileNotFound"] = "文件不存在",
            ["err.readFailed"] = "读取文件失败：{0}",
            ["err.invalidPaper"] = "文件不是有效的稿纸格式",
            ["err.writeFailed"] = "写入文件失败：{0}",
            ["err.writeSettingsFailed"] = "写入设置失败：{0}",
            ["err.recycleFailed"] = "送入回收站失败：{0}",
            ["err.recycleCode"] = "送入回收站失败（Shell 错误码 {0}）",
            ["err.recycleAborted"] = "删除操作被中止",
            ["err.historyNotFound"] = "这条历史记录不存在（可能已被删除）",

            /* 消息桥的通用错误（回给页面、显示在底部状态栏） */
            ["err.parseFailed"] = "消息解析失败",
            ["err.missingCmd"] = "消息缺少 cmd 字段",
            ["err.unknownCmd"] = "未知命令：{0}",
            ["err.cmdFailed"] = "命令处理失败：{0}",
            ["err.badParam"] = "参数缺失或类型错误：{0}",
            ["err.badParamType"] = "参数类型错误：{0}",
            ["err.badValue"] = "参数取值非法：{0}",
            ["err.saveSettingsFailed"] = "保存设置失败",
            ["err.bootFailed"] = "开机自启动设置失败：{0}",
            ["err.openLinkFailed"] = "打开链接失败：{0}",
            ["err.unsupportedLink"] = "不支持的外部链接：{0}",
            ["err.openPathFailed"] = "打开路径失败：{0}",
            ["err.clipboardFailed"] = "写入剪贴板失败：{0}（首次失败：{1}）",
            ["err.noBoundFile"] = "当前是临时稿纸，没有可删除的文件",
            ["err.menuOrderFailed"] = "写入 menuOrder 失败：{0}",
            ["err.badDoubleKey"] = "无法识别的双击键：{0}",

            /* 全局快捷键（错误在设置面板红字显示） */
            ["hotkey.empty"] = "全局快捷键为空",
            ["hotkey.bad"] = "无法识别的全局快捷键：{0}",
            ["hotkey.noModifier"] = "无法识别的全局快捷键：{0}（至少需要一个修饰键）",
            ["hotkey.noMainKey"] = "无法识别的全局快捷键：{0}（缺少主键，如 Alt+C）",
            ["hotkey.unsupportedKey"] = "无法识别的全局快捷键：{0}（不支持的主键 {1}）",
            ["hotkey.registerFailed"] = "全局快捷键 {0} 注册失败（可能已被其它程序占用）",

            /* 开机自启动（错误在设置面板提示） */
            ["boot.readFailed"] = "读取开机自启动状态失败：{0}",
            ["boot.openFailed"] = "无法打开开机自启动注册项，设置未生效（可能权限不足）",
            ["boot.noPath"] = "无法确定程序路径，开机自启动未生效",
            ["boot.badPath"] = "程序路径非法，开机自启动未生效：{0}",
            ["boot.writeFailed"] = "写入开机自启动注册项失败：{0}"
        },

        [En] = new(StringComparer.Ordinal)
        {
            ["app.name"] = "CalcPaper",
            ["app.versionUnknown"] = "Unknown",

            ["tray.show"] = "Show window",
            ["tray.exit"] = "Exit",
            ["jump.desc"] = "Exit CalcPaper",
            ["jump.noPath"] = "Cannot determine the program path; jump list task was not created",
            ["jump.failed"] = "Failed to create the jump list task: {0}",

            ["dlg.saveTitle"] = "Save paper as",
            ["dlg.openTitle"] = "Open paper",
            ["dlg.paperFilter"] = "CalcPaper (*.json)|*.json|All files (*.*)|*.*",
            ["dlg.defaultFileName"] = "CalcPaper.json",

            ["msg.dataDir"] = "The program folder is not writable. Please move the whole program folder to a writable location (e.g. drive D) and run again.\r\n\r\nData folder: {0}\r\nReason: {1}",
            ["msg.webview2"] = "Failed to initialize WebView2:\n{0}\n\nPlease make sure the Microsoft Edge WebView2 Runtime is installed.",

            ["err.pathEmpty"] = "File path is empty",
            ["err.fileNotFound"] = "File not found",
            ["err.readFailed"] = "Failed to read the file: {0}",
            ["err.invalidPaper"] = "The file is not a valid paper file",
            ["err.writeFailed"] = "Failed to write the file: {0}",
            ["err.writeSettingsFailed"] = "Failed to write settings: {0}",
            ["err.recycleFailed"] = "Failed to move to the Recycle Bin: {0}",
            ["err.recycleCode"] = "Failed to move to the Recycle Bin (Shell error {0})",
            ["err.recycleAborted"] = "The delete operation was aborted",
            ["err.historyNotFound"] = "This history entry no longer exists (it may have been deleted)",

            ["err.parseFailed"] = "Failed to parse the message",
            ["err.missingCmd"] = "The message has no cmd field",
            ["err.unknownCmd"] = "Unknown command: {0}",
            ["err.cmdFailed"] = "Command failed: {0}",
            ["err.badParam"] = "Missing or invalid parameter: {0}",
            ["err.badParamType"] = "Invalid parameter type: {0}",
            ["err.badValue"] = "Invalid parameter value: {0}",
            ["err.saveSettingsFailed"] = "Failed to save settings",
            ["err.bootFailed"] = "Failed to change the startup setting: {0}",
            ["err.openLinkFailed"] = "Failed to open the link: {0}",
            ["err.unsupportedLink"] = "Unsupported external link: {0}",
            ["err.openPathFailed"] = "Failed to open the folder: {0}",
            ["err.clipboardFailed"] = "Failed to write to the clipboard: {0} (first attempt: {1})",
            ["err.noBoundFile"] = "This is an untitled paper; there is no file to delete",
            ["err.menuOrderFailed"] = "Failed to write menuOrder: {0}",
            ["err.badDoubleKey"] = "Unrecognized double-tap key: {0}",

            ["hotkey.empty"] = "The global hotkey is empty",
            ["hotkey.bad"] = "Unrecognized global hotkey: {0}",
            ["hotkey.noModifier"] = "Unrecognized global hotkey: {0} (at least one modifier key is required)",
            ["hotkey.noMainKey"] = "Unrecognized global hotkey: {0} (missing main key, e.g. Alt+C)",
            ["hotkey.unsupportedKey"] = "Unrecognized global hotkey: {0} (unsupported main key {1})",
            ["hotkey.registerFailed"] = "Failed to register the global hotkey {0} (it may be used by another program)",

            ["boot.readFailed"] = "Failed to read the startup setting: {0}",
            ["boot.openFailed"] = "Cannot open the startup registry key; the setting was not applied (permission denied?)",
            ["boot.noPath"] = "Cannot determine the program path; the startup setting was not applied",
            ["boot.badPath"] = "Invalid program path; the startup setting was not applied: {0}",
            ["boot.writeFailed"] = "Failed to write the startup registry value: {0}"
        },

        [Ja] = new(StringComparer.Ordinal)
        {
            ["app.name"] = "CalcPaper",
            ["app.versionUnknown"] = "不明",

            ["tray.show"] = "ウィンドウを表示",
            ["tray.exit"] = "完全に終了",
            ["jump.desc"] = "CalcPaper を完全に終了",
            ["jump.noPath"] = "プログラムのパスを特定できないため、ジャンプリストのタスクを作成しませんでした",
            ["jump.failed"] = "ジャンプリストのタスク作成に失敗しました：{0}",

            ["dlg.saveTitle"] = "稿紙を名前を付けて保存",
            ["dlg.openTitle"] = "稿紙を開く",
            ["dlg.paperFilter"] = "CalcPaper (*.json)|*.json|すべてのファイル (*.*)|*.*",
            ["dlg.defaultFileName"] = "CalcPaper.json",

            ["msg.dataDir"] = "プログラムフォルダーに書き込めません。プログラムフォルダー全体を書き込み可能な場所（D ドライブなど）に移動してから再実行してください。\r\n\r\nデータフォルダー：{0}\r\n原因：{1}",
            ["msg.webview2"] = "WebView2 の初期化に失敗しました：\n{0}\n\nMicrosoft Edge WebView2 ランタイムがインストールされているか確認してください。",

            ["err.pathEmpty"] = "ファイルパスが空です",
            ["err.fileNotFound"] = "ファイルが存在しません",
            ["err.readFailed"] = "ファイルの読み込みに失敗しました：{0}",
            ["err.invalidPaper"] = "有効な稿紙ファイルではありません",
            ["err.writeFailed"] = "ファイルの書き込みに失敗しました：{0}",
            ["err.writeSettingsFailed"] = "設定の書き込みに失敗しました：{0}",
            ["err.recycleFailed"] = "ごみ箱への移動に失敗しました：{0}",
            ["err.recycleCode"] = "ごみ箱への移動に失敗しました（Shell エラー {0}）",
            ["err.recycleAborted"] = "削除操作が中止されました",
            ["err.historyNotFound"] = "この履歴は存在しません（削除された可能性があります）",

            ["err.parseFailed"] = "メッセージの解析に失敗しました",
            ["err.missingCmd"] = "メッセージに cmd フィールドがありません",
            ["err.unknownCmd"] = "不明なコマンド：{0}",
            ["err.cmdFailed"] = "コマンドの処理に失敗しました：{0}",
            ["err.badParam"] = "パラメータの欠落または型エラー：{0}",
            ["err.badParamType"] = "パラメータの型エラー：{0}",
            ["err.badValue"] = "パラメータの値が不正です：{0}",
            ["err.saveSettingsFailed"] = "設定の保存に失敗しました",
            ["err.bootFailed"] = "スタートアップ設定に失敗しました：{0}",
            ["err.openLinkFailed"] = "リンクを開けませんでした：{0}",
            ["err.unsupportedLink"] = "対応していない外部リンクです：{0}",
            ["err.openPathFailed"] = "フォルダーを開けませんでした：{0}",
            ["err.clipboardFailed"] = "クリップボードへの書き込みに失敗しました：{0}（初回の失敗：{1}）",
            ["err.noBoundFile"] = "一時稿紙のため、削除できるファイルがありません",
            ["err.menuOrderFailed"] = "menuOrder の書き込みに失敗しました：{0}",
            ["err.badDoubleKey"] = "認識できないダブルキーです：{0}",

            ["hotkey.empty"] = "グローバルホットキーが空です",
            ["hotkey.bad"] = "認識できないグローバルホットキーです：{0}",
            ["hotkey.noModifier"] = "認識できないグローバルホットキーです：{0}（修飾キーが少なくとも 1 つ必要です）",
            ["hotkey.noMainKey"] = "認識できないグローバルホットキーです：{0}（メインキーがありません。例：Alt+C）",
            ["hotkey.unsupportedKey"] = "認識できないグローバルホットキーです：{0}（未対応のメインキー {1}）",
            ["hotkey.registerFailed"] = "グローバルホットキー {0} の登録に失敗しました（他のアプリが使用中の可能性があります）",

            ["boot.readFailed"] = "スタートアップ設定の読み取りに失敗しました：{0}",
            ["boot.openFailed"] = "スタートアップのレジストリキーを開けず、設定が反映されませんでした（権限不足の可能性）",
            ["boot.noPath"] = "プログラムのパスを特定できないため、スタートアップに登録できませんでした",
            ["boot.badPath"] = "プログラムのパスが不正なため、スタートアップに登録できませんでした：{0}",
            ["boot.writeFailed"] = "スタートアップのレジストリ値の書き込みに失敗しました：{0}"
        },

        [Ko] = new(StringComparer.Ordinal)
        {
            ["app.name"] = "CalcPaper",
            ["app.versionUnknown"] = "알 수 없음",

            ["tray.show"] = "창 표시",
            ["tray.exit"] = "완전히 종료",
            ["jump.desc"] = "CalcPaper 완전히 종료",
            ["jump.noPath"] = "프로그램 경로를 확인할 수 없어 점프 목록 작업을 만들지 않았습니다",
            ["jump.failed"] = "점프 목록 작업 만들기 실패: {0}",

            ["dlg.saveTitle"] = "노트 다른 이름으로 저장",
            ["dlg.openTitle"] = "노트 열기",
            ["dlg.paperFilter"] = "CalcPaper (*.json)|*.json|모든 파일 (*.*)|*.*",
            ["dlg.defaultFileName"] = "CalcPaper.json",

            ["msg.dataDir"] = "프로그램 폴더에 쓸 수 없습니다. 프로그램 폴더 전체를 쓸 수 있는 위치(예: D 드라이브)로 옮긴 뒤 다시 실행해 주세요.\r\n\r\n데이터 폴더: {0}\r\n원인: {1}",
            ["msg.webview2"] = "WebView2 초기화에 실패했습니다:\n{0}\n\nMicrosoft Edge WebView2 런타임이 설치되어 있는지 확인해 주세요.",

            ["err.pathEmpty"] = "파일 경로가 비어 있습니다",
            ["err.fileNotFound"] = "파일이 없습니다",
            ["err.readFailed"] = "파일 읽기 실패: {0}",
            ["err.invalidPaper"] = "올바른 노트 파일이 아닙니다",
            ["err.writeFailed"] = "파일 쓰기 실패: {0}",
            ["err.writeSettingsFailed"] = "설정 쓰기 실패: {0}",
            ["err.recycleFailed"] = "휴지통으로 이동 실패: {0}",
            ["err.recycleCode"] = "휴지통으로 이동 실패(Shell 오류 {0})",
            ["err.recycleAborted"] = "삭제 작업이 중단되었습니다",
            ["err.historyNotFound"] = "이 기록은 존재하지 않습니다(삭제되었을 수 있습니다)",

            ["err.parseFailed"] = "메시지 분석 실패",
            ["err.missingCmd"] = "메시지에 cmd 필드가 없습니다",
            ["err.unknownCmd"] = "알 수 없는 명령: {0}",
            ["err.cmdFailed"] = "명령 처리 실패: {0}",
            ["err.badParam"] = "매개변수 누락 또는 형식 오류: {0}",
            ["err.badParamType"] = "매개변수 형식 오류: {0}",
            ["err.badValue"] = "매개변수 값이 올바르지 않습니다: {0}",
            ["err.saveSettingsFailed"] = "설정 저장 실패",
            ["err.bootFailed"] = "시작 시 자동 실행 설정 실패: {0}",
            ["err.openLinkFailed"] = "링크 열기 실패: {0}",
            ["err.unsupportedLink"] = "지원하지 않는 외부 링크입니다: {0}",
            ["err.openPathFailed"] = "폴더 열기 실패: {0}",
            ["err.clipboardFailed"] = "클립보드 쓰기 실패: {0}(첫 시도 실패: {1})",
            ["err.noBoundFile"] = "임시 노트이므로 삭제할 파일이 없습니다",
            ["err.menuOrderFailed"] = "menuOrder 쓰기 실패: {0}",
            ["err.badDoubleKey"] = "인식할 수 없는 더블 키입니다: {0}",

            ["hotkey.empty"] = "전역 단축키가 비어 있습니다",
            ["hotkey.bad"] = "인식할 수 없는 전역 단축키: {0}",
            ["hotkey.noModifier"] = "인식할 수 없는 전역 단축키: {0}(보조 키가 최소 하나 필요합니다)",
            ["hotkey.noMainKey"] = "인식할 수 없는 전역 단축키: {0}(기본 키 없음, 예: Alt+C)",
            ["hotkey.unsupportedKey"] = "인식할 수 없는 전역 단축키: {0}(지원하지 않는 기본 키 {1})",
            ["hotkey.registerFailed"] = "전역 단축키 {0} 등록 실패(다른 프로그램이 사용 중일 수 있습니다)",

            ["boot.readFailed"] = "시작 시 자동 실행 상태 읽기 실패: {0}",
            ["boot.openFailed"] = "시작 시 자동 실행 레지스트리 키를 열 수 없어 설정이 적용되지 않았습니다(권한 부족 가능)",
            ["boot.noPath"] = "프로그램 경로를 확인할 수 없어 시작 시 자동 실행이 적용되지 않았습니다",
            ["boot.badPath"] = "프로그램 경로가 올바르지 않아 시작 시 자동 실행이 적용되지 않았습니다: {0}",
            ["boot.writeFailed"] = "시작 시 자동 실행 레지스트리 값 쓰기 실패: {0}"
        }
    };
}