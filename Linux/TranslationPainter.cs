using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CentauriLens.Core;
using SkiaSharp;
using TextLayout = CentauriLens.Core.Layout;

namespace CentauriLens;

/// <summary>Tapa el texto original con su color de fondo y escribe la traducción en el mismo sitio.</summary>
static class TranslationPainter
{
    public static Bitmap Render(SKBitmap source, List<Paragraph> paragraphs)
    {
        var size = new PixelSize(source.Width, source.Height);
        var image = new RenderTargetBitmap(size);
        using var original = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, source.GetPixels(), size, new Vector(96, 96), source.RowBytes);
        using var g = image.CreateDrawingContext();
        g.DrawImage(original, new Rect(original.Size));
        var colors = paragraphs.Select(p => Colors(source, p)).ToList();

        // Primero se tapan todos los originales y después se escribe, para no pisar traducciones.
        for (int i = 0; i < paragraphs.Count; i++)
        {
            if (Same(paragraphs[i])) continue;
            foreach (var l in paragraphs[i].Lines)
                g.FillRectangle(colors[i].Back, new Rect(l.Box.X - 2, l.Box.Y - 1, l.Box.W + 4, l.Box.H + 2));
        }
        for (int i = 0; i < paragraphs.Count; i++)
            if (!Same(paragraphs[i])) Draw(g, paragraphs[i], paragraphs, colors[i], image.Size);
        return image;
    }

    static bool Same(Paragraph p) => p.Translation.Length == 0 || p.Translation == p.Text;

    static void Draw(DrawingContext g, Paragraph p, List<Paragraph> all, (IBrush Back, IBrush Fore) color, Size size)
    {
        // Espacio libre a la derecha y debajo, hasta el siguiente texto o el borde del recorte.
        double right = size.Width - 2, bottom = size.Height;
        foreach (var o in all)
        {
            if (o == p) continue;
            if (o.Box.Y < p.Box.Bottom && o.Box.Bottom > p.Box.Y && o.Box.X >= p.Box.Right) right = Math.Min(right, o.Box.X - 6);
            if (o.Box.X < p.Box.Right && o.Box.Right > p.Box.X && o.Box.Y >= p.Box.Bottom - 3) bottom = Math.Min(bottom, o.Box.Y);
        }
        bool single = p.Lines.Count == 1;
        double maxW = Math.Max(p.Box.W, single ? right - p.Box.X : p.Box.W) + 2;
        double maxH = Math.Max(p.Box.H, Math.Min(bottom - p.Box.Y, p.Box.H + (single ? 0 : p.LineHeight * 0.6)));
        var flow = TextLayout.IsRtl(p.Translation) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        // Si falta algún signo en el tipo de letra, el sistema busca otro que lo tenga.
        FormattedText Text(double px, bool wrap)
        {
            var t = new FormattedText(p.Translation, CultureInfo.InvariantCulture, flow, Typeface.Default, px, color.Fore);
            if (wrap) t.MaxTextWidth = maxW;
            return t;
        }

        double px = Math.Max(8, p.LineHeight * 0.72), min = Math.Max(7, px * 0.5);
        FormattedText text;
        while (true)
        {
            text = Text(px, !single);
            if (px <= min || (text.Width <= maxW && text.Height <= maxH * 1.12)) break;
            px = Math.Max(min, px - 0.5);
        }
        // Ni con la letra mínima cabe en una línea: se parte y ocupa el hueco de debajo.
        if (single && text.Width > maxW) text = Text(px, true);

        double w = Math.Max(p.Box.W, Math.Min(text.Width + 2, maxW)), h = text.Height;
        double x = p.Centered ? p.Box.CenterX - w / 2 : p.Box.X;
        double y = p.Box.Y + Math.Max(0, (p.Box.H - h) / 2);
        text.MaxTextWidth = w + 1;
        text.TextAlignment = p.Centered ? TextAlignment.Center : TextAlignment.Start;
        g.FillRectangle(color.Back, new Rect(x - 2, y, w + 4, h));
        g.DrawText(text, new Point(x, y));
    }

    static (IBrush Back, IBrush Fore) Colors(SKBitmap image, Paragraph p)
    {
        // Fondo: el color más repetido. Texto: la media de los píxeles que más se alejan de él.
        var px = image.GetPixelSpan();
        var count = new Dictionary<int, (int N, long R, long G, long B)>();
        var all = new List<(int R, int G, int B)>();
        foreach (var l in p.Lines)
        {
            int x0 = Math.Max(0, (int)l.Box.X), x1 = Math.Min(image.Width, (int)l.Box.Right), y0 = Math.Max(0, (int)l.Box.Y), y1 = Math.Min(image.Height, (int)l.Box.Bottom);
            int step = Math.Max(1, (int)Math.Sqrt((x1 - x0) * (double)(y1 - y0) / 20000));
            for (int y = y0; y < y1; y += step)
                for (int x = x0; x < x1; x += step)
                {
                    int i = y * image.RowBytes + x * 4, b = px[i], gg = px[i + 1], r = px[i + 2];
                    int key = (r >> 4 << 8) | (gg >> 4 << 4) | (b >> 4);
                    count.TryGetValue(key, out var c);
                    count[key] = (c.N + 1, c.R + r, c.G + gg, c.B + b);
                    all.Add((r, gg, b));
                }
        }
        if (all.Count == 0) return (Brushes.White, Brushes.Black);
        var m = count.Values.MaxBy(c => c.N);
        int br = (int)(m.R / m.N), bg = (int)(m.G / m.N), bb = (int)(m.B / m.N);
        int Dist((int R, int G, int B) c) => Math.Abs(c.R - br) + Math.Abs(c.G - bg) + Math.Abs(c.B - bb);
        var far = all.OrderByDescending(Dist).Take(Math.Max(1, all.Count / 40)).ToList();
        (int R, int G, int B) fore = ((int)far.Average(c => c.R), (int)far.Average(c => c.G), (int)far.Average(c => c.B));
        if (Dist(fore) < 120) fore = br * 3 + bg * 6 + bb > 1280 ? (0, 0, 0) : (255, 255, 255);
        return (new SolidColorBrush(Color.FromRgb((byte)br, (byte)bg, (byte)bb)), new SolidColorBrush(Color.FromRgb((byte)fore.R, (byte)fore.G, (byte)fore.B)));
    }
}
