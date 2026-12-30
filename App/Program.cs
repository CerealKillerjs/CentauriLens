namespace CentauriLens;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Abrirlo otra vez no crea un segundo proceso: le pide un recorte al que ya está en marcha.
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CentauriLens.Capture", out bool first);
        if (!first) { signal.Set(); return; }
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show(e.Exception.Message, "CentauriLens", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        using var app = new TrayApp(signal, args.Contains("--capturar"));
        Application.Run(app);
    }
}
