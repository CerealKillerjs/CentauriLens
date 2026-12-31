using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using CentauriLens.Core;
using TextLayout = CentauriLens.Core.Layout;

namespace CentauriLens;

/// <summary>Pantalla congelada sobre la que se elige la zona y se muestran las acciones y la traducción.</summary>
sealed class OverlayForm : Form
{
    sealed record Tool(string Id, string Text, Rectangle Rect);

    static readonly Color Accent = Color.FromArgb(138, 180, 248), Panel = Color.FromArgb(32, 33, 36), PanelHover = Color.FromArgb(60, 64, 67);

    readonly Bitmap _shot, _dim;
    readonly Rectangle _area;
    readonly Settings _settings;
    readonly OcrEngine _ocr;
    readonly CancellationTokenSource _closing = new();

    Point _anchor;
    Rectangle _sel;
    bool _dragging;
    List<Tool> _tools = [];
    string? _hover;
    string _status = "";
    Rectangle _statusRect;
    float _scale = 1;
    Task<List<OcrLine>>? _lines;
    CancellationTokenSource? _work;
    List<Paragraph>? _paragraphs;
    Bitmap? _translated;
    bool _showOriginal, _busy;
    InfoPanel? _info;
    Box _infoBox;            // el panel entero, con su marco; la página va dentro
    PanelImage? _frame;
    string? _infoHover;
    LanguagePicker? _picker;
    bool? _barAbove; // lado de la barra, fijo mientras no cambie la selección

