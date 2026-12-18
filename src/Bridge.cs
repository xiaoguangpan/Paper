using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Web.WebView2.Core;

namespace CalcPaper;

/// <summary>
/// JS ↔ C# 消息桥（宿主侧）。
///
/// 收到页面消息（CoreWebView2.WebMessageReceived 的 JSON 原文）后解析并分发；
/// 需要回发或推送给页面时调用 MainForm.PostToJs（即 CoreWebView2.PostWebMessageAsJson）。
///
/// ── 消息协议（后续任务依赖，务必保持稳定）──────────────────────────────
/// JS → C#：
///   { "cmd": "window", "action": "drag|minimize|close|resize|pin", "edge": "l|r|t|b|tl|tr|bl|br", "value": true|false }
///       （close = 隐藏到托盘，不退出；pin 用 value 置顶/取消置顶）
///   { "cmd": "ready" }
///   { "cmd": "ping" }
///   { "cmd": "flushed" }                                  （页面已完成退出前落盘）
///   { "cmd": "exitApp" }                                  （完全退出：先落盘）
///   { "cmd": "saveAs",    "paper": { "rows": [ { "expr": "...", "note": "..." } ] } }
///   { "cmd": "open" }
///   { "cmd": "autosave",  "paper": { "rows": [ ... ] } }
///   { "cmd": "getPaper" }
///   { "cmd": "deletePaper" }                              （把绑定文件送入回收站并解绑）
///   { "cmd": "unbindFile" }                               （仅解绑，不删除文件）
///   { "cmd": "revealFile" }                               （用资源管理器打开绑定文件所在路径并定位该文件）
///   { "cmd": "getAppInfo" }                               （读取应用信息：当前返回版本号，供「关于」卡片显示）
///   { "cmd": "openExternal", "target": "repo|releases|issues" }
///                                                        （用系统默认浏览器打开白名单外链，供「关于」卡片使用）
///   { "cmd": "getSettings" }
///   { "cmd": "setSettings", "angleMode": "deg|rad", "useGrouping": true|false, "startOnBoot": true|false,
///                           "globalHotkey": "Alt+C" | "双击 Alt" | "",
///                           "menuOrder": ["^", "x2", ...],
///                           "language": "zh-CN|en|ja|ko" }
///       （globalHotkey 为唯一取值，空串表示「未设置」；
///         menuOrder 为运算菜单的稳定 id 数组，缺省表示不改动）
///   { "cmd": "confirm",   "text": "..." }
///   { "cmd": "copyToClipboard", "text": "..." }
/// C# → JS：
///   { "type": "pong" }
///   { "type": "error",   "message": "..." }
///   { "type": "paper",     "rows": [...], "path": "..."|null, "fromAuto": bool, "isNew": bool }
///   { "type": "settings",  "angleMode": "deg|rad", "useGrouping": bool, "startOnBoot": bool,
///                          "globalHotkey": "...", "hotkeyError"?: "...",
///                          "menuOrder": ["^", ...] | null, "language": "zh-CN|en|ja|ko" }
///   { "type": "saved",     "ok": bool, "path"?: "...", "canceled"?: true, "error"?: "..." }
///   { "type": "opened",    "ok": bool, "path"?: "...", "paper"?: { rows: [...] },
///                          "canceled"?: true, "error"?: "..." }
///   { "type": "autosaved", "ok": bool, "path"?: "...", "auto"?: bool, "at"?: "HH:mm", "error"?: "..." }
///   { "type": "confirm",   "ok": bool }
///   { "type": "copied",    "ok": bool, "text"?: "...", "error"?: "..." }
///   { "type": "deleted",   "ok": bool, "path"?: "...", "error"?: "..." }
///   { "type": "unbound",   "ok": bool }
///   { "type": "windowState", "state": "hidden" | "minimized" | "restored" }
///   { "type": "pinned",     "value": true|false }          （窗口置顶状态；按钮视觉据此更新）
///   { "type": "flush" }                                   （请在落盘完成后回 {cmd:'flushed'}）
///   { "type": "appInfo",   "version": "1.5.0" }            （应用版本号，供「关于」卡片显示）
/// ──────────────────────────────────────────────────────────────
/// </summary>
internal sealed class Bridge
{
    /// <summary>回发消息用的 JSON 选项：camelCase + 中文不转义。</summary>
    private static readonly JsonSerializerOptions MessageJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly MainForm _form;

    public Bridge(MainForm form)
    {
        _form = form;
    }

    /// <summary>WebMessageReceived 的事件处理入口。</summary>
    public void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string json;
        try
        {
            json = e.WebMessageAsJson;
        }
        catch (Exception ex)
        {
            Logger.Error("读取页面消息失败: " + ex.Message);
            return;
        }

