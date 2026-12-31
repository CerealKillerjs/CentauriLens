using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CentauriLens.Core;

/// <summary>
/// Sirve durante unos segundos, solo en 127.0.0.1 y con una dirección aleatoria, una página que envía
/// el recorte a Google Lens desde el navegador del usuario. Nada se guarda en disco.
/// </summary>
public static class LensLauncher
{
    public const string UploadUrl = "https://lens.google.com/v3/upload";

    /// <summary>Las webs que se abren desde el panel son páginas normales; lo demás (intent:, market:…) son enlaces a apps del móvil.</summary>
    public static bool IsWeb(Uri? u) => u is { IsAbsoluteUri: true, Scheme: "https" or "http" };

    /// <summary>Si es una página de Google. Sus resultados dependen de la sesión del panel y no se pueden abrir en otro navegador.</summary>
    public static bool IsGoogle(Uri u) => u.IsLoopback || System.Text.RegularExpressions.Regex.IsMatch(u.Host, @"(^|\.)google\.[a-z.]{2,6}$");

    public static string Start(byte[] image, string mime, int width, int height, string lang, TimeSpan? lifetime = null)
    {
        string path = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        byte[] page = Encoding.UTF8.GetBytes(BuildPage(image, mime, width, height, lang));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            using var cts = new CancellationTokenSource(lifetime ?? TimeSpan.FromSeconds(60));
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(cts.Token);
                    _ = ServeAsync(client, path, page, cts);
                }
            }
            catch (OperationCanceledException) { }
            finally { listener.Stop(); }
        });
        return $"http://127.0.0.1:{port}{path}";
    }

    static async Task ServeAsync(TcpClient client, string path, byte[] page, CancellationTokenSource cts)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                string? first = await reader.ReadLineAsync(limit.Token);
                while (await reader.ReadLineAsync(limit.Token) is { Length: > 0 }) { }
                bool ok = first is not null && first.StartsWith("GET " + path + " ", StringComparison.Ordinal);
                byte[] body = ok ? page : [];
                string head = $"HTTP/1.1 {(ok ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\n" +
                              $"Content-Length: {body.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), limit.Token);
                await stream.WriteAsync(body, limit.Token);
                await stream.FlushAsync(limit.Token);
                client.Client.Shutdown(SocketShutdown.Send);
                if (ok) cts.CancelAfter(TimeSpan.FromSeconds(2));
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    public static string BuildPage(byte[] image, string mime, int width, int height, string lang)
    {
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string ext = mime == "image/png" ? "png" : "jpg";
        return $$"""
        <!doctype html><html lang="es"><meta charset="utf-8"><title>Google Lens</title>
        <style>body{font:16px "Segoe UI",sans-serif;display:grid;place-items:center;height:90vh;margin:0;color:#444;background:#fff}
        @media(prefers-color-scheme:dark){body{background:#202124;color:#ddd} }</style>
        <p id="m">Abriendo Google Lens…</p>
        <form id="f" method="post" enctype="multipart/form-data" hidden
          action="{{UploadUrl}}?ep=ccm&amp;s=&amp;st={{ts}}&amp;hl={{Uri.EscapeDataString(lang)}}">
        <input type="file" name="encoded_image" id="i"><input name="processed_image_dimensions" value="{{width}},{{height}}"></form>
        <script>
        try{
          const b=Uint8Array.from(atob("{{Convert.ToBase64String(image)}}"),c=>c.charCodeAt(0));
          const d=new DataTransfer();d.items.add(new File([b],"recorte.{{ext}}",{type:"{{mime}}"}));
          document.getElementById("i").files=d.files;document.getElementById("f").submit();
        }catch(e){document.getElementById("m").textContent="No se pudo abrir Google Lens: "+e;}
        </script></html>
        """;
    }
}
