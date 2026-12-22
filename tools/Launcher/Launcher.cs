using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

[assembly: AssemblyTitle("Genio da Manutencao")]
[assembly: AssemblyProduct("Genio da Manutencao")]
[assembly: AssemblyDescription("Inicializador portatil do Genio da Manutencao")]
// AssemblyVersion/AssemblyFileVersion são gerados pelo build.ps1 a partir do Genio.csproj.

namespace Genio.Launcher
{
    internal static class Program
    {
        private const uint MbIconError = 0x00000010;
        private const string Title = "G\u00eanio da Manuten\u00e7\u00e3o";

        private static readonly string[] CliFlags = new string[]
        {
            "--mcp",
            "--selftest",
            "--voicetest",
            "--ctxdump"
        };

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
        private static extern int MessageBoxW(IntPtr hWnd, string lpText, string lpCaption, uint uType);

        [STAThread]
        private static int Main(string[] args)
        {
            string rootDir = ResolveRootDir();
            string target = Path.Combine(Path.Combine(rootDir, "app"), "GenioManutencao.exe");
            bool isCli = HasCliFlag(args);

            if (!File.Exists(target))
            {
                ReportError(
                    isCli,
                    "Arquivo n\u00e3o encontrado: " + target + "\r\nExtraia a pasta completa antes de abrir o aplicativo.");
                return 1;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(target);
                psi.Arguments = BuildArguments(args);
                psi.WorkingDirectory = rootDir;
                psi.UseShellExecute = false;
                psi.EnvironmentVariables["GENIO_ROOT_DIR"] = rootDir;

                Process proc = Process.Start(psi);
                if (proc == null)
                {
                    ReportError(isCli, "N\u00e3o foi poss\u00edvel iniciar o aplicativo.");
                    return 1;
                }

                if (isCli)
                {
                    using (proc)
                    {
                        proc.WaitForExit();
                        return proc.ExitCode;
                    }
                }

                proc.Dispose();
                return 0;
            }
            catch (Exception ex)
            {
                ReportError(isCli, "Falha ao iniciar o aplicativo: " + ex.Message);
                return 1;
            }
        }

        private static string ResolveRootDir()
        {
            string location = Assembly.GetExecutingAssembly().Location;
            if (!string.IsNullOrEmpty(location))
            {
                string dir = Path.GetDirectoryName(location);
                if (!string.IsNullOrEmpty(dir))
                {
                    return dir;
                }
            }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        private static bool HasCliFlag(string[] args)
        {
            if (args == null)
            {
                return false;
            }
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.IsNullOrEmpty(arg))
                {
                    continue;
                }
                for (int j = 0; j < CliFlags.Length; j++)
                {
                    if (string.Equals(arg, CliFlags[j], StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static string BuildArguments(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(' ');
                }
                AppendQuotedArgument(sb, args[i] ?? string.Empty);
            }
            return sb.ToString();
        }

        private static void AppendQuotedArgument(StringBuilder sb, string arg)
        {
            if (arg.Length == 0)
            {
                sb.Append("\"\"");
                return;
            }

            bool needsQuotes = false;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\v' || c == '"')
                {
                    needsQuotes = true;
                    break;
                }
            }

            if (!needsQuotes)
            {
                sb.Append(arg);
                return;
            }

            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }

            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            sb.Append('"');
        }

        private static void ReportError(bool isCli, string message)
        {
            if (isCli)
            {
                try
                {
                    Console.Error.WriteLine(message);
                    Console.Error.Flush();
                }
                catch
                {
                }
            }
            else
            {
                try
                {
                    MessageBoxW(IntPtr.Zero, message, Title, MbIconError);
                }
                catch
                {
                }
            }
        }
    }
}
