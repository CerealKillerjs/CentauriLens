using CentauriLens.Core;

namespace CentauriLens;

sealed class TrayApp : ApplicationContext
{
    // Orden de preferencia cuando el usuario no ha elegido tecla.
    static readonly Keys[] Candidates = [Keys.F7, Keys.F6, Keys.F8, Keys.F9, Keys.F10, Keys.F4, Keys.F3, Keys.F2, Keys.F1, Keys.F11];

    readonly Settings _settings = Settings.Load();
    readonly OcrEngine _ocr = new();
    readonly NotifyIcon _tray;
    readonly HotkeyWindow _hotkeys;
    readonly ToolStripMenuItem _capture = new("Capturar"), _keys = new("Tecla de captura"), _langs = new("Traducir a…"), _login = new("Iniciar con Windows"),
        _update = new("Buscar actualizaciones"), _autoUpdate = new("Buscarlas cada día");
    readonly RegisteredWaitHandle _wait;
    readonly UpdateWatch _updates;
    Action? _balloonClick;
    UpdateForm? _updateForm;
    Keys _active = Keys.None;
    OverlayForm? _overlay;

    public TrayApp(EventWaitHandle signal, bool captureNow)
    {
        _hotkeys = new HotkeyWindow(Capture);
        Icon icon;
        using (var s = typeof(TrayApp).Assembly.GetManifestResourceStream("icon.ico")!) icon = new Icon(s, SystemInformation.SmallIconSize);

        _capture.Click += (_, _) => Capture();
        _login.Click += (_, _) =>
        {
            bool on = Settings.RunAtLogin = !Settings.RunAtLogin;
            Notify(on ? "CentauriLens se abrirá al iniciar Windows." : "CentauriLens ya no se abrirá al iniciar Windows.");
        };
        foreach (var k in Candidates.OrderBy(k => k))
            _keys.DropDownItems.Add(new ToolStripMenuItem(k.ToString(), null, (_, _) => ChooseKey(k)) { Tag = k });

        _langs.Click += (_, _) => LanguagePicker.Window(_settings.TargetLang, code =>
        {
            _settings.TargetLang = code;
            _settings.Save();
            Notify($"Se traducirá a {Settings.LangName(code).ToLower()}.");
        }).Show();
        _updates = new UpdateWatch(Install.Kind, _settings);
        _update.Click += (_, _) => ShowUpdate();
        _autoUpdate.Click += (_, _) => { _settings.CheckUpdates = !_settings.CheckUpdates; _settings.Save(); };
        var menu = new ContextMenuStrip();
        menu.Items.AddRange([_capture, new ToolStripSeparator(), _keys, _langs, _login, new ToolStripSeparator(), _update, _autoUpdate, new ToolStripSeparator(),
            new ToolStripMenuItem("Salir", null, (_, _) => ExitThread())]);
        menu.Opening += (_, _) =>
        {
            foreach (ToolStripMenuItem i in _keys.DropDownItems) i.Checked = (Keys)i.Tag! == _active;
            _langs.Text = $"Traducir a: {Settings.LangName(_settings.TargetLang)}…";
            _login.Checked = Settings.RunAtLogin;
            _update.Text = _updates.Pending is { } r ? $"Actualizar a la versión {r.Name}…" : "Buscar actualizaciones";
            _autoUpdate.Checked = _settings.CheckUpdates;
        };
        _tray = new NotifyIcon { Icon = icon, ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Capture(); };

        bool preferred = Enum.TryParse(_settings.Hotkey, out Keys saved) && _hotkeys.Register(saved);
        _active = preferred ? saved : Candidates.FirstOrDefault(_hotkeys.Register);
        UpdateKeyText();
        if (_active == Keys.None)
            Notify("Todas las teclas F están ocupadas por otros programas. Haz clic en este icono para capturar.");
        else if (!captureNow) // el aviso saldría en el propio recorte
            Notify($"Pulsa {_active} para recortar la pantalla, buscar o traducir.");

        var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => ui.Post(_ => Capture(), null), null, -1, false);
        if (captureNow) ui.Post(_ => Capture(), null);

        _tray.BalloonTipClicked += (_, _) => _balloonClick?.Invoke();
        _updates.Found += r => Notify($"Ya está la versión {r.Name}. Haz clic aquí para actualizar.", ShowUpdate);
        ui.Post(_ => { _ = _updates.RunAsync(); _ = Install.CleanAsync(); }, null);
    }

    void ShowUpdate()
    {
        if (_updateForm is not null) { _updateForm.Activate(); return; }
        _updateForm = new UpdateForm(_updates, ExitThread);
        _updateForm.FormClosed += (_, _) => _updateForm = null;
        _updateForm.Show();
        _updateForm.Activate();
    }

    void ChooseKey(Keys k)
    {
        if (k == _active) return;
        if (!_hotkeys.Register(k))
        {
            if (_active != Keys.None) _hotkeys.Register(_active);
            Notify($"{k} la está usando otro programa. Elige otra tecla.");
            return;
        }
        _active = k;
        _settings.Hotkey = k.ToString();
        _settings.Save();
        UpdateKeyText();
        Notify($"Ahora se recorta con {k}.");
    }

    void UpdateKeyText()
    {
        _capture.ShortcutKeyDisplayString = _active == Keys.None ? "" : _active.ToString();
        _tray.Text = _active == Keys.None ? "CentauriLens" : $"CentauriLens ({_active})";
    }

    void Notify(string text, Action? click = null)
    {
        _balloonClick = click;
        _tray.ShowBalloonTip(5000, "CentauriLens", text, ToolTipIcon.Info);
    }

    void Capture()
    {
        if (_overlay is not null) { _overlay.Close(); return; }
        var area = SystemInformation.VirtualScreen;
        var shot = new Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            using var g = Graphics.FromImage(shot);
            g.CopyFromScreen(area.Location, Point.Empty, area.Size);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            shot.Dispose();
            Notify("Windows no permite capturar la pantalla en este momento.");
            return;
        }
        _overlay = new OverlayForm(shot, area, _settings, _ocr);
        _overlay.FormClosed += (_, _) => { _overlay.Dispose(); _overlay = null; };
        _overlay.Show();
        _overlay.Activate();
        Native.SetForegroundWindow(_overlay.Handle);
        _ = _ocr.WarmUpAsync(); // carga el OCR mientras se elige la zona
    }

    protected override void ExitThreadCore()
    {
        _wait.Unregister(null);
        _overlay?.Close();
        _hotkeys.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        base.ExitThreadCore();
    }

    sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        readonly Action _pressed;
        public HotkeyWindow(Action pressed) { _pressed = pressed; CreateHandle(new CreateParams()); }
        public bool Register(Keys k)
        {
            Native.UnregisterHotKey(Handle, 1);
            return Native.RegisterHotKey(Handle, 1, Native.MOD_NOREPEAT, (uint)k);
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY) _pressed();
            base.WndProc(ref m);
        }
        public void Dispose() { Native.UnregisterHotKey(Handle, 1); DestroyHandle(); }
    }
}
