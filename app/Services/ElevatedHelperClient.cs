using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Genio.Services;

public sealed record HelperRequest(string ActionId, int SessionEpoch, string TurnId, string ToolName, string PayloadJson);
public sealed record HelperResponse(bool Ok, string StateAfterJson, string Output, int ExitCode, string? Error);

/// <summary>
/// Cliente do auxiliar elevado sob demanda (GenioHelper.exe):
/// verifica SHA-256 mantendo o arquivo travado contra escrita (anti-TOCTOU),
/// autentica via token CSPRNG em pipe nomeado único e propaga cancelamento.
/// </summary>
public static class ElevatedHelperClient
{
#if HAS_HELPER_HASH
    private static readonly string CompiledExpectedSha256 = Genio.Generated.HelperBuildInfo.Sha256;
#else
    private static readonly string CompiledExpectedSha256 = "";
#endif

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Hash SHA-256 esperado do GenioHelper.exe (permite override em testes ou injeção por build).</summary>
    public static string? ConfiguredExpectedSha256 { get; set; }

    public static string EffectiveExpectedSha256 =>
        string.IsNullOrWhiteSpace(ConfiguredExpectedSha256)
            ? CompiledExpectedSha256
            : ConfiguredExpectedSha256;

    /// <summary>
    /// Abre o executável com FileShare.Read (impedindo substituição no Windows) e compara o SHA-256
    /// em tempo constante. Quando ok=true, o caller deve manter lockedStream aberto até o auxiliar autenticar.
    /// </summary>
    public static (bool ok, FileStream? lockedStream, string actualHash, string? error) OpenAndVerifyBinary(
        string helperPath,
        string expectedSha256)
    {
        if (string.IsNullOrWhiteSpace(helperPath) || !File.Exists(helperPath))
            return (false, null, "", "Auxiliar elevado não encontrado: " + helperPath);

        FileStream? fs = null;
        try
        {
            fs = new FileStream(helperPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] hashBytes = SHA256.HashData(fs);
            fs.Position = 0;
            string actualHash = Convert.ToHexString(hashBytes).ToLowerInvariant();

            if (!TryParseSha256Hex(expectedSha256, out byte[] expectedBytes))
            {
                fs.Dispose();
                return (false, null, actualHash, "Hash SHA-256 esperado do auxiliar elevado ausente ou inválido.");
            }

            if (!CryptographicOperations.FixedTimeEquals(hashBytes, expectedBytes))
            {
                fs.Dispose();
                return (false, null, actualHash, "Hash SHA-256 do auxiliar elevado diverge do esperado.");
            }

            return (true, fs, actualHash, null);
        }
        catch (Exception ex)
        {
            fs?.Dispose();
            return (false, null, "", "Falha ao validar auxiliar elevado: " + ex.Message);
        }
    }

    public static async Task<HelperResponse> ExecuteAsync(
        HelperRequest req,
        string? helperPath = null,
        bool testModeNoUac = false,
        CancellationToken ct = default)
    {
        string path = string.IsNullOrWhiteSpace(helperPath)
            ? ResolveDefaultHelperPath()
            : helperPath;

        string expected = EffectiveExpectedSha256;
        if (string.IsNullOrWhiteSpace(expected))
            return new HelperResponse(false, "", "", 1, "Hash SHA-256 esperado do auxiliar elevado não configurado.");

        var (ok, lockedStream, _, verifyError) = OpenAndVerifyBinary(path, expected);
        if (!ok || lockedStream == null)
            return new HelperResponse(false, "", "", 1, verifyError ?? "Falha na verificação do auxiliar elevado.");

        string pipeName = "GenioHelper_" + Guid.NewGuid().ToString("N");
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        byte[] expectedTokenBytes = Encoding.UTF8.GetBytes(token);

        using var pipe = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);

        var writeLock = new SemaphoreSlim(1, 1);
        Process? proc = null;

        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(TimeSpan.FromSeconds(30));

            Task waitTask = pipe.WaitForConnectionAsync(connectCts.Token);

            var psi = new ProcessStartInfo
            {
                FileName = path,
                Arguments = $"--pipe {pipeName} --token {token}",
            };
            if (testModeNoUac)
            {
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
            }
            else
            {
                psi.UseShellExecute = true;
                psi.Verb = "runas";
            }

            try
            {
                proc = Process.Start(psi);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return new HelperResponse(false, "", "", 1223, "Elevação UAC cancelada pelo usuário.");
            }
            catch (Exception ex)
            {
                return new HelperResponse(false, "", "", 1, "Falha ao iniciar auxiliar elevado: " + ex.Message);
            }

            if (proc == null)
                return new HelperResponse(false, "", "", 1, "Não foi possível iniciar o auxiliar elevado.");

            try
            {
                await waitTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new HelperResponse(false, "", "", -1, ct.IsCancellationRequested ? "Cancelado aguardando conexão do auxiliar." : "Tempo esgotado aguardando conexão do auxiliar.");
            }

            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { NewLine = "\n", AutoFlush = true };

            // Autentica token antes de liberar o lock do binário ou enviar a requisição.
            using var authCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            authCts.CancelAfter(TimeSpan.FromSeconds(10));

            string? receivedToken;
            try
            {
                receivedToken = await reader.ReadLineAsync(authCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new HelperResponse(false, "", "", -1, "Tempo esgotado na autenticação do auxiliar elevado.");
            }

            if (receivedToken == null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(receivedToken.Trim()), expectedTokenBytes))
                return new HelperResponse(false, "", "", 3, "Token de autenticação do auxiliar elevado inválido.");

            // Autenticação concluída: já é seguro liberar o lock do arquivo.
            lockedStream.Dispose();
            lockedStream = null;

            await writeLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(req)).ConfigureAwait(false);
            }
            finally { writeLock.Release(); }

            // Propaga cancelamento ao auxiliar enviando a linha "CANCEL".
            using var reg = ct.Register(() =>
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await writeLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                        try
                        {
                            if (pipe.IsConnected)
                                await writer.WriteLineAsync("CANCEL").ConfigureAwait(false);
                        }
                        finally { writeLock.Release(); }
                    }
                    catch { /* pipe já encerrado */ }
                });
            });

            string? respLine = await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(respLine))
                return new HelperResponse(false, "", "", 3, "Auxiliar elevado encerrou sem responder.");

            try
            {
                return JsonSerializer.Deserialize<HelperResponse>(respLine, JsonOpts)
                    ?? new HelperResponse(false, "", "", 3, "Resposta nula do auxiliar elevado.");
            }
            catch (JsonException ex)
            {
                return new HelperResponse(false, "", "", 3, "Resposta JSON inválida do auxiliar elevado: " + ex.Message);
            }
        }
        finally
        {
            lockedStream?.Dispose();
            writeLock.Dispose();
            proc?.Dispose();
        }
    }

    private static string ResolveDefaultHelperPath()
    {
        string[] candidates =
        {
            Path.Combine(Paths.BinDir, "GenioHelper.exe"),
            Path.Combine(Paths.AppDir, "app", "GenioHelper.exe"),
            Path.Combine(Paths.AppDir, "GenioHelper.exe")
        };

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return candidates[0];
    }

    private static bool TryParseSha256Hex(string? hex, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string trimmed = hex.Trim();
        if (trimmed.Length != 64) return false;
        try
        {
            bytes = Convert.FromHexString(trimmed);
            return bytes.Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
