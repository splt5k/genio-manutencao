using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Genio.Services;

public sealed record QuotaBucket(string Window, double Remaining, DateTime? Reset, bool Disabled);
public sealed record QuotaGroup(string Name, IReadOnlyList<QuotaBucket> Buckets);
public sealed record ModelInfo(string Id, string Label);

/// <summary>Consultas rápidas ao agy (cota, modelos, conta). Nunca lançam: devolvem null se algo falhar.</summary>
public static class AgyInfo
{
    private static async Task<string?> RunAsync(int timeoutMs, params string[] args)
    {
        try
        {
            if (AppSession.MotorPath == null || !File.Exists(AppSession.MotorPath)) return null;
            if (AgyAuth.Needed) return null;   // sem sessão, cada consulta abriria o pedido de login de novo
            string id = AppSession.Machine.MachineId;
            var psi = new ProcessStartInfo(AppSession.MotorPath)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Paths.Workspace(id),
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            string home = Paths.AgyHome(id);
            psi.Environment["USERPROFILE"] = home; psi.Environment["HOME"] = home;
            using var p = Process.Start(psi)!;
            var err = Task.Run(async () =>
            {
                while (await p.StandardError.ReadLineAsync() is { } line)
                    if (AgyAuth.IsPrompt(line)) { AgyAuth.Needed = true; try { p.Kill(true); } catch { } break; }
            });
            var outTask = p.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeoutMs);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return null; }
            return await outTask;
        }
        catch (Exception ex) { Paths.Log("agyinfo: " + ex.Message); return null; }
    }

    /// <summary>Cota restante por grupo de modelos (agy usage --json).</summary>
    public static async Task<List<QuotaGroup>?> UsageAsync()
    {
        string? raw = await RunAsync(25000, "usage", "--json");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var groups = doc.RootElement.GetProperty("command").GetProperty("data").GetProperty("groups");
            var result = new List<QuotaGroup>();
            foreach (var g in groups.EnumerateArray())
            {
                var buckets = new List<QuotaBucket>();
                foreach (var b in g.GetProperty("buckets").EnumerateArray())
                {
                    DateTime? reset = null;
                    if (b.TryGetProperty("reset_time", out var rt) && rt.ValueKind == JsonValueKind.String
                        && DateTime.TryParse(rt.GetString(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d)) reset = d.ToLocalTime();
                    buckets.Add(new QuotaBucket(
                        b.GetProperty("window").GetString() ?? "",
                        b.TryGetProperty("remaining_fraction", out var rf) ? rf.GetDouble() : 0,
                        reset,
                        b.TryGetProperty("disabled", out var dis) && dis.GetBoolean()));
                }
                result.Add(new QuotaGroup(g.GetProperty("name").GetString() ?? "", buckets));
            }
            return result;
        }
        catch (Exception ex) { Paths.Log("usage parse: " + ex.Message); return null; }
    }

    /// <summary>Modelos disponíveis (agy models): linhas "id&lt;TAB&gt;rótulo".</summary>
    public static async Task<List<ModelInfo>?> ModelsAsync()
    {
        string? raw = await RunAsync(25000, "models");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var list = new List<ModelInfo>();
        foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length >= 2 && parts[0].Length > 0 && !parts[0].Contains(' ')) list.Add(new ModelInfo(parts[0], parts[1]));
        }
        return list.Count > 0 ? list : null;
    }

    /// <summary>E-mail e método de login guardados na sessão (JSON do cofre/credencial).</summary>
    public static (string? email, string? method) Account(string? sessionJson)
    {
        if (string.IsNullOrWhiteSpace(sessionJson)) return (null, null);
        try
        {
            using var doc = JsonDocument.Parse(sessionJson);
            var r = doc.RootElement;
            return (r.TryGetProperty("id_token_email", out var e) ? e.GetString() : null,
                    r.TryGetProperty("auth_method", out var m) ? m.GetString() : null);
        }
        catch { return (null, null); }
    }

    private static readonly Regex Effort = new(@"^(?<base>.+)-(?<eff>low|medium|high|xhigh)$", RegexOptions.Compiled);

    /// <summary>Separa "claude-opus-5-5-high" em (base "claude-opus-5-5", esforço "high"); sem sufixo → esforço null.</summary>
    public static (string baseId, string? effort) SplitEffort(string id)
    {
        var m = Effort.Match(id);
        return m.Success ? (m.Groups["base"].Value, m.Groups["eff"].Value) : (id, null);
    }

    public static string EffortLabel(string eff) => eff switch
    {
        "low" => "Baixo", "medium" => "Médio", "high" => "Alto", "xhigh" => "Muito alto", _ => eff
    };

    /// <summary>"Renova em 3 h 16 min" / "renova em 6 d 2 h".</summary>
    public static string ResetText(DateTime? reset)
    {
        if (reset == null) return "";
        var t = reset.Value - DateTime.Now;
        if (t.TotalMinutes < 1) return "renova agora";
        if (t.TotalHours < 1) return $"renova em {(int)t.TotalMinutes} min";
        if (t.TotalDays < 1) return $"renova em {(int)t.TotalHours} h {t.Minutes} min";
        return $"renova em {(int)t.TotalDays} d {t.Hours} h";
    }
}
