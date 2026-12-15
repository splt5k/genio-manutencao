using System.Text;
using System.Text.Json;

namespace Genio.Services;

/// <summary>
/// Acompanha em tempo real o transcript que o agy grava (transcript_full.jsonl) e traduz cada passo em linhas para o técnico:
/// o raciocínio resumido, o comando exato, a ferramenta chamada e o resultado. Só lê; nunca altera o arquivo.
/// Kinds: think, cmd, tool, read, edit, other, ok, fail.
/// </summary>
public sealed class LiveTranscript : IDisposable
{
    private readonly string _path;
    private long _pos = -1;
    private string _partial = "";
    private Timer? _timer;
    private int _busy;
    public event Action<string, string>? Entry;

    public LiveTranscript(string path) { _path = path; }

    public void Start()
    {
        _pos = File.Exists(_path) ? new FileInfo(_path).Length : 0;   // começa do fim: turnos anteriores não reaparecem
        _timer = new Timer(_ => Poll(), null, 400, 600);
    }

    public void Dispose() { _timer?.Dispose(); _timer = null; }

    /// <summary>Lê o que sobrou e para. Chamar ao fim do turno.</summary>
    public void Stop() { Poll(); Dispose(); }

    private void Poll()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (_pos < 0 || !File.Exists(_path)) return;
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < _pos) { _pos = 0; _partial = ""; }   // arquivo recomeçou
            if (fs.Length == _pos) return;
            fs.Seek(_pos, SeekOrigin.Begin);
            var buf = new byte[fs.Length - _pos];
            int n = fs.Read(buf, 0, buf.Length);
            _pos += n;
            string text = _partial + Encoding.UTF8.GetString(buf, 0, n);
            int last = text.LastIndexOf('\n');
            if (last < 0) { _partial = text; return; }
            _partial = text[(last + 1)..];
            foreach (var line in text[..last].Split('\n'))
                if (line.Trim().Length > 0) Parse(line);
        }
        catch (Exception ex) { Paths.Log("transcript: " + ex.Message); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private void Emit(string kind, string text) { try { Entry?.Invoke(kind, text); } catch { } }

    private static string Clip(string s, int max) { s = s.Replace("\r", "").Trim(); return s.Length <= max ? s : s[..max].TrimEnd() + "…"; }

    private static string ShortPath(string p) { try { return System.IO.Path.GetFileName(p.TrimEnd('\\', '/')) is { Length: > 0 } f ? f : p; } catch { return p; } }

    private static string Str(JsonElement a, params string[] names)
    {
        foreach (var n in names) if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
        return "";
    }

    private void Parse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            string type = r.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            if (type == "PLANNER_RESPONSE")
            {
                if (r.TryGetProperty("thinking", out var th) && th.ValueKind == JsonValueKind.String && th.GetString()!.Trim().Length > 0)
                    Emit("think", Clip(th.GetString()!, 320));
                if (r.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                    foreach (var c in calls.EnumerateArray())
                    {
                        string name = c.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
                        JsonElement a = c.TryGetProperty("args", out var aa) ? aa : default;
                        switch (name)
                        {
                            case "run_command": Emit("cmd", Clip(Str(a, "CommandLine", "Command"), 700)); break;
                            case "send_command_input": Emit("other", "Respondendo ao comando em execução"); break;
                            case "call_mcp_tool": Emit("tool", "Ferramenta de diagnóstico: " + Str(a, "ToolName")); break;
                            case "read_file": case "view_file": Emit("read", "Lendo " + ShortPath(Str(a, "Path", "AbsolutePath"))); break;
                            case "list_dir": Emit("read", "Listando " + ShortPath(Str(a, "Path", "DirectoryPath"))); break;
                            case "write_to_file": case "replace_file_content": case "multi_replace_file_content": case "sed_file":
                                Emit("edit", "Alterando " + ShortPath(Str(a, "TargetFile", "Path"))); break;
                            case "search_web": Emit("other", "Pesquisando na web: " + Clip(Str(a, "query", "Query"), 120)); break;
                            case "read_url_content": Emit("other", "Lendo página: " + Clip(Str(a, "Url", "url"), 140)); break;
                            case "command_status": break;
                            default: if (name.Length > 0) Emit("other", name); break;
                        }
                    }
            }
            else if (r.TryGetProperty("exit_code", out var ec) && ec.ValueKind == JsonValueKind.Number)
            {
                int code = ec.GetInt32();
                Emit(code == 0 ? "ok" : "fail", code == 0 ? "concluído" : $"falhou (código {code})");
            }
        }
        catch (JsonException) { }
    }
}
