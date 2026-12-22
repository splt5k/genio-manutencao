using System.Security.Cryptography;

namespace Genio.Services;

/// <summary>Estado global do atendimento em andamento (um por execucao).</summary>
public static class AppSession
{
    public static MachineInfo Machine { get; set; } = new();
    public static PcStore Store { get; set; } = null!;
    public static string? MotorPath { get; set; }
    public static string? Password { get; set; }
    public static string? SessionJson { get; set; }
    public static byte[]? VaultKey { get; set; }
    public static bool RememberOnDrive { get; set; }

    public static TurnController Turn { get; set; } = new();
    public static ExecutionGate Gate { get; set; } = new();
    public static ActionJournal? Journal { get; set; }
    public static ConversationStore? Conversations { get; set; }
    public static CostTracker Cost { get; } = new();

    /// <summary>Modo demonstracao (motor simulado): existe so em builds Debug.</summary>
    public static bool Demo =>
#if DEBUG
        Environment.GetEnvironmentVariable("GENIO_DEMO") == "1";
#else
        false;
#endif

    /// <summary>Zera e descarta segredos mantidos em memoria.</summary>
    public static void ClearSecrets()
    {
        if (VaultKey != null)
        {
            CryptographicOperations.ZeroMemory(VaultKey);
            VaultKey = null;
        }
        Password = null;
        SessionJson = null;
    }
}
