using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Genio.Services;

namespace Genio.Ui;

/// <summary>Anexos no chat: botão Anexar, Ctrl+V (imagem ou arquivos) e arrastar e soltar.</summary>
public sealed partial class MainWindow
{
    private sealed record Attachment(string Path, string Name, bool IsImage, Bitmap? Thumb);
    private readonly List<Attachment> _attachments = new();
    private readonly WrapPanel _attachBar = new() { IsVisible = false, Orientation = Orientation.Horizontal };
    private const long MaxAttachBytes = 100L * 1024 * 1024;
    private static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };

    // O Gênio roda como Administrador; o Windows (UIPI) bloqueia soltar arquivos vindos do Explorer comum numa janela elevada.
    // Estas mensagens precisam ser liberadas explicitamente para o arrastar funcionar.
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr changeInfo);

    private void EnableElevatedDrop()
    {
        try
        {
            var h = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (h == IntPtr.Zero) return;
            foreach (uint msg in new uint[] { 0x233 /*WM_DROPFILES*/, 0x4A /*WM_COPYDATA*/, 0x49 /*WM_COPYGLOBALDATA*/ })
                ChangeWindowMessageFilterEx(h, msg, 1 /*MSGFLT_ALLOW*/, IntPtr.Zero);
        }
        catch (Exception ex) { Paths.Log("drop admin: " + ex.Message); }
    }

    private void SetupAttachments()
    {
        EnableElevatedDrop();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            var files = e.DataTransfer.TryGetFiles();
            if (files == null) { SetStatus("Só consigo anexar arquivos."); return; }
            foreach (var f in files) { var p = f.TryGetLocalPath(); if (p != null) await AddAttachmentFileAsync(p); }
        });
    }

    private async Task PickFilesAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Anexar ao chat", AllowMultiple = true });
            foreach (var f in files) { var p = f.TryGetLocalPath(); if (p != null) await AddAttachmentFileAsync(p); }
        }
        catch (Exception ex) { SetStatus("Não consegui abrir o seletor: " + ex.Message); }
    }

    private string AttachDir()
    {
        string d = System.IO.Path.Combine(Paths.PcDir(AppSession.Machine.MachineId), "anexos");
        Directory.CreateDirectory(d);
        return d;
    }

    private static string UniqueName(string dir, string name)
    {
        string stem = System.IO.Path.GetFileNameWithoutExtension(name), ext = System.IO.Path.GetExtension(name);
        string safe = string.Concat(stem.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return $"{DateTime.Now:yyyyMMdd_HHmmss}_{safe}{ext}";
    }

    private async Task AddAttachmentFileAsync(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) { SetStatus("Pasta não pode ser anexada; anexe os arquivos."); return; }
            if (fi.Length > MaxAttachBytes) { SetStatus($"“{fi.Name}” passa de 100 MB e não foi anexado."); return; }
            string dest = System.IO.Path.Combine(AttachDir(), UniqueName(AttachDir(), fi.Name));
            await Task.Run(() => File.Copy(path, dest, false));
            bool img = ImageExt.Contains(fi.Extension.ToLowerInvariant());
            Bitmap? thumb = null;
            if (img) { try { using var s = File.OpenRead(dest); thumb = Bitmap.DecodeToWidth(s, 96); } catch { } }
            _attachments.Add(new Attachment(dest, fi.Name, img, thumb));
            RefreshAttachBar();
        }
        catch (Exception ex) { SetStatus("Não consegui anexar: " + ex.Message); }
    }

    private async Task AddAttachmentBitmapAsync(Bitmap bmp, string name)
    {
        try
        {
            string dest = System.IO.Path.Combine(AttachDir(), UniqueName(AttachDir(), name));
            await Task.Run(() => { using var fs = File.Create(dest); bmp.Save(fs); });
            Bitmap? thumb = null;
            try { using var s = File.OpenRead(dest); thumb = Bitmap.DecodeToWidth(s, 96); } catch { }
            _attachments.Add(new Attachment(dest, name, true, thumb));
            RefreshAttachBar();
        }
        catch (Exception ex) { SetStatus("Não consegui anexar a imagem: " + ex.Message); }
    }

    /// <summary>Ctrl+V: se a área de transferência tem imagem ou arquivos, anexa; texto segue o caminho normal. Devolve true se tratou.</summary>
    private async Task<bool> PasteAsync()
    {
        try
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb == null) return false;
            using var data = await cb.TryGetDataAsync();
            if (data == null) return false;
            var files = await data.TryGetFilesAsync();
            if (files != null && files.Count() > 0)
            {
                foreach (var f in files) { var p = f.TryGetLocalPath(); if (p != null) await AddAttachmentFileAsync(p); }
                return true;
            }
            var bmp = await data.TryGetBitmapAsync();
            if (bmp != null) { await AddAttachmentBitmapAsync(bmp, "imagem-colada.png"); return true; }
        }
        catch (Exception ex) { Paths.Log("colar: " + ex.Message); }
        return false;
    }

    private void RefreshAttachBar()
    {
        _attachBar.Children.Clear();
        _attachBar.IsVisible = _attachments.Count > 0;
        foreach (var a in _attachments.ToList())
        {
            var inner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (a.Thumb != null) inner.Children.Add(new Image { Source = a.Thumb, Height = 34, Stretch = Stretch.Uniform });
            inner.Children.Add(new TextBlock { Text = (a.IsImage ? "" : "📄 ") + a.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis });
            var x = new Button { Content = "✕", Classes = { "ghost" }, Padding = new Thickness(6, 0), FontSize = 11, MinHeight = 0, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(x, "Remover anexo");
            var aa = a;
            x.Click += (_, _) => { _attachments.Remove(aa); RefreshAttachBar(); };
            inner.Children.Add(x);
            _attachBar.Children.Add(new Border
            {
                Child = inner, Padding = new Thickness(8, 4), Margin = new Thickness(0, 0, 8, 6), CornerRadius = new CornerRadius(8),
                Background = Pal.B(Pal.Elevated), BorderBrush = Pal.B(Pal.Border), BorderThickness = new Thickness(1)
            });
        }
    }

    /// <summary>Texto extra para a IA e o que aparece no chat, e esvazia a lista.</summary>
    private (string forAi, string forDisplay) TakeAttachments(string text)
    {
        if (_attachments.Count == 0) return ("", "");
        var list = _attachments.ToList(); _attachments.Clear(); RefreshAttachBar();
        string ai = "\n\n[Arquivos anexados pelo técnico. Abra e leia com suas ferramentas (para imagens, visualize-as e descreva o que importa):\n"
            + string.Join("\n", list.Select(a => $"- {a.Path}" + (a.IsImage ? " (imagem)" : ""))) + "]";
        string show = "\n" + string.Join("\n", list.Select(a => (a.IsImage ? "🖼 " : "📎 ") + a.Name));
        return (ai, show);
    }
}
