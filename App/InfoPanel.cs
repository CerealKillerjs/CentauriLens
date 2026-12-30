using System.Text.Json;
using CentauriLens.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CentauriLens;

/// <summary>Panel que muestra los resultados de Google Lens dentro del recorte, con el motor web que trae Windows.</summary>
sealed class InfoPanel : Panel
{
    static readonly Color Back = Color.FromArgb(32, 33, 36), Hover = Color.FromArgb(60, 64, 67), Accent = Color.FromArgb(138, 180, 248);

    readonly WebView2 _web = new() { Visible = false };
    readonly Font _font;
    readonly Button _back;
    readonly Label _wait;

    public event Action? CloseRequested, ExitRequested;
    /// <summary>Pide el navegador: con una dirección, o con null para repetir allí la búsqueda.</summary>
    public event Action<string?>? BrowserRequested;

    public static bool Available
    {
        get
        {
            try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
            catch (Exception e) when (e is WebView2RuntimeNotFoundException or DllNotFoundException) { return false; }
        }
    }

    public InfoPanel(float scale)
    {
        int S(float v) => (int)MathF.Round(v * scale);
        BackColor = Back;
        Cursor = Cursors.Default;
        _font = new Font("Segoe UI", 14 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        Button Make(string text, string name, int width, DockStyle dock, Action click)
        {
            var b = new Button
            {
                Text = text, AccessibleName = name, Width = width, Dock = dock, FlatStyle = FlatStyle.Flat, BackColor = Back,
                ForeColor = Color.White, Font = _font, TabStop = false, UseVisualStyleBackColor = false, Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = b.FlatAppearance.MouseDownBackColor = Hover;
            b.Click += (_, _) => click();
            return b;
        }
        var head = new Panel { Dock = DockStyle.Top, Height = S(PanelPlace.Header), BackColor = Back };
        _back = Make("←", "Atrás", S(44), DockStyle.Left, () => { _web.CoreWebView2?.GoBack(); _web.Focus(); });
        _back.Visible = false;
        var open = Make("Abrir en el navegador", "Abrir en el navegador", S(170), DockStyle.Right, () =>
            BrowserRequested?.Invoke(_web.Source is { } u && LensLauncher.IsWeb(u) && !LensLauncher.IsGoogle(u) ? u.AbsoluteUri : null));
        open.ForeColor = Accent;
        var title = new Label
        {
            Text = "Google Lens", Font = _font, ForeColor = Color.White, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(S(10), 0, 0, 0)
        };
        head.Controls.AddRange([title, _back, open, Make("✕", "Cerrar información", S(44), DockStyle.Right, () => CloseRequested?.Invoke())]);
        _wait = new Label { Text = "Buscando información…", Font = _font, ForeColor = Color.White, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        _web.Dock = DockStyle.Fill;
        _web.DefaultBackgroundColor = Back;
        // El teclado lo tiene la página: Esc llega por aquí y no por la ventana de recorte.
        _web.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { e.Handled = true; ExitRequested?.Invoke(); } };
        Controls.AddRange([_web, _wait, head]);
    }

    public async Task LoadAsync(string url)
    {
        // Perfil propio: no usa ni toca las cookies del navegador del usuario.
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CentauriLens", "WebView");
        var env = await CoreWebView2Environment.CreateAsync(null, data, new CoreWebView2EnvironmentOptions { Language = "es" });
        if (IsDisposed) return;
        _web.Visible = true; // necesita su ventana creada; el aviso queda delante hasta que haya algo que ver
        _wait.BringToFront();
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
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
            e.Cancel = Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && !LensLauncher.IsWeb(u) && u.Scheme is not ("about" or "data" or "blob");
        core.HistoryChanged += (_, _) => _back.Visible = core.CanGoBack;
        core.NavigationCompleted += (_, e) =>
        {
            if (_web.Source.IsLoopback && e.IsSuccess) return; // la página que envía el recorte; ahora viene la de Google
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            _wait.Visible = !e.IsSuccess && e.HttpStatusCode == 0;
            _wait.Text = "No se pudo conectar con Google Lens. Revisa tu conexión.";
        };
        core.Navigate(url);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _font.Dispose();
    }
}
