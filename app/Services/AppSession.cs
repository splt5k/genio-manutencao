namespace Genio.Services;

/// <summary>Estado global do atendimento em andamento (um por execução).</summary>
public static class AppSession
{
    public static MachineInfo Machine { get; set; } = new();
    public static PcStore Store { get; set; } = null!;
    public static string? MotorPath { get; set; }
    public static string? Password { get; set; }

    /// <summary>Modo demonstração (motor simulado): existe só em builds Debug.</summary>
    public static bool Demo =>
#if DEBUG
        Environment.GetEnvironmentVariable("GENIO_DEMO") == "1";
#else
        false;
#endif
}
