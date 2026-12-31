using System.Text.Json;
using CentauriLens.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CentauriLens;

/// <summary>La página del panel de información: los resultados de Google Lens en el motor web que trae Windows. El marco lo pinta la ventana de recorte.</summary>
sealed class InfoPanel : Panel
{
    static readonly Color Back = Color.FromArgb(unchecked((int)PanelFrame.Back));
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Back };

    /// <summary>Ha cambiado Ready, CanGoBack o Error.</summary>
    public event Action? Changed;
    public event Action? ExitRequested;

    public bool Ready { get; private set; }
    public string? Error { get; private set; }
    public bool CanGoBack => _web.CoreWebView2?.CanGoBack == true;
    /// <summary>La web abierta, o null en los resultados de Google, que hay que volver a pedir desde el navegador.</summary>
    public string? Address => _web.Source is { } u && LensLauncher.IsWeb(u) && !LensLauncher.IsGoogle(u) ? u.AbsoluteUri : null;

    public static bool Available
    {
        get
        {
            try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
            catch (Exception e) when (e is WebView2RuntimeNotFoundException or DllNotFoundException) { return false; }
        }
    }

    public InfoPanel()
    {
        BackColor = Back;
        Cursor = Cursors.Default;
        // El teclado lo tiene la página: Esc llega por aquí y no por la ventana de recorte.
        _web.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { e.Handled = true; ExitRequested?.Invoke(); } };
        Controls.Add(_web);
    }

    public void GoBack() { _web.CoreWebView2?.GoBack(); _web.Focus(); }

    public async Task LoadAsync(string url)
    {
        // Perfil propio: no usa ni toca las cookies del navegador del usuario.
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CentauriLens", "WebView");
        var env = await CoreWebView2Environment.CreateAsync(null, data, new CoreWebView2EnvironmentOptions { Language = "es" });
        if (IsDisposed) return;
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
        await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
            if (top === window && /(^|\.)google\.[a-z.]{2,6}$/.test(location.hostname) && location.pathname === '/search') {
              const s = document.createElement('style');
              s.textContent = {{JsonSerializer.Serialize(PanelFrame.PageStyle)}};
              const add = () => (document.head || document.documentElement)?.append(s);
              add();
              // Google rehace la cabecera del documento al cargar; al final el estilo tiene que seguir puesto.
              addEventListener('DOMContentLoaded', add);
            }
            """);
        // El panel es estrecho como un móvil: así las páginas se adaptan a su ancho en lugar de salirse.
        string major = env.BrowserVersionString.Split('.')[0];
        await core.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride", JsonSerializer.Serialize(new
        {
            userAgent = $"Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{major}.0.0.0 Mobile Safari/537.36",
            userAgentMetadata = new
            {
                brands = new[] { new { brand = "Chromium", version = major }, new { brand = "Not=A?Brand", version = "24" } },
                platform = "Android", platformVersion = "10", architecture = "", model = "K", mobile = true
            }
        }));
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && LensLauncher.IsWeb(u)) core.Navigate(e.Uri);
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) return;
            e.Cancel = !LensLauncher.IsWeb(u) && u.Scheme is not ("about" or "data" or "blob");
            // Oscuro entre páginas de Google, para que no destelle; las demás webs cuentan con un fondo blanco.
            if (!e.Cancel) _web.DefaultBackgroundColor = LensLauncher.IsGoogle(u) ? Back : Color.White;
        };
        core.HistoryChanged += (_, _) => Changed?.Invoke();
        core.DOMContentLoaded += (_, _) =>
        {
            if (_web.Source.IsLoopback) return; // la página que envía el recorte; ahora viene la de Google
            (Ready, Error) = (true, null);
            Changed?.Invoke();
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (e.IsSuccess || e.HttpStatusCode != 0 || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            (Ready, Error) = (false, "No se pudo conectar. Revisa tu conexión.");
            Changed?.Invoke();
        };
        core.Navigate(url);
    }
}
