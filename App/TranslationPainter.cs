using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using CentauriLens.Core;
using TextLayout = CentauriLens.Core.Layout;

namespace CentauriLens;

/// <summary>Tapa el texto original con su color de fondo y escribe la traducción en el mismo sitio.</summary>
static class TranslationPainter
{
    public static Bitmap Render(Bitmap source, List<Paragraph> paragraphs)
    {
        var px = Pixels(source, out int stride);
        var image = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(image);
        g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var colors = paragraphs.Select(p => Colors(px, stride, source.Width, source.Height, p)).ToList();

        // Primero se tapan todos los originales y después se escribe, para no pisar traducciones.
        for (int i = 0; i < paragraphs.Count; i++)
        {
            if (Same(paragraphs[i])) continue;
            using var bg = new SolidBrush(colors[i].Back);
            foreach (var l in paragraphs[i].Lines)
                g.FillRectangle(bg, l.Box.X - 2, l.Box.Y - 1, l.Box.W + 4, l.Box.H + 2);
        }
        for (int i = 0; i < paragraphs.Count; i++)
            if (!Same(paragraphs[i])) Draw(g, paragraphs[i], paragraphs, colors[i], source.Size);
        return image;
    }

    static bool Same(Paragraph p) => p.Translation.Length == 0 || p.Translation == p.Text;

    static void Draw(Graphics g, Paragraph p, List<Paragraph> all, (Color Back, Color Fore) color, Size size)
    {
        // Espacio libre a la derecha y debajo, hasta el siguiente texto o el borde del recorte.
        float right = size.Width - 2, bottom = size.Height;
        foreach (var o in all)
        {
            if (o == p) continue;
            if (o.Box.Y < p.Box.Bottom && o.Box.Bottom > p.Box.Y && o.Box.X >= p.Box.Right) right = Math.Min(right, o.Box.X - 6);
            if (o.Box.X < p.Box.Right && o.Box.Right > p.Box.X && o.Box.Y >= p.Box.Bottom - 3) bottom = Math.Min(bottom, o.Box.Y);
        }
        bool single = p.Lines.Count == 1;
        float maxW = Math.Max(p.Box.W, single ? right - p.Box.X : p.Box.W) + 2;
        float maxH = Math.Max(p.Box.H, Math.Min(bottom - p.Box.Y, p.Box.H + (single ? 0 : p.LineHeight * 0.6f)));

        using var fmt = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.None };
        fmt.FormatFlags &= ~StringFormatFlags.LineLimit;
        fmt.FormatFlags |= StringFormatFlags.NoClip;
        if (TextLayout.IsRtl(p.Translation)) fmt.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
        if (single) fmt.FormatFlags |= StringFormatFlags.NoWrap;

        float px = Math.Max(8, p.LineHeight * 0.72f), min = Math.Max(7, px * 0.5f);
        SizeF need;
        string family = FontFor(p.Translation);
        Font font;
        while (true)
        {
            font = new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel);
            need = g.MeasureString(p.Translation, font, single ? new SizeF(100000, 1000) : new SizeF(maxW, 100000), fmt);
            if (px <= min || (need.Width <= maxW && need.Height <= maxH * 1.12f)) break;
            font.Dispose();
            px = Math.Max(min, px - 0.5f);
        }
        if (single && need.Width > maxW)
        {
            // Ni con la letra mínima cabe en una línea: se parte y ocupa el hueco de debajo.
            fmt.FormatFlags &= ~StringFormatFlags.NoWrap;
            need = g.MeasureString(p.Translation, font, new SizeF(maxW, 100000), fmt);
        }
        float w = Math.Max(p.Box.W, Math.Min(need.Width + 2, maxW)), x = p.Box.X;
        if (p.Centered) { x = p.Box.CenterX - w / 2; fmt.Alignment = StringAlignment.Center; }
        float y = p.Box.Y + Math.Max(0, (p.Box.H - need.Height) / 2);
        using (font)
        using (var bg = new SolidBrush(color.Back))
        using (var fg = new SolidBrush(color.Fore))
        {
            g.FillRectangle(bg, x - 2, y, w + 4, need.Height);
            g.DrawString(p.Translation, font, fg, new RectangleF(x, y, w + 1, need.Height + px), fmt);
        }
    }

    // GDI+ no busca por su cuenta un tipo de letra que tenga estos alfabetos.
    static string FontFor(string text) => ScriptClassifier.Dominant(text) switch
    {
        "Hangul" => "Malgun Gothic",
        "CJK" => text.Any(c => c is >= '\u3040' and <= '\u30ff') ? "Yu Gothic UI" : "Microsoft YaHei UI",
        "Devanagari" or "Bengali" or "Gurmukhi" or "Gujarati" or "Oriya" or "Tamil" or "Telugu" or "Kannada" or "Malayalam" or "Sinhala" or "sat" or "mni" => "Nirmala UI",
        "Thai" or "Lao" or "Khmer" => "Leelawadee UI",
        "Myanmar" => "Myanmar Text",
        "Tibetan" => "Microsoft Himalaya",
        "Ethiopic" or "Tifinagh" or "Nko" => "Ebrima",
        "Thaana" => "MV Boli",
        "Canadian_Aboriginal" => "Gadugi",
        _ => "Segoe UI"
    };

    static byte[] Pixels(Bitmap b, out int stride)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            stride = d.Stride;
            var buf = new byte[stride * b.Height];
            Marshal.Copy(d.Scan0, buf, 0, buf.Length);
            return buf;
        }
        finally { b.UnlockBits(d); }
    }

    static (Color Back, Color Fore) Colors(byte[] px, int stride, int w, int h, Paragraph p)
    {
        // Fondo: el color más repetido. Texto: la media de los píxeles que más se alejan de él.
        var count = new Dictionary<int, (int N, long R, long G, long B)>();
        var all = new List<(int R, int G, int B)>();
        foreach (var l in p.Lines)
        {
            int x0 = Math.Max(0, (int)l.Box.X), x1 = Math.Min(w, (int)l.Box.Right), y0 = Math.Max(0, (int)l.Box.Y), y1 = Math.Min(h, (int)l.Box.Bottom);
            int step = Math.Max(1, (int)Math.Sqrt((x1 - x0) * (double)(y1 - y0) / 20000));
            for (int y = y0; y < y1; y += step)
                for (int x = x0; x < x1; x += step)
                {
                    int i = y * stride + x * 4, b = px[i], gg = px[i + 1], r = px[i + 2];
                    int key = (r >> 4 << 8) | (gg >> 4 << 4) | (b >> 4);
                    count.TryGetValue(key, out var c);
                    count[key] = (c.N + 1, c.R + r, c.G + gg, c.B + b);
                    all.Add((r, gg, b));
                }
        }
        if (all.Count == 0) return (Color.White, Color.Black);
        var m = count.Values.MaxBy(c => c.N);
        int br = (int)(m.R / m.N), bgc = (int)(m.G / m.N), bb = (int)(m.B / m.N);
        int Dist((int R, int G, int B) c) => Math.Abs(c.R - br) + Math.Abs(c.G - bgc) + Math.Abs(c.B - bb);
        var far = all.OrderByDescending(Dist).Take(Math.Max(1, all.Count / 40)).ToList();
        var fore = Color.FromArgb((int)far.Average(c => c.R), (int)far.Average(c => c.G), (int)far.Average(c => c.B));
        if (Dist((fore.R, fore.G, fore.B)) < 120) fore = br * 3 + bgc * 6 + bb > 1280 ? Color.Black : Color.White;
        return (Color.FromArgb(br, bgc, bb), fore);
    }
}
