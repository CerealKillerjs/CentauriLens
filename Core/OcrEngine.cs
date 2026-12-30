using RapidOcrNet;
using SkiaSharp;

namespace CentauriLens.Core;

/// <summary>
/// Lectura de texto local: localiza las líneas, averigua el alfabeto de cada una y la lee con el
/// modelo que corresponde. La imagen no sale del equipo.
/// </summary>
public sealed class OcrEngine : IDisposable
{
    static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "models");
    static string M(string name) => Path.Combine(Dir, name);

    readonly Lazy<RapidOcr> _detector = new(LoadDetector);
    readonly Lazy<ScriptClassifier> _scripts = new(() => new(M("script.onnx"), M("script_names.txt")));
    readonly Dictionary<string, IRecognizer> _readers = []; // se cargan solo cuando aparece su alfabeto
    readonly SemaphoreSlim _gate = new(1, 1);

    static RapidOcr LoadDetector()
    {
        var ocr = new RapidOcr();
        ocr.InitModels(RapidOcrModelSet.PPOCRv6Small with
        {
            DetModelPath = M("PP-OCRv6_det_small.onnx"),
            RecModelPath = M("rare_rec.onnx"), // solo se usa el detector: se le da el reconocedor más ligero
            ClsModelPath = M("ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
            KeysPath = M("rare_dict.txt"),
        });
        return ocr;
    }

    IRecognizer Reader(string script)
    {
        string key = script is "Latin" or "CJK" ? "main" : script;
        if (_readers.TryGetValue(key, out var r)) return r;
        return _readers[key] = key switch
        {
            "main" => new CtcRecognizer(M("PP-OCRv6_rec_small.onnx"), M("ppocrv6_small_dict.txt")),
            "Hangul" => new CtcRecognizer(M("korean_PP-OCRv5_rec_mobile.onnx"), M("korean_dict.txt")),
            // Modelos propios, entrenados para CentauriLens (véase entrenamiento/).
            "Tifinagh" or "mni" or "Shan" => Rare(key),
            "Nko" or "Thaana" => Rare(key, reverse: true),
            "LatinAfrica" => new CtcRecognizer(M("latin_ext_rec.onnx"), M("latin_ext_dict.txt"), 40, ink: true),
            // Letras latinas con punto o tono (vietnamita, yoruba, igbo…) que el lector general no conoce.
            "LatinExtra" => new TesseractRecognizer(M("tess"), "vie+yor"),
            _ => new TesseractRecognizer(M("tess"), key),
        };
    }

    static CtcRecognizer Rare(string script, bool reverse = false) => new(M("rare_rec.onnx"), M("rare_dict.txt"), 40, ink: true, reverse,
        c => c < 128 || c is '،' or '؛' or '؟' || ScriptClassifier.Belongs(c, script == "Shan" ? "Myanmar" : script));

    public Task WarmUpAsync() => Task.Run(async () =>
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { _ = _detector.Value; _ = _scripts.Value; Reader("Latin"); }
        finally { _gate.Release(); }
    });

    public Task<List<OcrLine>> ReadAsync(byte[] png, CancellationToken ct = default) => Task.Run(async () =>
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return Read(png, ct); }
        finally { _gate.Release(); }
    }, ct);

    List<OcrLine> Read(byte[] png, CancellationToken ct)
    {
        using var bmp = SKBitmap.Decode(png) ?? throw new InvalidDataException("Imagen no válida");
        var boxes = _detector.Value.DetectBoxes(bmp, RapidOcrOptions.PPOCRv6, ct);
        var cuts = new List<SKBitmap>();
        try
        {
            foreach (var b in boxes) cuts.Add(LineImage.Cut(bmp, b.BoxPoints));
            var ranking = _scripts.Value.Classify(cuts);
            var found = new (Reading Read, string Script)[cuts.Count];
            for (int i = 0; i < cuts.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                found[i] = ReadLine(cuts[i], ranking[i]);
            }
            Reread(cuts, found, "Latin", "LatinExtra", IsVietnamese, 0.03f, 0.7f, ct);
            Reread(cuts, found, "Latin", "LatinAfrica", IsAfrican, 0.03f, 0.85f, ct);
            Reread(cuts, found, "Myanmar", "Shan", c => c is >= '\u1075' and <= '\u108d', 0.1f, 0.8f, ct);

            var lines = new List<OcrLine>();
            for (int i = 0; i < cuts.Count; i++)
            {
                var (read, script) = found[i];
                if (read.Score < Minimum(script) || string.IsNullOrWhiteSpace(read.Text)) continue;
                var p = boxes[i].BoxPoints;
                float x0 = Math.Clamp(p.Min(q => q.X), 0, bmp.Width), x1 = Math.Clamp(p.Max(q => q.X), 0, bmp.Width);
                float y0 = Math.Clamp(p.Min(q => q.Y), 0, bmp.Height), y1 = Math.Clamp(p.Max(q => q.Y), 0, bmp.Height);
                if (x1 - x0 < 2 || y1 - y0 < 2) continue;
                lines.Add(new(read.Text, new(x0, y0, x1 - x0, y1 - y0), script));
            }
            return lines;
        }
        finally { foreach (var c in cuts) c.Dispose(); }
    }

    static bool IsVietnamese(char c) => "ơƠưƯ".Contains(c) || (c is >= '\u1ea2' and <= '\u1ef1' && !"ẸẹẺẼẽỊịỌọỤụ".Contains(c));

    // Letras de lenguas como el yoruba, el ewé, el bambara, el igbo o el venda.
    static bool IsAfrican(char c) => "ẹẸọỌṣṢụỤịỊṅṄṱṰḓḒṋṊḽḼṭṬḍḌɔƆɛƐŋŊɖƉƒƑɣƔʋƲɓƁɗƊƙƘɲƝɩƖʊƱǝƎəƏɨɉƴƳǀǁǃǂ\u0323\u0331".Contains(c);

    static float Minimum(string script) => script is "Latin" or "CJK" or "Hangul" ? 0.5f : 0.25f;

    /// <summary>Lee con el alfabeto más probable y, si el resultado no cuadra, prueba el siguiente.</summary>
    (Reading, string) ReadLine(SKBitmap cut, string[] ranking)
    {
        (Reading Read, string Script) best = default;
        float bestQuality = -1;
        foreach (string script in ranking)
        {
            var read = Reader(script).Read(cut);
            // Un lector equivocado se delata: confía poco o apenas saca letras para lo ancha que es la línea.
            float expected = Math.Max(1, cut.Width / (float)cut.Height * (script is "CJK" or "Hangul" ? 0.5f : 0.9f));
            float quality = read.Score * Math.Min(1, read.Text.Count(char.IsLetterOrDigit) / expected);
            // Letras latinas donde se esperaba otro alfabeto: suele ser cirílico o griego mal encaminado.
            if (ScriptClassifier.Share(read.Text, script) < 0.3f) quality *= 0.5f;
            if (quality > bestQuality) (best, bestQuality) = ((read, script), quality);
            if (quality > 0.6f) break;
        }
        return best;
    }

    /// <summary>
    /// Algunas lenguas usan letras que el lector de su alfabeto no conoce. Se prueba con las líneas más
    /// largas y, si aparecen esas letras, se relee todo con el lector especializado.
    /// </summary>
    void Reread(List<SKBitmap> cuts, (Reading Read, string Script)[] found, string script, string reader,
        Func<char, bool> special, float ratio, float minimum, CancellationToken ct)
    {
        var mine = Enumerable.Range(0, cuts.Count).Where(i => found[i].Script == script).ToList();
        var done = new Dictionary<int, Reading>();
        int letters = 0, hits = 0;
        foreach (int i in mine.OrderByDescending(i => cuts[i].Width).Take(3))
        {
            ct.ThrowIfCancellationRequested();
            var r = done[i] = Reader(reader).Read(cuts[i]);
            if (r.Score < minimum) continue;
            letters += r.Text.Count(char.IsLetter);
            hits += r.Text.Count(special);
        }
        if (hits < 2 || hits < letters * ratio) return;
        foreach (int i in mine)
        {
            ct.ThrowIfCancellationRequested();
            var r = done.TryGetValue(i, out var d) ? d : Reader(reader).Read(cuts[i]);
            if (r.Score > minimum - 0.15f) found[i] = (r, reader);
        }
    }

    public void Dispose()
    {
        if (_detector.IsValueCreated) _detector.Value.Dispose();
        if (_scripts.IsValueCreated) _scripts.Value.Dispose();
        foreach (var r in _readers.Values) r.Dispose();
    }
}
