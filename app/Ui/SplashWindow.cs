using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Genio.Ui;

/// <summary>Primeira coisa que o usuário vê: feedback instantâneo enquanto o Gênio se prepara.</summary>
public sealed class SplashWindow : Window
{
    private readonly TextBlock _status;
    private readonly ProgressBar _bar;
    private readonly Spinner _spin;
    private readonly TextBlock _title;

    public SplashWindow()
    {
        Width = 560; Height = 340;
        CanResize = false;
        SystemDecorations = SystemDecorations.None;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        ShowInTaskbar = true;
        Title = "Gênio da Manutenção";
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://GenioManutencao/Assets/app.ico")));

        _spin = new Spinner { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center };
        _title = new TextBlock
        {
            Text = "Gênio da Manutenção", FontSize = 26, FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _status = new TextBlock
        {
            Text = "Iniciando…", Foreground = Pal.B(Pal.Muted), HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 440, MinHeight = 36
        };
        _bar = new ProgressBar { IsIndeterminate = true, Width = 300, Foreground = Pal.B(Pal.Gold), HorizontalAlignment = HorizontalAlignment.Center };

        var logoHost = new Grid { Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center };
        logoHost.Children.Add(new Logo());

        var stack = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(logoHost);
        stack.Children.Add(_title);
        stack.Children.Add(new TextBlock { Text = "Diagnóstico e reparo com IA, direto do pendrive", Classes = { "muted" }, HorizontalAlignment = HorizontalAlignment.Center });
        stack.Children.Add(new Border { Height = 6 });
        stack.Children.Add(_spin);
        stack.Children.Add(_status);
        stack.Children.Add(_bar);

        Content = new Border
        {
            Margin = new Thickness(12),
            CornerRadius = new CornerRadius(20),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#121823"), 0), new GradientStop(Color.Parse("#0B0F16"), 1) }
            },
            BorderBrush = Pal.B("#2A3548"), BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 8 40 0 #99000000"),
            Child = stack
        };
        PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
    }

    public void Step(string text, double? pct) => Dispatcher.UIThread.Post(() =>
    {
        _status.Text = text;
        if (pct is double p) { _bar.IsIndeterminate = false; _bar.Value = p; _bar.Minimum = 0; _bar.Maximum = 100; }
        else _bar.IsIndeterminate = true;
    });

    public void Fail(string text) => Dispatcher.UIThread.Post(() =>
    {
        _status.Text = text; _status.Foreground = Pal.B(Pal.Bad);
        _bar.IsVisible = false; _spin.IsVisible = false;
        var close = new Button { Content = "Fechar", Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Environment.Exit(1);
        ((StackPanel)((Border)Content!).Child!).Children.Add(close);
    });
}
