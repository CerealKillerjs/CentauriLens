using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using CentauriLens.Core;

namespace CentauriLens;

/// <summary>Panel que muestra los resultados de Google Lens dentro del recorte, con el WebKitGTK del sistema.</summary>
sealed class InfoPanel : DockPanel
{
    // El panel es estrecho como un móvil: así las páginas se adaptan a su ancho en lugar de salirse.
    const string MobileAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.5 Mobile/15E148 Safari/604.1";

    readonly NativeWebView _web;
    readonly Button _back;

    public event Action? CloseRequested, ExitRequested;
    /// <summary>Pide el navegador: con una dirección, o con null para repetir allí la búsqueda.</summary>
    public event Action<string?>? BrowserRequested;

    public static bool Available => WebViewAdapterInfo.GetAdapterInfo(WebViewAdapterType.WebKitGtk).IsInstalled;

    public InfoPanel(string url)
    {
        Background = Brush.Parse("#202124");
        Cursor = Cursor.Default;
        // Lo que se pulse aquí no debe empezar otra selección en la ventana de recorte.
        AddHandler(PointerPressedEvent, (_, e) => e.Handled = true, RoutingStrategies.Bubble);
        AddHandler(PointerMovedEvent, (_, e) => e.Handled = true, RoutingStrategies.Bubble);

        Button Make(string text, Dock dock, Action click)
        {
            var b = new Button
            {
                Content = text, FontSize = 14, Height = PanelPlace.Header, MinWidth = 44, Background = Brushes.Transparent,
                Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
            };
            b.Click += (_, _) => click();
            SetDock(b, dock);
            return b;
        }
        _web = new NativeWebView { AdapterPreference = [WebViewAdapterType.WebKitGtk] };
        _back = Make("←", Dock.Left, () => _web.GoBack());
        _back.IsVisible = false;
        var open = Make("Abrir en el navegador", Dock.Right, () =>
            BrowserRequested?.Invoke(_web.Source is { } u && LensLauncher.IsWeb(u) && !LensLauncher.IsGoogle(u) ? u.AbsoluteUri : null));
        open.Foreground = Brush.Parse("#8AB4F8");
        var title = new TextBlock { Text = "Google Lens", FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
        var head = new DockPanel { Height = PanelPlace.Header, Children = { Make("✕", Dock.Right, () => CloseRequested?.Invoke()), open, _back, title } };
        SetDock(head, Dock.Top);

        _web.EnvironmentRequested += (_, e) =>
        {
            e.EnableDevTools = false;
            if (e is not GtkWebViewEnvironmentRequestedEventArgs gtk) return;
            // Perfil propio: no usa ni toca las cookies del navegador del usuario.
            gtk.BaseDataDirectory = Path.Combine(Settings.Folder, "web");
            gtk.BaseCacheDirectory = Path.Combine(Desktop.CacheHome, "CentauriLens");
        };
        _web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (LensLauncher.IsWeb(e.Request)) _web.Navigate(e.Request!);
        };
        _web.NavigationStarted += (_, e) =>
            e.Cancel = e.Request is { IsAbsoluteUri: true } u && !LensLauncher.IsWeb(u) && u.Scheme is not ("about" or "data" or "blob");
        _web.NavigationCompleted += async (_, _) =>
        {
            _back.IsVisible = _web.CanGoBack;
            // El teclado lo tiene la página: Esc llega desde ella.
            try { await _web.InvokeScript("addEventListener('keydown',e=>{if(e.key==='Escape')invokeCSharpAction('salir')},true)"); }
            catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { }
        };
        _web.WebMessageReceived += (_, e) => { if (e.Body == "salir") ExitRequested?.Invoke(); };
        Children.Add(head);
        Children.Add(_web);
        // La identificación solo se puede cambiar con el motor ya creado, y tiene que ir en la primera petición.
        bool started = false;
        _web.AdapterCreated += (_, _) =>
        {
            if (started) return;
            started = true;
            _web.UserAgent = MobileAgent;
            _web.Navigate(new Uri(url));
        };
    }
}
