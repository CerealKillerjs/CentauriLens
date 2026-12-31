using CentauriLens.Core;

namespace CentauriLens;

/// <summary>Lista de idiomas con buscador. Se usa dentro del recorte y en la ventana que abre el icono.</summary>
sealed class LanguagePicker : Panel
{
    static readonly Color Back = Color.FromArgb(32, 33, 36), Field = Color.FromArgb(48, 49, 52), Selected = Color.FromArgb(60, 64, 67), Accent = Color.FromArgb(138, 180, 248);

    readonly TextBox _query;
    readonly ListBox _list;
    readonly Font _font;
    readonly string _current;

    public event Action<string>? Picked;
    public event Action? Cancelled;

    public static Size SizeFor(float scale) => new((int)(300 * scale), (int)(380 * scale));

    public LanguagePicker(string current, float scale)
    {
        int S(float v) => (int)MathF.Round(v * scale);
        _current = current;
        _font = new Font("Segoe UI", 14 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        Size = SizeFor(scale);
        BackColor = Back;
        Cursor = Cursors.Default;
        Padding = new Padding(S(10));
        _query = new TextBox { Dock = DockStyle.Top, Font = _font, BackColor = Field, ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle, PlaceholderText = "Buscar idioma" };
        _list = new ListBox
        {
            Dock = DockStyle.Fill, Font = _font, BackColor = Back, ForeColor = Color.White, BorderStyle = BorderStyle.None, IntegralHeight = false,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(28), TabStop = false
        };
        _list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var (code, name) = ((string, string))_list.Items[e.Index]!;
            using var b = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Selected : Back);
            e.Graphics.FillRectangle(b, e.Bounds);
            var r = e.Bounds;
            r.Inflate(-S(8), 0);
            TextRenderer.DrawText(e.Graphics, name, _font, r, code == _current ? Accent : Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
        _list.MouseMove += (_, e) => { int i = _list.IndexFromPoint(e.Location); if (i >= 0 && i != _list.SelectedIndex) _list.SelectedIndex = i; };
        _list.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left && _list.IndexFromPoint(e.Location) >= 0) Pick(); };
        _list.KeyDown += OnKey;
        _query.KeyDown += OnKey;
        _query.TextChanged += (_, _) => Fill();
        var gap = new Panel { Dock = DockStyle.Top, Height = S(8), BackColor = Back };
        Controls.AddRange([_list, gap, _query]);
        Fill();
    }

    public void FocusQuery() => _query.Focus();

    void Fill()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var l in LanguageSearch.Find(Settings.Languages, _query.Text)) _list.Items.Add(l);
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
        _list.EndUpdate();
    }

    void Pick()
    {
        if (_list.SelectedItem is ValueTuple<string, string> l) Picked?.Invoke(l.Item1);
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        int n = _list.Items.Count, i = _list.SelectedIndex, page = Math.Max(1, _list.Height / _list.ItemHeight - 1);
        switch (e.KeyCode)
        {
            case Keys.Escape: Cancelled?.Invoke(); break;
            case Keys.Enter: Pick(); break;
            case Keys.Down or Keys.Up or Keys.PageDown or Keys.PageUp when n > 0:
                int step = e.KeyCode switch { Keys.Down => 1, Keys.Up => -1, Keys.PageDown => page, _ => -page };
                _list.SelectedIndex = Math.Clamp(i + step, 0, n - 1);
                break;
            default: return;
        }
        e.Handled = e.SuppressKeyPress = true; // sin pitido y sin que la lista la atienda otra vez
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _font.Dispose();
    }

    /// <summary>La misma lista en una ventana propia, junto al reloj.</summary>
    public static Form Window(string current, Action<string> pick)
    {
        float scale = Native.ScaleAt(Cursor.Position);
        var picker = new LanguagePicker(current, scale) { Dock = DockStyle.Fill };
        var f = new Form
        {
            Text = "Traducir a", AutoScaleMode = AutoScaleMode.None, FormBorderStyle = FormBorderStyle.FixedToolWindow, StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false, TopMost = true, ClientSize = SizeFor(scale)
        };
        f.Controls.Add(picker);
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        f.Location = new(Math.Clamp(Cursor.Position.X - f.Width / 2, area.X, area.Right - f.Width), Math.Clamp(Cursor.Position.Y - f.Height, area.Y, area.Bottom - f.Height));
        picker.Picked += code => { f.Close(); pick(code); };
        picker.Cancelled += f.Close;
        f.Shown += (_, _) => { f.Activate(); picker.FocusQuery(); };
        f.Deactivate += (_, _) => f.BeginInvoke(f.Close);
        return f;
    }
}
