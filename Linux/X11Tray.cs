using System.Runtime.InteropServices;
using Avalonia;
using SkiaSharp;

namespace CentauriLens;

static unsafe partial class X11
{
    [DllImport(Lib)] static extern nuint XInternAtom(IntPtr d, string name, int onlyIfExists);
    [DllImport(Lib)] static extern IntPtr XGetSelectionOwner(IntPtr d, nuint selection);
    [DllImport(Lib)] static extern int XSelectInput(IntPtr d, IntPtr w, nint mask);
    [DllImport(Lib)] static extern int XDefaultScreen(IntPtr d);
    [DllImport(Lib)] static extern IntPtr XDefaultVisual(IntPtr d, int screen);
    [DllImport(Lib)] static extern int XDefaultDepth(IntPtr d, int screen);
    [DllImport(Lib)] static extern IntPtr XCreateColormap(IntPtr d, IntPtr w, IntPtr visual, int alloc);
    [DllImport(Lib)] static extern int XFreeColormap(IntPtr d, IntPtr map);
    [DllImport(Lib)] static extern IntPtr XCreateWindow(IntPtr d, IntPtr parent, int x, int y, uint w, uint h, uint border, int depth, uint cls, IntPtr visual, nuint mask, Attributes* attributes);
    [DllImport(Lib)] static extern int XDestroyWindow(IntPtr d, IntPtr w);
    [DllImport(Lib)] static extern int XStoreName(IntPtr d, IntPtr w, string name);
    [DllImport(Lib)] static extern int XChangeProperty(IntPtr d, IntPtr w, nuint property, nuint type, int format, int mode, void* data, int count);
    [DllImport(Lib)] static extern int XGetWindowProperty(IntPtr d, IntPtr w, nuint property, nint offset, nint length, int delete, nuint wanted, out nuint type, out int format, out nuint count, out nuint left, out nuint* data);
    [DllImport(Lib)] static extern VisualInfo* XGetVisualInfo(IntPtr d, nint mask, VisualInfo* template, out int count);
    [DllImport(Lib)] static extern int XSendEvent(IntPtr d, IntPtr w, int propagate, nint mask, nint* ev);
    [DllImport(Lib)] static extern IntPtr XCreateGC(IntPtr d, IntPtr w, nuint mask, void* values);
    [DllImport(Lib)] static extern int XFreeGC(IntPtr d, IntPtr gc);
    [DllImport(Lib)] static extern IntPtr XCreateImage(IntPtr d, IntPtr visual, uint depth, int format, int offset, void* data, uint w, uint h, int pad, int stride);
    [DllImport(Lib)] static extern int XPutImage(IntPtr d, IntPtr w, IntPtr gc, IntPtr image, int sx, int sy, int x, int y, uint width, uint height);
    [DllImport(Lib)] static extern int XClearWindow(IntPtr d, IntPtr w);
    [DllImport(Lib)] static extern IntPtr XCreateBitmapFromData(IntPtr d, IntPtr w, byte* bits, uint width, uint height);
    [DllImport(Lib)] static extern int XFreePixmap(IntPtr d, IntPtr pixmap);
    [DllImport(Lib)] static extern int XQueryPointer(IntPtr d, IntPtr w, out IntPtr root, out IntPtr child, out int rootX, out int rootY, out int x, out int y, out uint mask);
    [DllImport("libXext.so.6")] static extern void XShapeCombineMask(IntPtr d, IntPtr w, int kind, int x, int y, IntPtr mask, int op);

    [StructLayout(LayoutKind.Sequential)] struct VisualInfo { public IntPtr Visual; public nuint Id; public int Screen, Depth, Class; public nuint R, G, B; public int Size, Bits; }
    [StructLayout(LayoutKind.Sequential)]
    struct Attributes
    {
        public nuint BackPixmap, BackPixel, BorderPixmap, BorderPixel;
        public int BitGravity, WinGravity, BackingStore;
        public nuint BackingPlanes, BackingPixel;
        public int SaveUnder;
        public nint EventMask, DoNotPropagate;
        public int OverrideRedirect;
        public IntPtr Colormap, Cursor;
    }

    public static PixelPoint Pointer()
    {
        var d = XOpenDisplay(null);
        if (d == IntPtr.Zero) return default;
        XQueryPointer(d, XDefaultRootWindow(d), out _, out _, out int x, out int y, out _, out _, out _);
        XCloseDisplay(d);
        return new(x, y);
    }

