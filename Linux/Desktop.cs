using System.Diagnostics;
using System.Text.RegularExpressions;
using Tmds.DBus.Protocol;

namespace CentauriLens;

/// <summary>Lo que cambia de un escritorio a otro: sesión, inicio automático, avisos y portales.</summary>
static class Desktop
{
    public const string AppId = "io.github.cerealkillerjs.CentauriLens";

    static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string ConfigHome => Env("XDG_CONFIG_HOME") ?? Path.Combine(Home, ".config");
    public static string CacheHome => Env("XDG_CACHE_HOME") ?? Path.Combine(Home, ".cache");
    static string DataHome => Env("XDG_DATA_HOME") ?? Path.Combine(Home, ".local/share");

    public static bool Wayland { get; } = Env("WAYLAND_DISPLAY") is not null || Env("XDG_SESSION_TYPE") == "wayland";
    static readonly string[] Names = (Env("XDG_CURRENT_DESKTOP") ?? "").Split(':');
    public static bool Gnome { get; } = Names.Any(d => d is "GNOME" or "Unity");
    /// <summary>Sway, Hyprland y similares abren toda ventana en el monitor activo, sin atender al que se les pide.</summary>
    public static bool PlacesWindows { get; } = Wayland && !Gnome && !Names.Contains("KDE");

    /// <summary>Con qué se abre CentauriLens: en una AppImage, el propio archivo y no su contenido, que cambia de sitio.</summary>
    public static string Executable => Env("APPIMAGE") ?? Environment.ProcessPath!;

    // ---------- Inicio automático y menú de aplicaciones ----------

    static string AutostartFile => Path.Combine(ConfigHome, "autostart", AppId + ".desktop");

