using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace CentauriLens.Core;

/// <summary>Cómo se ha instalado el programa, que decide qué archivo del Release le toca.</summary>
public enum PackageKind { Unknown, Setup, Portable, Deb, AppImage }

/// <summary>Una versión publicada en GitHub. File es null si no trae un archivo para este tipo de instalación.</summary>
public sealed record Release(Version Version, string Page, ReleaseFile? File)
{
    public string Name => Updater.Short(Version);
}

public sealed record ReleaseFile(string Name, string Url, long Size, string Sha256);

/// <summary>Consulta la última versión publicada y la descarga. No envía ningún dato del usuario.</summary>
public static class Updater
{
    public const string ReleasesPage = "https://github.com/CerealKillerjs/CentauriLens/releases/latest";

    // Para probar sin publicar: dotnet publish -p:UpdateApi=http://127.0.0.1:8000/latest.json
    static readonly string Api = typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "UpdateApi").Value!;

    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    static readonly TimeSpan Stalled = TimeSpan.FromSeconds(30);

    public static Version Current { get; } = Normalize((Assembly.GetEntryAssembly() ?? typeof(Updater).Assembly).GetName().Version!);

    /// <summary>1.4.0 se enseña como 1.4, igual que en los Releases.</summary>
    public static string Short(Version v) => v.Build > 0 ? v.ToString(3) : v.ToString(2);

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    public static async Task<Release> LatestAsync(PackageKind kind, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Stalled);
        using var ask = Request(Api);
        ask.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(ask, limit.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return Parse(await resp.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false), kind);
    }

    public static Release Parse(string json, PackageKind kind)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v', 'V'), out var version))
            throw new InvalidDataException("GitHub ha devuelto una versión que no entiendo.");
        string? suffix = kind switch
        {
            PackageKind.Setup => "-Setup.exe",
            PackageKind.Portable => "-portable.zip",
            PackageKind.Deb => "_amd64.deb",
            PackageKind.AppImage => "-x86_64.AppImage",
            _ => null
        };
        ReleaseFile? file = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString()!;
            // Sin la huella que calcula GitHub no hay forma de comprobar la descarga, así que no se ofrece.
            if (suffix is null || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(name) != name || a.GetProperty("state").GetString() != "uploaded"
                || !a.TryGetProperty("digest", out var d) || d.GetString() is not { } digest || !digest.StartsWith("sha256:")) continue;
            file = new(name, a.GetProperty("browser_download_url").GetString()!, a.GetProperty("size").GetInt64(), digest[7..]);
        }
        return new(Normalize(version), root.GetProperty("html_url").GetString() ?? ReleasesPage, file);
    }

    /// <summary>Descarga el archivo y lo deja en target solo si está completo y coincide con la huella publicada.</summary>
    public static async Task DownloadAsync(ReleaseFile file, string target, IProgress<double>? progress, CancellationToken ct)
    {
        // Al reintentar una instalación que falló, el archivo bueno ya está ahí.
        if (File.Exists(target) && await MatchesAsync(target, file.Sha256, ct).ConfigureAwait(false)) return;
        string part = target + ".part";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            limit.CancelAfter(Stalled);
            using var ask = Request(file.Url);
            using var resp = await Http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long done = 0;
            await using (var from = await resp.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false))
            await using (var to = File.Create(part))
            {
                var buffer = new byte[1 << 17];
                int n;
                while ((n = await from.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
                {
                    limit.CancelAfter(Stalled); // el límite es sin recibir nada, no para toda la descarga
                    if ((done += n) > file.Size) break;
                    hash.AppendData(buffer, 0, n);
                    await to.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    progress?.Report((double)done / file.Size);
                }
            }
            if (done != file.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("La descarga ha llegado dañada. Vuelve a probar.");
            File.Move(part, target, true);
        }
        catch
        {
            try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    static async Task<bool> MatchesAsync(string path, string sha256, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    static HttpRequestMessage Request(string url)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        r.Headers.UserAgent.ParseAdd("CentauriLens/" + Current); // GitHub rechaza las peticiones sin nombre de programa
        return r;
    }

    /// <summary>El motivo de un fallo, en palabras para el usuario.</summary>
    public static string Explain(Exception e) => e switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => "GitHub ha limitado las consultas. Prueba dentro de un rato.",
        HttpRequestException or OperationCanceledException => "No se pudo conectar con GitHub. Revisa tu conexión.",
        JsonException or KeyNotFoundException => "GitHub ha dado una respuesta inesperada.",
        _ => e.Message
    };
}

/// <summary>Lo que hay que recordar entre un arranque y otro.</summary>
public interface IUpdateSettings
{
    bool CheckUpdates { get; set; }
    DateTime LastUpdateCheck { get; set; }
    string? UpdateNotified { get; set; }
    void Save();
}

/// <summary>Mira una vez al día si hay una versión nueva y avisa una sola vez de cada una.</summary>
public sealed class UpdateWatch(PackageKind kind, IUpdateSettings settings)
{
    public PackageKind Kind => kind;

    /// <summary>La versión nueva que se puede instalar, si la hay.</summary>
    public Release? Pending { get; private set; }

    /// <summary>Ha aparecido una versión de la que aún no se había avisado.</summary>
    public event Action<Release>? Found;

    public static bool Due(DateTime last, DateTime now) => now - last >= TimeSpan.FromDays(1) || last > now;

    /// <summary>Se llama desde el hilo de la interfaz y vive mientras el programa esté abierto.</summary>
    public async Task RunAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(90)); // deja arrancar al equipo y no tapa el aviso de la tecla
        // Se mira cada hora si ya toca: una espera de 24 horas no cuenta el tiempo que el equipo está suspendido.
        for (; ; await Task.Delay(TimeSpan.FromHours(1)))
        {
            // Al abrir el programa se consulta aunque no toque si ya se sabía de una versión nueva, para volver a ofrecerla en el menú.
            bool known = Pending is null && Version.TryParse(settings.UpdateNotified, out var v) && v > Updater.Current;
            if (!settings.CheckUpdates || !(known || Due(settings.LastUpdateCheck, DateTime.UtcNow))) continue;
            try
            {
                await CheckAsync();
                if (Pending is { } r && settings.UpdateNotified != r.Version.ToString())
                {
                    settings.UpdateNotified = r.Version.ToString();
                    settings.Save();
                    Found?.Invoke(r);
                }
            }
            catch (Exception) { } // sin conexión, por ejemplo: se vuelve a probar en una hora
        }
    }

    /// <summary>Consulta ahora mismo. Devuelve la última versión publicada, sea o no más nueva.</summary>
    public async Task<Release> CheckAsync(CancellationToken ct = default)
    {
        var latest = await Updater.LatestAsync(kind, ct);
        bool newer = latest.Version > Updater.Current;
        // Una versión recién publicada puede no tener aún todos los archivos: no se avisa hasta que esté el que toca.
        Pending = newer && (latest.File is not null || kind == PackageKind.Unknown) ? latest : null;
        if (!newer || Pending is not null)
        {
            settings.LastUpdateCheck = DateTime.UtcNow;
            settings.Save();
        }
        return latest;
    }
}
