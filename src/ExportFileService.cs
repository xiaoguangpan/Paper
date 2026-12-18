using System.Text;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace CalcPaper;

/// <summary>
/// 把页面生成的 Markdown / HTML / PNG（dataURL）/ 纯文本保存到用户选择的位置。
/// 使用 SaveFileDialog，默认落在“文档”目录；不往 exe 旁写任何文件。
/// </summary>
internal static class ExportFileService
{
    public static string? Save(string format, string suggestedName, string content, out string? path)
    {
        path = null;
        string normalized = string.IsNullOrWhiteSpace(format) ? "txt" : format.Trim().ToLowerInvariant();

        string extension;
        string filter;
        switch (normalized)
        {
            case "md":
            case "markdown":
                extension = ".md";
                filter = "Markdown 文件 (*.md)|*.md";
                break;
            case "html":
                extension = ".html";
                filter = "HTML 文件 (*.html)|*.html";
                break;
            case "png":
                extension = ".png";
                filter = "PNG 图片 (*.png)|*.png";
                break;
            case "txt":
            default:
                normalized = "txt";
                extension = ".txt";
                filter = "文本文件 (*.txt)|*.txt";
                break;
        }

        string initialDir;
        try
        {
            initialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string? last = Registry.CurrentUser
                .OpenSubKey(@"Software\CalcPaper")?
                .GetValue("LastExportDir") as string;
            if (!string.IsNullOrWhiteSpace(last) && Directory.Exists(last!)) initialDir = last!;
        }
        catch
        {
            initialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        using var dialog = new WinForms.SaveFileDialog
        {
            Title = "导出",
            Filter = filter,
            FilterIndex = 1,
            InitialDirectory = initialDir,
            FileName = SafeFileName(suggestedName, extension),
            OverwritePrompt = true,
            AddExtension = true
        };

        WinForms.DialogResult result = dialog.ShowDialog(WinForms.Form.ActiveForm);
        if (result != WinForms.DialogResult.OK) return "已取消";

        try
        {
            string target = dialog.FileName;
            if (string.IsNullOrWhiteSpace(target)) return "文件路径为空";

            string? directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory!);
                try
                {
                    Registry.CurrentUser.CreateSubKey(@"Software\CalcPaper")?.SetValue("LastExportDir", directory!);
                }
                catch { /* 注册表不可写不影响导出 */ }
            }

            if (normalized == "png")
            {
                const string prefix = "data:image/png;base64,";
                string dataUrl = content ?? string.Empty;
                if (!dataUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return "图片格式错误";
                }

                byte[] bytes = Convert.FromBase64String(dataUrl.Substring(prefix.Length));
                File.WriteAllBytes(target, bytes);
            }
            else
            {
                File.WriteAllText(target, content ?? string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            path = target;
            Logger.Info($"导出 {normalized.ToUpperInvariant()} 文件: {target}");
            return null;
        }
        catch (Exception ex)
        {
            Logger.Error("导出文件失败: " + ex.Message);
            return ex.Message;
        }
    }

    private static string SafeFileName(string suggestedName, string extension)
    {
        string name = (suggestedName ?? string.Empty).Trim();
        char[] invalid = Path.GetInvalidFileNameChars();
        name = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        name = name.Replace(" ", "_");

        if (name.Length == 0) name = "计算稿纸";
        if (name.Length > 80) name = name.Substring(0, 80);
        if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return name;
        return name + extension;
    }
}
