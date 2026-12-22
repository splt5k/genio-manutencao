using System.Collections.ObjectModel;
using System.Text.RegularExpressions;

namespace Genio.Services;

public enum ToolClass
{
    Interruptible,
    LocalCritical,
    WindowsDelegated
}

public enum ReversibleKind
{
    None,
    Service,
    StartupItem,
    RegistryKey,
    QuarantineFile
}

public sealed record ToolSpec(
    string Name,
    ToolClass Class,
    bool IsMutation,
    ReversibleKind Reversible,
    bool RequiresAdmin,
    int DrainTimeoutSec,
    bool AllowForceAfterTimeout,
    string Summary);

/// <summary>
/// Catalogo fixo de ferramentas, classificacao de risco/interrupcao e categorias de cache afetadas.
/// </summary>
public static partial class ToolPolicy
{
    private static readonly Dictionary<string, ToolSpec> CatalogMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // Leitura (interruptiveis)
        ["genio_resumo_sistema"] = new(
            "genio_resumo_sistema",
            ToolClass.Interruptible,
            IsMutation: false,
            ReversibleKind.None,
            RequiresAdmin: false,
            DrainTimeoutSec: 0,
            AllowForceAfterTimeout: true,
            "Coleta resumo geral de hardware, sistema e saude basica."),
        ["genio_saude_discos"] = new(
            "genio_saude_discos",
            ToolClass.Interruptible,
            IsMutation: false,
            ReversibleKind.None,
            RequiresAdmin: false,
            DrainTimeoutSec: 0,
            AllowForceAfterTimeout: true,
            "Consulta espaco livre, SMART e estado dos discos."),
        ["genio_erros_recentes"] = new(
            "genio_erros_recentes",
            ToolClass.Interruptible,
            IsMutation: false,
            ReversibleKind.None,
            RequiresAdmin: false,
            DrainTimeoutSec: 0,
            AllowForceAfterTimeout: true,
            "Le erros e alertas recentes no Visualizador de Eventos."),
        ["genio_servicos_falhos"] = new(
            "genio_servicos_falhos",
            ToolClass.Interruptible,
            IsMutation: false,
            ReversibleKind.None,
            RequiresAdmin: false,
            DrainTimeoutSec: 0,
            AllowForceAfterTimeout: true,
            "Lista servicos automaticos parados ou em estado de falha."),
        ["genio_rede"] = new(
            "genio_rede",
            ToolClass.Interruptible,
            IsMutation: false,
            ReversibleKind.None,
            RequiresAdmin: false,
            DrainTimeoutSec: 0,
            AllowForceAfterTimeout: true,
            "Verifica adaptadores, DNS, conectividade e latencia."),
        ["genio_maiores_consumidores"] = new(
            "genio_maiores_consumidores",
            ToolClass.Interruptible,
            IsMutation: false,
            ReversibleKind.None,
            RequiresAdmin: false,
            DrainTimeoutSec: 0,
            AllowForceAfterTimeout: true,
            "Identifica processos com maior uso de CPU e memoria."),
        ["genio_windows_update"] = new(
            "genio_windows_update",
            ToolClass.Interruptible,
            IsMutation: false,
            ReversibleKind.None,
            RequiresAdmin: false,
            DrainTimeoutSec: 0,
            AllowForceAfterTimeout: true,
            "Consulta status e historico recente do Windows Update."),
        ["genio_ler_log"] = new(
            "genio_ler_log",
            ToolClass.Interruptible,
            IsMutation: false,
            ReversibleKind.None,
            RequiresAdmin: false,
            DrainTimeoutSec: 0,
            AllowForceAfterTimeout: true,
            "Le trecho de log salvo em disco."),

