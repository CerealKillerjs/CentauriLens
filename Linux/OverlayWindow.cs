using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using CentauriLens.Core;
using SkiaSharp;
using TextLayout = CentauriLens.Core.Layout;

namespace CentauriLens;

/// <summary>
/// Pantalla congelada sobre la que se elige la zona y se muestran las acciones y la traducción.
/// Hay una ventana por monitor: así cada una usa su escala y ningún gestor de ventanas las recorta.
/// </summary>
sealed class OverlayWindow : Window
{
    sealed record Tool(string Id, FormattedText Text, Rect Rect);

    const string Hint = "Arrastra para elegir una zona. O: opciones. Esc: salir.";
    static readonly IBrush Accent = Brush.Parse("#8AB4F8"), Panel = Brush.Parse("#202124"), PanelHover = Brush.Parse("#3C4043"),
        Veil = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0));
    static readonly Cursor Cross = new(StandardCursorType.Cross), Hand = new(StandardCursorType.Hand);

    readonly SKBitmap _shot;
    readonly Settings _settings;
    readonly OcrEngine _ocr;
    readonly CancellationTokenSource _closing = new();
    readonly Surface _surface;
    ContextMenu? _menu;

    public Action CloseAll = () => { };
    public Func<IEnumerable<OverlayWindow>> Others = () => [];
    public Action<string> SetLanguage = _ => { };
    public Func<List<Entry>> OptionsMenu = () => [];

    readonly Avalonia.Controls.Panel _root;
    InfoPanel? _info;
    Box _infoBox;        // el panel entero, con su marco; la página va dentro
    PanelImage? _frame;
    Bitmap? _frameImage;
    string? _infoHover;
    LanguagePicker? _picker;
    static bool _toldMissing;
    Bitmap? _image;      // la parte de la captura que corresponde a este monitor
    SKRectI _part;
    Point _anchor;
    Rect _area;          // área útil: el monitor sin paneles ni barras de tareas
    bool _moved;
    double? _barY;       // se decide una vez por selección, para que la barra no salte
    Rect _sel;           // en unidades de la ventana, no en píxeles
    bool _dragging;
    List<Tool> _tools = [];
    string? _hover;
    string _status = "";
    Task<List<OcrLine>>? _lines;
    CancellationTokenSource? _work;
    List<Paragraph>? _paragraphs;
    Bitmap? _translated;
    bool _showOriginal, _busy;

    /// <summary>Lienzo donde se pinta todo; la ventana solo aporta el marco.</summary>
    sealed class Surface(OverlayWindow owner) : Control
    {
        public override void Render(DrawingContext g) => owner.Paint(g);
    }

    public OverlayWindow(SKBitmap shot, Settings settings, OcrEngine ocr)
    {
        (_shot, _settings, _ocr) = (shot, settings, ocr);
        Title = "CentauriLens";
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Topmost = true;
        CanResize = true; // algunos gestores no ponen a pantalla completa una ventana de tamaño fijo
        Background = Brushes.Black;
        Cursor = Cross;
        _surface = new Surface(this);
        Content = _root = new Avalonia.Controls.Panel { Children = { _surface } };
        _status = Hint;
        PositionChanged += (_, _) => FindPart();
        SizeChanged += (_, _) => { FindPart(); _barY = null; CloseInfo(); if (!_sel.IsEmpty()) LayoutTools(); };
        Deactivated += (_, _) => _dragging = false;
    }

    public void ShowOn(Screen screen)
    {
        Position = screen.Bounds.Position;
        (Width, Height) = (screen.Bounds.Width / screen.Scaling, screen.Bounds.Height / screen.Scaling);
        SetPart(screen, screen.Bounds);
        WindowState = WindowState.FullScreen; // antes de mostrarla: si no, los gestores de mosaico la encajan como una más
        Show();
        Activate();
        if (!Desktop.Wayland) Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            CheckPlace(screen);
            PositionChanged += (_, _) => CheckPlace(screen); // hay gestores que la mueven más tarde
        }, TimeSpan.FromMilliseconds(80));
    }

    /// <summary>Corrige lo que algunos gestores de X11 hacen a su manera: el monitor y el foco.</summary>
    void CheckPlace(Screen screen)
    {
        if (!IsVisible) return;
        if (!_moved && !screen.Bounds.Contains(Position + new PixelPoint(2, 2)))
        {
            _moved = true; // un solo intento: si el gestor insiste, se queda donde la ponga
            // XFCE pone a pantalla completa en el monitor del ratón: se saca, se lleva a su sitio y se repite.
            WindowState = WindowState.Normal;
            Position = screen.Bounds.Position;
            WindowState = WindowState.FullScreen;
        }
        if (screen.IsPrimary && !IsActive && !Others().Any(o => o.IsActive) && TryGetPlatformHandle() is { } h) X11.Focus(h.Handle);
    }

    // El gestor de ventanas puede colocarla en un monitor distinto del pedido.
    void FindPart()
    {
        if (!IsVisible || Screens.ScreenFromPoint(Position + new PixelPoint(2, 2)) is not { } s) return;
        // Lo normal es que ocupe un monitor justo. Si el gestor le ha dado otro tamaño, se enseña lo que hay debajo de verdad.
        var size = PixelSize.FromSize(ClientSize, s.Scaling);
        bool exact = Math.Abs(size.Width - s.Bounds.Width) <= 2 && Math.Abs(size.Height - s.Bounds.Height) <= 2;
        SetPart(s, exact ? s.Bounds : new PixelRect(Position, size));
    }

    void SetPart(Screen screen, PixelRect b)
    {
        // En Wayland con escala, la captura puede venir con más píxeles que los que declara XWayland.
        var all = Screens.All.Select(s => s.Bounds).Aggregate((a, b) => a.Union(b));
        double kx = _shot.Width / (double)all.Width, ky = _shot.Height / (double)all.Height;
        var part = new SKRectI((int)Math.Round((b.X - all.X) * kx), (int)Math.Round((b.Y - all.Y) * ky),
            (int)Math.Round((b.Right - all.X) * kx), (int)Math.Round((b.Bottom - all.Y) * ky));
        part.Intersect(new SKRectI(0, 0, _shot.Width, _shot.Height));
        double k = screen.Scaling;
        var w = screen.WorkingArea;
        _area = new Rect((w.X - b.X) / k, (w.Y - b.Y) / k, w.Width / k, w.Height / k).Intersect(new Rect(0, 0, b.Width / k, b.Height / k));
        if (_area.IsEmpty()) _area = new Rect(0, 0, b.Width / k, b.Height / k);
        // Los menús se colocan dentro de una capa (un Canvas) de la ventana. Se recorta por abajo y por la derecha para que
        // no tapen la barra de tareas; el origen no cambia, porque Avalonia calcula la posición desde el de la ventana.
        // Como no son más altos que el área útil, los que no caben suben sin tapar un panel superior.
        Resources["FlyoutThemeMaxHeight"] = _area.Height;
        Styles.Clear();
        Styles.Add(new Style(x => x.Is<Canvas>())
        {
            Setters = { new Setter(MarginProperty, new Thickness(0, 0, b.Width / k - _area.Right, b.Height / k - _area.Bottom)) }
        });
        if (part == _part || part.IsEmpty) return;
        _part = part;
        _image?.Dispose();
        var start = _shot.GetPixels() + part.Top * _shot.RowBytes + part.Left * 4;
        _image = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, start, new PixelSize(part.Width, part.Height), new Vector(96, 96), _shot.RowBytes);
        _surface.InvalidateVisual();
    }

    // ---------- Ratón y teclado ----------

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(_surface);
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (_menu is { IsOpen: true }) { _menu.Close(); return; }
        if (_picker is not null) { ClosePicker(); return; }
        if (kind == PointerUpdateKind.RightButtonPressed)
        {
            if (_sel.IsEmpty() && Others().All(o => o._sel.IsEmpty())) CloseAll();
            else { Reset(); foreach (var o in Others()) o.Reset(); }
            return;
        }
        if (kind != PointerUpdateKind.LeftButtonPressed) return;
        if (_tools.FirstOrDefault(t => t.Rect.Contains(p)) is { } tool) { Run(tool.Id); return; }
        if (ToolBarRect().Contains(p)) return;
        if (_info is not null && ToRect(_infoBox).Contains(p))
        {
            if (PanelButton(p) is { } button) Run(button);
            return;
        }
        foreach (var o in Others()) o.Reset();
        Reset();
        _anchor = p;
        _dragging = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(_surface);
        if (_dragging)
        {
            _sel = new Rect(_anchor, p).Normalize().Intersect(new Rect(_surface.Bounds.Size));
            _surface.InvalidateVisual();
            return;
        }
        string? hover = _tools.FirstOrDefault(t => t.Rect.Contains(p))?.Id;
        bool inPanel = hover is null && _info is not null && ToRect(_infoBox).Contains(p);
        string? button = inPanel ? PanelButton(p) : null;
        Cursor = hover is not null || button is not null ? Hand : inPanel ? Cursor.Default : Cross;
        if (button != _infoHover) { _infoHover = button; DrawFrame(); }
        if (hover == _hover) return;
        _hover = hover;
        _surface.InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging || e.InitialPressMouseButton != MouseButton.Left) return;
        _dragging = false;
        if (_sel.Width < 8 || _sel.Height < 8) 
        {
            bool click = _sel.Width < 2 && _sel.Height < 2;
            Reset();
            SetStatus(click ? Hint : "La zona es demasiado pequeña. Arrastra para elegir una mayor.");
            return;
        }
        LayoutTools();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _picker is not null) return; // la usa un menú abierto o el buscador de idiomas
        if (e.Key == Key.Escape) { CloseAll(); return; }
        if (e.Key == Key.O && e.KeyModifiers == KeyModifiers.None && !_dragging)
        {
            (Others().FirstOrDefault(o => !o._sel.IsEmpty()) ?? this).ShowOptions();
            return;
        }
        // El teclado puede estar en la ventana de otro monitor.
        var target = _sel.IsEmpty() ? Others().FirstOrDefault(o => !o._sel.IsEmpty()) : this;
        target?.Shortcut(e);
    }

    void Shortcut(KeyEventArgs e)
    {
        if (_dragging) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.C: Run(ctrl ? "image" : "copy"); break;
            case Key.Enter or Key.B or Key.I when !ctrl: Run("search"); break;
            case Key.T when !ctrl: Run("translate"); break;
        }
    }

    void Run(string id)
    {
        switch (id)
        {
            case "search": ShowInfo(); break;
            case "translate":
                if (_translated is null) _ = TranslateAsync();
                else { _showOriginal = !_showOriginal; LayoutTools(); }
                break;
            case "lang": ShowLanguages(); break;
            case "options": ShowOptions(); break;
            case "copy": _ = CopyTextAsync(); break;
            case "image": _ = CopyImageAsync(); break;
            case "close": CloseAll(); break;
            case "info-close": CloseInfo(); break;
            case "info-back": _info?.GoBack(); break;
            case "info-browser": OpenBrowser(_info?.Address); break;
        }
    }

    void OpenMenu(string id, List<Entry> entries)
    {
        // Sin selección no hay barra: el menú sale bajo el aviso de arriba.
        var r = _tools.FirstOrDefault(t => t.Id == id)?.Rect ?? new Rect(_area.Center.X - 90, _area.Y + 28, 180, 38);
        _menu?.Close();
        _menu = new ContextMenu
        {
            ItemsSource = Entry.Window(entries), Cursor = Cursor.Default, PlacementRect = r,
            Placement = PlacementMode.BottomEdgeAlignedLeft
        };
        _menu.Open(_surface);
    }

    public void ShowOptions()
    {
        CloseInfo(); // la página se pinta siempre por delante y taparía el menú
        OpenMenu("options", OptionsMenu());
    }

    void Reset()
    {
        ClosePicker();
        CloseInfo();
        _work?.Cancel();
        _work = null;
        _lines = null;
        _paragraphs = null;
        _translated?.Dispose();
        _translated = null;
        _showOriginal = _busy = _dragging = false;
        _sel = default;
        _barY = null;
        _tools = [];
        _hover = null;
        _status = "";
        Cursor = Cross;
        _surface.InvalidateVisual();
    }

    // ---------- Acciones ----------

    /// <summary>El recorte, con los píxeles originales de la captura.</summary>
    SKBitmap Crop()
    {
        var r = PixelSelection();
        var crop = new SKBitmap(new SKImageInfo(r.Width, r.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var c = new SKCanvas(crop);
        c.DrawBitmap(_shot, -r.Left, -r.Top);
        return crop;
    }

    SKRectI PixelSelection()
    {
        double kx = _part.Width / _surface.Bounds.Width, ky = _part.Height / _surface.Bounds.Height;
        int x = Math.Clamp((int)Math.Round(_sel.X * kx), 0, _part.Width - 1), y = Math.Clamp((int)Math.Round(_sel.Y * ky), 0, _part.Height - 1);
        int w = Math.Clamp((int)Math.Round(_sel.Width * kx), 1, _part.Width - x), h = Math.Clamp((int)Math.Round(_sel.Height * ky), 1, _part.Height - y);
        return SKRectI.Create(_part.Left + x, _part.Top + y, w, h);
    }

    static byte[] Encode(SKBitmap b, bool jpeg)
    {
        using var data = b.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 92);
        return data.ToArray();
    }

    /// <summary>Prepara el recorte para Google Lens y devuelve la dirección local que lo envía.</summary>
    string LensUrl()
    {
        using var crop = Crop();
        float k = Math.Min(1f, 1600f / Math.Max(crop.Width, crop.Height));
        using var small = k < 1 ? crop.Resize(new SKSizeI(Math.Max(1, (int)(crop.Width * k)), Math.Max(1, (int)(crop.Height * k))), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) : null;
        var send = small ?? crop;
        bool jpeg = send.Width * send.Height > 600_000;
        return LensLauncher.Start(Encode(send, jpeg), jpeg ? "image/jpeg" : "image/png", send.Width, send.Height, "es");
    }

    /// <summary>Muestra lo que Google Lens sabe del recorte en un panel junto a la selección.</summary>
    void ShowInfo()
    {
        if (_info is not null) { CloseInfo(); return; }
        if (!InfoPanel.Available)
        {
            // Sin WebKitGTK no hay panel: se abre el navegador, y la primera vez se dice cómo tenerlo.
            if (!_toldMissing) _ = Desktop.NotifyAsync("Para ver la información sin abrir el navegador, instala WebKitGTK (en Debian y Ubuntu, el paquete libwebkit2gtk-4.1-0).");
            _toldMissing = true;
            OpenBrowser(null);
            return;
        }
        SetStatus("");
        try
        {
            _infoBox = ToBox(ToRect(PanelPlace.Beside(ToBox(_sel), ToBox(_area), 1)));
            var page = ToRect(PanelFrame.Page(_infoBox, 1));
            // Con su tamaño real pero fuera de la vista hasta que haya algo que enseñar.
            var away = new Thickness(_surface.Bounds.Width + 10, page.Y, 0, 0);
            var panel = new InfoPanel(LensUrl())
            {
                Width = page.Width, Height = page.Height, Margin = away,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top
            };
            panel.ExitRequested += () => CloseAll();
            panel.Changed += () =>
            {
                if (panel != _info) return;
                panel.Margin = panel.Ready ? new Thickness(page.X, page.Y, 0, 0) : away;
                DrawFrame();
            };
            _info = panel;
            _root.Children.Add(panel);
            DrawFrame();
        }
        catch (Exception e) { CloseInfo(); SetStatus("No se pudo mostrar la información: " + e.Message); }
        LayoutTools();
    }

    void DrawFrame()
    {
        if (_info is null) return;
        // Con los píxeles del monitor, para que la letra y los iconos salgan nítidos con cualquier escala.
        float k = (float)(_part.Width / _surface.Bounds.Width);
        _frame?.Dispose();
        _frameImage?.Dispose();
        _frame = PanelFrame.Paint(_infoBox.W * k, _infoBox.H * k, _info.CanGoBack, _infoHover, _info.Error, k);
        var b = _frame.Bitmap;
        _frameImage = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, b.GetPixels(), new PixelSize(b.Width, b.Height), new Vector(96, 96), b.RowBytes);
        _surface.InvalidateVisual();
    }

    string? PanelButton(Point p)
    {
        float k = (float)(_part.Width / _surface.Bounds.Width);
        return _frame?.At((float)(p.X - _infoBox.X) * k, (float)(p.Y - _infoBox.Y) * k);
    }

    void CloseInfo()
    {
        if (_info is not { } panel) return;
        _info = null;
        _infoHover = null;
        _root.Children.Remove(panel);
        _frame?.Dispose();
        _frameImage?.Dispose();
        (_frame, _frameImage) = (null, null);
        _surface.InvalidateVisual();
        if (!_sel.IsEmpty()) LayoutTools();
        if (!Desktop.Wayland && TryGetPlatformHandle() is { } h) X11.Focus(h.Handle); // el teclado estaba en la página
    }

    void OpenBrowser(string? url)
    {
        try
        {
            Desktop.OpenUrl(url ?? LensUrl());
            CloseAll();
        }
        catch (Exception e) { SetStatus("No se pudo abrir el navegador: " + e.Message); }
    }

    void ShowLanguages()
    {
        if (_picker is not null) { ClosePicker(); return; }
        var bar = _tools.First(t => t.Id == "lang").Rect;
        _picker = new LanguagePicker(_settings.TargetLang) { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        double under = bar.Bottom + 12, over = bar.Y - 12 - _picker.Height;
        double y = under + _picker.Height <= _area.Bottom || over < _area.Y ? Math.Max(_area.Y, Math.Min(under, _area.Bottom - _picker.Height)) : over;
        _picker.Margin = new Thickness(Math.Clamp(bar.X, _area.X, Math.Max(_area.X, _area.Right - _picker.Width)), y, 0, 0);
        _picker.Cancelled += ClosePicker;
        _picker.Picked += code =>
        {
            ClosePicker();
            SetLanguage(code);
            LayoutTools();
            _ = TranslateAsync();
        };
        _root.Children.Add(_picker);
    }

    void ClosePicker()
    {
        if (_picker is not { } picker) return;
        _picker = null;
        _root.Children.Remove(picker);
        Focus();
    }

    static Box ToBox(Rect r) => new((float)r.X, (float)r.Y, (float)r.Width, (float)r.Height);
    static Rect ToRect(Box b) => new(Math.Round(b.X), Math.Round(b.Y), Math.Round(b.W), Math.Round(b.H));

    Task<List<OcrLine>> ReadLines(CancellationToken ct)
    {
        if (_lines is { IsFaulted: false, IsCanceled: false }) return _lines;
        using var crop = Crop();
        return _lines = _ocr.ReadAsync(Encode(crop, false), ct);
    }

    CancellationToken NewWork()
    {
        _work ??= CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        return _work.Token;
    }

    async Task TranslateAsync()
    {
        if (_busy || _sel.IsEmpty()) return;
        _busy = true;
        var ct = NewWork();
        string lang = _settings.TargetLang;
        try
        {
            SetStatus("Leyendo el texto…");
            var lines = await ReadLines(ct);
            if (ct.IsCancellationRequested) return;
            if (lines.Count == 0) { SetStatus("No he encontrado texto en esta zona."); return; }
            SetStatus("Traduciendo…");
            var ps = TextLayout.Group(lines);
            await new Translator().TranslateAsync(ps, lang, ct);
            if (ct.IsCancellationRequested) return;
            using var crop = Crop();
            var image = TranslationPainter.Render(crop, ps);
            _translated?.Dispose();
            (_translated, _paragraphs, _showOriginal) = (image, ps, false);
            LayoutTools();
            SetStatus(ps.All(p => p.SourceLang.Split('-')[0] == lang.Split('-')[0]) ? $"El texto ya está en {Settings.LangName(lang).ToLowerInvariant()}." : "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        { SetStatus("No se pudo conectar con Google Translate. Revisa tu conexión."); }
        catch (Exception e) { SetStatus("No se pudo traducir: " + e.Message); }
        finally { if (!ct.IsCancellationRequested) _busy = false; }
    }

    async Task CopyTextAsync()
    {
        if (_busy) return;
        if (_translated is not null && !_showOriginal)
        {
            await SetClipboard(c => c.SetTextAsync(string.Join('\n', _paragraphs!.Select(p => p.Translation))), "Traducción copiada.");
            return;
        }
        _busy = true;
        var ct = NewWork();
        try
        {
            SetStatus("Leyendo el texto…");
            var lines = await ReadLines(ct);
            if (ct.IsCancellationRequested) return;
            if (lines.Count == 0) SetStatus("No he encontrado texto en esta zona.");
            else await SetClipboard(c => c.SetTextAsync(TextLayout.PlainText(lines)), "Texto copiado.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { SetStatus("No se pudo leer el texto: " + e.Message); }
        finally { if (!ct.IsCancellationRequested) _busy = false; }
    }

    /// <summary>Copia lo que se ve en la selección: el recorte o, si está a la vista, su traducción.</summary>
    async Task CopyImageAsync()
    {
        using var crop = Crop();
        bool translated = _translated is not null && !_showOriginal;
        // No se libera: el portapapeles la entrega cuando otro programa la pega.
        // Por eso la traducida se pinta de nuevo: la de pantalla se descarta al cerrar.
        var image = translated ? TranslationPainter.Render(crop, _paragraphs!)
            : new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, crop.GetPixels(), new PixelSize(crop.Width, crop.Height), new Vector(96, 96), crop.RowBytes);
        await SetClipboard(c => c.SetBitmapAsync(image), translated ? "Imagen traducida copiada." : "Imagen copiada.");
    }

    async Task SetClipboard(Func<IClipboard, Task> set, string done)
    {
        try { await set(Clipboard!); SetStatus(done); }
        catch (Exception e) when (e is ExternalException or TimeoutException or InvalidOperationException) { SetStatus("El portapapeles está ocupado. Prueba otra vez."); }
    }

    // ---------- Disposición y pintura ----------

    static FormattedText Label(string text, IBrush color) =>
        new(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 14, color);

    Rect ToolBarRect() => _tools.Count == 0 ? default : _tools[0].Rect.Union(_tools[^1].Rect).Inflate(6);

    void LayoutTools()
    {
        if (_sel.IsEmpty()) return;
        (string Id, string Text)[] items =
        [
            ("search", "Información"),
            ("translate", _translated is null ? "Traducir" : _showOriginal ? "Ver traducción" : "Ver original"),
            ("lang", Settings.LangName(_settings.TargetLang) + " ▾"),
            ("copy", _translated is not null && !_showOriginal ? "Copiar traducción" : "Copiar texto"),
            ("image", _translated is not null && !_showOriginal ? "Copiar imagen traducida" : "Copiar imagen"),
            ("options", "Opciones ▾"),
            ("close", "✕"),
        ];
        const double h = 34, gap = 2, pad = 12, margin = 12;
        var labels = items.Select(i => Label(i.Text, i.Id is "search" or "translate" ? Accent : Brushes.White)).ToArray();
        double total = labels.Sum(l => l.Width + pad * 2) + gap * (items.Length - 1);
        var free = _info is null ? _area : ToRect(PanelPlace.Rest(ToBox(_area), _infoBox));
        double x = Math.Clamp(_sel.X + (_sel.Width - total) / 2, free.X + margin, Math.Max(free.X + margin, free.Right - total - margin));
        double y = _barY ??= BarTop(x, total);
        _tools = [];
        for (int i = 0; i < items.Length; i++)
        {
            double w = labels[i].Width + pad * 2;
            _tools.Add(new(items[i].Id, labels[i], new(Math.Round(x), Math.Round(y), w, h)));
            x += w + gap;
        }
        _surface.InvalidateVisual();
    }

    /// <summary>Debajo de la selección; encima si allí no cabe o tapa menos; y dentro si no hay sitio fuera.</summary>
    double BarTop(double x, double width)
    {
        const double h = 34, margin = 12, edge = 6; // el fondo de la barra sobresale 6 por cada lado
        double below = _sel.Bottom + margin, above = _sel.Y - h - margin;
        bool fitsBelow = below + h + edge <= _area.Bottom, fitsAbove = above - edge >= _area.Y;
        if (!fitsBelow && !fitsAbove) return Math.Min(_sel.Bottom, _area.Bottom) - h - margin;
        if (!fitsBelow || !fitsAbove) return fitsBelow ? below : above;
        double Covered(double y) => Clutter(new Rect(x - edge, y - edge, width + edge * 2, h + edge * 2));
        double under = Covered(below);
        return under > 0.005 && Covered(above) < under / 4 ? above : below;
    }

    /// <summary>Qué parte de una zona tiene contenido: la proporción de píxeles que cambian respecto al vecino.</summary>
    double Clutter(Rect zone)
    {
        double kx = _part.Width / _surface.Bounds.Width, ky = _part.Height / _surface.Bounds.Height;
        int x0 = Math.Max(_part.Left + (int)(zone.X * kx), _part.Left), x1 = Math.Min(_part.Left + (int)(zone.Right * kx), _part.Right - 1);
        int y0 = Math.Max(_part.Top + (int)(zone.Y * ky), _part.Top), y1 = Math.Min(_part.Top + (int)(zone.Bottom * ky), _part.Bottom);
        var px = _shot.GetPixelSpan();
        int changes = 0, total = 0;
        for (int y = y0; y < y1; y += 2)
            for (int x = x0; x < x1; x++, total++)
            {
                int i = y * _shot.RowBytes + x * 4;
                if (Math.Abs(px[i] - px[i + 4]) + Math.Abs(px[i + 1] - px[i + 5]) + Math.Abs(px[i + 2] - px[i + 6]) > 60) changes++;
            }
        return total == 0 ? 0 : changes / (double)total;
    }

    public void SetStatus(string text)
    {
        _status = text;
        _surface.InvalidateVisual();
    }

    void Paint(DrawingContext g)
    {
        if (_image is null) return;
        var size = _surface.Bounds.Size;
        using (g.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None, EdgeMode = EdgeMode.Aliased }))
        {
            g.DrawImage(_image, new Rect(_image.Size), new Rect(size));
            g.FillRectangle(Veil, new Rect(size));
            if (!_sel.IsEmpty())
            {
                using (g.PushClip(_sel)) g.DrawImage(_image, new Rect(_image.Size), new Rect(size));
                if (_translated is not null && !_showOriginal) g.DrawImage(_translated, new Rect(_translated.Size), _sel);
                g.DrawRectangle(null, new Pen(Accent, 2), _sel.Inflate(1));
            }
        }
        var bar = ToolBarRect();
        if (_tools.Count > 0)
        {
            g.DrawRectangle(Panel, null, bar, 10, 10);
            foreach (var t in _tools)
            {
                if (t.Id == _hover) g.DrawRectangle(PanelHover, null, t.Rect, 7, 7);
                g.DrawText(t.Text, t.Rect.Center - new Point(t.Text.Width / 2, t.Text.Height / 2));
            }
        }
        if (_frame is not null && _frameImage is not null)
        {
            double k = _part.Width / size.Width;
            g.DrawImage(_frameImage, new Rect(_infoBox.X - _frame.Pad / k, _infoBox.Y - _frame.Pad / k, _frameImage.Size.Width / k, _frameImage.Size.Height / k));
        }
        if (_dragging && !_sel.IsEmpty())
        {
            // El tamaño, sobre la esquina de la selección o, si no cabe, dentro.
            var px = PixelSelection();
            var text = Label($"{px.Width} × {px.Height}", Brushes.White);
            double tw = text.Width + 16, th = 26, ty = _sel.Y - th - 6 >= _area.Y ? _sel.Y - th - 6 : _sel.Y + 6;
            var tag = new Rect(Math.Round(Math.Clamp(_sel.X, _area.X, Math.Max(_area.X, _area.Right - tw))), Math.Round(ty), tw, th);
            g.DrawRectangle(Panel, null, tag, 7, 7);
            g.DrawText(text, tag.Center - new Point(text.Width / 2, text.Height / 2));
        }
        if (_status.Length == 0) return;
        var label = Label(_status, Brushes.White);
        double w = label.Width + 28, h = 34;
        double x = bar.Width == 0 ? _area.Center.X - w / 2 : bar.Center.X - w / 2, y = bar.Width == 0 ? _area.Y + 28 : bar.Bottom + 6;
        if (y + h > _area.Bottom) y = bar.Y - h - 6;
        var box = new Rect(Math.Round(Math.Clamp(x, 0, Math.Max(0, size.Width - w))), Math.Round(y), w, h);
        g.DrawRectangle(Panel, null, box, 10, 10);
        g.DrawText(label, box.Center - new Point(label.Width / 2, label.Height / 2));
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _closing.Cancel();
        _image?.Dispose();
        _image = null;
        _translated?.Dispose();
        _translated = null;
        _frame?.Dispose();
        _frameImage?.Dispose();
        (_frame, _frameImage) = (null, null);
    }
}

static class RectExtensions
{
    public static bool IsEmpty(this Rect r) => r.Width <= 0 || r.Height <= 0;
}
