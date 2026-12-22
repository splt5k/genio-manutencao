using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Genio.Services;

/// <summary>
/// Exporta a conversa para HTML e, quando há Edge/Chrome no PC (o Edge vem com o Windows), converte em PDF.
/// Tudo é gravado em Dados\exportar (no pendrive); o perfil temporário do navegador é apagado depois.
/// </summary>
public static class ChatExport
{
    public sealed record Result(string? Pdf, string Html, string? Note);

    public static async Task<Result> ExportAsync(IReadOnlyList<ChatEntry> chat, string host, string machineId)
    {
        string dir = Path.Combine(Paths.Dados, "exportar");
        Directory.CreateDirectory(dir);
        string stem = $"Atendimento_{Safe(host)}_{DateTime.Now:yyyyMMdd_HHmm}";
        string html = Path.Combine(dir, stem + ".html");
        string pdf = Path.Combine(dir, stem + ".pdf");
        File.WriteAllText(html, BuildHtml(chat, host, machineId), new UTF8Encoding(false));

        string? browser = FindBrowser();
        if (browser == null) return new Result(null, html, "Não encontrei o Edge nem o Chrome neste PC; salvei em HTML (abra e use Imprimir → Salvar como PDF).");

        string prof = Path.Combine(dir, ".perfil-tmp");
        try
        {
            var psi = new ProcessStartInfo(browser) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "--headless=new", "--disable-gpu", "--no-first-run", "--no-pdf-header-footer", $"--user-data-dir={prof}", $"--print-to-pdf={pdf}", new Uri(html).AbsoluteUri })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return new Result(null, html, "Não consegui iniciar o navegador; salvei em HTML.");
            var done = Task.Run(() => p.WaitForExit(45000));
            if (!await done) { try { p.Kill(true); } catch { } return new Result(null, html, "O navegador demorou demais; salvei em HTML."); }
        }
        catch (Exception ex) { return new Result(null, html, "Falha ao gerar o PDF (" + ex.Message + "); salvei em HTML."); }
        finally { try { if (Directory.Exists(prof)) Directory.Delete(prof, true); } catch { } }

        return File.Exists(pdf) && new FileInfo(pdf).Length > 0
            ? new Result(pdf, html, null)
            : new Result(null, html, "O navegador não gerou o PDF; salvei em HTML.");
    }

    private static string Safe(string s) => Regex.Replace(s, @"[^\w\-]+", "_");

    private static string? FindBrowser()
    {
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var p in new[]
        {
            Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"), Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"), Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
        })
            if (File.Exists(p)) return p;
        return null;
    }

    // ---------- HTML ----------
    private static string E(string s) => WebUtility.HtmlEncode(s);

    private static string BuildHtml(IReadOnlyList<ChatEntry> chat, string host, string machineId)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"pt-BR\"><head><meta charset=\"utf-8\"><title>Atendimento ").Append(E(host)).Append("</title><style>")
          .Append("body{font-family:'Segoe UI',Arial,sans-serif;color:#1b1f27;margin:28px;font-size:13px;line-height:1.5}")
          .Append("h1{font-size:20px;margin:0 0 2px}.meta{color:#667;margin-bottom:18px}")
          .Append(".msg{margin:12px 0;padding:10px 14px;border-radius:10px;page-break-inside:auto}")
          .Append(".user{background:#fff4d6;border:1px solid #e8cf86;margin-left:80px}.ia{background:#f3f6fa;border:1px solid #d5dde8;margin-right:40px}")
          .Append(".who{font-size:11px;font-weight:600;color:#667;margin-bottom:4px}")
          .Append("code{font-family:Consolas,monospace;background:#e7ecf2;padding:0 4px;border-radius:3px}pre{background:#0f1520;color:#d7f3ef;padding:10px;border-radius:6px;white-space:pre-wrap;word-break:break-word}pre code{background:none;padding:0;color:inherit}")
          .Append("table{border-collapse:collapse;margin:8px 0;width:100%}th,td{border:1px solid #c9d2de;padding:5px 8px;text-align:left;vertical-align:top}th{background:#e3e9f1}")
          .Append("h3,h4{margin:10px 0 4px}ul,ol{margin:4px 0 4px 20px;padding:0}hr{border:0;border-top:1px solid #ccd}")
          .Append("</style></head><body><h1>Gênio da Manutenção - atendimento</h1><div class=\"meta\">")
          .Append(E(host)).Append(" · ").Append(E(machineId)).Append(" · exportado em ").Append(DateTime.Now.ToString("dd/MM/yyyy HH:mm")).Append("</div>");
        foreach (var m in chat)
        {
            bool user = m.Role == "user";
            sb.Append("<div class=\"msg ").Append(user ? "user" : "ia").Append("\"><div class=\"who\">")
              .Append(user ? "Técnico" : "Gênio").Append(" · ").Append(m.Ts.ToString("dd/MM HH:mm")).Append("</div>")
              .Append(user ? "<div>" + E(Genio.Ui.Secrets.Redact(m.Text)).Replace("\n", "<br>") + "</div>" : Md(Genio.Ui.Secrets.Redact(m.Text))).Append("</div>");
        }
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static string Inline(string s)
    {
        s = E(s);
        s = Regex.Replace(s, @"`([^`]+)`", "<code>$1</code>");
        s = Regex.Replace(s, @"\*\*(.+?)\*\*", "<b>$1</b>");
        s = Regex.Replace(s, @"(?<![\*\w])\*(?!\s)([^*]+?)(?<!\s)\*(?!\*)", "<i>$1</i>");
        return s;
    }

    private static string Md(string md)
    {
        var o = new StringBuilder();
        var lines = md.Replace("\r\n", "\n").Split('\n');
        bool code = false; var tbl = new List<string>(); string? list = null;
        void CloseList() { if (list != null) { o.Append("</").Append(list).Append('>'); list = null; } }
        void CloseTable()
        {
            if (tbl.Count == 0) return;
            var rows = tbl.Select(r => r.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToList())
                          .Where(c => !c.All(x => x.Length > 0 && x.All(ch => ch is '-' or ':' or ' '))).ToList();
            o.Append("<table>");
            for (int i = 0; i < rows.Count; i++)
            {
                o.Append("<tr>");
                foreach (var c in rows[i]) o.Append(i == 0 ? "<th>" : "<td>").Append(Inline(c)).Append(i == 0 ? "</th>" : "</td>");
                o.Append("</tr>");
            }
            o.Append("</table>"); tbl.Clear();
        }
        foreach (var raw in lines)
        {
            string t = raw.Trim();
            if (t.StartsWith("```")) { CloseList(); CloseTable(); o.Append(code ? "</code></pre>" : "<pre><code>"); code = !code; continue; }
            if (code) { o.Append(E(raw)).Append('\n'); continue; }
            if (t.StartsWith('|')) { CloseList(); tbl.Add(t); continue; }
            CloseTable();
            if (t.Length == 0) { CloseList(); continue; }
            var h = Regex.Match(t, @"^(#{1,6})\s+(.*)$");
            if (h.Success) { CloseList(); o.Append(h.Groups[1].Length <= 2 ? "<h3>" : "<h4>").Append(Inline(h.Groups[2].Value)).Append(h.Groups[1].Length <= 2 ? "</h3>" : "</h4>"); continue; }
            if (Regex.IsMatch(t, @"^([-*_])\1{2,}$")) { CloseList(); o.Append("<hr>"); continue; }
            var li = Regex.Match(raw, @"^\s*([-*•]|\d+[.)])\s+(.*)$");
            if (li.Success)
            {
                string kind = char.IsDigit(li.Groups[1].Value[0]) ? "ol" : "ul";
                if (list != kind) { CloseList(); o.Append('<').Append(kind).Append('>'); list = kind; }
                o.Append("<li>").Append(Inline(li.Groups[2].Value)).Append("</li>");
                continue;
            }
            CloseList(); o.Append("<p>").Append(Inline(t)).Append("</p>");
        }
        CloseList(); CloseTable();
        if (code) o.Append("</code></pre>");
        return o.ToString();
    }
}
