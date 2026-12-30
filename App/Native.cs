using System.Runtime.InteropServices;

namespace CentauriLens;

static class Native
{
    public const int WM_HOTKEY = 0x0312, WM_DPICHANGED = 0x02E0, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105, WM_SYSCOMMAND = 0x0112, SC_KEYMENU = 0xF100;
    public const uint MOD_NOREPEAT = 0x4000;
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    public const uint ATTACH_PARENT_PROCESS = uint.MaxValue;
    [DllImport("kernel32.dll")] public static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll")] static extern uint GetFileType(IntPtr handle);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr m, int type, out uint x, out uint y);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    /// <summary>Si la salida va a un archivo (1) o a otro programa (3). Console la da también por redirigida cuando no hay consola.</summary>
    public static bool IsRedirected(bool error) => GetFileType(GetStdHandle(error ? -12 : -11)) is 1 or 3;

    public static float ScaleAt(Point p)
    {
        try
        {
            var m = MonitorFromPoint(new POINT { X = p.X, Y = p.Y }, 2);
            return GetDpiForMonitor(m, 0, out uint x, out _) == 0 ? x / 96f : 1f;
        }
        catch { return 1f; }
    }
}
