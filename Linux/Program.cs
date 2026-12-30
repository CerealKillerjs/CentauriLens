using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;

namespace CentauriLens;

static class Program
{
    static int Main(string[] args)
    {
        const string usage = """
            Uso: centaurilens [opción]
              (sin opciones)  abre CentauriLens; si ya está abierto, inicia un recorte
              --capturar      inicia un recorte (también --capture)
              --opciones      abre las opciones: tecla, inicio con la sesión y salir
              --salir         cierra CentauriLens
              --version       muestra la versión
              --help          muestra esta ayuda (también -h y --ayuda)
            """;
        string? order = null;
        switch (args)
        {
            case []: break;
            case ["--help" or "-h" or "--ayuda"]: Console.WriteLine(usage); return 0;
            case ["--version"]: Console.WriteLine("CentauriLens " + typeof(Program).Assembly.GetName().Version!.ToString(3)); return 0;
            case ["--capturar" or "--capture"]: order = "capturar"; break;
            case ["--opciones"]: order = "opciones"; break;
            case ["--salir"]: order = "salir"; break;
            default:
                Console.Error.WriteLine($"Opción no reconocida: {string.Join(' ', args)}\n\n{usage}");
                return 2;
        }

        // Abrirlo otra vez no crea un segundo proceso: le pasa el encargo al que ya está en marcha.
        if (Instance.Send(order ?? "capturar") || order == "salir") return 0;
        using var instance = Instance.Listen();
        if (instance is null) return Instance.Send(order ?? "capturar") ? 0 : 1;

        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            Console.Error.WriteLine("CentauriLens necesita una sesión gráfica con X11 o XWayland (la variable DISPLAY está vacía).");
            return 1;
        }
        return AppBuilder.Configure(() => new App(instance, order))
            .UseX11().UseSkia().UseHarfBuzz()
            // Los menús se pintan dentro de la propia ventana: así no dependen de cómo trate cada escritorio las emergentes.
            .With(new X11PlatformOptions { OverlayPopups = true, WmClass = Desktop.AppId, EnableSessionManagement = false })
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}

/// <summary>Un único proceso por usuario, que recibe órdenes por un socket privado.</summary>
sealed class Instance : IDisposable
{
    static readonly string SocketPath = Path.Combine(RuntimeDir(), "centaurilens.sock");
    readonly Socket _socket;
    readonly FileStream _lock;
    public event Action<string>? Received;

    Instance(Socket socket, FileStream guard)
    {
        (_socket, _lock) = (socket, guard);
        _ = Task.Run(async () =>
        {
            var buf = new byte[32];
            while (true)
            {
                try
                {
                    using var c = await _socket.AcceptAsync();
                    using var limit = new CancellationTokenSource(1000);
                    int n = await c.ReceiveAsync(buf, SocketFlags.None, limit.Token);
                    if (n > 0) Received?.Invoke(System.Text.Encoding.ASCII.GetString(buf, 0, n));
                }
                catch (ObjectDisposedException) { return; }
                catch (Exception e) when (e is SocketException or OperationCanceledException) { if (!_socket.IsBound) return; }
            }
        });
    }

    static string RuntimeDir()
    {
        string? dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
        return Directory.CreateDirectory(Settings.Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
    }

    public static bool Send(string order)
    {
        using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try { s.Connect(new UnixDomainSocketEndPoint(SocketPath)); s.Send(System.Text.Encoding.ASCII.GetBytes(order)); return true; }
        catch (SocketException) { return false; }
    }

    public static Instance? Listen()
    {
        FileStream guard;
        try { guard = new FileStream(SocketPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { Thread.Sleep(300); return null; } // otro acaba de arrancar
        File.Delete(SocketPath); // resto de un cierre brusco
        var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        s.Bind(new UnixDomainSocketEndPoint(SocketPath));
        s.Listen(4);
        return new(s, guard);
    }

    public void Dispose()
    {
        _socket.Dispose();
        File.Delete(SocketPath);
        _lock.Dispose();
    }
}
