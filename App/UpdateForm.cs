using CentauriLens.Core;

namespace CentauriLens;

/// <summary>Busca la última versión, la ofrece y enseña cómo avanza la descarga.</summary>
sealed class UpdateForm : Form
{
    static readonly Color Back = Color.FromArgb(32, 33, 36), ButtonBack = Color.FromArgb(60, 64, 67), Accent = Color.FromArgb(138, 180, 248);

    readonly UpdateWatch _updates;
    readonly Action _exit;
    readonly CancellationTokenSource _cancel = new();
    readonly Label _title, _text;
    readonly ProgressBar _bar;
    readonly Button _yes, _no;
    readonly LinkLabel _news;
    Action? _action;

    public UpdateForm(UpdateWatch updates, Action exit)
    {
        (_updates, _exit) = (updates, exit);
        float scale = Native.ScaleAt(Cursor.Position);
        int S(float v) => (int)MathF.Round(v * scale);
        Font F(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI", size * scale, style, GraphicsUnit.Pixel);
        Text = "Actualizar CentauriLens";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = MinimizeBox = false;
        using (var s = typeof(UpdateForm).Assembly.GetManifestResourceStream("icon.ico")!) Icon = new Icon(s);
        ClientSize = new(S(420), S(196));
        (BackColor, ForeColor, Font) = (Back, Color.White, F(14));

        _title = new Label { Bounds = new(S(20), S(16), S(380), S(28)), Font = F(18, FontStyle.Bold) };
        _text = new Label { Bounds = new(S(20), S(48), S(380), S(66)), UseMnemonic = false };
        _bar = new ProgressBar { Bounds = new(S(20), S(118), S(380), S(8)), Visible = false, Maximum = 1000 };
        _news = new LinkLabel { Bounds = new(S(20), S(154), S(140), S(22)), Text = "Ver novedades", LinkColor = Accent, ActiveLinkColor = Color.White, Visible = false };
        Button B(int x, int w, Color back, Color fore)
        {
            var b = new Button { Bounds = new(S(x), S(148), S(w), S(32)), BackColor = back, ForeColor = fore, FlatStyle = FlatStyle.Flat };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }
        _yes = B(170, 126, Accent, Back);
        _no = B(304, 96, ButtonBack, Color.White);
        _yes.Click += (_, _) => _action?.Invoke();
        _no.Click += (_, _) => Close();
        _news.LinkClicked += (_, _) => OpenPage();
        CancelButton = _no;
        Controls.AddRange([_title, _text, _bar, _yes, _no, _news]);
        Shown += (_, _) => _ = CheckAsync();
        FormClosed += (_, _) => _cancel.Cancel();
    }

    string Page => _updates.Pending?.Page ?? Updater.ReleasesPage;

    void Set(string title, string text, string no = "Cerrar", string? yes = null, Action? action = null)
    {
        (_title.Text, _text.Text, _no.Text, _action) = (title, text, no, action);
        _yes.Visible = yes is not null;
        _yes.Text = yes;
        _bar.Visible = false;
        if (yes is not null) _yes.Focus();
    }

    void OpenPage() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Page) { UseShellExecute = true })?.Dispose();

    async Task CheckAsync()
    {
        Set("Buscando actualizaciones…", $"Tienes la versión {Updater.Short(Updater.Current)}.");
        try
        {
            var latest = await _updates.CheckAsync(_cancel.Token);
            if (IsDisposed) return;
            string have = $"Tienes la versión {Updater.Short(Updater.Current)}.";
            _news.Visible = _updates.Pending is not null;
            if (latest.Version <= Updater.Current) Set("Ya tienes la última versión", have);
            else if (latest.File is { } file)
                Set($"Versión {latest.Name} disponible", $"{have} Se descargarán {file.Size / 1048576} MB y CentauriLens se cerrará y volverá a abrirse solo. Tus ajustes se conservan.",
                    "Más tarde", "Actualizar ahora", () => _ = UpdateAsync(file));
            else if (_updates.Pending is null) Set($"Versión {latest.Name} en camino", $"{have} La nueva ya está publicada, pero todavía le falta el archivo para tu instalación. Vuelve a probar más tarde.");
            else Set($"Versión {latest.Name} disponible", $"{have} Esta copia no se puede actualizar sola. Descarga la nueva desde GitHub.", "Más tarde", "Abrir GitHub", OpenPage);
        }
        catch (Exception e) { Fail(e, () => _ = CheckAsync()); }
    }

    async Task UpdateAsync(ReleaseFile file)
    {
        Set("Descargando…", "Puedes seguir usando CentauriLens mientras tanto.", "Cancelar");
        _bar.Value = 0;
        _bar.Visible = true;
        try
        {
            var progress = new Progress<double>(p => { if (!IsDisposed) _bar.Value = (int)(p * 1000); });
            await Install.UpdateAsync(file, progress, () => Invoke(() =>
            {
                Set("Instalando…", "CentauriLens se abrirá solo cuando termine.");
                _no.Enabled = false;
            }), _cancel.Token);
            _exit();
        }
        catch (Exception e) { _no.Enabled = true; Fail(e, () => _ = UpdateAsync(file)); }
    }

    void Fail(Exception e, Action again)
    {
        if (IsDisposed || _cancel.IsCancellationRequested) return;
        Set("No se pudo actualizar", Updater.Explain(e), "Cerrar", "Reintentar", again);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { _title.Font.Dispose(); Font.Dispose(); Icon?.Dispose(); }
    }
}
