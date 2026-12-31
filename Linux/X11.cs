using System.Runtime.InteropServices;
using SkiaSharp;

namespace CentauriLens;

/// <summary>Las pocas funciones de X11 que Avalonia no ofrece: teclas globales, captura, foco y bandeja clásica.</summary>
static unsafe partial class X11
{
    const string Lib = "libX11.so.6";
    [DllImport(Lib)] static extern IntPtr XOpenDisplay(string? name);
    [DllImport(Lib)] static extern int XCloseDisplay(IntPtr d);
    [DllImport(Lib)] static extern IntPtr XDefaultRootWindow(IntPtr d);
    [DllImport(Lib)] static extern int XGrabKey(IntPtr d, int code, uint mods, IntPtr w, int owner, int pointer, int keyboard);
    [DllImport(Lib)] static extern int XUngrabKey(IntPtr d, int code, uint mods, IntPtr w);
    [DllImport(Lib)] static extern byte XKeysymToKeycode(IntPtr d, nuint sym);
    [DllImport(Lib)] static extern int XSync(IntPtr d, int discard);
    [DllImport(Lib)] static extern int XPending(IntPtr d);
    [DllImport(Lib)] static extern int XNextEvent(IntPtr d, int* ev);
    [DllImport(Lib)] static extern int XConnectionNumber(IntPtr d);
    [DllImport(Lib)] static extern int XkbSetDetectableAutoRepeat(IntPtr d, int on, out int supported);
    [DllImport(Lib)] static extern IntPtr XSetErrorHandler(IntPtr handler);
    [DllImport(Lib)] static extern int XGetGeometry(IntPtr d, IntPtr w, out IntPtr root, out int x, out int y, out uint width, out uint height, out uint border, out uint depth);
    [DllImport(Lib)] static extern XImage* XGetImage(IntPtr d, IntPtr w, int x, int y, uint width, uint height, nuint planes, int format);
    [DllImport(Lib)] static extern int XFree(void* p);
    [DllImport(Lib)] static extern int XSetInputFocus(IntPtr d, IntPtr w, int revert, IntPtr time);
    [DllImport("libc")] static extern int pipe(int* fds);
    [DllImport("libc")] static extern int poll(PollFd* fds, nuint n, int timeout);
    [DllImport("libc")] static extern nint write(int fd, byte* p, nuint n);
    [DllImport("libc")] static extern nint read(int fd, byte* p, nuint n);
    [DllImport("libc")] static extern int close(int fd);

    struct PollFd { public int Fd; public short Events, Revents; }
    struct XImage { public int Width, Height, XOffset, Format; public byte* Data; public int ByteOrder, Unit, BitOrder, Pad, Depth, BytesPerLine, BitsPerPixel; public nuint Red, Green, Blue; }
    struct XErrorEvent { public int Type; public IntPtr Display; public nuint Resource, Serial; public byte Code, Request, Minor; }

    // Xlib cierra el programa ante cualquier error si nadie lo atiende: aquí solo se anota.
    static readonly Lock ErrorLock = new();
    static volatile bool _failed;
    [UnmanagedCallersOnly] static int OnError(IntPtr d, XErrorEvent* e) { _failed = true; return 0; }

    static bool Try(IntPtr display, Action action)
    {
        lock (ErrorLock)
        {
            delegate* unmanaged<IntPtr, XErrorEvent*, int> handler = &OnError;
            _failed = false;
            var old = XSetErrorHandler((IntPtr)handler);
            try { action(); XSync(display, 0); return !_failed; }
            finally { XSetErrorHandler(old); }
        }
    }