    /// <summary>
    /// Icono en la bandeja clásica de X11 (protocolo XEmbed), para los paneles que no entienden los iconos modernos.
    /// Si todavía no hay bandeja, espera a que aparezca una.
    /// </summary>
    public sealed class Tray : IDisposable
    {
        const int ButtonPress = 4, Expose = 12, DestroyNotify = 17, ReparentNotify = 21, ConfigureNotify = 22, ClientMessage = 33;
        const byte Quit = 1, DockNow = 2;

        readonly IntPtr _d, _root;
        readonly SKBitmap _icon;
        readonly Action _clicked;
        readonly Action<PixelPoint> _menu;
        readonly Func<Task<bool>> _wanted;
        readonly int _wakeRead, _wakeWrite;
        readonly Thread _thread;
        readonly nuint _selection, _manager;
        IntPtr _window, _visual, _colormap;
        int _depth;

        Tray(IntPtr d, SKBitmap icon, Action clicked, Action<PixelPoint> menu, Func<Task<bool>> wanted)
        {
            (_d, _icon, _clicked, _menu, _wanted) = (d, icon, clicked, menu, wanted);
            _root = XDefaultRootWindow(d);
            _selection = XInternAtom(d, $"_NET_SYSTEM_TRAY_S{XDefaultScreen(d)}", 0);
            _manager = XInternAtom(d, "MANAGER", 0);
            int* fds = stackalloc int[2];
            if (pipe(fds) != 0) throw new IOException("No se pudo crear la tubería de avisos.");
            (_wakeRead, _wakeWrite) = (fds[0], fds[1]);
            XSelectInput(d, _root, 1 << 17); // las bandejas nuevas se anuncian en la ventana raíz
            Present = XGetSelectionOwner(d, _selection) != IntPtr.Zero;
            if (Present) Wake(DockNow);
            _thread = new Thread(Loop) { IsBackground = true, Name = "Bandeja" };
            _thread.Start();
        }

        /// <summary>Si ya había una bandeja al empezar.</summary>
        public bool Present { get; }

        /// <param name="wanted">Se consulta cuando aparece una bandeja más tarde: puede que ya se vea el icono moderno.</param>
        public static Tray? Start(SKBitmap icon, Action clicked, Action<PixelPoint> menu, Func<Task<bool>> wanted)
        {
            var d = XOpenDisplay(null);
            return d == IntPtr.Zero ? null : new(d, icon, clicked, menu, wanted);
        }

        void Wake(byte order) => write(_wakeWrite, &order, 1);

        // El mismo panel suele ofrecer los dos tipos de bandeja, uno detrás de otro: se espera un poco antes de decidir.
        void AskLater() => Task.Delay(1500).ContinueWith(_ => _wanted()).Unwrap()
            .ContinueWith(t => { if (t is { IsCompletedSuccessfully: true, Result: true }) Wake(DockNow); });

        void Loop()
        {
            nint* ev = stackalloc nint[24]; // XEvent ocupa 192 bytes
            var fds = stackalloc PollFd[2];
            fds[0] = new() { Fd = XConnectionNumber(_d), Events = 1 };
            fds[1] = new() { Fd = _wakeRead, Events = 1 };
            while (true)
            {
                while (XPending(_d) > 0)
                {
                    XNextEvent(_d, (int*)ev);
                    switch (*(int*)ev)
                    {
                        case ClientMessage when (nuint)ev[5] == _manager && (nuint)ev[8] == _selection: AskLater(); break;
                        case Expose or ConfigureNotify when ev[4] == _window && _window != 0: Try(_d, Draw); break;
                        case DestroyNotify when ev[5] == _window: Forget(false); break;
                        // Al cerrarse el panel, el icono vuelve a la raíz: se retira y se espera a la siguiente bandeja.
                        case ReparentNotify when ev[5] == _window && ev[6] == _root: Forget(true); break;
                        case ButtonPress:
                            int* b = (int*)ev;
                            if (b[21] == 1) _clicked();
                            else if (b[21] == 3) _menu(new(b[18], b[19]));
                            break;
                    }
                }
                poll(fds, 2, -1);
                if (fds[1].Revents == 0) continue;
                byte order;
                if (read(_wakeRead, &order, 1) != 1 || order == Quit) return;
                if (_window == 0) Try(_d, Dock);
            }
        }

