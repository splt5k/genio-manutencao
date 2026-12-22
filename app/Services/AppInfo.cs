namespace Genio.Services;

/// <summary>Versão do app. A fonte única é <c>&lt;Version&gt;</c> no Genio.csproj.</summary>
public static class AppInfo
{
    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "?";
}
