using System.Net;
using System.Text.Json;

namespace CentauriLens.Core;

public sealed class Translator
{
    static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = false
    }) { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Traduce con el servicio web gratuito de Google Translate. Solo se envía texto.</summary>
    public async Task TranslateAsync(IReadOnlyList<Paragraph> items, string target, CancellationToken ct = default)
    {
        for (int i = 0; i < items.Count;)
        {
            var batch = new List<Paragraph>();
            int chars = 0;
            while (i < items.Count && batch.Count < 50 && (batch.Count == 0 || chars + items[i].Text.Length < 4000))
            {
                chars += items[i].Text.Length;
                batch.Add(items[i++]);
            }
            var form = new FormUrlEncodedContent(batch.Select(p => KeyValuePair.Create("q", p.Text)));
            string url = $"https://translate.googleapis.com/translate_a/t?client=gtx&sl=auto&tl={Uri.EscapeDataString(target)}";
            using var resp = await Http.PostAsync(url, form, ct).ConfigureAwait(false);
            // Cuando Google limita las peticiones responde 429 o desvía a una página de comprobación.
            if (resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode is >= 300 and < 400)
                throw new InvalidOperationException("Google Translate ha limitado las peticiones. Espera un momento.");
            resp.EnsureSuccessStatusCode();
            Apply(batch, await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
    }

    public static void Apply(IReadOnlyList<Paragraph> batch, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != batch.Count)
            throw new InvalidOperationException("Respuesta inesperada de Google Translate.");
        for (int i = 0; i < batch.Count; i++)
        {
            var e = root[i];
            bool pair = e.ValueKind == JsonValueKind.Array;
            batch[i].Translation = WebUtility.HtmlDecode((pair ? e[0] : e).GetString() ?? "");
            batch[i].SourceLang = pair && e.GetArrayLength() > 1 ? e[1].GetString() ?? "" : "";
        }
    }
}
