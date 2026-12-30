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
        var boxes = _detector.Value.DetectBoxes(bmp, RapidOcrOptions.PPOCRv6, ct).Select(b => b.BoxPoints).ToList();
        var cuts = new List<SKBitmap>();
        try
        {
            foreach (var b in boxes) cuts.Add(LineImage.Cut(bmp, b));
            var ranking = _scripts.Value.Classify(cuts);
            if (IsFragmentedThaana(cuts, ranking))
            {
                // El detector no conoce el thaana y trocea las líneas por sus signos sueltos: se recomponen.
                boxes = SplitRows(bmp, boxes);
                foreach (var c in cuts) c.Dispose();
                cuts.Clear();
                foreach (var b in boxes) cuts.Add(LineImage.Cut(bmp, b));
                ranking = cuts.Select(_ => new[] { "Thaana", "Latin" }).ToList();
            }
            var found = new (Reading Read, string Script)[cuts.Count];
            for (int i = 0; i < cuts.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                found[i] = ReadLine(cuts[i], ranking[i]);
            }
            Reread(cuts, found, "Latin", "LatinExtra", IsVietnamese, 0.03f, 0.7f, ct);
            Reread(cuts, found, "Latin", "LatinAfrica", IsAfrican, 0.03f, 0.85f, ct);
            Reread(cuts, found, "Myanmar", "Shan", c => c is >= '\u1075' and <= '\u108d', 0.3f, 0.65f, ct, unlessAbove: 0.6f);
            if (found.Count(f => f.Script == "Shan") * 2 > found.Length)
            {
                // Los signos altos y bajos del shan quedan cortados en las cajas del detector.
                var rows = SplitRows(bmp, boxes);
                var again = rows.Select(r => { using var c = LineImage.Cut(bmp, r); return (Reader("Shan").Read(c), "Shan"); }).ToArray();
                if (again.Length > 0 && again.Average(r => r.Item1.Score) > found.Average(f => f.Script == "Shan" ? f.Read.Score : 0.3f))
                    (boxes, found) = (rows, again);
            }

            var lines = new List<OcrLine>();
            for (int i = 0; i < found.Length; i++)
            {
                var (read, script) = found[i];
                if (read.Score < Minimum(script) || string.IsNullOrWhiteSpace(read.Text)) continue;
                var p = boxes[i];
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

    static bool IsFragmentedThaana(List<SKBitmap> cuts, List<string[]> ranking)
    {
        float all = 0, thaana = 0;
        for (int i = 0; i < cuts.Count; i++)
        {
            all += cuts[i].Width * cuts[i].Height;
            if (ranking[i][0] == "Thaana") thaana += cuts[i].Width * cuts[i].Height;
        }
        return thaana > all * 0.5f;
    }

    /// <summary>Separa las líneas por la cantidad de tinta de cada fila de píxeles, sin usar los trozos detectados.</summary>
    static List<SKPointI[]> SplitRows(SKBitmap bmp, List<SKPointI[]> boxes)
    {
        const int margin = 6;
        int left = Math.Max(0, boxes.Min(b => b.Min(p => p.X)) - margin), right = Math.Min(bmp.Width, boxes.Max(b => b.Max(p => p.X)) + margin);
        int top = Math.Max(0, boxes.Min(b => b.Min(p => p.Y)) - margin), bottom = Math.Min(bmp.Height, boxes.Max(b => b.Max(p => p.Y)) + margin);
        int w = right - left, h = bottom - top;
        using var area = LineImage.Cut(bmp, [new(left, top), new(right, top), new(right, bottom), new(left, bottom)], keepUpright: true);
        var ink = LineImage.Ink(area);
        w = area.Width; h = area.Height;
        var rows = new float[h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (ink[y * w + x] > 0.4f) rows[y]++;

        // Extensión horizontal de la línea en torno a cada fila: una línea corta también cuenta.
        var width = new int[h];
        for (int y = 0; y < h; y++)
        {
            int a = w, b = 0;
            for (int x = 0; x < w; x++) if (ink[y * w + x] > 0.4f) { a = Math.Min(a, x); b = x; }
            width[y] = Math.Max(1, b - a + 1);
        }
        // El cuerpo de las letras es la parte densa; los signos de vocal, encima y debajo, son ralos.
        var density = Enumerable.Range(0, h).Select(y => width[y] < 12 ? 0 : rows[y] / width[y]).ToArray();
        var smooth = Enumerable.Range(0, h).Select(y => (density[Math.Max(0, y - 1)] + density[y] * 2 + density[Math.Min(h - 1, y + 1)]) / 4).ToArray();
        float limit = smooth.Max() * 0.45f;
        var cores = new List<(int From, int To)>();
        for (int y = 0; y < h; y++)
        {
            if (smooth[y] < limit) continue;
            int from = y;
            while (y + 1 < h && smooth[y + 1] >= limit) y++;
            cores.Add((from, y));
        }
        if (cores.Count > 1)
        {
            // Dos zonas densas muy juntas son la misma línea.
            var pitches = cores.Zip(cores.Skip(1), (p, q) => (q.From + q.To - p.From - p.To) / 2f).Order().ToList();
            float pitch = pitches[pitches.Count * 2 / 3];
            for (int i = cores.Count - 1; i > 0; i--)
                if ((cores[i].From + cores[i].To - cores[i - 1].From - cores[i - 1].To) / 2f < pitch * 0.55f)
                {
                    cores[i - 1] = (cores[i - 1].From, cores[i].To);
                    cores.RemoveAt(i);
                }
        }
        var result = new List<SKPointI[]>();
        for (int i = 0, start = 0; i < cores.Count; i++)
        {
            int end = h;
            if (i + 1 < cores.Count)
            {
                end = cores[i].To + 1;
                for (int y = end; y < cores[i + 1].From; y++) if (rows[y] < rows[end]) end = y;
            }
            int y0 = Math.Max(start, cores[i].From - (cores[i].To - cores[i].From) * 2), y1 = Math.Min(end, cores[i].To + (cores[i].To - cores[i].From) * 2);
            while (y0 < cores[i].From && rows[y0] == 0) y0++;
            while (y1 > cores[i].To + 1 && rows[y1 - 1] == 0) y1--;
            start = end;
            int x0 = w, x1 = 0;
            for (int y = cores[i].From; y <= cores[i].To; y++)
                for (int x = 0; x < w; x++) if (ink[y * w + x] > 0.4f) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); }
            if (x1 - x0 < 4) continue;
            int l = left + Math.Max(0, x0 - 3), r = left + Math.Min(w, x1 + 4), t = top + Math.Max(0, y0 - 1), d = top + Math.Min(h, y1 + 1);
            result.Add([new(l, t), new(r, t), new(r, d), new(l, d)]);
        }
        return result;
    }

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
        Func<char, bool> special, float ratio, float minimum, CancellationToken ct, float unlessAbove = 1)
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
        if (done.Count > 0 && done.Keys.Average(i => found[i].Read.Score) > unlessAbove) return;
        if (hits < 2 || hits < letters * ratio) return;
        foreach (int i in mine)
        {
            ct.ThrowIfCancellationRequested();
            var r = done.TryGetValue(i, out var d) ? d : Reader(reader).Read(cuts[i]);
            if (r.Score > minimum - 0.2f) found[i] = (r, reader);
        }
    }

    public void Dispose()
    {
        if (_detector.IsValueCreated) _detector.Value.Dispose();
        if (_scripts.IsValueCreated) _scripts.Value.Dispose();
        foreach (var r in _readers.Values) r.Dispose();
    }
}
