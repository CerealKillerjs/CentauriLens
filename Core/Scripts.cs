using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace CentauriLens.Core;

/// <summary>Reconoce en qué alfabeto está escrita cada línea.</summary>
public sealed class ScriptClassifier : IDisposable
{
    const int Height = 32;
    readonly InferenceSession _s;
    public string[] Names { get; }

    internal ScriptClassifier(string model, string names)
    {
        _s = new InferenceSession(model);
        Names = File.ReadAllLines(names).Where(l => l.Length > 0).ToArray();
    }

    /// <summary>Los alfabetos más probables de cada línea. Las dudosas (cortas o con letras comunes) siguen al resto del recorte.</summary>
    internal List<string[]> Classify(IReadOnlyList<SKBitmap> lines)
    {
        var logp = lines.Select(Score).ToList();
        int n = Names.Length;
        var prior = new float[n];
        foreach (var (p, line) in logp.Zip(lines))
            for (int i = 0; i < n; i++) prior[i] += MathF.Exp(p[i]) * Math.Min(line.Width / (float)line.Height, 12);
        float total = prior.Sum() + 1e-6f;
        for (int i = 0; i < n; i++) prior[i] = MathF.Log(prior[i] / total + 0.02f);
        int main = Array.IndexOf(prior, prior.Max()); // el dominante del recorte siempre es candidato
        return logp.Select(p => Enumerable.Range(0, n).OrderByDescending(i => p[i] * 0.6f + prior[i]).Take(3).Append(main).Distinct().Select(i => Names[i]).ToArray()).ToList();
    }

    float[] Score(SKBitmap original)
    {
        using var line = LineImage.Trim(original);
        int w = Math.Clamp((int)(line.Width * (float)Height / line.Height), 16, 1024);
        using var b = LineImage.Scale(line, w, Height);
        using var res = _s.Run([NamedOnnxValue.CreateFromTensor("x", new DenseTensor<float>(LineImage.Ink(b), [1, 1, Height, w]))]);
        var t = (DenseTensor<float>)res[0].Value;
        int n = t.Dimensions[1], steps = t.Dimensions[2];
        var span = t.Buffer.Span;
        var z = new float[n];
        for (int i = 0; i < n; i++)
        {
            float s = 0;
            for (int j = 0; j < steps; j++) s += span[i * steps + j];
            z[i] = s / steps;
        }
        float max = z.Max(), sum = z.Sum(v => MathF.Exp(v - max));
        return z.Select(v => v - max - MathF.Log(sum)).ToArray();
    }

    public void Dispose() => _s.Dispose();

    // Letras propias de cada alfabeto, para comprobar que una lectura cuadra con él.
    static readonly Dictionary<string, (int From, int To)[]> Blocks = new()
    {
        ["Cyrillic"] = [(0x400, 0x52f)], ["Greek"] = [(0x370, 0x3ff), (0x1f00, 0x1fff)], ["Hangul"] = [(0x1100, 0x11ff), (0xac00, 0xd7a3)],
        ["CJK"] = [(0x3005, 0x30ff), (0x3400, 0x9fff)], ["Arabic"] = [(0x600, 0x6ff), (0x750, 0x77f), (0xfb50, 0xfeff)], ["Hebrew"] = [(0x590, 0x5ff), (0xfb1d, 0xfb4f)],
        ["Armenian"] = [(0x530, 0x58f)], ["Georgian"] = [(0x10a0, 0x10ff), (0x1c90, 0x1cbf)], ["Devanagari"] = [(0x900, 0x97f)], ["Bengali"] = [(0x980, 0x9ff)],
        ["Gurmukhi"] = [(0xa00, 0xa7f)], ["Gujarati"] = [(0xa80, 0xaff)], ["Oriya"] = [(0xb00, 0xb7f)], ["Tamil"] = [(0xb80, 0xbff)], ["Telugu"] = [(0xc00, 0xc7f)],
        ["Kannada"] = [(0xc80, 0xcff)], ["Malayalam"] = [(0xd00, 0xd7f)], ["Sinhala"] = [(0xd80, 0xdff)], ["Thai"] = [(0xe00, 0xe7f)], ["Lao"] = [(0xe80, 0xeff)],
        ["Tibetan"] = [(0xf00, 0xfff)], ["Myanmar"] = [(0x1000, 0x109f), (0xa9e0, 0xa9ff), (0xaa60, 0xaa7f)], ["Ethiopic"] = [(0x1200, 0x139f), (0x2d80, 0x2ddf)],
        ["Khmer"] = [(0x1780, 0x17ff)], ["Thaana"] = [(0x780, 0x7bf)], ["Canadian_Aboriginal"] = [(0x1400, 0x167f)], ["sat"] = [(0x1c50, 0x1c7f)],
        ["mni"] = [(0xaae0, 0xaaff), (0xabc0, 0xabff)], ["Tifinagh"] = [(0x2d30, 0x2d7f)], ["Nko"] = [(0x7c0, 0x7ff)],
    };

    public static bool Belongs(char c, string script) => Blocks.TryGetValue(script, out var b) && b.Any(r => c >= r.From && c <= r.To);

    /// <summary>Alfabeto que predomina en un texto.</summary>
    public static string Dominant(string text) => Blocks.Keys.Select(k => (k, n: text.Count(c => Belongs(c, k)))).Append(("Latin", text.Count(char.IsAsciiLetter))).MaxBy(t => t.Item2).Item1;

    /// <summary>Parte de las letras que son del alfabeto (1 si no hay ninguna letra).</summary>
    public static float Share(string text, string script)
    {
        if (script == "Latin") return 1;
        int own = text.Count(c => Belongs(c, script)), latin = text.Count(char.IsAsciiLetter);
        return own + latin == 0 ? 1 : own / (float)(own + latin);
    }
}
