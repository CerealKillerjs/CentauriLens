using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using CentauriLens.Core;

namespace CentauriLens;

/// <summary>La página del panel de información: los resultados de Google Lens en el WebKitGTK del sistema. El marco lo pinta la ventana de recorte.</summary>
sealed class InfoPanel : Panel
{
    // El panel es estrecho como un móvil: así las páginas se adaptan a su ancho en lugar de salirse.
    const string MobileAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.5 Mobile/15E148 Safari/604.1";

    readonly NativeWebView _web = new() { AdapterPreference = [WebViewAdapterType.WebKitGtk] };
    IntPtr _view;
    bool _failed;

    /// <summary>Ha cambiado Ready, CanGoBack o Error.</summary>
    public event Action? Changed;
    public event Action? ExitRequested;

    public bool Ready { get; private set; }
    public string? Error { get; private set; }
    public bool CanGoBack => _web.CanGoBack;
    /// <summary>La web abierta, o null en los resultados de Google, que hay que volver a pedir desde el navegador.</summary>
    public string? Address => _web.Source is { } u && LensLauncher.IsWeb(u) && !LensLauncher.IsGoogle(u) ? u.AbsoluteUri : null;

    public static bool Available => WebViewAdapterInfo.GetAdapterInfo(WebViewAdapterType.WebKitGtk).IsInstalled;

