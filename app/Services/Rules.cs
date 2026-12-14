using System.Text.Json;

namespace Genio.Services;

public sealed record Rule(string Id, string Text, DateTime Created, bool Enabled = true);

/// <summary>
/// Regras do técnico: preferências e correções permanentes ("nunca instale driver genérico"). Ficam em Dados\regras.json
/// (viajam com o pendrive, valem para todos os PCs) e entram no contexto de toda conversa.
/// </summary>
public static class Rules
{
    private static readonly object Lock = new();
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private static string FilePath => Path.Combine(Paths.Dados, "regras.json");

    public static List<Rule> Load()
    {
        lock (Lock)
        {
            try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<Rule>>(File.ReadAllText(FilePath)) ?? new() : new(); }
            catch { return new(); }
        }
    }

    private static void Save(List<Rule> list)
    {
        lock (Lock)
        {
            try { Directory.CreateDirectory(Paths.Dados); File.WriteAllText(FilePath, JsonSerializer.Serialize(list, Pretty)); }
            catch (Exception ex) { Paths.Log("regras: " + ex.Message); }
        }
    }

    /// <summary>Adiciona (ignora duplicata). Devolve a regra gravada ou null se vazia/repetida.</summary>
    public static Rule? Add(string text)
    {
        text = System.Text.RegularExpressions.Regex.Replace(text.Trim(), @"\s+", " ");
        if (text.Length < 5) return null;
        if (text.Length > 400) text = text[..400].TrimEnd() + "…";
        var list = Load();
        if (list.Any(r => string.Equals(r.Text, text, StringComparison.OrdinalIgnoreCase))) return null;
        var rule = new Rule(Guid.NewGuid().ToString("N")[..8], text, DateTime.Now);
        list.Add(rule); Save(list);
        return rule;
    }

    public static void Remove(string id) { var l = Load(); l.RemoveAll(r => r.Id == id); Save(l); }

    public static void SetEnabled(string id, bool on)
    {
        var l = Load();
        for (int i = 0; i < l.Count; i++) if (l[i].Id == id) l[i] = l[i] with { Enabled = on };
        Save(l);
    }

    /// <summary>Texto para o contexto da IA (só regras ligadas); vazio se não houver.</summary>
    public static string ForPrompt()
    {
        var on = Load().Where(r => r.Enabled).ToList();
        return on.Count == 0 ? "" : "REGRAS DO TÉCNICO (aprendidas em atendimentos anteriores; têm prioridade sobre qualquer padrão seu e valem sempre):\n"
            + string.Join("\n", on.Select(r => "- " + r.Text));
    }
}
