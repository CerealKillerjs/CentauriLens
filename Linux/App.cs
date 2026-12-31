using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using CentauriLens.Core;

namespace CentauriLens;

sealed class App(Instance instance, string? firstOrder) : Application
{
    readonly Settings _settings = Settings.Load();
    readonly OcrEngine _ocr = new();
    readonly TrayIcon _tray = new();
    X11.Tray? _x11Tray;
    Hotkeys _hotkeys = null!;
    List<OverlayWindow> _overlays = [];
    bool _capturing;
    UpdateWatch _updates = null!;
    UpdateWindow? _updateWindow;

    public override void Initialize()
    {
        Name = "CentauriLens";
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var lifetime = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        _hotkeys = new Hotkeys(() => Dispatcher.UIThread.Post(Capture), () => Dispatcher.UIThread.Post(UpdateTray));
        using (var icon = typeof(App).Assembly.GetManifestResourceStream("icon.png")!) _tray.Icon = new WindowIcon(new Bitmap(icon));
        _updates = new UpdateWatch(Install.Kind, _settings);
        _tray.Clicked += (_, _) => Capture();
        TrayIcon.SetIcons(this, [_tray]);
        UpdateTray();
        instance.Received += order => Dispatcher.UIThread.Post(() =>
        {
            if (order == "salir") Quit();
            else if (order == "opciones") ShowOptions();
            else Capture();
        });
        lifetime.Exit += (_, _) => { _hotkeys.Dispose(); _x11Tray?.Dispose(); };
        // Un fallo suelto no debe cerrar un programa que vive en segundo plano.
        Dispatcher.UIThread.UnhandledException += (_, e) => { e.Handled = true; Console.Error.WriteLine(e.Exception); _ = Desktop.NotifyAsync("Error: " + e.Exception.Message); };
        base.OnFrameworkInitializationCompleted();
        _ = StartAsync();
        _updates.Found += r =>
        {
            UpdateTray();
            _ = Desktop.NotifyAsync($"Ya está la versión {r.Name}. Para instalarla, haz clic aquí o elige «Actualizar» en las opciones.", ("Actualizar", () => Dispatcher.UIThread.Post(ShowUpdate)));
        };
        _ = _updates.RunAsync();
    }

    async Task StartAsync()
    {
        if (firstOrder == "opciones") ShowOptions();
        else if (firstOrder is not null) Capture();
        _ = Task.Run(Desktop.AddToMenu);
        await _hotkeys.StartAsync(_settings.Hotkey);
        UpdateTray();
        bool tray = await ShowTrayAsync();
        if (firstOrder is not null) return;
        // Sin icono a la vista, este aviso es lo único que dice que CentauriLens está en marcha.
        string options = tray ? "" : " Para las opciones, pulsa O durante el recorte.";
        if (_hotkeys.Active is null)
            await Desktop.NotifyAsync(_hotkeys.CanChoose
                ? "No he podido reservar ninguna tecla F. " + (tray ? "Haz clic en el icono del panel para capturar." : "Para capturar, abre CentauriLens otra vez desde el menú de aplicaciones.")
                : _hotkeys.Registered ? "Falta elegir la tecla: en los ajustes de atajos del sistema, asigna una (por ejemplo F7) a «Recortar la pantalla»."
                : "Este escritorio no deja reservar teclas. En sus ajustes, asigna una tecla al comando «centaurilens --capturar».");
        else
            await Desktop.NotifyAsync($"Pulsa {_hotkeys.Active} para recortar la pantalla, buscar o traducir.{options}");
    }

    // ---------- Menú ----------

    void UpdateTray()
    {
        _tray.ToolTipText = _hotkeys.Active is { } key ? $"CentauriLens ({key})" : "CentauriLens";
        _tray.Menu = Entry.Native(TrayMenu());
    }

    List<Entry> TrayMenu() =>
    [
        new(_hotkeys.Active is { } k ? $"Capturar ({k})" : "Capturar", Capture),
        Entry.Separator,
        new($"Traducir a: {Settings.LangName(_settings.TargetLang)}…", () => PopupWindow.Languages(_settings.TargetLang, code =>
        {
            SetLanguage(code);
            Tell($"Se traducirá a {Settings.LangName(code).ToLowerInvariant()}.");
        })),
        .. OptionsMenu()
    ];

    /// <summary>Sin sitio para el icono moderno se usa la bandeja clásica de X11. Devuelve si el icono queda a la vista.</summary>
    async Task<bool> ShowTrayAsync()
    {
        if (await Desktop.HasTrayAsync()) return true;
        if (Desktop.Wayland) return false;
        using var file = typeof(App).Assembly.GetManifestResourceStream("icon.png")!;
        _x11Tray = X11.Tray.Start(SkiaSharp.SKBitmap.Decode(file), () => Dispatcher.UIThread.Post(Capture),
            at => Dispatcher.UIThread.Post(() => PopupWindow.Menu(TrayMenu(), at)), async () => !await Desktop.HasTrayAsync());
        return _x11Tray is { Present: true };
    }

