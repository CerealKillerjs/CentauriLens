using System.Diagnostics;
using CentauriLens.Core;

namespace CentauriLens;

/// <summary>Cómo está instalado el programa y cómo se sustituye por una versión nueva.</summary>
static class Install
{
    const string DebFolder = "/opt/centaurilens";
    static readonly string Folder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    // Las variables pueden venir heredadas de otra AppImage, por ejemplo un terminal: solo valen si este programa está dentro de ella.
    static readonly string? AppImage = Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } path && File.Exists(path)
        && Environment.GetEnvironmentVariable("APPDIR") is { Length: > 0 } dir && Folder.StartsWith(dir.TrimEnd('/') + "/") ? path : null;

    public static PackageKind Kind { get; } =
        AppImage is not null ? PackageKind.AppImage
        : Folder == DebFolder && File.Exists("/var/lib/dpkg/info/centaurilens.list") ? PackageKind.Deb
        : PackageKind.Unknown;

    /// <summary>Descarga e instala la versión nueva, y la deja esperando a que este programa se cierre para abrirse.</summary>
    public static async Task UpdateAsync(ReleaseFile file, IProgress<double> progress, Action installing, CancellationToken ct)
    {
        if (Kind == PackageKind.AppImage)
        {
            // Se conserva el nombre del archivo, aunque lleve la versión vieja: lo usan los accesos directos y los atajos de teclado del usuario.
            string fresh = AppImage + ".nueva";
            var mode = File.GetUnixFileMode(AppImage!);
            try { await Updater.DownloadAsync(file, fresh, progress, ct); }
            catch (UnauthorizedAccessException) { throw new IOException($"No tengo permiso para cambiar {AppImage}. Mueve el archivo a tu carpeta personal y vuelve a probar."); }
            installing();
            File.SetUnixFileMode(fresh, mode | UnixFileMode.UserExecute);
            File.Move(fresh, AppImage!, true); // el programa abierto sigue usando el archivo viejo hasta que se cierra
            Reopen(AppImage!);
            return;
        }
        string folder = Directory.CreateDirectory(Path.Combine(Desktop.CacheHome, "CentauriLens", "actualizacion")).FullName;
        string deb = Path.Combine(folder, file.Name);
        await Updater.DownloadAsync(file, deb, progress, ct);
        installing();
        await InstallDebAsync(deb);
        File.Delete(deb);
        Reopen(Path.Combine(DebFolder, "centaurilens"));
    }

    static async Task InstallDebAsync(string deb)
    {
        string byHand = $"Puedes instalarla desde un terminal:\nsudo apt install {(deb.Contains(' ') ? $"'{deb}'" : deb)}";
        var start = new ProcessStartInfo("pkexec", ["/usr/bin/apt-get", "install", "-y", "-o", "DPkg::Lock::Timeout=120", deb])
        { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        try
        {
            using var p = Process.Start(start)!;
            p.StandardInput.Close();
            _ = p.StandardOutput.ReadToEndAsync();
            string errors = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            if (p.ExitCode == 0) return;
            Console.Error.WriteLine(errors);
            throw new IOException(p.ExitCode switch
            {
                126 => "Has cancelado la instalación.",
                127 => "El sistema no ha dado permiso. " + byHand,
                _ => "El sistema no pudo instalarla. " + byHand
            });
        }
        catch (System.ComponentModel.Win32Exception) { throw new IOException("Falta el programa pkexec para pedir la contraseña. " + byHand); }
    }

    /// <summary>Solo puede haber un CentauriLens abierto, así que el nuevo espera a que se cierre este.</summary>
    static void Reopen(string program)
    {
        var start = new ProcessStartInfo("setsid", ["sh", "-c", "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; exec \"$0\"", program, Environment.ProcessId.ToString()])
        { WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        foreach (var name in new[] { "APPIMAGE", "APPDIR", "ARGV0", "OWD" }) start.Environment.Remove(name);
        Process.Start(start)!.Dispose();
    }
}
