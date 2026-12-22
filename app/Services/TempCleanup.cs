namespace Genio.Services;

/// <summary>
/// Limpeza dos arquivos temporarios locais dentro de .\data\tmp.
/// </summary>
public static class TempCleanup
{
    public static void CleanLocalTmp() => Paths.CleanTmp();

    /// <summary>Wrapper de compatibilidade: agora limpa apenas .\data\tmp (sem extracao em %TEMP%\.net\).</summary>
    public static void ScheduleAfterExit() => CleanLocalTmp();
}