    /// <summary>Opciones que también salen en la ventana de recorte, porque hay escritorios sin iconos en el panel.</summary>
    List<Entry> OptionsMenu()
    {
        var menu = new List<Entry>();
        if (_hotkeys.CanChoose)
            menu.Add(new("Tecla de captura", null, false, Hotkeys.Choices.Select(f => new Entry($"F{f}", () => ChooseKey(f), _hotkeys.Active == $"F{f}")).ToList()));
        menu.Add(new("Iniciar con la sesión", ToggleRunAtLogin, Desktop.RunAtLogin));
        menu.Add(Entry.Separator);
        menu.Add(new(_updates.Pending is { } r ? $"Actualizar a la versión {r.Name}…" : "Buscar actualizaciones", ShowUpdate));
        menu.Add(new("Buscarlas cada día", ToggleCheckUpdates, _settings.CheckUpdates));
        menu.Add(Entry.Separator);
        menu.Add(new("Salir de CentauriLens", Quit));
        return menu;
    }

    void ToggleRunAtLogin()
    {
        bool wanted = !Desktop.RunAtLogin;
        Desktop.RunAtLogin = wanted;
        UpdateTray();
        Tell(Desktop.RunAtLogin != wanted ? "No se pudo cambiar el inicio con la sesión."
            : wanted ? "CentauriLens se abrirá al iniciar la sesión." : "CentauriLens ya no se abrirá al iniciar la sesión.");
    }

    void ToggleCheckUpdates()
    {
        _settings.CheckUpdates = !_settings.CheckUpdates;
        _settings.Save();
        UpdateTray();
        Tell(_settings.CheckUpdates ? "Se buscarán versiones nuevas cada día." : "Ya no se buscarán versiones nuevas cada día.");
    }

    void ShowUpdate()
    {
        CloseOverlays(); // taparía la ventana
        if (_updateWindow is not null) { _updateWindow.Activate(); return; }
        _updateWindow = new UpdateWindow(_updates, Quit);
        _updateWindow.Closed += (_, _) => { _updateWindow = null; UpdateTray(); };
        _updateWindow.Show();
        _updateWindow.Activate();
    }

    /// <summary>Confirma un cambio en la ventana de recorte, que taparía una notificación, o con una notificación si está cerrada.</summary>
    void Tell(string text)
    {
        if (_overlays.Count == 0) _ = Desktop.NotifyAsync(text);
        else (_overlays.FirstOrDefault(o => o.IsActive) ?? _overlays[0]).SetStatus(text);
    }

    void SetLanguage(string code)
    {
        _settings.TargetLang = code;
        _settings.Save();
        UpdateTray();
    }

    async void ChooseKey(int f)
    {
        if (await _hotkeys.ChooseAsync(f))
        {
            _settings.Hotkey = $"F{f}";
            _settings.Save();
            UpdateTray();
            Tell($"Tecla de captura: F{f}.");
        }
        else Tell($"F{f} la está usando otro programa. Elige otra tecla.");
    }

    void Quit()
    {
        CloseOverlays();
        ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Shutdown();
    }

    // ---------- Captura ----------

    async void Capture()
    {
        if (_overlays.Count > 0) CloseOverlays();
        else await OpenAsync();
    }

    async void ShowOptions()
    {
        if (_overlays.Count == 0) await OpenAsync();
        _overlays.FirstOrDefault()?.ShowOptions();
    }

    async Task OpenAsync()
    {
        if (_capturing) return;
        _capturing = true;
        try
        {
            var shot = await ScreenCapture.TakeAsync();
            if (shot is null)
            {
                await Desktop.NotifyAsync("El escritorio no ha permitido capturar la pantalla. Si te pide permiso, acéptalo y vuelve a probar.");
                return;
            }
            _ = _ocr.WarmUpAsync(); // carga el OCR mientras se elige la zona
            var first = new OverlayWindow(shot, _settings, _ocr);
            var screens = first.Screens.All.OrderByDescending(s => s.IsPrimary).Take(Desktop.PlacesWindows ? 1 : int.MaxValue).ToList();
            _overlays = [first, .. screens.Skip(1).Select(_ => new OverlayWindow(shot, _settings, _ocr))];
            int open = _overlays.Count;
            foreach (var (o, screen) in _overlays.Zip(screens))
            {
                o.CloseAll = CloseOverlays;
                o.Others = () => _overlays.Where(x => x != o);
                o.SetLanguage = SetLanguage;
                o.OptionsMenu = OptionsMenu;
                o.Closed += (_, _) =>
                {
                    // Alt+F4 o el gestor de ventanas cierran solo una y sin pasar por CloseOverlays.
                    if (_overlays.Remove(o)) CloseOverlays();
                    if (--open == 0) shot.Dispose();
                };
                o.ShowOn(screen);
            }
        }
        finally { _capturing = false; }
    }

    void CloseOverlays()
    {
        var all = _overlays;
        _overlays = [];
        foreach (var o in all) o.Close();
    }
}
