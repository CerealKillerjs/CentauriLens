namespace CentauriLens.Core;

/// <summary>Dónde va el panel de información: junto a la selección, sin taparla si hay sitio.</summary>
public static class PanelPlace
{
    public const float Width = 440, MaxHeight = 900, Margin = 12, Header = 40, Bar = 720;

    public static Box Beside(Box sel, Box area, float scale)
    {
        float m = Margin * scale;
        float w = Math.Min(Width * scale, area.W - m * 2), h = Math.Min(MaxHeight * scale, area.H - m * 2);
        // Al lado con más sitio, pegado a la selección salvo que haya que apartarse para que quepa la barra de acciones.
        bool right = area.Right - sel.Right >= sel.X - area.X;
        float x = right
            ? Math.Min(Math.Max(sel.Right + m, area.X + Bar * scale), area.Right - w - m)
            : Math.Max(Math.Min(sel.X - m, area.Right - Bar * scale) - w, area.X + m);
        float y = Math.Clamp(sel.CenterY - h / 2, area.Y + m, Math.Max(area.Y + m, area.Bottom - h - m));
        return new(x, y, w, h);
    }

    /// <summary>Lo que queda del área para la barra de acciones cuando el panel está abierto.</summary>
    public static Box Rest(Box area, Box panel) =>
        panel.X - area.X >= area.Right - panel.Right
            ? area with { W = panel.X - area.X }
            : new(panel.Right, area.Y, area.Right - panel.Right, area.H);
}
