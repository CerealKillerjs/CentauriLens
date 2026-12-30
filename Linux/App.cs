using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using CentauriLens.Core;

namespace CentauriLens;

sealed class App(Instance instance, bool captureNow) : Application
{
    readonly Settings _settings = Settings.Load();
    readonly OcrEngine _ocr = new();
    readonly TrayIcon _tray = new();
    Hotkeys _hotkeys = null!;
    List<OverlayWindow> _overlays = [];
    bool _capturing;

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
        _tray.Clicked += (_, _) => Capture();
        TrayIcon.SetIcons(this, [_tray]);
        UpdateTray();
        instance.Received += order => Dispatcher.UIThread.Post(() => { if (order == "salir") Quit(); else Capture(); });
        lifetime.Exit += (_, _) => _hotkeys.Dispose();
        // Un fallo suelto no debe cerrar un programa que vive en segundo plano.
        Dispatcher.UIThread.UnhandledException += (_, e) => { e.Handled = true; Console.Error.WriteLine(e.Exception); _ = Desktop.NotifyAsync("Error: " + e.Exception.Message); };
        base.OnFrameworkInitializationCompleted();
        _ = StartAsync();
    }

    async Task StartAsync()
    {
        if (captureNow) Capture();
        _ = Task.Run(Desktop.AddToMenu);
        await _hotkeys.StartAsync(_settings.Hotkey);
        UpdateTray();
        if (captureNow) return;
        if (_hotkeys.Active is null)
            await Desktop.NotifyAsync(_hotkeys.CanChoose
                ? "No he podido reservar ninguna tecla F. Haz clic en el icono del panel para capturar."
                : _hotkeys.Registered ? "Falta elegir la tecla: en los ajustes de atajos del sistema, asigna una (por ejemplo F7) a «Recortar la pantalla»."
                : "Este escritorio no deja reservar teclas. En sus ajustes, asigna una tecla al comando «centaurilens --capturar».");
        else if (!_settings.Welcomed || (_settings.Hotkey is { } wanted && wanted != _hotkeys.Active))
            await Desktop.NotifyAsync($"Pulsa {_hotkeys.Active} para recortar la pantalla, buscar o traducir.");
        _settings.Welcomed = true;
        _settings.Save();
    }

    // ---------- Menú ----------

    void UpdateTray()
    {
        _tray.ToolTipText = _hotkeys.Active is { } key ? $"CentauriLens ({key})" : "CentauriLens";
        _tray.Menu = Entry.Native(
        [
            new(_hotkeys.Active is { } k ? $"Capturar ({k})" : "Capturar", Capture),
            Entry.Separator,
            new("Traducir a", null, false, Settings.LanguageMenu(_settings.TargetLang, SetLanguage)),
            .. OptionsMenu()
        ]);
    }

    /// <summary>Opciones que también salen en la ventana de recorte, porque hay escritorios sin iconos en el panel.</summary>
    List<Entry> OptionsMenu()
    {
        var menu = new List<Entry>();
        if (_hotkeys.CanChoose)
            menu.Add(new("Tecla de captura", null, false, Hotkeys.Choices.Select(f => new Entry($"F{f}", () => ChooseKey(f), _hotkeys.Active == $"F{f}")).ToList()));
        menu.Add(new("Iniciar con la sesión", () => { Desktop.RunAtLogin = !Desktop.RunAtLogin; UpdateTray(); }, Desktop.RunAtLogin));
        menu.Add(Entry.Separator);
        menu.Add(new("Salir de CentauriLens", Quit));
        return menu;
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
        }
        else await Desktop.NotifyAsync($"F{f} la está usando otro programa. Elige otra tecla.");
    }

    void Quit()
    {
        CloseOverlays();
        ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Shutdown();
    }

    // ---------- Captura ----------

    async void Capture()
    {
        if (_overlays.Count > 0) { CloseOverlays(); return; }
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
                o.LanguageMenu = pick => Settings.LanguageMenu(_settings.TargetLang, code => { SetLanguage(code); pick(); });
                o.OptionsMenu = OptionsMenu;
                o.Closed += (_, _) => { if (--open == 0) shot.Dispose(); };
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
