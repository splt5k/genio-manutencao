namespace Genio.Services;

/// <summary>
/// Utilitarios para preparar a pasta portatil antes da ejecao segura do pendrive.
/// </summary>
public static class SafeEject
{
    public static bool IsRemovableDrive(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return false;
            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Removable;
        }
        catch
        {
            return false;
        }
    }

    public static string DescribeDrive(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return path;
            var drive = new DriveInfo(root);
            string label = drive.IsReady && !string.IsNullOrWhiteSpace(drive.VolumeLabel)
                ? $" ({drive.VolumeLabel})"
                : "";
            string kind = drive.DriveType == DriveType.Removable ? "unidade removivel" : drive.DriveType.ToString().ToLowerInvariant();
            return $"{drive.Name}{label} - {kind}";
        }
        catch
        {
            return path;
        }
    }

    /// <summary>Executa limpeza final, remove temporarios locais e libera a trava da pasta.</summary>
    public static (bool ok, string message) PrepareForEject(Action? cleanup = null)
    {
        string? cleanupError = null;
        try
        {
            cleanup?.Invoke();
        }
        catch (Exception ex)
        {
            cleanupError = ex.Message;
            Paths.Log("safe eject cleanup: " + ex.Message);
        }

        try
        {
            TempCleanup.CleanLocalTmp();
        }
        catch (Exception ex)
        {
            Paths.Log("safe eject tmp: " + ex.Message);
        }

        Paths.ReleaseInstanceLock();

        string driveDesc = DescribeDrive(Paths.AppDir);
        bool removable = IsRemovableDrive(Paths.AppDir);

        if (cleanupError != null)
        {
            return (false, $"A trava foi liberada, mas houve erro na limpeza: {cleanupError}. Revise antes de remover {driveDesc}.");
        }

        if (removable)
        {
            return (true, $"Pronto para ejecao. Feche o programa e use o icone 'Remover hardware com seguranca' na barra de tarefas para ejetar {driveDesc}.");
        }

        return (true, $"Limpeza concluida e trava liberada em {driveDesc}.");
    }
}
