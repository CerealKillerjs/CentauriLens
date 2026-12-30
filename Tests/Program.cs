using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using CentauriLens.Core;

// Tests imagen.png [...]            -> lectura, agrupado y traducción al español
// Tests --leer salida.json a.png …  -> solo lectura, para medir la precisión por alfabeto
using var ocr = new OcrEngine();
await ocr.WarmUpAsync();
if (args is ["--leer", var output, ..])
{
    var all = new Dictionary<string, object>();
    foreach (var f in args[2..])
    {
        var sw = Stopwatch.StartNew();
        var lines = await ocr.ReadAsync(File.ReadAllBytes(f));
        all[Path.GetFileNameWithoutExtension(f)] = new
        {
            ms = sw.ElapsedMilliseconds,
            scripts = string.Join(" ", lines.CountBy(l => l.Script).Select(c => $"{c.Key}:{c.Value}")),
            text = Layout.PlainText(lines)
        };
    }
    File.WriteAllText(output, JsonSerializer.Serialize(all, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true }));
    return;
}
foreach (var f in args)
{
    var ps = Layout.Group(await ocr.ReadAsync(File.ReadAllBytes(f)));
    await new Translator().TranslateAsync(ps, "es");
    foreach (var p in ps) Console.WriteLine($"[{p.Lines.Count} {p.SourceLang}] {p.Text}\n   => {p.Translation}");
}
