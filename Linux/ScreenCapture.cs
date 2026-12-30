using SkiaSharp;
using Tmds.DBus.Protocol;

namespace CentauriLens;

static class ScreenCapture
{
    /// <summary>Imagen de todas las pantallas juntas, o null si el escritorio no lo permite.</summary>
    public static async Task<SKBitmap?> TakeAsync()
    {
        if (!Desktop.Wayland) return await Task.Run(X11.Capture);
        // En Wayland la captura se pide al escritorio. La primera vez puede preguntar al usuario.
        return await PortalAsync() ?? await GrimAsync();
    }

    static async Task<SKBitmap?> PortalAsync()
    {
        try
        {
            var (code, results) = await Desktop.PortalAsync("Screenshot", "Screenshot", "sa{sv}",
                (ref MessageWriter w) => w.WriteString(""), new() { ["interactive"] = false }, TimeSpan.FromMinutes(1));
            if (code != 0 || !results.TryGetValue("uri", out var uri)) return null;
            string file = new Uri(uri.GetString()).LocalPath;
            var image = await Task.Run(() => SKBitmap.Decode(file));
            // El escritorio la deja en un archivo, a veces en la carpeta de imágenes: no se conserva.
            try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return image;
        }
        catch (Exception e) when (e is DBusExceptionBase or TimeoutException or InvalidOperationException or IOException) { return null; }
    }

    // Sway, Hyprland y otros escritorios basados en wlroots.
    static async Task<SKBitmap?> GrimAsync()
    {
        string file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".png");
        using (new FileStream(file, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite })) { }
        try { return await Desktop.RunAsync("grim", file) is null ? null : await Task.Run(() => SKBitmap.Decode(file)); }
        finally { File.Delete(file); }
    }
}
