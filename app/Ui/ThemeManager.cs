using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Genio.Services;

namespace Genio.Ui;

/// <summary>
/// Gerencia os temas Escuro (padrao) e Claro com contraste AA, atualizando ThemeVariant,
/// recursos dinamicos da Application e persistencia em config.json.
/// </summary>
public static class ThemeManager
{
    public static bool IsLight { get; private set; }
    public static string CurrentTheme => IsLight ? "light" : "dark";
    public static event Action<bool>? ThemeChanged;

    public static void InitFromConfig()
    {
        try
        {
            var cfg = Paths.LoadConfig();
            Apply(cfg.Theme, persist: false);
        }
        catch
        {
            Apply("dark", persist: false);
        }
    }

    public static void Toggle()
    {
        Apply(IsLight ? "dark" : "light", persist: true);
    }

    public static void Apply(string? theme, bool persist = true)
    {
        bool light = string.Equals(theme?.Trim(), "light", StringComparison.OrdinalIgnoreCase);
        IsLight = light;
        Pal.SyncBrushes();

        var app = Application.Current;
        if (app != null)
        {
            app.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
            Pal.ApplyToResources(app.Resources);
        }

        if (persist)
        {
            try
            {
                var cfg = Paths.LoadConfig();
                Paths.SaveConfig(cfg with { Theme = light ? "light" : "dark" });
            }
            catch (Exception ex)
            {
                Paths.Log("tema: " + ex.Message);
            }
        }

        ThemeChanged?.Invoke(light);
    }
}