        void Forget(bool destroy)
        {
            if (_window == 0) return;
            var w = _window;
            _window = 0;
            Try(_d, () => { if (destroy) XDestroyWindow(_d, w); if (_colormap != 0) XFreeColormap(_d, _colormap); });
            _colormap = 0;
        }

        void Dock()
        {
            var owner = XGetSelectionOwner(_d, _selection);
            if (owner == 0) return;
            int screen = XDefaultScreen(_d);
            (_visual, _depth) = (XDefaultVisual(_d, screen), XDefaultDepth(_d, screen));
            // Las bandejas que admiten transparencia dicen con qué formato de color.
            if (XGetWindowProperty(_d, owner, XInternAtom(_d, "_NET_SYSTEM_TRAY_VISUAL", 0), 0, 1, 0, 32, out _, out int format, out nuint count, out _, out nuint* data) == 0 && data is not null)
            {
                if (format == 32 && count == 1)
                {
                    var wanted = new VisualInfo { Id = *data };
                    var info = XGetVisualInfo(_d, 1, &wanted, out int n);
                    if (info is not null) { if (n > 0 && info->Depth == 32) (_visual, _depth) = (info->Visual, 32); XFree(info); }
                }
                XFree(data);
            }
            const nuint backPixmap = 1, backPixel = 2, borderPixel = 8, eventMask = 1 << 11, colormap = 1 << 13;
            _colormap = XCreateColormap(_d, _root, _visual, 0);
            var a = new Attributes { BackPixmap = 1 /* el fondo del panel */, EventMask = 1 << 2 | 1 << 15 | 1 << 17, Colormap = _colormap };
            _window = XCreateWindow(_d, _root, 0, 0, 24, 24, 0, _depth, 1, _visual, (_depth == 32 ? backPixel : backPixmap) | borderPixel | eventMask | colormap, &a);
            XStoreName(_d, _window, "CentauriLens");
            nuint embed = XInternAtom(_d, "_XEMBED_INFO", 0);
            nuint* visible = stackalloc nuint[2] { 0, 1 };
            XChangeProperty(_d, _window, embed, embed, 32, 0, visible, 2);
            nint* ev = stackalloc nint[24];
            new Span<nint>(ev, 24).Clear();
            *(int*)ev = ClientMessage;
            (ev[4], ev[5], *(int*)(ev + 6)) = (owner, (nint)XInternAtom(_d, "_NET_SYSTEM_TRAY_OPCODE", 0), 32);
            ev[9] = _window; // data: hora, orden 0 (acoplar) y ventana
            XSendEvent(_d, owner, 0, 0, ev);
        }

        void Draw()
        {
            XGetGeometry(_d, _window, out _, out _, out _, out uint w, out uint h, out _, out _);
            int size = (int)Math.Min(w, h);
            if (size < 4) return;
            using var small = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var c = new SKCanvas(small))
            using (var image = SKImage.FromBitmap(_icon))
            {
                c.Clear(SKColors.Transparent);
                c.DrawImage(image, new SKRect(0, 0, size, size), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            }
            int x = ((int)w - size) / 2, y = ((int)h - size) / 2;
            if (_depth != 32)
            {
                // Sin transparencia: se recorta la ventana con la silueta del icono.
                int stride = (size + 7) / 8;
                var bits = new byte[stride * size];
                for (int j = 0; j < size; j++)
                    for (int i = 0; i < size; i++)
                        if (small.GetPixel(i, j).Alpha > 127) bits[j * stride + i / 8] |= (byte)(1 << i % 8);
                fixed (byte* p = bits)
                {
                    var mask = XCreateBitmapFromData(_d, _window, p, (uint)size, (uint)size);
                    XShapeCombineMask(_d, _window, 0, x, y, mask, 0);
                    XFreePixmap(_d, mask);
                }
            }
            XClearWindow(_d, _window);
            var gc = XCreateGC(_d, _window, 0, null);
            var pixels = XCreateImage(_d, _visual, (uint)_depth, 2, 0, (void*)small.GetPixels(), (uint)size, (uint)size, 32, small.RowBytes);
            XPutImage(_d, _window, gc, pixels, 0, 0, x, y, (uint)size, (uint)size);
            XFree((void*)pixels); // solo la ficha: los píxeles son de Skia
            XFreeGC(_d, gc);
        }

        public void Dispose()
        {
            Wake(Quit);
            _thread.Join();
            XCloseDisplay(_d);
            close(_wakeRead);
            close(_wakeWrite);
            _icon.Dispose();
        }
    }
}