    public static bool RunAtLogin
    {
        get => File.Exists(AutostartFile);
        set
        {
            try { if (value) WriteEntry(AutostartFile, "X-GNOME-Autostart-enabled=true\n"); else File.Delete(AutostartFile); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>El lanzador del paquete instalado, si lo hay.</summary>
    static bool Installed => (Env("XDG_DATA_DIRS") ?? "/usr/local/share:/usr/share").Split(':')
        .Any(d => d.Length > 0 && File.Exists(Path.Combine(d, "applications", AppId + ".desktop")));

    /// <summary>
    /// Una AppImage no se instala: se apunta ella misma en el menú de aplicaciones. Además, algunos
    /// escritorios solo recuerdan los permisos de los programas que están en ese menú.
    /// </summary>
    public static void AddToMenu()
    {
        string launcher = Path.Combine(DataHome, "applications", AppId + ".desktop");
        try
        {
            // El inicio automático apunta a un archivo concreto: se corrige si ya no está.
            if (RunAtLogin && !File.Exists(Target(AutostartFile))) RunAtLogin = true;
            if (Installed)
            {
                // Un lanzador de la AppImage taparía al del paquete, que es el que se actualiza con el sistema.
                if (File.Exists(launcher) && File.ReadAllText(launcher).Contains(Signature)) File.Delete(launcher);
                return;
            }
            if (Env("APPIMAGE") is null) return;
            string icon = Path.Combine(DataHome, "icons/hicolor/256x256/apps", AppId + ".png");
            Directory.CreateDirectory(Path.GetDirectoryName(icon)!);
            using (var from = typeof(Desktop).Assembly.GetManifestResourceStream("icon.png")!)
            using (var to = File.Create(icon)) from.CopyTo(to);
            WriteEntry(launcher, "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Comienzo de los lanzadores escritos aquí: los del paquete, o los que haya hecho el usuario, no lo llevan.
    const string Signature = "Comment=Recorta la pantalla para buscar o traducir\nExec=\"";

    /// <summary>El programa al que apunta un lanzador escrito por WriteEntry.</summary>
    static string? Target(string path)
    {
        var m = Regex.Match(File.ReadAllText(path), "^Exec=\"(.*)\"$", RegexOptions.Multiline);
        return m.Success ? Regex.Replace(m.Groups[1].Value, @"\\\\(\\\\|.)", c => c.Groups[1].Value[..1]).Replace("%%", "%") : null;
    }

    static void WriteEntry(string path, string extra)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // En Exec van entre comillas y con estos signos escapados dos veces: una por Exec y otra por ser una cadena.
        string exe = Executable.Replace("%", "%%");
        foreach (var c in new[] { "\\", "\"", "`", "$" }) exe = exe.Replace(c, "\\\\" + (c == "\\" ? "\\\\" : c));
        File.WriteAllText(path, $"[Desktop Entry]\nType=Application\nName=CentauriLens\n{Signature}{exe}\"\nIcon={AppId}\nTerminal=false\nCategories=Utility;\nStartupNotify=false\nStartupWMClass={AppId}\n{extra}");
    }

    // ---------- Programas externos ----------

    /// <summary>Ejecuta un programa y devuelve lo que escribe, o null si falla o no existe.</summary>
    public static async Task<string?> RunAsync(string program, params string[] args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(program, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { p.Kill(); return null; }
            return p.ExitCode == 0 ? await output : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    public static void OpenUrl(string url)
    {
        using var p = Process.Start(new ProcessStartInfo("xdg-open", [url]) { RedirectStandardOutput = true, RedirectStandardError = true });
    }

    // ---------- D-Bus ----------

    static readonly SemaphoreSlim ClickGate = new(1, 1);
    static readonly Dictionary<uint, Action> Clicks = []; // avisos con botón que siguen a la vista
    static bool _listening;

    /// <summary>Enseña un aviso. Con un botón, lo atiende también si se hace clic en el propio aviso.</summary>
    public static async Task NotifyAsync(string text, (string Label, Action Click)? button = null)
    {
        try
        {
            var bus = await BusAsync();
            if (button is not null) await ListenAsync(bus);
            uint id = await bus.CallMethodAsync(Message(bus), (Message m, object? _) => m.GetBodyReader().ReadUInt32(), null);
            if (button is { } b) lock (Clicks) Clicks[id] = b.Click;
        }
        catch (Exception e) when (e is DBusExceptionBase or InvalidOperationException or IOException) { Console.Error.WriteLine(text); }

        MessageBuffer Message(DBusConnection bus)
        {
            using var w = bus.GetMessageWriter();
            w.WriteMethodCallHeader("org.freedesktop.Notifications", "/org/freedesktop/Notifications", "org.freedesktop.Notifications", "Notify", "susssasa{sv}i");
            w.WriteString("CentauriLens"); w.WriteUInt32(0); w.WriteString(AppId); w.WriteString("CentauriLens"); w.WriteString(text);
            w.WriteArray(button is { } b ? ["default", b.Label, "action", b.Label] : Array.Empty<string>());
            w.WriteDictionary(new Dictionary<string, VariantValue> { ["desktop-entry"] = AppId });
            w.WriteInt32(6000);
            return w.CreateMessage();
        }
    }

    static async Task ListenAsync(DBusConnection bus)
    {
        await ClickGate.WaitAsync();
        try
        {
            if (_listening) return;
            await bus.WatchSignalAsync("org.freedesktop.Notifications", "/org/freedesktop/Notifications", "org.freedesktop.Notifications", "ActionInvoked",
                (Message m, object? _) => m.GetBodyReader().ReadUInt32(),
                (Exception? e, uint id) =>
                {
                    Action? click = null;
                    if (e is null) lock (Clicks) Clicks.Remove(id, out click);
                    click?.Invoke();
                }, null, false, ObserverFlags.None);
            _listening = true;
        }
        finally { ClickGate.Release(); }
    }

    /// <summary>Si el escritorio tiene dónde enseñar el icono. XFCE, por ejemplo, puede no tenerlo.</summary>
    public static async Task<bool> HasTrayAsync()
    {
        const string watcher = "org.kde.StatusNotifierWatcher";
        try
        {
            var bus = await BusAsync();
            return await bus.CallMethodAsync(Message(bus), (Message m, object? _) => m.GetBodyReader().ReadVariantValue().GetBool(), null);
        }
        catch (Exception e) when (e is DBusExceptionBase or InvalidOperationException or IOException) { return false; }

        static MessageBuffer Message(DBusConnection bus)
        {
            using var w = bus.GetMessageWriter();
            w.WriteMethodCallHeader(watcher, "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties", "Get", "ss");
            w.WriteString(watcher);
            w.WriteString("IsStatusNotifierHostRegistered");
            return w.CreateMessage();
        }
    }

    static readonly SemaphoreSlim BusGate = new(1, 1);
    static DBusConnection? _bus;

    /// <summary>Conexión propia, que ya se ha presentado al portal con el nombre de la aplicación.</summary>
    public static async Task<DBusConnection> BusAsync()
    {
        await BusGate.WaitAsync();
        try
        {
            if (_bus is not null) return _bus;
            var bus = new DBusConnection(DBusAddress.Session ?? throw new InvalidOperationException("No hay sesión de D-Bus."));
            await bus.ConnectAsync();
            try { await bus.CallMethodAsync(Register(bus)); }
            catch (DBusExceptionBase) { } // los portales anteriores a 2025 no lo tienen y averiguan el nombre por su cuenta
            return _bus = bus;
        }
        finally { BusGate.Release(); }

        static MessageBuffer Register(DBusConnection bus)
        {
            using var w = bus.GetMessageWriter();
            w.WriteMethodCallHeader(Portal, PortalPath, "org.freedesktop.host.portal.Registry", "Register", "sa{sv}");
            w.WriteString(AppId);
            w.WriteDictionary(new Dictionary<string, VariantValue>());
            return w.CreateMessage();
        }
    }

    public const string Portal = "org.freedesktop.portal.Desktop", PortalPath = "/org/freedesktop/portal/desktop";
    static int _token;
    public static string NewToken() => $"centaurilens{Environment.ProcessId}_{Interlocked.Increment(ref _token)}";

    public delegate void WriteArguments(ref MessageWriter writer);

    /// <summary>Pide algo a un portal y espera la respuesta. El código 0 es que se ha concedido.</summary>
    public static async Task<(uint Code, Dictionary<string, VariantValue> Results)> PortalAsync(
        string iface, string method, string signature, WriteArguments arguments, Dictionary<string, VariantValue> options, TimeSpan timeout)
    {
        var bus = await BusAsync();
        string token = NewToken();
        options["handle_token"] = token;
        string path = $"{PortalPath}/request/{bus.UniqueName![1..].Replace('.', '_')}/{token}";
        var done = new TaskCompletionSource<(uint, Dictionary<string, VariantValue>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await bus.WatchSignalAsync(Portal, path, "org.freedesktop.portal.Request", "Response",
            (Message m, object? _) => { var r = m.GetBodyReader(); return (r.ReadUInt32(), r.ReadDictionaryOfStringToVariantValue()); },
            (Exception? e, (uint, Dictionary<string, VariantValue>) r) => { if (e is null) done.TrySetResult(r); else done.TrySetException(e); },
            null, false, ObserverFlags.None);
        await bus.CallMethodAsync(Message());
        return await done.Task.WaitAsync(timeout);

        MessageBuffer Message()
        {
            var w = bus.GetMessageWriter();
            try
            {
                w.WriteMethodCallHeader(Portal, PortalPath, "org.freedesktop.portal." + iface, method, signature);
                arguments(ref w);
                w.WriteDictionary(options);
                return w.CreateMessage();
            }
            finally { w.Dispose(); }
        }
    }
}