    public OverlayForm(Bitmap shot, Rectangle area, Settings settings, OcrEngine ocr)
    {
        (_shot, _area, _settings, _ocr) = (shot, area, settings, ocr);
        _dim = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(_dim))
        {
            g.DrawImageUnscaled(shot, 0, 0);
            using var veil = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
            g.FillRectangle(veil, 0, 0, shot.Width, shot.Height);
        }
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        Text = "CentauriLens";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Bounds = area;
        _scale = Native.ScaleAt(Cursor.Position);
        ShowHint("Arrastra para elegir una zona. Esc para salir.");
    }

    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x80; return p; } // fuera de Alt+Tab
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_DPICHANGED) return; // se trabaja siempre en píxeles reales
        // Sin menú de ventana, Alt solo serviría para dejarla esperando una letra.
        if (m.Msg == Native.WM_SYSCOMMAND && ((int)m.WParam & 0xFFF0) == Native.SC_KEYMENU) return;
        if (m.Msg is Native.WM_SYSKEYDOWN or Native.WM_SYSKEYUP)
        {
            if (m.Msg == Native.WM_SYSKEYDOWN && (Keys)(int)m.WParam == Keys.F4) Close();
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Bounds = _area; }

    int S(float v) => (int)MathF.Round(v * _scale);
    Font UiFont() => new("Segoe UI", 14 * _scale, FontStyle.Regular, GraphicsUnit.Pixel);

    // ---------- Ratón y teclado ----------

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (_picker is not null) { ClosePicker(); return; }
        if (e.Button == MouseButtons.Right)
        {
            if (_sel.IsEmpty) Close(); else Reset();
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (_tools.FirstOrDefault(t => t.Rect.Contains(e.Location)) is { } tool) { Run(tool.Id); return; }
        if (ToolBarRect().Contains(e.Location)) return;
        if (_info is not null && ToRect(_infoBox).Contains(e.Location))
        {
            if (_frame!.At(e.X - _infoBox.X, e.Y - _infoBox.Y) is { } button) Run(button);
            return;
        }
        Reset();
        _anchor = e.Location;
        _dragging = true;
        _status = "";
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            var old = _sel;
            _sel = Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(
                Math.Min(_anchor.X, e.X), Math.Min(_anchor.Y, e.Y), Math.Max(_anchor.X, e.X), Math.Max(_anchor.Y, e.Y)));
            var dirty = old.IsEmpty ? _sel : Rectangle.Union(old, _sel);
            dirty.Inflate(6, 6);
            dirty = Rectangle.Union(dirty, SizeLabel(_sel));
            if (!old.IsEmpty) dirty = Rectangle.Union(dirty, SizeLabel(old));
            Invalidate(dirty);
            return;
        }
        string? hover = _tools.FirstOrDefault(t => t.Rect.Contains(e.Location))?.Id;
        bool inPanel = hover is null && _info is not null && ToRect(_infoBox).Contains(e.Location);
        string? button = inPanel ? _frame!.At(e.X - _infoBox.X, e.Y - _infoBox.Y) : null;
        Cursor = hover is not null || button is not null ? Cursors.Hand : inPanel ? Cursors.Default : Cursors.Cross;
        if (button != _infoHover) { _infoHover = button; DrawFrame(); }
        if (hover == _hover) return;
        _hover = hover;
        Invalidate(ToolBarRect());
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!_dragging || e.Button != MouseButtons.Left) return;
        _dragging = false;
        if (_sel.Width < 8 || _sel.Height < 8)
        {
            // Un clic suelto no es un intento de recortar; un arrastre corto sí merece explicación.
            bool click = _sel.Width < 3 && _sel.Height < 3;
            Reset();
            ShowHint(click ? "Arrastra para elegir una zona. Esc para salir." : "Zona demasiado pequeña. Arrastra para elegir una mayor.");
            return;
        }
        _barAbove = null;
        var c = new Point(_sel.X + _sel.Width / 2 + _area.X, _sel.Y + _sel.Height / 2 + _area.Y);
        _scale = Native.ScaleAt(c);
        LayoutTools();
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_picker is not null) return; // se está escribiendo en el buscador
        if (e.KeyCode == Keys.Escape) { Close(); return; }
        if (_sel.IsEmpty || _dragging) return;
        if (e.Control && e.KeyCode == Keys.C) { Run("image"); return; }
        switch (e.KeyCode)
        {
            case Keys.Enter or Keys.B or Keys.I: Run("search"); break;
            case Keys.T: Run("translate"); break;
            case Keys.C: Run("copy"); break;
        }
    }

    void Run(string id)
    {
        switch (id)
        {
            case "search": _ = ShowInfoAsync(); break;
            case "translate":
                if (_translated is null) _ = TranslateAsync();
                else { _showOriginal = !_showOriginal; LayoutTools(); Invalidate(); }
                break;
            case "lang":
                ShowLanguages();
                break;
            case "copy": _ = CopyTextAsync(); break;
            case "image": CopyImage(); break;
            case "close": Close(); break;
            case "info-close": CloseInfo(); break;
            case "info-back": _info?.GoBack(); break;
            case "info-browser": OpenBrowser(_info?.Address); break;
        }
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
        _showOriginal = _busy = false;
        _sel = Rectangle.Empty;
        _tools = [];
        _hover = null;
        _status = "";
        Cursor = Cursors.Cross;
        Invalidate();
    }

    // ---------- Acciones ----------

    Bitmap Crop() => _shot.Clone(_sel, PixelFormat.Format24bppRgb);

    static byte[] Encode(Bitmap b, bool jpeg)
    {
        using var ms = new MemoryStream();
        if (jpeg)
        {
            using var p = new EncoderParameters(1);
            p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
            b.Save(ms, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), p);
        }
        else b.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>Prepara el recorte para Google Lens y devuelve la dirección local que lo envía.</summary>
    string LensUrl()
    {
        using var crop = Crop();
        float k = Math.Min(1f, 1600f / Math.Max(crop.Width, crop.Height));
        using var send = k < 1 ? Shrink(crop, k) : (Bitmap)crop.Clone();
        bool jpeg = send.Width * send.Height > 600_000;
        return LensLauncher.Start(Encode(send, jpeg), jpeg ? "image/jpeg" : "image/png", send.Width, send.Height, "es");
    }

    /// <summary>Muestra lo que Google Lens sabe del recorte en un panel junto a la selección.</summary>
    async Task ShowInfoAsync()
    {
        if (_info is not null) { CloseInfo(); return; }
        // Sin WebView2 (algunos Windows 10) no hay panel: se abre el navegador, como siempre.
        if (!InfoPanel.Available) { OpenBrowser(null); return; }
        SetStatus("");
        var area = MonitorRect(new Point(_sel.X + _sel.Width / 2, _sel.Y + _sel.Height / 2));
        _infoBox = PanelPlace.Beside(ToBox(_sel), ToBox(area), _scale);
        _infoBox = ToBox(ToRect(_infoBox));
        var page = ToRect(PanelFrame.Page(_infoBox, _scale));
        // Con su tamaño real pero fuera de la vista hasta que haya algo que enseñar.
        var panel = _info = new InfoPanel { Bounds = page with { X = ClientSize.Width + 10 } };
        panel.ExitRequested += Close;
        panel.Changed += () =>
        {
            if (panel != _info) return;
            panel.Left = panel.Ready ? page.X : ClientSize.Width + 10;
            DrawFrame();
        };
        Controls.Add(panel);
        DrawFrame();
        LayoutTools();
        try { await panel.LoadAsync(LensUrl()); }
        catch (Exception)
        {
            if (panel != _info || IsDisposed) return; // se ha cerrado mientras cargaba
            CloseInfo();
            OpenBrowser(null); // el motor web de Windows no ha arrancado
        }
    }

    /// <summary>Lo que ocupa el panel con su sombra.</summary>
    Rectangle FrameRect() => _frame is null ? Rectangle.Empty
        : new((int)_infoBox.X - _frame.Pad, (int)_infoBox.Y - _frame.Pad, _frame.Bitmap.Width, _frame.Bitmap.Height);

    void DrawFrame()
    {
        if (_info is null) return;
        _frame?.Dispose();
        _frame = PanelFrame.Paint(_infoBox.W, _infoBox.H, _info.CanGoBack, _infoHover, _info.Error, _scale);
        var area = FrameRect();
        if (_info.Ready) area.Height = _info.Top - area.Top; // con la página delante solo cambia la cabecera
        Invalidate(area);
    }

    void CloseInfo()
    {
        if (_info is not { } panel) return;
        _info = null;
        var area = FrameRect();
        _frame?.Dispose();
        (_frame, _infoHover) = (null, null);
        Invalidate(area);
        Controls.Remove(panel);
        // Fuera del evento del propio panel, que puede ser quien lo ha pedido.
        BeginInvoke(panel.Dispose);
        if (_sel.IsEmpty) return;
        LayoutTools();
        Focus();
    }

    void OpenBrowser(string? url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url ?? LensUrl()) { UseShellExecute = true });
            Close();
        }
        catch (Exception e) { SetStatus("No se pudo abrir el navegador: " + e.Message); }
    }

    void ShowLanguages()
    {
        if (_picker is not null) { ClosePicker(); return; }
        var bar = _tools.First(t => t.Id == "lang").Rect;
        var mon = MonitorRect(new Point(bar.X, bar.Y));
        var size = LanguagePicker.SizeFor(_scale);
        int gap = S(12), under = bar.Bottom + gap, over = bar.Y - gap - size.Height;
        int y = under + size.Height <= mon.Bottom || over < mon.Y ? Math.Max(mon.Y, Math.Min(under, mon.Bottom - size.Height)) : over;
        _picker = new LanguagePicker(_settings.TargetLang, _scale) { Location = new(Math.Clamp(bar.X, mon.X, Math.Max(mon.X, mon.Right - size.Width)), y) };
        _picker.Cancelled += ClosePicker;
        _picker.Picked += code =>
        {
            ClosePicker();
            _settings.TargetLang = code;
            _settings.Save();
            LayoutTools();
            _ = TranslateAsync();
        };
        Controls.Add(_picker);
        _picker.BringToFront();
        _picker.FocusQuery();
    }

    void ClosePicker()
    {
        if (_picker is not { } picker) return;
        _picker = null;
        Controls.Remove(picker);
        BeginInvoke(picker.Dispose);
        Focus();
    }

    static Box ToBox(Rectangle r) => new(r.X, r.Y, r.Width, r.Height);
    static Rectangle ToRect(Box b) => Rectangle.Round(new RectangleF(b.X, b.Y, b.W, b.H));

    static Bitmap Shrink(Bitmap src, float k)
    {
        var dst = new Bitmap(Math.Max(1, (int)(src.Width * k)), Math.Max(1, (int)(src.Height * k)), PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(src, new Rectangle(0, 0, dst.Width, dst.Height));
        return dst;
    }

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
        if (_busy || _sel.IsEmpty) return;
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
            SetStatus(ps.All(p => p.SourceLang.Split('-')[0] == lang.Split('-')[0]) ? $"El texto ya está en {Settings.LangName(lang).ToLower()}." : "");
            Invalidate();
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
            string t = string.Join(Environment.NewLine, _paragraphs!.Select(p => p.Translation));
            SetClipboard(() => Clipboard.SetText(t), "Traducción copiada.");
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
            else SetClipboard(() => Clipboard.SetText(TextLayout.PlainText(lines)), "Texto copiado.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { SetStatus("No se pudo leer el texto: " + e.Message); }
        finally { if (!ct.IsCancellationRequested) _busy = false; }
    }

    /// <summary>Copia lo que se ve en la selección: el recorte o, si está a la vista, su traducción.</summary>
    void CopyImage()
    {
        bool translated = _translated is not null && !_showOriginal;
        using var b = translated ? _translated!.Clone(new Rectangle(Point.Empty, _translated.Size), PixelFormat.Format24bppRgb) : Crop();
        SetClipboard(() => Clipboard.SetImage(b), translated ? "Imagen traducida copiada." : "Imagen copiada.");
    }

    void SetClipboard(Action set, string done)
    {
        try { set(); SetStatus(done); }
        catch (System.Runtime.InteropServices.ExternalException) { SetStatus("El portapapeles está ocupado. Prueba otra vez."); }
    }

    // ---------- Disposición y pintura ----------

    /// <summary>Zona útil del monitor, sin la barra de tareas.</summary>
    Rectangle MonitorRect(Point client)
    {
        var r = Screen.FromPoint(new Point(client.X + _area.X, client.Y + _area.Y)).WorkingArea;
        r.Offset(-_area.X, -_area.Y);
        return r;
    }

    Rectangle ToolBarRect()
    {
        if (_tools.Count == 0) return Rectangle.Empty;
        var r = Rectangle.Union(_tools[0].Rect, _tools[^1].Rect);
        r.Inflate(S(6), S(6));
        return r;
    }

    void LayoutTools()
    {
        if (_sel.IsEmpty) return;
        (string, string)[] items =
        [
            ("search", "Información"),
            ("translate", _translated is null ? "Traducir" : _showOriginal ? "Ver traducción" : "Ver original"),
            ("lang", Settings.LangName(_settings.TargetLang) + " ▾"),
            ("copy", _translated is not null && !_showOriginal ? "Copiar traducción" : "Copiar texto"),
            ("image", _translated is not null && !_showOriginal ? "Copiar imagen traducida" : "Copiar imagen"),
            ("close", "✕"),
        ];
        using var font = UiFont();
        int h = S(34), gap = S(2), pad = S(12), margin = S(12);
        var widths = items.Select(i => TextRenderer.MeasureText(i.Item2, font, Size.Empty, TextFormatFlags.NoPadding).Width + pad * 2).ToArray();
        int total = widths.Sum() + gap * (items.Length - 1);
        var mon = MonitorRect(new Point(_sel.X + _sel.Width / 2, _sel.Y + _sel.Height / 2));
        if (_info is not null) mon = ToRect(PanelPlace.Rest(ToBox(mon), _infoBox));
        int x = Math.Clamp(_sel.X + (_sel.Width - total) / 2, mon.X + margin, Math.Max(mon.X + margin, mon.Right - total - margin));
        int below = _sel.Bottom + margin, above = _sel.Y - h - margin;
        bool fitsBelow = below + h + margin <= mon.Bottom, fitsAbove = above >= mon.Y + margin;
        // Debajo, salvo que allí tape algo y encima no; si no cabe fuera, dentro de la selección.
        _barAbove ??= fitsAbove && (!fitsBelow || (HasContent(new(x, below, total, h)) && !HasContent(new(x, above, total, h))));
        int y = _barAbove.Value ? above : fitsBelow ? below : Math.Min(_sel.Bottom, mon.Bottom) - h - margin * 2;
        var old = ToolBarRect();
        _tools = [];
        for (int i = 0; i < items.Length; i++)
        {
            _tools.Add(new(items[i].Item1, items[i].Item2, new(x, y, widths[i], h)));
            x += widths[i] + gap;
        }
        if (!old.IsEmpty) Invalidate(old);
        Invalidate(ToolBarRect());
    }

    /// <summary>Si en esa zona de la pantalla hay algo más que un fondo liso o un degradado suave.</summary>
    bool HasContent(Rectangle r)
    {
        r.Inflate(S(6), S(6));
        r.Intersect(new Rectangle(Point.Empty, _shot.Size));
        if (r.Width < 4 || r.Height < 4) return false;
        int edges = 0, total = 0;
        for (int y = r.Y; y < r.Bottom; y += 3)
        {
            var last = _shot.GetPixel(r.X, y);
            for (int x = r.X + 2; x < r.Right; x += 2, total++)
            {
                var c = _shot.GetPixel(x, y);
                if (Math.Abs(c.R - last.R) + Math.Abs(c.G - last.G) + Math.Abs(c.B - last.B) > 90) edges++;
                last = c;
            }
        }
        return edges > total * 0.004f;
    }

    string SizeText(Rectangle sel) => $"{sel.Width} × {sel.Height}";

    /// <summary>Dónde va el tamaño mientras se arrastra: sobre la esquina de la selección o, si no cabe, dentro.</summary>
    Rectangle SizeLabel(Rectangle sel)
    {
        using var font = UiFont();
        int w = TextRenderer.MeasureText(SizeText(sel), font, Size.Empty, TextFormatFlags.NoPadding).Width + S(16), h = S(26), gap = S(6);
        var mon = MonitorRect(_anchor);
        int y = sel.Y - h - gap >= mon.Y ? sel.Y - h - gap : sel.Y + gap;
        return new(Math.Clamp(sel.X, mon.X, Math.Max(mon.X, mon.Right - w)), y, w, h);
    }

    void ShowHint(string text) => SetStatus(text);

    void SetStatus(string text)
    {
        if (IsDisposed) return;
        Invalidate(_statusRect);
        _status = text;
        if (text.Length == 0) return;
        using var font = UiFont();
        var size = TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding);
        int w = size.Width + S(28), h = S(34);
        var bar = ToolBarRect();
        Rectangle mon;
        int x, y;
        if (bar.IsEmpty)
        {
            var c = Cursor.Position;
            mon = MonitorRect(new Point(c.X - _area.X, c.Y - _area.Y));
            (x, y) = (mon.X + (mon.Width - w) / 2, mon.Y + S(28));
        }
        else
        {
            mon = MonitorRect(new Point(bar.X + bar.Width / 2, bar.Y + bar.Height / 2));
            x = bar.X + (bar.Width - w) / 2;
            // Al otro lado de la barra respecto a la selección, para no tapar el texto elegido.
            int under = bar.Bottom + S(6), over = bar.Y - h - S(6);
            y = (_barAbove == true && over >= mon.Y) || under + h > mon.Bottom ? over : under;
        }
        _statusRect = new(Math.Clamp(x, mon.X, Math.Max(mon.X, mon.Right - w)), y, w, h);
        Invalidate(_statusRect);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(_dim, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
        if (!_sel.IsEmpty)
        {
            var vis = Rectangle.Intersect(e.ClipRectangle, _sel);
            if (!vis.IsEmpty)
            {
                if (_translated is not null && !_showOriginal)
                    g.DrawImage(_translated, vis, new Rectangle(vis.X - _sel.X, vis.Y - _sel.Y, vis.Width, vis.Height), GraphicsUnit.Pixel);
                else g.DrawImage(_shot, vis, vis, GraphicsUnit.Pixel);
            }
        }
        g.CompositingMode = CompositingMode.SourceOver;
        if (!_sel.IsEmpty)
        {
            using var pen = new Pen(Accent, 2);
            g.DrawRectangle(pen, _sel.X - 1, _sel.Y - 1, _sel.Width + 2, _sel.Height + 2);
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = UiFont();
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        if (_dragging && _sel.Width > 0 && _sel.Height > 0)
        {
            var label = SizeLabel(_sel);
            FillRound(g, label, S(7), Panel);
            TextRenderer.DrawText(g, SizeText(_sel), font, label, Color.White, flags);
        }
        if (_tools.Count > 0)
        {
            FillRound(g, ToolBarRect(), S(10), Panel);
            foreach (var t in _tools)
            {
                if (t.Id == _hover) FillRound(g, t.Rect, S(7), PanelHover);
                TextRenderer.DrawText(g, t.Text, font, t.Rect, t.Id is "search" or "translate" ? Accent : Color.White, flags);
            }
        }
        if (_frame is not null && e.ClipRectangle.IntersectsWith(FrameRect()))
        {
            var b = _frame.Bitmap;
            using var image = new Bitmap(b.Width, b.Height, b.RowBytes, PixelFormat.Format32bppPArgb, b.GetPixels());
            g.DrawImage(image, FrameRect(), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel);
        }
        if (_status.Length > 0)
        {
            FillRound(g, _statusRect, S(10), Panel);
            TextRenderer.DrawText(g, _status, font, _statusRect, Color.White, flags);
        }
    }

    static void FillRound(Graphics g, Rectangle r, int radius, Color c)
    {
        using var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d - 1, d, d, 90, 90);
        path.CloseFigure();
        using var b = new SolidBrush(c);
        g.FillPath(b, path);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closing.Cancel();
            _shot.Dispose();
            _dim.Dispose();
            _translated?.Dispose();
            _frame?.Dispose();
        }
        base.Dispose(disposing);
    }
}