    public InfoPanel(string url)
    {
        _web.EnvironmentRequested += (_, e) =>
        {
            e.EnableDevTools = false;
            if (e is not GtkWebViewEnvironmentRequestedEventArgs gtk) return;
            // Perfil propio: no usa ni toca las cookies del navegador del usuario.
            gtk.BaseDataDirectory = Path.Combine(Settings.Folder, "web");
            gtk.BaseCacheDirectory = Path.Combine(Desktop.CacheHome, "CentauriLens");
        };
        // La identificación solo se puede cambiar con el motor ya creado, y tiene que ir en la primera petición.
        bool started = false;
        _web.AdapterCreated += async (_, e) =>
        {
            if (started) return;
            started = true;
            _web.UserAgent = MobileAgent;
            if (e.TryGetPlatformHandle() is IGtkWebViewPlatformHandle h)
            {
                _view = h.WebKitWebView;
                await Gtk.Run(() => Gtk.Dress(_view, () => Dispatcher.UIThread.Post(Fail)));
            }
            _web.Navigate(new Uri(url));
        };
        _web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (LensLauncher.IsWeb(e.Request)) _web.Navigate(e.Request!);
        };
        _web.NavigationStarted += (_, e) =>
        {
            _failed = false;
            if (e.Request is not { IsAbsoluteUri: true } u) return;
            e.Cancel = !LensLauncher.IsWeb(u) && u.Scheme is not ("about" or "data" or "blob");
            // Oscuro entre páginas de Google, para que no destelle; las demás webs cuentan con un fondo blanco.
            var view = _view;
            if (!e.Cancel && view != 0) _ = Gtk.Run(() => Gtk.Background(view, LensLauncher.IsGoogle(u)));
        };
        _web.NavigationCompleted += async (_, e) =>
        {
            if (_failed) return;
            if (e.Request is { IsLoopback: true }) return; // la página que envía el recorte; ahora viene la de Google
            // El teclado lo tiene la página: Esc llega desde ella.
            try { await _web.InvokeScript("addEventListener('keydown',e=>{if(e.key==='Escape')invokeCSharpAction('salir')},true)"); }
            catch (Exception x) when (x is InvalidOperationException or OperationCanceledException) { }
            (Ready, Error) = (true, null);
            Changed?.Invoke();
        };
        _web.WebMessageReceived += (_, e) => { if (e.Body == "salir") ExitRequested?.Invoke(); };
        Children.Add(_web);
    }

    public void GoBack() => _web.GoBack();

    void Fail()
    {
        (_failed, Ready, Error) = (true, false, "No se pudo conectar. Revisa tu conexión.");
        Changed?.Invoke();
    }

    /// <summary>Lo que el control web no ofrece: tema oscuro, color de fondo y estilo propio para los resultados.</summary>
    static unsafe class Gtk
    {
        const string WebKit = "libwebkit2gtk-4.1.so.0", GObject = "libgobject-2.0.so.0";
        [DllImport("libglib-2.0.so.0")] static extern uint g_idle_add(delegate* unmanaged<IntPtr, int> f, IntPtr data);
        [DllImport("libgtk-3.so.0")] static extern IntPtr gtk_settings_get_default();
        [DllImport(GObject)] static extern void* g_value_init(void* value, nuint type);
        [DllImport(GObject)] static extern void g_value_set_boolean(void* value, int on);
        [DllImport(GObject)] static extern void g_object_set_property(IntPtr o, string name, void* value);
        [DllImport(GObject)]
        static extern nuint g_signal_connect_data(IntPtr o, string signal, delegate* unmanaged<IntPtr, int, IntPtr, int*, IntPtr, int> f, IntPtr data,
            delegate* unmanaged<IntPtr, IntPtr, void> release, int flags);
        [DllImport(WebKit)] static extern void webkit_web_view_set_background_color(IntPtr view, double* rgba);
        [DllImport(WebKit)] static extern IntPtr webkit_web_view_get_user_content_manager(IntPtr view);
        [DllImport(WebKit)] static extern IntPtr webkit_user_style_sheet_new(string css, int frames, int level, IntPtr* allow, IntPtr* block);
        [DllImport(WebKit)] static extern void webkit_user_content_manager_add_style_sheet(IntPtr manager, IntPtr sheet);
        [DllImport(WebKit)] static extern void webkit_user_style_sheet_unref(IntPtr sheet);

        [UnmanagedCallersOnly]
        static int Idle(IntPtr data)
        {
            var h = GCHandle.FromIntPtr(data);
            var action = (Action)h.Target!;
            h.Free();
            action();
            return 0;
        }

        /// <summary>GTK solo admite llamadas desde su propio hilo, que no es el de la ventana.</summary>
        public static Task Run(Action action)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action wrapped = () =>
            {
                try { action(); }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { } // versión antigua: se ve sin adornos
                done.SetResult();
            };
            g_idle_add(&Idle, GCHandle.ToIntPtr(GCHandle.Alloc(wrapped)));
            return done.Task;
        }

        public static void Background(IntPtr view, bool dark)
        {
            double r = (PanelFrame.Back >> 16 & 255) / 255.0, g = (PanelFrame.Back >> 8 & 255) / 255.0, b = (PanelFrame.Back & 255) / 255.0;
            double* color = stackalloc double[4] { dark ? r : 1, dark ? g : 1, dark ? b : 1, 1 };
            webkit_web_view_set_background_color(view, color);
        }

        /// <summary>El control web da por buena una carga fallida, así que el fallo se recoge de WebKit. Devolver 1 evita su página de error.</summary>
        [UnmanagedCallersOnly]
        static int LoadFailed(IntPtr view, int stage, IntPtr uri, int* error, IntPtr data)
        {
            if (error[1] is 302 or 102) return 0; // cancelada, o un enlace que no se abre: la página sigue como estaba
            ((Action)GCHandle.FromIntPtr(data).Target!)();
            return 1;
        }

        [UnmanagedCallersOnly]
        static void Release(IntPtr data, IntPtr closure) => GCHandle.FromIntPtr(data).Free();

        public static void Dress(IntPtr view, Action failed)
        {
            g_signal_connect_data(view, "load-failed", &LoadFailed, GCHandle.ToIntPtr(GCHandle.Alloc(failed)), &Release, 0);
            Background(view, true);
            byte* value = stackalloc byte[24];
            new Span<byte>(value, 24).Clear();
            g_value_init(value, 5 << 2); // G_TYPE_BOOLEAN
            g_value_set_boolean(value, 1);
            g_object_set_property(gtk_settings_get_default(), "gtk-application-prefer-dark-theme", value);
            string[] pages = ["https://www.google.com/search*", "https://www.google.es/search*"];
            IntPtr* allow = stackalloc IntPtr[pages.Length + 1];
            for (int i = 0; i < pages.Length; i++) allow[i] = Marshal.StringToCoTaskMemUTF8(pages[i]);
            allow[pages.Length] = 0;
            var sheet = webkit_user_style_sheet_new(PanelFrame.PageStyle, 1, 0, allow, null);
            for (int i = 0; i < pages.Length; i++) Marshal.FreeCoTaskMem(allow[i]);
            webkit_user_content_manager_add_style_sheet(webkit_web_view_get_user_content_manager(view), sheet);
            webkit_user_style_sheet_unref(sheet);
        }
    }
}
