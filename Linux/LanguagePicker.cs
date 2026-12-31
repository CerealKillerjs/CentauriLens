using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using CentauriLens.Core;

namespace CentauriLens;

/// <summary>Lista de idiomas con buscador. Se usa dentro del recorte y en la ventana que abre el icono.</summary>
sealed class LanguagePicker : Border
{
    readonly TextBox _query = new() { PlaceholderText = "Buscar idioma", FontSize = 14, Margin = new Thickness(0, 0, 0, 8) };
    readonly ListBox _list = new() { Background = Brushes.Transparent, Focusable = false };

    public event Action<string>? Picked;
    public event Action? Cancelled;

    public LanguagePicker(string current)
    {
        (Width, Height) = (300, 380);
        Background = Brush.Parse("#202124");
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(10);
        Cursor = Cursor.Default;
        AddHandler(PointerPressedEvent, (_, e) => e.Handled = true, RoutingStrategies.Bubble);
        AddHandler(PointerMovedEvent, (_, e) => e.Handled = true, RoutingStrategies.Bubble);
        _list.ItemTemplate = new FuncDataTemplate<(string Code, string Name)>((l, _) =>
            new TextBlock { Text = l.Name, FontSize = 14, Foreground = l.Code == current ? Brush.Parse("#8AB4F8") : Brushes.White });
        _list.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && (e.Source as Control)?.DataContext is ValueTuple<string, string> l) Picked?.Invoke(l.Item1);
        }, RoutingStrategies.Bubble, true);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        _query.TextChanged += (_, _) => Fill();
        _query.AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => _query.Focus());
        DockPanel.SetDock(_query, Dock.Top);
        Child = new DockPanel { Children = { _query, _list } };
        Fill();
    }

    void Fill()
    {
        _list.ItemsSource = LanguageSearch.Find(Settings.Languages, _query.Text ?? "");
        _list.SelectedIndex = _list.ItemCount > 0 ? 0 : -1;
        if (_list.ItemCount > 0) _list.ScrollIntoView(0);
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Cancelled?.Invoke(); break;
            case Key.Enter: if (_list.SelectedItem is ValueTuple<string, string> l) Picked?.Invoke(l.Item1); break;
            case Key.Down or Key.Up or Key.PageDown or Key.PageUp when _list.ItemCount > 0:
                int step = e.Key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => 9, _ => -9 };
                _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + step, 0, _list.ItemCount - 1);
                _list.ScrollIntoView(_list.SelectedIndex);
                break;
            default: return;
        }
        e.Handled = true;
    }
}

/// <summary>Ventana pequeña junto al ratón, para lo que se abre desde el icono. Se cierra al hacer clic fuera.</summary>
sealed class PopupWindow : Window
{
    PopupWindow()
    {
        Title = "CentauriLens";
        WindowDecorations = WindowDecorations.None;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Topmost = true;
        CanResize = false;
        Background = Brush.Parse("#202124");
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public static void Languages(string current, Action<string> pick, PixelPoint? at = null)
    {
        var w = new PopupWindow();
        var picker = new LanguagePicker(current) { CornerRadius = default };
        picker.Picked += code => { w.Close(); pick(code); };
        picker.Cancelled += w.Close;
        w.Content = picker;
        w.ShowAt(at ?? X11.Pointer());
    }

    public static void Menu(List<Entry> entries, PixelPoint at)
    {
        var w = new PopupWindow();
        w.Content = w.List(entries, null, at);
        w.ShowAt(at);
    }

    StackPanel List(List<Entry> entries, List<Entry>? parent, PixelPoint at)
    {
        var list = new StackPanel { Margin = new Thickness(4), MinWidth = 220 };
        void Go(List<Entry> to, List<Entry>? from) { Content = List(to, from, at); Avalonia.Threading.Dispatcher.UIThread.Post(() => Place(at)); }
        void Add(string text, Action click)
        {
            var b = new Button { Content = text, FontSize = 14, Background = Brushes.Transparent, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            b.Click += (_, _) => click();
            list.Children.Add(b);
        }
        if (parent is not null) Add("←", () => Go(parent, null));
        foreach (var e in entries)
        {
            if (e == Entry.Separator) list.Children.Add(new Separator());
            else if (e.Children is { } more) Add(e.Text + "  ▸", () => Go(more, entries));
            else Add((e.Checked ? "✓ " : "") + e.Text, () => { Close(); e.Click?.Invoke(); });
        }
        return list;
    }

    void ShowAt(PixelPoint at)
    {
        Position = at;
        Show();
        Place(at);
        Activate();
        if (!Desktop.Wayland) Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            if (IsVisible && !IsActive && TryGetPlatformHandle() is { } h) X11.Focus(h.Handle);
            Deactivated += (_, _) => Close(); // después de tener el foco: antes, el gestor puede dárselo y quitárselo
        }, TimeSpan.FromMilliseconds(150));
    }

    void Place(PixelPoint at)
    {
        if ((Screens.ScreenFromPoint(at) ?? Screens.Primary) is not { } s) return;
        UpdateLayout();
        var size = PixelSize.FromSize(ClientSize, s.Scaling);
        var a = s.WorkingArea;
        // Hacia el lado de la pantalla donde haya sitio, como los menús de cualquier panel.
        int x = at.X + size.Width <= a.Right ? at.X : at.X - size.Width, y = at.Y + size.Height <= a.Bottom ? at.Y : at.Y - size.Height;
        Position = new(Math.Clamp(x, a.X, Math.Max(a.X, a.Right - size.Width)), Math.Clamp(y, a.Y, Math.Max(a.Y, a.Bottom - size.Height)));
    }
}
