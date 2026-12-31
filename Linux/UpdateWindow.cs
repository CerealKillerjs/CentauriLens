using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CentauriLens.Core;

namespace CentauriLens;

/// <summary>Busca la última versión, la ofrece y enseña cómo avanza la descarga.</summary>
sealed class UpdateWindow : Window
{
    readonly UpdateWatch _updates;
    readonly Action _exit;
    readonly CancellationTokenSource _cancel = new();
    readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
    readonly SelectableTextBlock _text = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
    readonly ProgressBar _bar = new() { Maximum = 1, IsVisible = false };
    readonly Button _yes = new() { Background = Brush.Parse("#8AB4F8"), Foreground = Brush.Parse("#202124") }, _no = new();
    readonly Button _news = new() { Content = "Ver novedades", Background = Brushes.Transparent, Foreground = Brush.Parse("#8AB4F8"), IsVisible = false };
    Action? _action;

    public UpdateWindow(UpdateWatch updates, Action exit)
    {
        (_updates, _exit) = (updates, exit);
        Title = "Actualizar CentauriLens";
        using (var icon = typeof(UpdateWindow).Assembly.GetManifestResourceStream("icon.png")!) Icon = new WindowIcon(new Bitmap(icon));
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brush.Parse("#202124");
        _yes.Click += (_, _) => _action?.Invoke();
        _no.Click += (_, _) => Close();
        _news.Click += (_, _) => Desktop.OpenUrl(Page);
        KeyDown += (_, e) => { if (e.Key == Key.Escape && _no.IsEnabled) Close(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _yes, _no } };
        DockPanel.SetDock(buttons, Dock.Right);
        Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 12,
            Children = { _title, _text, _bar, new DockPanel { LastChildFill = false, Children = { buttons, _news } } }
        };
        Opened += (_, _) => _ = CheckAsync();
        // A medio instalar no se puede cancelar: la ventana se cierra sola al terminar.
        Closing += (_, e) => e.Cancel = !_no.IsEnabled && !e.IsProgrammatic;
        Closed += (_, _) => _cancel.Cancel();
    }

    string Page => _updates.Pending?.Page ?? Updater.ReleasesPage;

    void Set(string title, string text, string no = "Cerrar", string? yes = null, Action? action = null)
    {
        (_title.Text, _text.Text, _no.Content, _action) = (title, text, no, action);
        _yes.Content = yes;
        _yes.IsVisible = yes is not null;
        _bar.IsVisible = false;
        if (yes is not null) _yes.Focus();
    }

    async Task CheckAsync()
    {
        string have = $"Tienes la versión {Updater.Short(Updater.Current)}.";
        Set("Buscando actualizaciones…", have);
        try
        {
            var latest = await _updates.CheckAsync(_cancel.Token);
            _news.IsVisible = _updates.Pending is not null;
            if (latest.Version <= Updater.Current) Set("Ya tienes la última versión", have);
            else if (latest.File is { } file)
                Set($"Versión {latest.Name} disponible", $"{have} Se descargarán {file.Size / 1048576} MB y CentauriLens se cerrará y volverá a abrirse solo. Tus ajustes se conservan."
                    + (_updates.Kind == PackageKind.Deb ? " El sistema te pedirá la contraseña para instalarla." : ""),
                    "Más tarde", "Actualizar ahora", () => _ = UpdateAsync(file));
            else if (_updates.Pending is null) Set($"Versión {latest.Name} en camino", $"{have} La nueva ya está publicada, pero todavía le falta el archivo para tu instalación. Vuelve a probar más tarde.");
            else Set($"Versión {latest.Name} disponible", $"{have} Esta copia no se puede actualizar sola. Descarga la nueva desde GitHub.", "Más tarde", "Abrir GitHub", () => Desktop.OpenUrl(Page));
        }
        catch (Exception e) { Fail(e, () => _ = CheckAsync()); }
    }

    async Task UpdateAsync(ReleaseFile file)
    {
        Set("Descargando…", "Puedes seguir usando CentauriLens mientras tanto.", "Cancelar");
        _bar.Value = 0;
        _bar.IsVisible = true;
        try
        {
            await Install.UpdateAsync(file, new Progress<double>(p => _bar.Value = p), () =>
            {
                Set("Instalando…", "CentauriLens se abrirá solo cuando termine.");
                _no.IsEnabled = false;
            }, _cancel.Token);
            _exit();
        }
        catch (Exception e)
        {
            _no.IsEnabled = true;
            Fail(e, () => _ = UpdateAsync(file));
        }
    }

    void Fail(Exception e, Action again)
    {
        if (_cancel.IsCancellationRequested) return;
        Set("No se pudo actualizar", Updater.Explain(e), "Cerrar", "Reintentar", again);
    }
}
