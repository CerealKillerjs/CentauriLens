using SkiaSharp;

namespace CentauriLens.Core;

/// <summary>El marco del panel de información ya pintado, en píxeles. Pad es el borde extra que ocupa la sombra.</summary>
public sealed record PanelImage(SKBitmap Bitmap, int Pad, IReadOnlyList<(string Id, Box Box)> Buttons) : IDisposable
{
    public string? At(float x, float y) => Buttons.FirstOrDefault(b => x >= b.Box.X && x < b.Box.Right && y >= b.Box.Y && y < b.Box.Bottom).Id;
    public void Dispose() => Bitmap.Dispose();
}

/// <summary>El aspecto del panel de información. Se pinta aquí para que sea idéntico en Windows y en Linux.</summary>
public static class PanelFrame
{
    public const float Header = 48, Foot = 12;
    public const uint Back = 0xFF202124;

    static readonly SKColor Surface = new(Back), Raised = new(0x2D, 0x2F, 0x33), Line = new(255, 255, 255, 26), Hover = new(0x3C, 0x40, 0x43),
        Text = new(0xF1, 0xF3, 0xF4), Muted = new(0xA8, 0xAD, 0xB4);

    /// <summary>
    /// Estilo que se añade a los resultados de Google: los colores y la letra del panel, y fuera el logotipo, el cuadro de búsqueda y el pie.
    /// Se apoya en nombres estables de la página; si Google los cambia, se ve su versión oscura normal.
    /// </summary>
    public const string PageStyle = """
        :root{color-scheme:dark}
        html,body,#gsr,#main,#cnt,#cnt>div{background-color:#202124!important}
        body *{font-family:"Segoe UI Variable Text","Segoe UI",system-ui,sans-serif!important}
        header:has(form[role=search]),#sfooter,#footcnt,#lfootercc{display:none!important}
        #rso>div{margin:0 12px 10px!important}
        #rso>div>div{background-color:#2a2c30!important;border-radius:12px!important;overflow:hidden}
        #rso h2{background-color:transparent!important}
        ::-webkit-scrollbar{width:10px}
        ::-webkit-scrollbar-track{background:#202124}
        ::-webkit-scrollbar-thumb{background:#55595f;border:3px solid #202124;border-radius:5px}
        """;

    // Trazos sobre una cuadrícula de 24.
    static readonly Dictionary<string, SKPath> Icons = new Dictionary<string, string>
    {
        ["info-close"] = "M6.5 6.5L17.5 17.5M17.5 6.5L6.5 17.5",
        ["info-back"] = "M19 12H5.5M11.5 6L5.5 12L11.5 18",
        ["info-browser"] = "M14 4.5H19.5V10M19.5 4.5L11.5 12.5M17.5 14V18A1.5 1.5 0 0 1 16 19.5H6A1.5 1.5 0 0 1 4.5 18V8A1.5 1.5 0 0 1 6 6.5H10",
    }.ToDictionary(i => i.Key, i => SKPath.ParseSvgPathData(i.Value));

    static readonly SKTypeface Regular = Face(SKFontStyle.Normal), Strong = Face(new SKFontStyle(600, 5, SKFontStyleSlant.Upright));

    static SKTypeface Face(SKFontStyle style)
    {
        foreach (string name in new[] { "Segoe UI", "Inter", "Cantarell", "Ubuntu", "Noto Sans", "DejaVu Sans" })
            if (SKFontManager.Default.MatchFamily(name, style) is { } f && f.FamilyName.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return f;
        return SKTypeface.FromFamilyName(null, style) ?? SKTypeface.Default;
    }

    /// <summary>El hueco para la página dentro del panel.</summary>
    public static Box Page(Box panel, float scale) =>
        new(panel.X + 1, panel.Y + Header * scale, panel.W - 2, panel.H - (Header + Foot) * scale);

    /// <summary>Pinta el marco. Bajo la página queda un esqueleto, o el error, que se ve mientras no hay página delante.</summary>
    public static PanelImage Paint(float w, float h, bool back, string? hover, string? error, float scale)
    {
        if (!back && hover == "info-back") hover = null; // el botón ya no está bajo el ratón
        float S(float v) => v * scale;
        int pad = (int)MathF.Ceiling(S(20));
        var bitmap = new SKBitmap(new SKImageInfo((int)MathF.Ceiling(w) + pad * 2, (int)MathF.Ceiling(h) + pad * 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        var buttons = new List<(string, Box)>();
        using var c = new SKCanvas(bitmap);
        using var title = new SKFont(Strong, S(14)) { Edging = SKFontEdging.Antialias, Subpixel = true };
        using var font = new SKFont(Regular, S(14)) { Edging = SKFontEdging.Antialias, Subpixel = true };
        c.Clear(SKColors.Transparent);
        c.Translate(pad, pad);

        void Fill(SKRect r, float radius, SKColor color)
        {
            using var p = new SKPaint { IsAntialias = true, Color = color };
            c.DrawRoundRect(r, radius, radius, p);
        }
        void Write(string text, float x, float cy, SKFont f, SKColor color)
        {
            using var p = new SKPaint { IsAntialias = true, Color = color };
            c.DrawText(text, x, cy - (f.Metrics.Ascent + f.Metrics.Descent) / 2, f, p);
        }

        var all = new SKRect(0, 0, w, h);
        using (var shadow = new SKPaint { IsAntialias = true, Color = Surface, ImageFilter = SKImageFilter.CreateDropShadow(0, S(5), S(8), S(8), new SKColor(0, 0, 0, 130)) })
            c.DrawRoundRect(all, S(12), S(12), shadow);
        Fill(all, S(12), Surface);
        all.Inflate(-.5f, -.5f);
        using (var line = new SKPaint { IsAntialias = true, Color = Line, IsStroke = true, StrokeWidth = 1 }) c.DrawRoundRect(all, S(12), S(12), line);

        float cy = S(Header) / 2, b = S(34);
        void Button(string id, float x)
        {
            var r = new SKRect(x, cy - b / 2, x + b, cy + b / 2);
            if (hover == id) Fill(r, S(7), Hover);
            using var p = new SKPaint { IsAntialias = true, Color = hover == id ? Text : Muted, IsStroke = true, StrokeWidth = 1.8f, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
            c.Save();
            c.Translate(r.MidX - S(10), cy - S(10));
            c.Scale(S(20) / 24);
            c.DrawPath(Icons[id], p);
            c.Restore();
            buttons.Add((id, new(r.Left, r.Top, b, b)));
        }
        if (back) Button("info-back", S(7));
        // Al pasar por un icono, el título dice qué hace.
        string? does = hover switch { "info-browser" => "Abrir en el navegador", "info-close" => "Cerrar", "info-back" => "Volver", _ => null };
        Write(does ?? "Información", back ? S(50) : S(18), cy, does is null ? title : font, does is null ? Text : Muted);
        Button("info-close", w - S(7) - b);
        Button("info-browser", w - S(9) - b * 2);

        if (error is not null) { Write(error, (w - font.MeasureText(error)) / 2, h / 2, font, Muted); return new(bitmap, pad, buttons); }
        float left = S(18), y = S(Header) + S(14);
        Write("Buscando información…", left, y, font, Muted);
        y += S(26);
        void Bar(float part, float height, float radius) { Fill(new(left, y, left + (w - left * 2) * part, y + S(height)), S(radius), Raised); y += S(height + 12); }
        foreach (float part in new[] { .55f, 1, .94f, .98f, .7f }) Bar(part, 14, 5);
        y += S(10);
        Bar(1, 160, 12);
        return new(bitmap, pad, buttons);
    }
}