        // Mutacoes
        ["genio_servico_alterar"] = new(
            "genio_servico_alterar",
            ToolClass.LocalCritical,
            IsMutation: true,
            ReversibleKind.Service,
            RequiresAdmin: true,
            DrainTimeoutSec: 15,
            AllowForceAfterTimeout: true,
            "Altera estado ou tipo de inicializacao de servico do Windows."),
        ["genio_inicializacao_alterar"] = new(
            "genio_inicializacao_alterar",
            ToolClass.LocalCritical,
            IsMutation: true,
            ReversibleKind.StartupItem,
            RequiresAdmin: false,
            DrainTimeoutSec: 15,
            AllowForceAfterTimeout: true,
            "Habilita, desabilita ou altera item de inicializacao."),
        ["genio_registro_alterar"] = new(
            "genio_registro_alterar",
            ToolClass.LocalCritical,
            IsMutation: true,
            ReversibleKind.RegistryKey,
            RequiresAdmin: true,
            DrainTimeoutSec: 15,
            AllowForceAfterTimeout: true,
            "Altera valor especifico no Registro do Windows."),
        ["genio_arquivo_quarentena"] = new(
            "genio_arquivo_quarentena",
            ToolClass.LocalCritical,
            IsMutation: true,
            ReversibleKind.QuarantineFile,
            RequiresAdmin: false,
            DrainTimeoutSec: 15,
            AllowForceAfterTimeout: true,
            "Move arquivo para a quarentena com hash verificado."),
        ["genio_reparo_windows"] = new(
            "genio_reparo_windows",
            ToolClass.WindowsDelegated,
            IsMutation: true,
            ReversibleKind.None,
            RequiresAdmin: true,
            DrainTimeoutSec: 0,
            AllowForceAfterTimeout: false,
            "Executa reparo delegado ao Windows (DISM/SFC/Windows Update)."),
        ["genio_comando_livre"] = new(
            "genio_comando_livre",
            ToolClass.LocalCritical,
            IsMutation: true,
            ReversibleKind.None,
            RequiresAdmin: false,
            DrainTimeoutSec: 15,
            AllowForceAfterTimeout: true,
            "Executa comando livre com classificacao conservadora.")
    };

    public static IReadOnlyDictionary<string, ToolSpec> Catalog { get; } =
        new ReadOnlyDictionary<string, ToolSpec>(CatalogMap);

    [GeneratedRegex(@"\b(dism|sfc|msiexec|pnputil|wusa|setup\.exe|tiworker)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsDelegatedRegex();

    public static ToolSpec? Get(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return CatalogMap.TryGetValue(name.Trim(), out var spec) ? spec : null;
    }

    /// <summary>
    /// Classifica comando livre: WindowsDelegated quando invoca utilitarios de servicing do Windows;
    /// caso contrario LocalCritical. Nunca Interruptible.
    /// </summary>
    public static ToolClass ClassifyFreeCommand(string cmd)
    {
        if (!string.IsNullOrWhiteSpace(cmd) && WindowsDelegatedRegex().IsMatch(cmd))
            return ToolClass.WindowsDelegated;
        return ToolClass.LocalCritical;
    }

    public static ToolSpec ResolveSpec(string toolName, string? commandText = null)
    {
        var spec = Get(toolName);
        if (spec == null)
        {
            return new ToolSpec(
                Name: string.IsNullOrWhiteSpace(toolName) ? "desconhecida" : toolName.Trim(),
                Class: ToolClass.LocalCritical,
                IsMutation: true,
                Reversible: ReversibleKind.None,
                RequiresAdmin: false,
                DrainTimeoutSec: 15,
                AllowForceAfterTimeout: true,
                Summary: "Ferramenta nao catalogada - tratada como critica.");
        }

        if (string.Equals(spec.Name, "genio_comando_livre", StringComparison.OrdinalIgnoreCase))
        {
            var cls = ClassifyFreeCommand(commandText ?? string.Empty);
            if (cls == ToolClass.WindowsDelegated)
            {
                return spec with
                {
                    Class = ToolClass.WindowsDelegated,
                    DrainTimeoutSec = 0,
                    AllowForceAfterTimeout = false
                };
            }
            return spec with { Class = ToolClass.LocalCritical };
        }

        return spec;
    }

    public static string[] AffectedCacheCategories(string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return [];
        return toolName.Trim().ToLowerInvariant() switch
        {
            "genio_servico_alterar" => ["services", "sensors", "summary"],
            "genio_inicializacao_alterar" => ["startup", "summary"],
            "genio_registro_alterar" => ["all"],
            "genio_arquivo_quarentena" => ["disk", "summary"],
            "genio_reparo_windows" => ["all"],
            "genio_comando_livre" => ["all"],
            _ => []
        };
    }
}
