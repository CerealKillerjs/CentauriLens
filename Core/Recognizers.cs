using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;
using Tesseract;

namespace CentauriLens.Core;

public readonly record struct Reading(string Text, float Score);

interface IRecognizer : IDisposable { Reading Read(SKBitmap line); }

static class LineImage
{
    /// <summary>Endereza y recorta una línea a partir de las cuatro esquinas detectadas.</summary>
    public static SKBitmap Cut(SKBitmap src, SKPointI[] p, bool keepUpright = false)
    {
        static float Len(SKPointI a, SKPointI b) => MathF.Sqrt((a.X - b.X) * (float)(a.X - b.X) + (a.Y - b.Y) * (float)(a.Y - b.Y));
        float w = Math.Max(1, Math.Max(Len(p[0], p[1]), Len(p[3], p[2]))), h = Math.Max(1, Math.Max(Len(p[0], p[3]), Len(p[1], p[2])));
        // Afín inversa: lleva la esquina superior izquierda a (0,0) y los lados a los ejes.
        var toSource = new SKMatrix((p[1].X - p[0].X) / w, (p[3].X - p[0].X) / h, p[0].X,
                                    (p[1].Y - p[0].Y) / w, (p[3].Y - p[0].Y) / h, p[0].Y, 0, 0, 1);
        bool vertical = !keepUpright && h >= w * 1.5f;
        var dst = new SKBitmap(new SKImageInfo(Math.Max(1, (int)MathF.Round(vertical ? h : w)), Math.Max(1, (int)MathF.Round(vertical ? w : h)), SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var c = new SKCanvas(dst);
        if (!toSource.TryInvert(out var m)) return dst;
        if (vertical) c.Concat(new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1)); // giro de 90° a la izquierda
        c.Concat(m);
        using var img = SKImage.FromBitmap(src);
        c.DrawImage(img, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
        return dst;
    }

    public static SKBitmap Scale(SKBitmap src, int w, int h)
    {
        var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var c = new SKCanvas(dst);
        using var img = SKImage.FromBitmap(src);
        var s = h < src.Height ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKCubicResampler.CatmullRom);
        c.DrawImage(img, new SKRect(0, 0, w, h), s);
        return dst;
    }

    /// <summary>
    /// Ajusta el alto al texto con un margen fijo. El detector deja más aire del que conocen los
    /// modelos propios, y con él confunden alfabetos parecidos.
    /// </summary>
    public static SKBitmap Trim(SKBitmap line)
    {
        var ink = Ink(line);
        int w = line.Width, h = line.Height, top = 0, bottom = h - 1;
        bool Has(int y)
        {
            int n = 0;
            for (int x = 0; x < w; x++) if (ink[y * w + x] > 0.4f) n++;
            return n > 0 && n < w * 0.9f; // una fila llena es un borde o un subrayado, no letras
        }
        while (top < bottom && !Has(top)) top++;
        while (bottom > top && !Has(bottom)) bottom--;
        int text = bottom - top + 1;
        if (text < h * 0.3f) (top, bottom, text) = (0, h - 1, h);
        int pad = Math.Max(1, (int)MathF.Round(text * 0.1f));
        var dst = new SKBitmap(new SKImageInfo(w, text + pad * 2, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var c = new SKCanvas(dst);
        c.Clear(line.GetPixel(0, Math.Min(h - 1, Math.Max(0, top - 1))));
        c.DrawBitmap(line, 0, pad - top);
        return dst;
    }

    public static float[] Gray(SKBitmap b)
    {
        var px = b.GetPixelSpan();
        var g = new float[b.Width * b.Height];
        for (int y = 0, i = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++, i++)
            {
                int o = y * b.RowBytes + x * 4;
                g[i] = (px[o] * 0.114f + px[o + 1] * 0.587f + px[o + 2] * 0.299f) / 255f;
            }
        return g;
    }

    /// <summary>Separa tinta y fondo: 0 es el fondo, 1 el trazo, sea texto claro u oscuro.</summary>
    public static float[] Ink(SKBitmap b)
    {
        var g = Gray(b);
        var sorted = (float[])g.Clone();
        Array.Sort(sorted);
        float bg = sorted[sorted.Length / 2], max = 0.05f;
        for (int i = 0; i < g.Length; i++) { g[i] = Math.Abs(g[i] - bg); max = Math.Max(max, g[i]); }
        for (int i = 0; i < g.Length; i++) g[i] /= max;
        return g;
    }
}

/// <summary>Reconocedor CTC en ONNX: los de PaddleOCR (color) y el propio de tifinagh y n'ko (tinta).</summary>
sealed class CtcRecognizer : IRecognizer
{
    readonly InferenceSession _s;
    readonly string[] _chars;
    readonly bool _ink, _reverse;
    readonly int _height;
    readonly bool[]? _allowed; // un mismo modelo lee varios alfabetos: aquí solo valen los signos del pedido

    public CtcRecognizer(string model, string dict, int height = 48, bool ink = false, bool reverse = false, Func<char, bool>? allowed = null)
    {
        _s = new InferenceSession(model);
        _chars = File.ReadAllText(dict).Replace("\r", "").TrimEnd('\n').Split('\n');
        (_height, _ink, _reverse) = (height, ink, reverse);
        if (allowed is not null) _allowed = _chars.Select(c => c.Length == 0 || c.All(allowed)).ToArray();
    }

    public Reading Read(SKBitmap line)
    {
        using var trimmed = _ink ? LineImage.Trim(line) : null;
        line = trimmed ?? line;
        int w = Math.Clamp((int)MathF.Ceiling(line.Width * (float)_height / line.Height), 16, 3200);
        using var b = LineImage.Scale(line, w, _height);
        int ch = _ink ? 1 : 3, area = w * _height;
        var data = new float[area * ch];
        if (_ink) LineImage.Ink(b).CopyTo(data, 0);
        else
        {
            var px = b.GetPixelSpan();
            for (int y = 0, i = 0; y < _height; y++)
                for (int x = 0; x < w; x++, i++)
                    for (int c = 0; c < 3; c++) data[c * area + i] = px[y * b.RowBytes + x * 4 + c] / 127.5f - 1;
        }
        using var res = _s.Run([NamedOnnxValue.CreateFromTensor(_s.InputMetadata.Keys.First(), new DenseTensor<float>(data, [1, ch, _height, w]))]);
        var t = (DenseTensor<float>)res[0].Value;
        int steps = t.Dimensions[1], n = t.Dimensions[2], last = 0, count = 0;
        var span = t.Buffer.Span;
        var parts = new List<string>();
        float sum = 0;
        for (int i = 0; i < steps; i++)
        {
            var row = span.Slice(i * n, n);
            int best = 0;
            for (int j = 1; j < n; j++)
                if (row[j] > row[best] && (_allowed is null || j > _allowed.Length || _allowed[j - 1])) best = j;
            if (best != 0 && best != last)
            {
                parts.Add(best - 1 < _chars.Length ? _chars[best - 1] : " ");
                sum += row[best];
                count++;
            }
            last = best;
        }
        if (_reverse) parts.Reverse(); // el modelo lee de izquierda a derecha; el texto va al revés
        return new(string.Concat(parts).Trim(), count == 0 ? 0 : sum / count);
    }

    public void Dispose() => _s.Dispose();
}

sealed class TesseractRecognizer : IRecognizer
{
    readonly TesseractEngine _e;
    readonly bool _thai; // el tailandés no separa palabras y el modelo pone un espacio tras cada signo

    static TesseractRecognizer()
    {
        // El paquete pide «libdl», pero sin las herramientas de desarrollo Linux solo tiene libdl.so.2.
        if (OperatingSystem.IsLinux())
            NativeLibrary.SetDllImportResolver(typeof(TesseractEngine).Assembly,
                (name, _, _) => name == "libdl" ? NativeLibrary.Load("libdl.so.2") : IntPtr.Zero);
    }

    public TesseractRecognizer(string dir, string model)
    {
        // Sin diccionarios: con palabras muy largas (etíope, jemer…) la búsqueda se eterniza y apenas ayudan,
        // salvo en cingalés, donde distinguen letras casi iguales.
        _thai = model == "Thai";
        bool words = model == "Sinhala";
        var options = new Dictionary<string, object> { ["load_system_dawg"] = words, ["load_freq_dawg"] = words };
        _e = new TesseractEngine(ShortPath(dir), model, EngineMode.LstmOnly, [], options, false);
        _e.SetVariable("debug_file", OperatingSystem.IsWindows() ? "NUL" : "/dev/null");
    }

    public Reading Read(SKBitmap line)
    {
        const int h = 40, pad = 12;
        int w = Math.Clamp((int)(line.Width * (float)h / line.Height), 8, 6000);
        using var scaled = LineImage.Scale(line, w, h);
        var ink = LineImage.Ink(scaled);
        using var page = new SKBitmap(new SKImageInfo(w + pad * 2, h + pad * 2, SKColorType.Bgra8888, SKAlphaType.Opaque));
        page.Erase(SKColors.White);
        var px = page.GetPixelSpan();
        unsafe
        {
            fixed (byte* p = px)
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        byte v = (byte)(255 - 255 * ink[y * w + x]);
                        byte* o = p + (y + pad) * page.RowBytes + (x + pad) * 4;
                        o[0] = o[1] = o[2] = v;
                    }
        }
        using var png = page.Encode(SKEncodedImageFormat.Png, 100);
        using var pix = Pix.LoadFromMemory(png.ToArray());
        using var result = _e.Process(pix, PageSegMode.SingleLine);
        string text = result.GetText().Trim().Replace("\n", " ");
        if (_thai) text = Regex.Replace(text, @"(?<=[\u0e00-\u0e7f]) +(?=[\u0e00-\u0e7f])", "");
        return new(text, result.GetMeanConfidence());
    }

    public void Dispose() => _e.Dispose();

    // Tesseract abre los archivos con rutas ANSI: con acentos u otros alfabetos en la carpeta fallaría.
    static string ShortPath(string path)
    {
        if (!OperatingSystem.IsWindows() || path.All(char.IsAscii)) return path;
        var buf = new char[1024];
        uint n = GetShortPathNameW(path, buf, (uint)buf.Length);
        return n > 0 && n < buf.Length ? new string(buf, 0, (int)n) : path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetShortPathNameW(string path, [Out] char[] buffer, uint size);
}
