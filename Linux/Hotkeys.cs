using Tmds.DBus.Protocol;

namespace CentauriLens;

/// <summary>
/// Tecla global. En X11 la reserva el programa. En Wayland eso está prohibido: en GNOME se crea un atajo
/// del sistema y en los demás se pide al portal, que deja la elección final al escritorio.
/// </summary>
sealed class Hotkeys(Action pressed, Action changed) : IDisposable
{
    // Orden de preferencia cuando el usuario no ha elegido tecla.
    static readonly int[] Candidates = [7, 6, 8, 9, 10, 4, 3, 2, 1, 11];
    public static IEnumerable<int> Choices => Candidates.Order();

    X11.Hotkey? _x11;
    readonly List<IDisposable> _portal = [];
    bool _gnome;

    /// <summary>La tecla en uso, tal como se le enseña al usuario; null si no hay ninguna.</summary>
    public string? Active { get; private set; }
    /// <summary>Si la tecla se elige desde CentauriLens o en los ajustes del escritorio.</summary>
    public bool CanChoose => !Desktop.Wayland || Desktop.Gnome;

    /// <summary>El escritorio conoce el atajo, aunque puede que aún falte darle una tecla en sus ajustes.</summary>
    public bool Registered { get; private set; }

    /// <summary>Empieza con la tecla guardada o, si no hay o está ocupada, con la primera libre.</summary>
    public async Task StartAsync(string? saved)
    {
        if (!CanChoose) { await StartPortalAsync(); return; }
        int preferred = int.TryParse(saved?.TrimStart('F'), out int n) && Candidates.Contains(n) ? n : Candidates[0];
        foreach (int f in Candidates.OrderByDescending(f => f == preferred))
            if (await ChooseAsync(f)) return;
    }

    public async Task<bool> ChooseAsync(int f)
    {
        if (Desktop.Wayland)
        {
            if (!await SetGnomeAsync(f)) return false;
            _gnome = true;
        }
        else
        {
            if (Active == $"F{f}") return true;
            if (X11.Hotkey.Register(f, pressed) is not { } key) return false; // se conserva la que hubiera
            _x11?.Dispose();
            _x11 = key;
        }
        Active = $"F{f}";
        return true;
    }

    // ---------- GNOME ----------

    const string Schema = "org.gnome.settings-daemon.plugins.media-keys", List = "custom-keybindings",
        Shortcut = "/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/centaurilens/";

    static async Task<bool> SetGnomeAsync(int f)
    {
        string item = $"{Schema}.custom-keybinding:{Shortcut}";
        if (await Desktop.RunAsync("gsettings", "get", Schema, List) is not { } list) return false;
        // La lista mezcla atajos de otros programas: si alguno ya usa la tecla, no se le quita.
        foreach (string path in Paths(list).Where(p => p != Shortcut))
            if ((await Desktop.RunAsync("gsettings", "get", $"{Schema}.custom-keybinding:{path}", "binding"))?.Trim() == $"'F{f}'") return false;
        string command = $"'{Desktop.Executable.Replace("'", @"'\''")}' --capturar";
        if (await Desktop.RunAsync("gsettings", "set", item, "name", "CentauriLens") is null
            || await Desktop.RunAsync("gsettings", "set", item, "command", Quote(command)) is null
            || await Desktop.RunAsync("gsettings", "set", item, "binding", $"F{f}") is null) return false;
        return Paths(list).Contains(Shortcut) || await SetPathsAsync(Paths(list).Append(Shortcut));
    }

    static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    static List<string> Paths(string list) => list.Split('\'').Where(p => p.StartsWith('/')).ToList();
    static async Task<bool> SetPathsAsync(IEnumerable<string> paths) =>
        await Desktop.RunAsync("gsettings", "set", Schema, List, "[" + string.Join(", ", paths.Select(p => $"'{p}'")) + "]") is not null;

    // ---------- Portal (KDE Plasma, Hyprland…) ----------

    async Task StartPortalAsync()
    {
        try
        {
            var timeout = TimeSpan.FromMinutes(5); // el escritorio puede preguntar al usuario
            // KDE guarda la tecla elegida bajo este nombre: si cambiase en cada arranque, se perdería.
            var (code, created) = await Desktop.PortalAsync("GlobalShortcuts", "CreateSession", "a{sv}", (ref MessageWriter _) => { },
                new() { ["session_handle_token"] = "CentauriLens" }, timeout);
            if (code != 0) return;
            string session = created["session_handle"].GetString();
            var bus = await Desktop.BusAsync();
            _portal.Add(await bus.WatchSignalAsync(Desktop.Portal, Desktop.PortalPath, "org.freedesktop.portal.GlobalShortcuts", "Activated",
                (Message m, object? _) => { var r = m.GetBodyReader(); return r.ReadObjectPathAsString(); },
                (Exception? e, string s) => { if (e is null && s == session) pressed(); }, null, false, ObserverFlags.None));
            _portal.Add(await bus.WatchSignalAsync(Desktop.Portal, Desktop.PortalPath, "org.freedesktop.portal.GlobalShortcuts", "ShortcutsChanged",
                (Message m, object? _) =>
                {
                    var r = m.GetBodyReader();
                    string from = r.ReadObjectPathAsString();
                    string? key = null;
                    var end = r.ReadArrayStart(DBusType.Struct);
                    while (r.HasNext(end)) { r.AlignStruct(); r.ReadString(); key ??= Trigger(r.ReadDictionaryOfStringToVariantValue()); }
                    return (from, key);
                },
                (Exception? e, (string From, string? Key) c) => { if (e is null && c.From == session) { Active = c.Key; changed(); } }, null, false, ObserverFlags.None));
            var (bound, results) = await Desktop.PortalAsync("GlobalShortcuts", "BindShortcuts", "oa(sa{sv})sa{sv}", (ref MessageWriter w) =>
            {
                w.WriteObjectPath(session);
                var array = w.WriteArrayStart(DBusType.Struct);
                w.WriteStructureStart();
                w.WriteString("capturar");
                w.WriteDictionary(new Dictionary<string, VariantValue> { ["description"] = "Recortar la pantalla", ["preferred_trigger"] = "F7" });
                w.WriteArrayEnd(array);
                w.WriteString("");
            }, [], timeout);
            if (bound != 0) return;
            Registered = true;
            // [("capturar", {"trigger_description": "F7", …})]. KDE la manda vacía mientras el usuario no elige tecla.
            if (results.TryGetValue("shortcuts", out var list) && list.Count > 0)
                Active = Trigger(list.GetItem(0).GetItem(1).GetDictionary<string, VariantValue>());
        }
        catch (Exception e) when (e is DBusExceptionBase or TimeoutException or InvalidOperationException or IOException or KeyNotFoundException) { Console.Error.WriteLine("Atajo global: " + e.Message); }
    }

    static string? Trigger(Dictionary<string, VariantValue> shortcut) =>
        shortcut.TryGetValue("trigger_description", out var t) && t.GetString() is { Length: > 0 } text ? text : null;

    public void Dispose()
    {
        _x11?.Dispose();
        foreach (var p in _portal) p.Dispose();
        if (!_gnome) return;
        // Sin esto la tecla seguiría abriendo CentauriLens después de salir.
        Task.Run(async () =>
        {
            if (await Desktop.RunAsync("gsettings", "get", Schema, List) is { } list) await SetPathsAsync(Paths(list).Where(p => p != Shortcut));
        }).Wait(3000);
    }
}
