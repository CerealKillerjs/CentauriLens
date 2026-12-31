namespace CentauriLens;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--version")) { Print($"CentauriLens {Version}"); return 0; }
        if (args.Any(a => a is "--ayuda" or "--help" or "-h" or "/?")) { Print(Usage); return 0; }
        if (args is [Install.ReplaceOption, var folder, var pid]) return Install.Replace(folder, int.Parse(pid));
        if (args.FirstOrDefault(a => a is not ("--capturar" or "--capture")) is { } unknown)
        {
            Print($"Opción desconocida: {unknown}\n\n{Usage}", error: true);
            return 2;
        }
        // Abrirlo otra vez no crea un segundo proceso: le pide un recorte al que ya está en marcha.
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CentauriLens.Capture", out bool first);
        if (!first) { signal.Set(); return 0; }
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show(e.Exception.Message, "CentauriLens", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        using var app = new TrayApp(signal, args.Length > 0);
        Application.Run(app);
        return 0;
    }

    static string Version => typeof(Program).Assembly.GetName().Version!.ToString(3);

    const string Usage = """
        Uso: CentauriLens [opción]
          (sin opciones)   abre CentauriLens junto al reloj; si ya está abierto, recorta
          --capturar       recorta la pantalla
          --version        muestra la versión
          --ayuda          muestra esta ayuda
        """;

    /// <summary>Escribe en la consola desde la que se ha llamado o, si no la hay, en una ventana.</summary>
    static void Print(string text, bool error = false)
    {
        // Si la salida va a un archivo o a otro programa ya está lista; si no, se usa la consola de origen.
        bool redirected = Native.IsRedirected(error);
        if (redirected || Native.AttachConsole(Native.ATTACH_PARENT_PROCESS))
        {
            using var w = new StreamWriter(error ? Console.OpenStandardError() : Console.OpenStandardOutput(), Console.OutputEncoding);
            w.WriteLine((redirected ? "" : Environment.NewLine) + text.ReplaceLineEndings());
        }
        else MessageBox.Show(text, "CentauriLens", MessageBoxButtons.OK, error ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
    }
}
