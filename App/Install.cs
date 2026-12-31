using System.Diagnostics;
using System.IO.Compression;
using CentauriLens.Core;
using Microsoft.Win32;

namespace CentauriLens;

/// <summary>Cómo está instalado el programa y cómo se sustituye por una versión nueva.</summary>
static class Install
{
    /// <summary>
    /// El programa nuevo, recién descomprimido, se llama así para ocupar el sitio del viejo. La versión que
    /// actualiza y la nueva tienen que entenderse, así que estos argumentos no se pueden cambiar.
    /// </summary>
    public const string ReplaceOption = "--sustituir";

    static readonly string Folder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    static readonly string Temp = Path.Combine(Path.GetTempPath(), "CentauriLens-actualizacion");
    const string Exe = "CentauriLens.exe";

    public static PackageKind Kind { get; } = Detect();

    static PackageKind Detect()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\CentauriLens");
        if (k?.GetValue("InstallLocation") is string dir && dir.TrimEnd('\\').Equals(Folder, StringComparison.OrdinalIgnoreCase)) return PackageKind.Setup;
        // El zip lleva este archivo. Sin él es una copia compilada a mano, que no se debe pisar.
        return File.Exists(Path.Combine(Folder, "LEEME.txt")) ? PackageKind.Portable : PackageKind.Unknown;
    }

    /// <summary>Descarga la versión nueva y la pone en marcha. Al volver, este programa tiene que cerrarse.</summary>
    public static async Task UpdateAsync(ReleaseFile file, IProgress<double> progress, Action installing, CancellationToken ct)
    {
        if (Kind == PackageKind.Portable) CheckWritable();
        Directory.CreateDirectory(Temp);
        string download = Path.Combine(Temp, file.Name);
        await Updater.DownloadAsync(file, download, progress, ct);
        installing();
        if (Kind == PackageKind.Setup)
        {
            Process.Start(new ProcessStartInfo(download, ["/S", "/RELAUNCH"]) { WorkingDirectory = Temp })!.Dispose();
            return;
        }
        string unpacked = Path.Combine(Temp, "nuevo");
        await Task.Run(() =>
        {
            if (Directory.Exists(unpacked)) Directory.Delete(unpacked, true);
            ZipFile.ExtractToDirectory(download, unpacked);
            File.Delete(download);
        }, ct);
        string exe = Directory.EnumerateFiles(unpacked, Exe, SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new InvalidDataException("El archivo descargado no contiene CentauriLens.");
        ct.ThrowIfCancellationRequested();
        Process.Start(new ProcessStartInfo(exe, [ReplaceOption, Folder, Environment.ProcessId.ToString()]) { WorkingDirectory = Temp })!.Dispose();
    }

    static void CheckWritable()
    {
        string probe = Path.Combine(Folder, Path.GetRandomFileName());
        try { File.Create(probe, 1, FileOptions.DeleteOnClose).Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Windows no deja cambiar la carpeta de CentauriLens. Muévela a otro sitio, por ejemplo Documentos, y vuelve a probar.");
        }
    }

    /// <summary>
    /// Lo ejecuta la versión nueva desde la carpeta temporal: espera a que se cierre la vieja, copia encima
    /// sus archivos y la abre. Si algo falla, deja la vieja como estaba.
    /// </summary>
    public static int Replace(string target, int pid)
    {
        string backup = Path.Combine(target, ".version-anterior");
        var moved = new List<string>(); // rutas relativas ya apartadas
        var added = new List<string>();
        try
        {
            try
            {
                using var old = Process.GetProcessById(pid);
                if (!old.WaitForExit(30_000)) throw new IOException("CentauriLens sigue abierto.");
            }
            catch (ArgumentException) { } // ya se ha cerrado
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            foreach (var from in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetRelativePath(Folder, from), to = Path.Combine(target, name), saved = Path.Combine(backup, name);
                if (File.Exists(to))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                    Retry(() => File.Move(to, saved));
                    moved.Add(name);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                added.Add(name);
                Retry(() => File.Copy(from, to, true));
            }
            try { Directory.Delete(backup, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            Open();
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            bool restored = true;
            foreach (var name in added)
                try { if (File.Exists(Path.Combine(target, name))) File.Delete(Path.Combine(target, name)); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { restored = false; }
            foreach (var name in moved)
                try { File.Move(Path.Combine(backup, name), Path.Combine(target, name), true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { restored = false; }
            if (restored) try { Directory.Delete(backup, true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            MessageBox.Show($"No se pudo actualizar: {e.Message}\n\n" + (restored ? "Se mantiene la versión que tenías." : $"Descarga CentauriLens otra vez desde {Updater.ReleasesPage}"),
                "CentauriLens", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (restored) Open();
            return 1;
        }

        void Open() => Process.Start(new ProcessStartInfo(Path.Combine(target, Exe)) { WorkingDirectory = target })?.Dispose();
    }

    /// <summary>Un antivirus puede tener un archivo cogido un momento.</summary>
    static void Retry(Action action)
    {
        for (int i = 0; ; i++)
            try { action(); return; }
            catch (Exception e) when (i < 20 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
    }

    /// <summary>Borra lo que dejó la última actualización, cuando quien la hizo ya se ha cerrado.</summary>
    public static async Task CleanAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(60));
        try { if (Directory.Exists(Temp)) await Task.Run(() => Directory.Delete(Temp, true)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
