using Avalonia.Controls;

namespace CentauriLens;

/// <summary>Una opción de menú, que se muestra igual en el icono del panel y en la ventana de recorte.</summary>
sealed record Entry(string Text, Action? Click = null, bool Checked = false, List<Entry>? Children = null)
{
    public static readonly Entry Separator = new("-");

    public static NativeMenu Native(IEnumerable<Entry> entries)
    {
        var menu = new NativeMenu();
        foreach (var e in entries)
        {
            if (e == Separator) { menu.Add(new NativeMenuItemSeparator()); continue; }
            var item = new NativeMenuItem(e.Text);
            if (e.Checked) (item.ToggleType, item.IsChecked) = (MenuItemToggleType.CheckBox, true);
            if (e.Click is not null) item.Click += (_, _) => e.Click();
            if (e.Children is not null) item.Menu = Native(e.Children);
            menu.Add(item);
        }
        return menu;
    }

    public static List<Control> Window(IEnumerable<Entry> entries) => entries.Select(e =>
    {
        if (e == Separator) return new Separator();
        var item = new MenuItem { Header = e.Text, Icon = e.Checked ? new TextBlock { Text = "✓" } : null };
        if (e.Click is not null) item.Click += (_, _) => e.Click();
        if (e.Children is not null) item.ItemsSource = Window(e.Children);
        return (Control)item;
    }).ToList();
}