    /// <summary>Copia toda la pantalla. En Wayland solo saldrían las ventanas de X11, así que allí no sirve.</summary>
    public static SKBitmap? Capture()
    {
        var d = XOpenDisplay(null);
        if (d == IntPtr.Zero) return null;
        XImage* image = null;
        try
        {
            var root = XDefaultRootWindow(d);
            XGetGeometry(d, root, out _, out _, out _, out uint w, out uint h, out _, out _);
            const int zPixmap = 2;
            if (!Try(d, () => image = XGetImage(d, root, 0, 0, w, h, nuint.MaxValue, zPixmap)) || image is null) return null;
            if (image->BitsPerPixel != 32 || image->ByteOrder != 0) return null;
            var type = image->Depth == 30 ? SKColorType.Bgr101010x : SKColorType.Bgra8888;
            using var pixels = new SKPixmap(new SKImageInfo((int)w, (int)h, type, SKAlphaType.Opaque), (IntPtr)image->Data, image->BytesPerLine);
            var copy = new SKBitmap(new SKImageInfo((int)w, (int)h, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using var source = SKImage.FromPixels(pixels);
            using var canvas = new SKCanvas(copy);
            canvas.DrawImage(source, 0, 0);
            canvas.Flush();
            // X11 deja sin definir el byte sobrante de cada píxel, y al dibujar encima contaría como transparencia.
            foreach (ref uint p in MemoryMarshal.Cast<byte, uint>(new Span<byte>((void*)copy.GetPixels(), copy.ByteCount))) p |= 0xff000000;
            return copy;
        }
        finally
        {
            if (image is not null) { NativeMemory.Free(image->Data); XFree(image); }
            XCloseDisplay(d);
        }
    }

    /// <summary>Da el teclado a la ventana aunque el gestor de ventanas no se lo ceda a un programa en segundo plano.</summary>
    public static void Focus(IntPtr window)
    {
        var d = XOpenDisplay(null);
        if (d == IntPtr.Zero) return;
        Try(d, () => XSetInputFocus(d, window, 2, 0));
        XCloseDisplay(d);
    }

    /// <summary>Una tecla F global. Atiende los avisos en su propio hilo, dormido mientras no se pulsa.</summary>
    public sealed class Hotkey : IDisposable
    {
        const int KeyPress = 2, KeyRelease = 3;
        // Con Bloq Núm o Bloq Mayús activados la tecla es, para X11, otra combinación.
        static readonly uint[] Locks = [0, 2, 16, 18];
        readonly IntPtr _d;
        readonly int _wakeRead, _wakeWrite;
        readonly Thread _thread;
        readonly Action _pressed;

        Hotkey(IntPtr d, Action pressed)
        {
            (_d, _pressed) = (d, pressed);
            int* fds = stackalloc int[2];
            if (pipe(fds) != 0) throw new IOException("No se pudo crear la tubería de avisos.");
            (_wakeRead, _wakeWrite) = (fds[0], fds[1]);
            _thread = new Thread(Loop) { IsBackground = true, Name = "Tecla global" };
            _thread.Start();
        }

        /// <summary>Reserva la tecla F indicada, o devuelve null si ya la tiene otro programa.</summary>
        public static Hotkey? Register(int f, Action pressed)
        {
            var d = XOpenDisplay(null);
            if (d == IntPtr.Zero) return null;
            int code = XKeysymToKeycode(d, (nuint)(0xffbd + f)); // XK_F1 es 0xffbe
            XkbSetDetectableAutoRepeat(d, 1, out _);
            bool ok = code != 0 && Try(d, () => { foreach (uint m in Locks) XGrabKey(d, code, m, XDefaultRootWindow(d), 0, 1, 1); });
            if (ok) return new(d, pressed);
            XCloseDisplay(d); // libera también lo que se haya reservado a medias
            return null;
        }

        void Loop()
        {
            int* ev = stackalloc int[48]; // XEvent ocupa 192 bytes
            var fds = stackalloc PollFd[2];
            fds[0] = new() { Fd = XConnectionNumber(_d), Events = 1 };
            fds[1] = new() { Fd = _wakeRead, Events = 1 };
            bool down = false;
            while (true)
            {
                while (XPending(_d) > 0)
                {
                    XNextEvent(_d, ev);
                    if (ev[0] == KeyRelease) down = false;
                    else if (ev[0] == KeyPress && !down) { down = true; _pressed(); } // mantenerla pulsada cuenta una vez
                }
                poll(fds, 2, -1);
                if (fds[1].Revents != 0) return;
            }
        }

        public void Dispose()
        {
            byte b = 1;
            write(_wakeWrite, &b, 1);
            _thread.Join();
            XCloseDisplay(_d);
            close(_wakeRead);
            close(_wakeWrite);
        }
    }
}