        Handle(json);
    }

    /// <summary>解析并分发一条来自页面的消息。任何异常都在此兜底，绝不向外抛出。</summary>
    public void Handle(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (Exception ex)
        {
            // 解析失败兜底：记日志 + 回 error，宿主继续运行
            Logger.Error($"消息解析失败: {ex.Message} | 原文: {Truncate(json)}");
            SendError(Strings.Get("err.parseFailed"));
            return;
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("cmd", out JsonElement cmdElement) ||
                cmdElement.ValueKind != JsonValueKind.String)
            {
                Logger.Error($"消息缺少 cmd 字段 | 原文: {Truncate(json)}");
                SendError(Strings.Get("err.missingCmd"));
                return;
            }

            string cmd = cmdElement.GetString() ?? string.Empty;

            // 业务处理统一兜底：单条命令异常只记日志 + 回 error，不影响宿主
            try
            {
                switch (cmd)
                {
                    case "window":
                        HandleWindow(root);
                        break;

                    case "ready":
                        _form.OnPageReady();
                        break;

                    case "ping":
                        SendJson("{\"type\":\"pong\"}");
                        break;

                    case "flushed":
                        Logger.Info("收到页面 flushed（退出前落盘完成）");
                        _form.OnFlushed();
                        break;

                    case "exitApp":
                        _form.ExitApplication();
                        break;

                    case "copyToClipboard":
                        HandleCopyToClipboard(root);
                        break;

                    case "copyImage":
                        HandleCopyImage(root);
                        break;

                    case "saveAs":
                        HandleSaveAs(root);
                        break;

                    case "open":
                        HandleOpen(root);
                        break;

                    case "autosave":
                        HandleAutosave(root);
                        break;

                    case "getPaper":
                        HandleGetPaper(root);
                        break;

                    case "deletePaper":
                        HandleDeletePaper(root);
                        break;

                    case "unbindFile":
                        HandleUnbindFile(root);
                        break;

                    case "revealFile":
                        HandleRevealFile(root);
                        break;

                    case "getAppInfo":
                        HandleGetAppInfo(root);
                        break;

                    case "openExternal":
                        HandleOpenExternal(root);
                        break;

                    case "getSettings":
                        HandleGetSettings(root);
                        break;

                    case "setSettings":
                        HandleSetSettings(root);
                        break;

                    // ── 计算历史（右侧按日期分组的快照列表）──────────────────
                    case "historyList":
                        HandleHistoryList(root);
                        break;

                    case "historySave":
                        HandleHistorySave(root);
                        break;

                    case "historyOpen":
                        HandleHistoryOpen(root);
                        break;

                    case "historyDelete":
                        HandleHistoryDelete(root);
                        break;

                    // ── 记事本、全局检索、导出 ─────────────────────────────
                    case "noteList":
                        HandleNoteList(root);
                        break;

                    case "noteSave":
                        HandleNoteSave(root);
                        break;

                    case "noteOpen":
                        HandleNoteOpen(root);
                        break;

                    case "noteDelete":
                        HandleNoteDelete(root);
                        break;

                    case "search":
                        HandleSearch(root);
                        break;

                    case "exportFile":
                        HandleExportFile(root);
                        break;

                    case "confirm":
                        HandleConfirm(root);
                        break;

                    default:
                        Logger.Error($"未知命令: {cmd}");
                        SendError(Strings.Fmt("err.unknownCmd", cmd));
                        break;
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"处理命令 [{cmd}] 失败: {ex}");
                SendError(Strings.Fmt("err.cmdFailed", ex.Message));
            }
        }
    }

    private void HandleWindow(JsonElement root)
    {
        string action = GetString(root, "action");
        switch (action)
        {
            case "drag":
                _form.BeginDrag();
                break;
            case "minimize":
                _form.MinimizeWindow();
                break;
            case "close":
                // 关闭语义 = 隐藏到托盘（任务栏不留图标，程序继续运行；真正退出走 exitApp / 托盘 / 跳转列表）
                Logger.Info("页面请求关闭，改为隐藏到托盘");
                _form.HideWindow();
                break;
            case "resize":
                _form.BeginResize(GetString(root, "edge"));
                break;
            case "pin":
                // 窗口置顶：value=true 置顶、false 取消；宿主处理 TopMost 后回发 {type:'pinned'}
                HandlePin(root);
                break;
            default:
                Logger.Error($"未知的 window action: {action}");
                SendError(Strings.Fmt("err.badValue", "window action: " + action));
                break;
        }
    }

    /// <summary>
    /// 窗口置顶命令：value=true 置顶、false 取消置顶。
    /// 参数缺失或类型非法时按 false 处理并记日志（防御性，前端永远发布尔值）。
    /// </summary>
    private void HandlePin(JsonElement root)
    {
        bool value = root.TryGetProperty("value", out JsonElement el)
            && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
            ? el.GetBoolean()
            : false;

        _form.SetWindowPinned(value);
    }

    // ======================================================================
    // 持久化命令（Task 5）
    // ======================================================================

    /// <summary>另存稿纸：系统保存对话框 → 写入页面传来的 paper → 记为绑定文件。</summary>
    private void HandleSaveAs(JsonElement root)
    {
        List<PaperRow>? rows = ReadPaperRows(root);
        if (rows == null)
        {
            return;   // 参数错误已在 ReadPaperRows 内回包
        }

        string path;
        using (var dialog = new SaveFileDialog())
        {
            dialog.Title = Strings.Get("dlg.saveTitle");
            dialog.Filter = Strings.Get("dlg.paperFilter");
            dialog.DefaultExt = "json";
            dialog.AddExtension = true;
            dialog.FileName = Strings.Get("dlg.defaultFileName");
            dialog.OverwritePrompt = true;

            if (dialog.ShowDialog(_form) != DialogResult.OK)
            {
                Logger.Info("另存稿纸已取消");
                Send(new { type = "saved", ok = false, canceled = true });
                return;
            }

            path = dialog.FileName;
        }

        string? error = PaperIo.SavePaper(path, rows);
        if (error != null)
        {
            Logger.Error($"另存稿纸失败: {path} | {error}");
            Send(new { type = "saved", ok = false, error });
            return;
        }

        Logger.Info($"另存稿纸完成: {path}（{rows.Count} 行）");
        BindLastFile(path);
        Send(new { type = "saved", ok = true, path });
    }

    /// <summary>加载稿纸：系统打开对话框 → 校验并回填。非法文件不改动当前稿纸。</summary>
    private void HandleOpen(JsonElement root)
    {
        string path;
        using (var dialog = new OpenFileDialog())
        {
            dialog.Title = Strings.Get("dlg.openTitle");
            dialog.Filter = Strings.Get("dlg.paperFilter");
            dialog.DefaultExt = "json";
            dialog.CheckFileExists = true;

            if (dialog.ShowDialog(_form) != DialogResult.OK)
            {
                Logger.Info("加载稿纸已取消");
                Send(new { type = "opened", ok = false, canceled = true });
                return;
            }

            path = dialog.FileName;
        }

        var (rows, error, warning) = PaperIo.LoadPaper(path);
        if (rows == null)
        {
            Logger.Error($"加载稿纸失败: {path} | {error}");
            Send(new { type = "opened", ok = false, error = error ?? PaperIo.InvalidPaperMessage });
            return;
        }

        if (!string.IsNullOrEmpty(warning))
        {
            Logger.Info($"加载稿纸提示: {warning}");
        }

        Logger.Info($"加载稿纸: {path}（{rows.Count} 行）");
        BindLastFile(path);
        Send(new { type = "opened", ok = true, path, paper = new { rows } });
    }

    /// <summary>自动保存：优先写绑定文件，否则写数据库的 autosave 槽位。</summary>
    private void HandleAutosave(JsonElement root)
    {
        List<PaperRow>? rows = ReadPaperRows(root);
        if (rows == null)
        {
            return;
        }

        AppSettings settings = PaperIo.LoadSettings();
        string? bound = settings.LastFilePath;
        bool useBound = !string.IsNullOrWhiteSpace(bound) && File.Exists(bound);

        bool isAuto = !useBound;
        string? error;
        string target;

        if (useBound)
        {
            target = bound!;
            error = PaperIo.SavePaper(target, rows);
        }
        else
        {
            target = "数据库";
            error = PaperIo.SaveAutosave(rows);
        }

        if (error != null)
        {
            Logger.Error($"自动保存失败: {target} | {error}");
            Send(new { type = "autosaved", ok = false, error });
            return;
        }

        Logger.Info($"自动保存完成: {(useBound ? target : "数据库")}（{rows.Count} 行）");
        Send(new
        {
            type = "autosaved",
            ok = true,
            path = useBound ? target : (string?)null,
            auto = isAuto,
            at = DateTime.Now.ToString("HH:mm")
        });
    }

    /// <summary>
    /// 启动：每次都是全新的空白稿纸；之前的内容都在「稿纸列表」（历史）里，点选即可恢复。
    /// </summary>
    private void HandleGetPaper(JsonElement root)
    {
        Logger.Info("启动：新建空白稿纸");
        var newRows = new List<PaperRow> { new() };
        Send(new { type = "paper", rows = newRows, path = (string?)null, fromAuto = false, isNew = true });
    }

    // ======================================================================
    // 计算历史（右侧按日期分组的历史面板）
    //
    // 语义：一条历史 = 一次「编辑会话」的快照。同一会话内反复修改只更新时间，
    // 不新增条目；空白稿纸不入历史。数据存 data\history.json。
    //
    // JS → C#：
    //   { "cmd": "historyList" }
    //   { "cmd": "historySave", "id": "h..."|null, "paper": { "rows": [...] } }
    //   { "cmd": "historyOpen", "id": "h..." }
    //   { "cmd": "historyDelete", "id": "h..." }（只支持单条删除，无全量清空）
    // C# → JS：
    //   { "type": "historyList", "items": [{ id, date, time, at, preview, rowCount }] }
    //   { "type": "historySaved", "ok", "id"?, "isNew"?, "skipped"?, "date"?, "time"?, "at"?,
    //                             "preview"?, "rowCount"?, "error"? }
    //   { "type": "historyOpened", "ok", "id", "rows"?, "error"? }
    //   { "type": "historyDeleted", "ok", "id", "error"? }
    //
    // date / time / at 由宿主格式化好再下发，页面只做字符串切分，避免时区解析差异。
    // ======================================================================

    private void HandleHistoryList(JsonElement root)
    {
        HistoryDocument document = HistoryStore.Load();
        var items = new List<object>(document.Items.Count);
        foreach (HistoryItem item in document.Items)
        {
            items.Add(new
            {
                id = item.Id,
                date = item.At.ToString("yyyy-MM-dd"),
                time = item.At.ToString("HH:mm"),
                at = item.At.ToString("yyyy-MM-ddTHH:mm:ss"),
                preview = item.Preview,
                name = item.Name ?? string.Empty,
                locked = item.Locked,
                rowCount = item.Rows != null ? item.Rows.Count : 0
            });
        }

        Send(new { type = "historyList", items });
    }

    private void HandleHistorySave(JsonElement root)
    {
        List<PaperRow>? rows = ReadPaperRows(root);
        if (rows == null)
        {
            return;
        }

        string id = GetString(root, "id");

        // 可选：name / locked（改名、锁定与快照一起写入；缺省表示不改动）
        string? name = null;
        if (root.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String)
        {
            name = nameEl.GetString() ?? string.Empty;
        }

        bool? locked = null;
        if (root.TryGetProperty("locked", out JsonElement lockEl) &&
            (lockEl.ValueKind == JsonValueKind.True || lockEl.ValueKind == JsonValueKind.False))
        {
            locked = lockEl.GetBoolean();
        }

        (HistoryItem? item, bool isNew, bool skipped, string? error) =
            HistoryStore.Upsert(string.IsNullOrWhiteSpace(id) ? null : id, rows, name, locked);

        if (skipped)
        {
            // 空白稿纸：静默跳过（不是错误，页面据此不刷新列表）
            Send(new { type = "historySaved", ok = true, skipped = true });
            return;
        }

        if (error != null || item == null)
        {
            Logger.Error("写入历史记录失败: " + error);
            Send(new { type = "historySaved", ok = false, error });
            return;
        }

        Logger.Info($"{(isNew ? "新增" : "更新")}稿纸: {item.Id}（{item.Rows.Count} 行）");
        Send(new
        {
            type = "historySaved",
            ok = true,
            id = item.Id,
            isNew,
            date = item.At.ToString("yyyy-MM-dd"),
            time = item.At.ToString("HH:mm"),
            at = item.At.ToString("yyyy-MM-ddTHH:mm:ss"),
            preview = item.Preview,
            name = item.Name,
            locked = item.Locked,
            rowCount = item.Rows.Count
        });
    }

    private void HandleHistoryOpen(JsonElement root)
    {
        string id = GetString(root, "id");
        HistoryItem? item = HistoryStore.Get(id);
        if (item == null)
        {
            Logger.Error($"稿纸不存在: {id}");
            Send(new { type = "historyOpened", ok = false, id, error = Strings.Get("err.historyNotFound") });
            return;
        }

        Logger.Info($"打开稿纸: {id}（{item.Rows.Count} 行）");
        Send(new
        {
            type = "historyOpened",
            ok = true,
            id = item.Id,
            rows = item.Rows,
            name = item.Name,
            locked = item.Locked
        });
    }

    private void HandleHistoryDelete(JsonElement root)
    {
        string id = GetString(root, "id");
        (bool ok, string? error) = HistoryStore.Delete(id);
        if (error != null)
        {
            Logger.Error($"删除历史记录失败: {id} | {error}");
            Send(new { type = "historyDeleted", ok = false, id, error });
            return;
        }

        Logger.Info($"删除历史记录: {id}（命中: {ok}）");
        Send(new { type = "historyDeleted", ok = true, id });
    }

    // ======================================================================
    // 记事本 / 全局检索 / 导出
    // JS → C#：
    //   { "cmd":"noteList" }
    //   { "cmd":"noteSave", "id"?, "name", "html", "locked" }
    //   { "cmd":"noteOpen", "id" } / noteDelete（无全量清空命令）
    //   { "cmd":"search", "query", "limit"? }
    //   { "cmd":"exportFile", "format":"md|html|png|txt", "suggestedName", "content" }
    // C# → JS：noteList / noteSaved / noteOpened / noteDeleted /
    //          searchResult / exported / error
    // ======================================================================

    private void HandleNoteList(JsonElement root)
    {
        Logger.Info("页面请求记事本列表");
        var items = new List<object>();
        foreach (NoteItem item in NoteStore.Load())
        {
            items.Add(new
            {
                id = item.Id,
                date = item.At.ToString("yyyy-MM-dd"),
                time = item.At.ToString("HH:mm"),
                at = item.At.ToString("yyyy-MM-ddTHH:mm:ss"),
                preview = item.Preview,
                name = item.Name,
                locked = item.Locked
            });
        }

        Send(new { type = "noteList", items });
    }

    private void HandleNoteSave(JsonElement root)
    {
        string id = GetString(root, "id");
        string name = GetString(root, "name");
        string html = GetString(root, "html");
        bool locked = false;
        if (root.TryGetProperty("locked", out JsonElement lockEl) &&
            (lockEl.ValueKind == JsonValueKind.True || lockEl.ValueKind == JsonValueKind.False))
        {
            locked = lockEl.GetBoolean();
        }

        NoteItem? item = NoteStore.Upsert(
            string.IsNullOrWhiteSpace(id) ? null : id, name, html, locked);
        if (item == null)
        {
            Send(new { type = "noteSaved", ok = false, error = Strings.Get("err.writeFailed") });
            return;
        }

        Send(new
        {
            type = "noteSaved",
            ok = true,
            id = item.Id,
            name = item.Name,
            locked = item.Locked,
            date = item.At.ToString("yyyy-MM-dd"),
            time = item.At.ToString("HH:mm"),
            at = item.At.ToString("yyyy-MM-ddTHH:mm:ss"),
            preview = item.Preview
        });
    }

    private void HandleNoteOpen(JsonElement root)
    {
        string id = GetString(root, "id");
        NoteItem? item = NoteStore.Get(id);
        if (item == null)
        {
            Send(new { type = "noteOpened", ok = false, id, error = Strings.Get("err.historyNotFound") });
            return;
        }

        Send(new
        {
            type = "noteOpened",
            ok = true,
            id = item.Id,
            html = item.ContentHtml,
            name = item.Name,
            locked = item.Locked
        });
    }

    private void HandleNoteDelete(JsonElement root)
    {
        string id = GetString(root, "id");
        bool ok = NoteStore.Delete(id);
        Send(new { type = "noteDeleted", ok, id });
    }

    private void HandleSearch(JsonElement root)
    {
        string query = GetString(root, "query");
        int limit = 200;
        if (root.TryGetProperty("limit", out JsonElement limitEl) &&
            limitEl.ValueKind == JsonValueKind.Number &&
            limitEl.TryGetInt32(out int requested))
        {
            limit = Math.Max(1, Math.Min(requested, SearchStore.MaxResults));
        }

        if (!SearchStore.IsValid(query))
        {
            Send(new { type = "searchResult", ok = false, query, error = Strings.Fmt("err.badValue", "query") });
            return;
        }

        List<SearchHit> hits = SearchStore.Search(query, limit);
        Send(new { type = "searchResult", ok = true, query, hits });
    }

    private void HandleExportFile(JsonElement root)
    {
        string format = GetString(root, "format").Trim().ToLowerInvariant();
        string suggestedName = GetString(root, "suggestedName");
        string content = GetString(root, "content");

        string? error = ExportFileService.Save(format, suggestedName, content, out string? path);
        Send(new
        {
            type = "exported",
            ok = error == null,
            format,
            path = path ?? string.Empty,
            error = error ?? string.Empty
        });
    }

    /// <summary>
    /// 读取应用级设置：angleMode / useGrouping / globalHotkey（空串表示未设置）/ menuOrder
    /// 取自 settings.json；startOnBoot 以注册表实际状态为准（不在 settings.json 中保存）。
    /// hotkeyError 非 null 时表示全局快捷键当前注册失败（设置面板据此提示）。
    /// menuOrder 为 null 表示配置中无该字段（界面按默认顺序渲染）。
    /// </summary>
    private void HandleGetSettings(JsonElement root)
    {
        AppSettings settings = PaperIo.LoadSettings();

        bool startOnBoot = AutoStart.IsEnabled(out string? bootError);
        if (bootError != null)
        {
            Logger.Error("读取开机自启动状态失败: " + bootError);
        }

        Send(new
        {
            type = "settings",
            angleMode = settings.AngleMode,
            useGrouping = settings.UseGrouping,
            fontFamily = settings.FontFamily,
            fontSize = settings.FontSize,
            decimals = settings.Decimals,
            roundMode = settings.RoundMode,
            startOnBoot,
            globalHotkey = settings.GlobalHotkey,
            hotkeyError = _form.HotkeyError,
            menuOrder = ReadMenuOrder(),
            language = Strings.Language
        });
    }

    /// <summary>
    /// 合并写入应用级设置，并回包最终值。
    /// · angleMode / useGrouping / globalHotkey（唯一取值，空串=未设置）/ menuOrder
    ///   （运算菜单顺序，稳定 id 数组）存 settings.json；
    /// · startOnBoot 写 / 删 HKCU 注册项（**不**存 settings.json，避免与实际不一致），
    ///   回包一律以注册表实际状态为准；失败时额外回 error，不静默。
    /// </summary>
    private void HandleSetSettings(JsonElement root)
    {
        AppSettings settings = PaperIo.LoadSettings();

        // 本次是否改动了会影响热键注册的项（用于决定是否重新注册）
        bool inputChanged = false;

        // 本次是否改动了界面语言（用于决定是否刷新窗口标题/托盘/跳转列表）
        bool languageChanged = false;

        if (root.TryGetProperty("angleMode", out JsonElement angleElement))
        {
            if (angleElement.ValueKind != JsonValueKind.String)
            {
                Logger.Error("setSettings 参数类型错误: angleMode");
                SendError(Strings.Fmt("err.badParamType", "angleMode"));
                return;
            }

            string angle = angleElement.GetString() ?? string.Empty;
            if (angle != "deg" && angle != "rad")
            {
                Logger.Error($"setSettings 参数取值非法: angleMode={angle}");
                SendError(Strings.Fmt("err.badValue", "angleMode"));
                return;
            }

            settings.AngleMode = angle;
        }

        if (root.TryGetProperty("useGrouping", out JsonElement groupingElement))
        {
            if (groupingElement.ValueKind != JsonValueKind.True &&
                groupingElement.ValueKind != JsonValueKind.False)
            {
                Logger.Error("setSettings 参数类型错误: useGrouping");
                SendError(Strings.Fmt("err.badParamType", "useGrouping"));
                return;
            }

            settings.UseGrouping = groupingElement.GetBoolean();
        }

        // 数字字体（白名单内的系统字体名；空串 = 默认字体栈）
        if (root.TryGetProperty("fontFamily", out JsonElement fontElement))
        {
            if (fontElement.ValueKind != JsonValueKind.String)
            {
                Logger.Error("setSettings 参数类型错误: fontFamily");
                SendError(Strings.Fmt("err.badParamType", "fontFamily"));
                return;
            }

            settings.FontFamily = fontElement.GetString() ?? string.Empty;
        }

        // 字号档位（sm / md / lg / xl）
        if (root.TryGetProperty("fontSize", out JsonElement fontSizeElement))
        {
            if (fontSizeElement.ValueKind != JsonValueKind.String)
            {
                Logger.Error("setSettings 参数类型错误: fontSize");
                SendError(Strings.Fmt("err.badParamType", "fontSize"));
                return;
            }

            string sizeRaw = (fontSizeElement.GetString() ?? string.Empty).Trim().ToLowerInvariant();
            if (sizeRaw != "sm" && sizeRaw != "md" && sizeRaw != "lg" && sizeRaw != "xl")
            {
                Logger.Error($"setSettings 参数取值非法: fontSize={sizeRaw}");
                SendError(Strings.Fmt("err.badValue", "fontSize"));
                return;
            }

            settings.FontSize = sizeRaw;
        }

        // 小数位数（-1 = 不处理；0~6 = 固定位数）
        if (root.TryGetProperty("decimals", out JsonElement decimalsElement))
        {
            if (decimalsElement.ValueKind != JsonValueKind.Number ||
                !decimalsElement.TryGetInt32(out int decimalsValue) ||
                decimalsValue < -1 || decimalsValue > 6)
            {
                Logger.Error($"setSettings 参数取值非法: decimals={decimalsElement}");
                SendError(Strings.Fmt("err.badValue", "decimals"));
                return;
            }

            settings.Decimals = decimalsValue;
        }

        // 舍入方式（round / ceil / floor）
        if (root.TryGetProperty("roundMode", out JsonElement roundElement))
        {
            if (roundElement.ValueKind != JsonValueKind.String)
            {
                Logger.Error("setSettings 参数类型错误: roundMode");
                SendError(Strings.Fmt("err.badParamType", "roundMode"));
                return;
            }

            string roundRaw = (roundElement.GetString() ?? string.Empty).Trim().ToLowerInvariant();
            if (roundRaw != "round" && roundRaw != "ceil" && roundRaw != "floor")
            {
                Logger.Error($"setSettings 参数取值非法: roundMode={roundRaw}");
                SendError(Strings.Fmt("err.badValue", "roundMode"));
                return;
            }

            settings.RoundMode = roundRaw;
        }

        // 全局快捷键：唯一取值（组合键 / "双击 XXX" / 空串=未设置）。
        // 解析失败不在此处拒绝，交由注册阶段以 hotkeyError 告知页面。
        if (root.TryGetProperty("globalHotkey", out JsonElement hotkeyElement))
        {
            if (hotkeyElement.ValueKind != JsonValueKind.String)
            {
                Logger.Error("setSettings 参数类型错误: globalHotkey");
                SendError(Strings.Fmt("err.badParamType", "globalHotkey"));
                return;
            }

            settings.GlobalHotkey = hotkeyElement.GetString() ?? string.Empty;
            inputChanged = true;
        }

        // 开机自启动：此处只校验类型，稍后单独落到注册表
        bool? bootRequest = null;
        if (root.TryGetProperty("startOnBoot", out JsonElement bootElement))
        {
            if (bootElement.ValueKind != JsonValueKind.True &&
                bootElement.ValueKind != JsonValueKind.False)
            {
                Logger.Error("setSettings 参数类型错误: startOnBoot");
                SendError(Strings.Fmt("err.badParamType", "startOnBoot"));
                return;
            }

            bootRequest = bootElement.GetBoolean();
        }

        // 运算菜单顺序：类型不对（非数组 / 含非字符串项）直接拒绝；缺省表示不改动
        List<string>? menuOrder = null;
        if (root.TryGetProperty(MenuOrderProperty, out JsonElement menuElement))
        {
            menuOrder = ParseMenuOrder(menuElement, out string? menuError);
            if (menuOrder == null)
            {
                Logger.Error("setSettings " + menuError);
                SendError(menuError ?? Strings.Fmt("err.badParamType", "menuOrder"));
                return;
            }
        }

        // 界面语言：类型不对 / 取值非法直接拒绝；缺省表示不改动
        if (root.TryGetProperty("language", out JsonElement langElement))
        {
            if (langElement.ValueKind != JsonValueKind.String)
            {
                Logger.Error("setSettings 参数类型错误: language");
                SendError(Strings.Fmt("err.badParamType", "language"));
                return;
            }

            string langRaw = langElement.GetString() ?? string.Empty;
            string? lang = Strings.Normalize(langRaw);
            if (lang == null)
            {
                Logger.Error($"setSettings 参数取值非法: language={langRaw}");
                SendError(Strings.Fmt("err.badValue", "language"));
                return;
            }

            settings.Language = lang;
            languageChanged = true;
        }

        // 本次生效的顺序：请求里带则用请求值，否则沿用文件中已有的（避免被覆盖丢失）
        List<string>? effectiveOrder = menuOrder ?? ReadMenuOrder();

        /* 语言在落盘前先应用，使本次回包里的 language 与宿主实际状态一致
           （窗口标题 / 托盘 / 跳转列表的刷新放在落盘成功之后） */
        if (languageChanged)
        {
            Strings.SetLanguage(settings.Language);
        }

        string? error = SaveSettingsWithMenuOrder(settings, effectiveOrder);
        if (error != null)
        {
            Logger.Error("保存设置失败: " + error);
            SendError(Strings.Get("err.saveSettingsFailed"));
            return;
        }

        // 界面语言：先落盘（settings.Language 已在上方写入），再应用——
        // 刷新窗口标题 / 托盘菜单文案 / 跳转列表任务项（均由宿主自己绘制或提供文本）
        if (languageChanged)
        {
            _form.ApplyLanguage();
            _form.RefreshTrayText();

            string? jumpError = ShellIntegration.SetupJumpList();
            if (jumpError != null)
            {
                Logger.Error("跳转列表（语言切换后重建）: " + jumpError);
            }

            Logger.Info($"界面语言已切换: {Strings.Language}");
        }

        // 全局快捷键 / 双击键：先注销再按新设置注册
        if (inputChanged)
        {
            _form.ApplyInputSettings(settings);
        }

        // 开机自启动：写 / 删注册项；失败原因记日志并回 error
        string? bootError = null;
        if (bootRequest.HasValue)
        {
            bootError = AutoStart.SetEnabled(bootRequest.Value);
        }

        // 无论本次是否修改 startOnBoot，回包都以注册表实际状态为准
        bool startOnBoot = AutoStart.IsEnabled(out string? bootReadError);
        if (bootReadError != null)
        {
            Logger.Error("读取开机自启动状态失败: " + bootReadError);
        }

        Logger.Info(
            $"设置已更新: angleMode={settings.AngleMode}, useGrouping={settings.UseGrouping}, "
            + $"startOnBoot={startOnBoot}, globalHotkey={settings.GlobalHotkey}, "
            + $"menuOrder={DescribeMenuOrder(effectiveOrder)}"
            + (bootError != null ? $" | 开机自启动设置失败: {bootError}" : string.Empty));

        // 先回发实际状态（客户端据此回显；注册表写入被回滚时开关会跟着弹回）
        Send(new
        {
            type = "settings",
            angleMode = settings.AngleMode,
            useGrouping = settings.UseGrouping,
            fontFamily = settings.FontFamily,
            fontSize = settings.FontSize,
            decimals = settings.Decimals,
            roundMode = settings.RoundMode,
            startOnBoot,
            globalHotkey = settings.GlobalHotkey,
            hotkeyError = _form.HotkeyError,
            menuOrder = effectiveOrder,
            language = Strings.Language
        });

        // 再单独回 error，避免静默失败
        if (bootError != null)
        {
            Logger.Error("开机自启动设置失败: " + bootError);
            SendError(Strings.Fmt("err.bootFailed", bootError));
        }
    }

    /// <summary>把文本写入系统剪贴板（失败重试一次），并回包 {type:'copied'}。</summary>
    private void HandleCopyToClipboard(JsonElement root)
    {
        if (!root.TryGetProperty("text", out JsonElement textElement) ||
            textElement.ValueKind != JsonValueKind.String)
        {
            Logger.Error("copyToClipboard 参数缺失或类型错误: text");
            Send(new { type = "copied", ok = false, error = Strings.Fmt("err.badParam", "text") });
            return;
        }

        string text = textElement.GetString() ?? string.Empty;
        string? error = SetClipboardText(text);
        if (error != null)
        {
            Logger.Error("写入剪贴板失败: " + error);
            Send(new { type = "copied", ok = false, error });
            return;
        }

        Logger.Info($"已复制到剪贴板（{text.Length} 字符）");
        Send(new { type = "copied", ok = true, text });
    }

    /// <summary>
    /// 复制稿纸为图片：页面用 canvas 渲染出 PNG（dataURL）发来，宿主解码后写入剪贴板。
    /// </summary>
    private void HandleCopyImage(JsonElement root)
    {
        if (!root.TryGetProperty("dataUrl", out JsonElement dataElement) ||
            dataElement.ValueKind != JsonValueKind.String)
        {
            Logger.Error("copyImage 参数缺失或类型错误: dataUrl");
            Send(new { type = "copied", ok = false, error = Strings.Fmt("err.badParam", "dataUrl") });
            return;
        }

        string text = dataElement.GetString() ?? string.Empty;
        const string prefix = "data:image/png;base64,";
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            Logger.Error("copyImage 的 dataUrl 不是 PNG");
            Send(new { type = "copied", ok = false, error = "图片格式错误" });
            return;
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(text.Substring(prefix.Length));
            using var stream = new MemoryStream(bytes);
            using System.Drawing.Image image = System.Drawing.Image.FromStream(stream);
            System.Windows.Forms.Clipboard.SetImage(image);
            Logger.Info($"已复制图片到剪贴板（{bytes.Length} 字节）");
            Send(new { type = "copied", ok = true, image = true });
        }
        catch (Exception ex)
        {
            Logger.Error("写入图片到剪贴板失败: " + ex.Message);
            Send(new { type = "copied", ok = false, error = ex.Message });
        }
    }

    /// <summary>
    /// 写剪贴板：Clipboard 偶发被其它进程占用，失败时等待后重试一次
    /// （第二次改用 SetDataObject(text, copy: true) 以延长数据存活）。
    /// </summary>
    private static string? SetClipboardText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return null;
        }
        catch (Exception first)
        {
            try
            {
                Thread.Sleep(80);
                Clipboard.SetDataObject(text, copy: true);
                return null;
            }
            catch (Exception second)
            {
                return Strings.Fmt("err.clipboardFailed", second.Message, first.Message);
            }
        }
    }

    /// <summary>危险操作二次确认：原生 Yes/No 对话框。</summary>
    private void HandleConfirm(JsonElement root)
    {
        if (!root.TryGetProperty("text", out JsonElement textElement) ||
            textElement.ValueKind != JsonValueKind.String)
        {
            Logger.Error("confirm 参数缺失或类型错误: text");
            SendError(Strings.Fmt("err.badParam", "text"));
            return;
        }

        string text = textElement.GetString() ?? string.Empty;
        DialogResult result = MessageBox.Show(
            _form, text, "计算稿纸", MessageBoxButtons.YesNo, MessageBoxIcon.Question);

        bool ok = (result == DialogResult.Yes);
        Send(new { type = "confirm", ok });
    }

    // ======================================================================
    // 内部助手
    // ======================================================================

    /// <summary>
    /// 删除当前绑定稿纸：把 lastFilePath 指向的文件送入系统回收站 → 清空绑定 → 回 {type:'deleted'}。
    /// 文件已不存在也视为成功（仅解绑）；无绑定文件时明确回中文错误。
    /// </summary>
    private void HandleDeletePaper(JsonElement root)
    {
        AppSettings settings = PaperIo.LoadSettings();
        string? path = settings.LastFilePath;

        if (string.IsNullOrWhiteSpace(path))
        {
            Logger.Info("删除稿纸：当前无绑定文件（临时稿纸）");
            Send(new { type = "deleted", ok = false, error = Strings.Get("err.noBoundFile") });
            return;
        }

        if (File.Exists(path))
        {
            string? recycleError = RecycleBin.SendToRecycleBin(path);
            if (recycleError != null)
            {
                Logger.Error($"删除稿纸失败: {path} | {recycleError}");
                Send(new { type = "deleted", ok = false, error = recycleError });
                return;
            }

            Logger.Info($"稿纸已送入回收站: {path}");
        }
        else
        {
            Logger.Info($"删除稿纸：文件已不存在，视为成功并解绑: {path}");
        }

        ClearLastFilePath();
        Send(new { type = "deleted", ok = true, path });
    }

    /// <summary>解绑当前文件（只清空 lastFilePath，不删除磁盘文件）。</summary>
    private void HandleUnbindFile(JsonElement root)
    {
        AppSettings settings = PaperIo.LoadSettings();
        string? path = settings.LastFilePath;

        ClearLastFilePath();
        Logger.Info($"已解绑稿纸文件: {path ?? "(无)"}");
        Send(new { type = "unbound", ok = true });
    }

    /// <summary>
    /// 用默认资源管理器打开当前绑定文件的所在路径并定位到该文件（前端文件名行右键触发）。
    /// · 未绑定文件（临时稿纸）→ 无操作（前端本就不会发该命令，这里再兜底一次）；
    /// · 文件已被删除 / 移动 → 静默无操作并记日志（不弹错误框，符合「文件不存在时静默」约定）；
    /// · 打开失败（资源管理器异常等）→ 记日志并回 error，不静默。
    /// </summary>
    private void HandleRevealFile(JsonElement root)
    {
        AppSettings settings = PaperIo.LoadSettings();
        string? path = settings.LastFilePath;

        if (string.IsNullOrWhiteSpace(path))
        {
            Logger.Info("打开路径：当前无绑定文件（临时稿纸），忽略请求");
            return;
        }

        if (!File.Exists(path))
        {
            Logger.Info($"打开路径：文件已不存在，静默忽略: {path}");
            return;
        }

        string? error = ShellIntegration.RevealInExplorer(path);
        if (error != null)
        {
            Logger.Error($"打开路径失败: {path} | {error}");
            SendError(Strings.Fmt("err.openPathFailed", error));
            return;
        }

        Logger.Info($"已在资源管理器中定位: {path}");
    }

    /// <summary>
    /// 「关于」卡片：用系统默认浏览器打开一条白名单外链（开源地址 / 检查更新 / 问题反馈）。
    /// target 为稳定枚举（repo / releases / issues），实际地址由 <see cref="ShellIntegration.OpenExternal"/>
    /// 的白名单决定；未知 target 直接拒绝并回 error（**绝不打开页面传来的任意 URL**）。
    /// </summary>
    private void HandleOpenExternal(JsonElement root)
    {
        string target = GetString(root, "target");
        if (string.IsNullOrEmpty(target))
        {
            Logger.Error("openExternal 参数缺失: target");
            SendError(Strings.Fmt("err.badParam", "target"));
            return;
        }

        string? error = ShellIntegration.OpenExternal(target);
        if (error != null)
        {
            Logger.Error($"打开外部链接失败: {target} | {error}");
            SendError(Strings.Fmt("err.openLinkFailed", error));
            return;
        }

        Logger.Info($"已用默认浏览器打开外部链接: {target}");
    }

    /// <summary>
    /// 回发应用信息（当前为版本号）供「关于」卡片显示。版本号在**运行时读取 exe 版本资源**，
    /// 不硬编码，避免与 csproj 的 `Version` 漂移。
    /// </summary>
    private void HandleGetAppInfo(JsonElement root)
    {
        Send(new { type = "appInfo", version = ReadAppVersion() });
    }

    /// <summary>读取应用版本号：优先 ProductVersion（如 1.5.0），其次 FileVersion；失败回「未知」。</summary>
    private static string ReadAppVersion()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(exe);
                if (!string.IsNullOrWhiteSpace(info.ProductVersion))
                {
                    return info.ProductVersion!;
                }

                if (!string.IsNullOrWhiteSpace(info.FileVersion))
                {
                    return info.FileVersion!;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("读取应用版本失败: " + ex.Message);
        }

        return Strings.Get("app.versionUnknown");
    }

    /// <summary>把 settings.lastFilePath 置 null 并保存设置（保留 menuOrder）。</summary>
    private static void ClearLastFilePath()
    {
        AppSettings settings = PaperIo.LoadSettings();
        settings.LastFilePath = null;

        string? error = SaveSettingsWithMenuOrder(settings, ReadMenuOrder());
        if (error != null)
        {
            Logger.Error("清除 lastFilePath 失败: " + error);
        }
    }

    /// <summary>把当前绑定文件写入 settings.lastFilePath（此后自动保存的目标）。</summary>
    private static void BindLastFile(string path)
    {
        AppSettings settings = PaperIo.LoadSettings();
        settings.LastFilePath = path;

        string? error = SaveSettingsWithMenuOrder(settings, ReadMenuOrder());
        if (error != null)
        {
            Logger.Error("写入设置失败（lastFilePath）: " + error);
            return;
        }

        Logger.Info($"已绑定稿纸文件: {path}");
    }

    /// <summary>
    /// 从消息里取出 paper.rows；缺失或类型不对时记日志 + 回 error 并返回 null。
    /// 单个行元素不是对象时按空行处理（页面自身永远发送对象）。
    /// </summary>
    private List<PaperRow>? ReadPaperRows(JsonElement root)
    {
        if (!root.TryGetProperty("paper", out JsonElement paper) ||
            paper.ValueKind != JsonValueKind.Object ||
            !paper.TryGetProperty("rows", out JsonElement rowsElement) ||
            rowsElement.ValueKind != JsonValueKind.Array)
        {
            Logger.Error("命令参数缺失或类型错误: paper.rows");
            SendError(Strings.Fmt("err.badParam", "paper.rows"));
            return null;
        }

        var rows = new List<PaperRow>();
        foreach (JsonElement item in rowsElement.EnumerateArray())
        {
            // 非对象元素按空行处理，避免 TryGetProperty 在非对象上抛异常
            rows.Add(item.ValueKind == JsonValueKind.Object
                ? new PaperRow { Expr = GetString(item, "expr"), Note = GetString(item, "note") }
                : new PaperRow());
        }

        return rows;
    }

    // ======================================================================
    // 运算菜单顺序（settings.json 的 menuOrder 字段）
    // ----------------------------------------------------------------------
    // AppSettings 只覆盖角度制 / 千分位 / 绑定路径 / 全局快捷键，menuOrder 以
    // 「原始 JSON 合并」的方式读写：先由 PaperIo.SaveSettings 写出其余字段
    // （其序列化会覆盖整份文件），再把 menuOrder 合并进同一份 settings.json，
    // 从而在不改动 PaperIo 的前提下与既有设置共存、且始终随设置一同存续。
    // 读取/写入都做基本校验：必须是字符串数组、去空项、去重（保留首次出现）。
    // 字段缺失或非法时返回 null，由界面按默认顺序渲染（向后兼容老配置）。
    // ======================================================================

    /// <summary>settings.json 中运算菜单顺序的字段名。</summary>
    private const string MenuOrderProperty = "menuOrder";

    /// <summary>
    /// 合并写 menuOrder 专用的 JSON 选项（缩进 + 中文不转义 + 显式反射解析器）。
    /// · 不复用 PaperIo.JsonOptions：避免与其它设置写入相互影响；
    /// · 必须显式指定 TypeInfoResolver —— JsonNode.ToJsonString 会按节点运行时类型
    ///   取 TypeInfo，在未挂解析器的 JsonSerializerOptions 上会直接抛
    ///   「must specify a TypeInfoResolver setting before being marked as read-only」
    ///   （实测：不指定解析器，首次与后续调用都失败）。
    /// </summary>
    private static readonly JsonSerializerOptions MenuOrderJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    /// <summary>从 settings.json 读取 menuOrder；字段缺失 / 非法时返回 null（界面用默认顺序）。</summary>
    private static List<string>? ReadMenuOrder()
    {
        try
        {
            string? text = Storage.GetValue("settings");
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty(MenuOrderProperty, out JsonElement element) ||
                element.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var raw = new List<string>();
            foreach (JsonElement item in element.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    continue;                       // 非字符串项忽略
                }

                raw.Add(item.GetString() ?? string.Empty);
            }

            List<string> order = NormalizeMenuOrder(raw);
            return order.Count > 0 ? order : null;
        }
        catch (Exception ex)
        {
            Logger.Error("读取 menuOrder 失败: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// 把 menuOrder 合并写入 settings.json（保留其余字段）。order 为 null 时不改动文件。
    /// 返回 null 表示成功，否则为中文错误信息。
    /// </summary>
    private static string? WriteMenuOrder(List<string>? order)
    {
        if (order == null)
        {
            return null;
        }

        List<string> clean = NormalizeMenuOrder(order);
        try
        {
            string? existing = Storage.GetValue("settings");
            JsonObject root = !string.IsNullOrWhiteSpace(existing)
                ? (JsonNode.Parse(existing) as JsonObject ?? new JsonObject())
                : new JsonObject();

            var array = new JsonArray();
            foreach (string id in clean)
            {
                array.Add(id);
            }

            root[MenuOrderProperty] = array;

            return Storage.SetValue("settings", root.ToJsonString(MenuOrderJson))
                ? null
                : Strings.Fmt("err.menuOrderFailed", "数据库写入失败");
        }
        catch (Exception ex)
        {
            return Strings.Fmt("err.menuOrderFailed", ex.Message);
        }
    }

    /// <summary>
    /// 解析 setSettings 传入的 menuOrder：必须是字符串数组（含非字符串项视为类型错误），
    /// 去空项、去重。返回 null 时 error 为对应中文文案。
    /// </summary>
    private static List<string>? ParseMenuOrder(JsonElement element, out string? error)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            error = Strings.Fmt("err.badParamType", "menuOrder");
            return null;
        }

        var raw = new List<string>();
        foreach (JsonElement item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                error = Strings.Fmt("err.badParamType", "menuOrder");
                return null;
            }

            raw.Add(item.GetString() ?? string.Empty);
        }

        error = null;
        return NormalizeMenuOrder(raw);
    }

    /// <summary>
    /// 运算菜单顺序的基本校验：逐项去首尾空白、丢弃空项、去重（保留首次出现）。
    /// 读取 / 写入 / setSettings 入参三条路径统一走这里，保证落盘与内存中的顺序都干净。
    /// </summary>
    private static List<string> NormalizeMenuOrder(IEnumerable<string>? ids)
    {
        var order = new List<string>();
        if (ids == null)
        {
            return order;
        }

        foreach (string raw in ids)
        {
            string id = (raw ?? string.Empty).Trim();
            if (id.Length == 0 || order.Contains(id))
            {
                continue;
            }

            order.Add(id);
        }

        return order;
    }

    /// <summary>保存设置后再合并写回 menuOrder（PaperIo.SaveSettings 会覆盖整份文件）。</summary>
    private static string? SaveSettingsWithMenuOrder(AppSettings settings, List<string>? menuOrder)
    {
        string? error = PaperIo.SaveSettings(settings);
        if (error != null)
        {
            return error;
        }

        return WriteMenuOrder(menuOrder);
    }

    /// <summary>menuOrder 的日志展示（数量 + 前若干项），null 显示为「(未设置)」。</summary>
    private static string DescribeMenuOrder(List<string>? order)
        => order == null ? "(未设置)" : $"({order.Count}) [{string.Join(",", order)}]";

    private static string GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? string.Empty
            : string.Empty;

    private void SendJson(string json) => _form.PostToJs(json);

    private void Send(object payload) => _form.PostToJs(JsonSerializer.Serialize(payload, MessageJson));

    private void SendError(string message) => Send(new { type = "error", message });

    private static string Truncate(string text, int max = 200)
        => text.Length <= max ? text : text[..max] + "…";
}