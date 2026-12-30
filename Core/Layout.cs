using System.Text;

namespace CentauriLens.Core;

public sealed class Paragraph
{
    public List<OcrLine> Lines { get; } = [];
    public Box Box { get; private set; }
    public bool Centered { get; internal set; }
    public string Translation { get; set; } = "";
    public string SourceLang { get; set; } = "";
    public float LineHeight => Lines.Average(l => l.Box.H);
    public string Text => Layout.JoinLines(Lines.Select(l => l.Text));

    internal void Add(OcrLine l)
    {
        Box = Lines.Count == 0 ? l.Box : Box.Union(Box, l.Box);
        Lines.Add(l);
    }
}

public static class Layout
{
    /// <summary>Une las líneas partidas de un mismo párrafo, para traducir frases enteras.</summary>
    public static List<Paragraph> Group(IEnumerable<OcrLine> lines)
    {
        var result = new List<Paragraph>();
        foreach (var line in lines.OrderBy(l => l.Box.Y).ThenBy(l => l.Box.X))
        {
            var best = result.Where(p => Continues(p, line))
                             .OrderBy(p => line.Box.Y - p.Lines[^1].Box.Bottom).FirstOrDefault();
            if (best is null) result.Add(best = new Paragraph());
            else if (best.Lines.Count == 1) best.Centered = IsCentered(best.Lines[0].Box, line.Box);
            best.Add(line);
        }
        return JoinLoose(result);
    }

    /// <summary>
    /// Une los párrafos con mucho interlineado, que quedan sueltos línea a línea. Como una lista de títulos
    /// se les parece, solo se unen si las líneas llenan el ancho y hay señales de que es texto corrido.
    /// </summary>
    static List<Paragraph> JoinLoose(List<Paragraph> parts)
    {
        // Vecino de debajo de cada trozo, y solo si ese vecino no tiene otro más cerca por encima.
        var below = parts.Select(p => parts.Where(q => q != p && Below(p, q)).MinBy(q => q.Box.Y)).ToArray();
        var above = parts.Select(q => parts.Where(p => p != q && Below(p, q)).MaxBy(p => p.Box.Bottom)).ToArray();
        int Next(int i) => below[i] is { } q && parts.IndexOf(q) is var j && above[j] == parts[i] ? j : -1;
        var next = Enumerable.Range(0, parts.Count).Select(Next).ToArray();
        float Pitch(int i) => next[i] < 0 ? float.MaxValue : parts[next[i]].Lines[0].Box.CenterY - parts[i].Lines[^1].Box.CenterY;
        // Separación entre las líneas que rodean a la unión: si es menor, la unión es un cambio de párrafo.
        float Before(int i) => parts[i].Lines.Count > 1 ? parts[i].Lines[^1].Box.CenterY - parts[i].Lines[^2].Box.CenterY
            : Array.IndexOf(next, i) is >= 0 and var k ? Pitch(k) : float.MaxValue;
        float After(int i) => parts[i].Lines.Count > 1 ? parts[i].Lines[1].Box.CenterY - parts[i].Lines[0].Box.CenterY : Pitch(i);

        var linked = new bool[parts.Count];
        for (int i = 0; i < parts.Count; i++)
            linked[i] = next[i] >= 0 && Pitch(i) <= Math.Min(Before(i), After(next[i])) * 1.15f && MayWrap(parts[i], parts[next[i]]);

        var result = new List<Paragraph>();
        for (int i = 0; i < parts.Count; i++)
        {
            if (Array.IndexOf(next, i) is >= 0 and var k && linked[k]) continue; // ya va dentro de otra cadena
            var chain = new List<Paragraph> { parts[i] };
            for (int j = i; linked[j]; j = next[j]) chain.Add(parts[next[j]]);
            if (chain.Count == 1 || !IsProse(chain)) { result.AddRange(chain); continue; }
            var whole = new Paragraph { Centered = chain.All(c => c.Lines.Count == 1 || c.Centered) && IsCentered(chain[0].Lines[^1].Box, chain[1].Lines[0].Box) };
            foreach (var l in chain.SelectMany(c => c.Lines)) whole.Add(l);
            result.Add(whole);
        }
        return result;
    }

    static bool Below(Paragraph p, Paragraph q) =>
        q.Lines[0].Box.CenterY > p.Lines[^1].Box.Bottom &&
        Math.Min(p.Box.Right, q.Box.Right) - Math.Max(p.Box.X, q.Box.X) >= Math.Min(p.Box.W, q.Box.W) * 0.5f;

    /// <summary>Si la última línea de p puede seguir en la primera de q, aunque estén separadas.</summary>
    static bool MayWrap(Paragraph p, Paragraph q)
    {
        OcrLine last = p.Lines[^1], first = q.Lines[0];
        Box a = last.Box, b = first.Box;
        float h = (p.LineHeight + q.LineHeight) / 2, ratio = q.LineHeight / p.LineHeight;
        if (ratio is < 0.72f or > 1.4f || b.Y - a.Bottom > h * 1.3f || a.W < h * 8) return false;
        if (EndsSentence(last.Text) || StartsListItem(first.Text) || !SameScript(last.Script, first.Script)) return false;
        bool rtl = IsRtl(last.Text) && IsRtl(first.Text);
        bool aligned = (rtl ? Math.Abs(p.Box.Right - b.Right) : Math.Abs(p.Box.X - b.X)) < h * 1.2f;
        if (!aligned && !IsCentered(a, b)) return false;

        // La línea está llena si la primera palabra de la siguiente ya no cabía en ella.
        int word = first.Text.IndexOf(' ');
        float slack = IsUnspaced(first.Text[0]) || word < 0 ? h * 2 : b.W * (word + 1) / first.Text.Length + h * 0.5f;
        return a.W + slack >= Math.Max(p.Box.W, q.Box.W);
    }

    static bool IsProse(List<Paragraph> chain)
    {
        var text = chain.SelectMany(c => c.Lines).Select(l => l.Text).ToList();
        if (chain.Skip(1).Any(c => char.IsLower(c.Lines[0].Text[0])) || (EndsSentence(text[^1]) && !"?!:;？！؟".Contains(text[^1][^1]))) return true;
        if (text.Any(t => t.Any(char.IsUpper))) return false;
        // Sin mayúsculas que orienten valen los signos de puntuación o, donde no se usan (tailandés, jemer…), varias líneas llenas.
        return text.Any(t => t.IndexOfAny([',', '.', '、', '。', '，', '،', '।', '၊', '።', '፣']) >= 0)
            || (text.Count > 2 && text.All(t => IsUnspaced(t[0]) && !IsCjk(t[0])));
    }

    static bool IsCentered(Box a, Box b)
    {
        float h = Math.Max(a.H, b.H);
        return Math.Abs(a.X - b.X) > h * 0.6f && Math.Abs(a.CenterX - b.CenterX) < h * 0.8f;
    }

    static bool Continues(Paragraph p, OcrLine next)
    {
        var last = p.Lines[^1];
        Box a = last.Box, b = next.Box;
        float h = p.LineHeight;
        float ratio = b.H / h;
        if (ratio is < 0.72f or > 1.4f) return false;
        float gap = b.Y - a.Bottom;
        if (gap > h * 0.35f || gap < -h * 0.5f) return false;
        if (p.Lines.Count > 1)
        {
            float pitch = a.CenterY - p.Lines[^2].Box.CenterY;
            if (b.CenterY - a.CenterY > pitch * 1.3f) return false;
        }
        if (Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X) < Math.Min(a.W, b.W) * 0.5f) return false;
        if (StartsListItem(next.Text) || !SameScript(last.Script, next.Script)) return false;

        bool centered = p.Lines.Count > 1 ? p.Centered && Math.Abs(p.Box.CenterX - b.CenterX) < h * 0.8f
                                          : IsCentered(a, b);
        if (IsRtl(next.Text) && IsRtl(last.Text))
        {
            // Mismo criterio en espejo: las líneas se alinean y terminan por el otro lado.
            float all = p.Box.Right - Math.Min(p.Box.X, b.X);
            return Math.Abs(p.Box.Right - b.Right) < h * 1.2f && !EndsSentence(last.Text) && a.W > h * 6 && a.W > all * 0.7f;
        }
        bool left = Math.Abs(p.Box.X - b.X) < h * 1.2f || (p.Lines.Count == 1 && a.X > b.X && a.X - b.X < h * 4);
        if (centered) return !EndsSentence(last.Text) || Math.Max(a.W, b.W) > h * 8;
        if (!left) return false;

        // Una línea corta cierra el párrafo; así los menús y las listas no se mezclan.
        float width = Math.Max(p.Box.W, b.W);
        if (a.W < h * 8 && b.W < h * 8) return char.IsLower(next.Text[0]);
        if (a.Right < p.Box.X + width * 0.7f) return char.IsLower(next.Text[0]) && !EndsSentence(last.Text);
        return true;
    }

    static bool SameScript(string a, string b) => a == b || (a.StartsWith("Latin") && b.StartsWith("Latin"));

    static bool EndsSentence(string s) => s.Length > 0 && ".!?:;。！？…؟۔।॥።။។༎׃".Contains(s[^1]);

    static bool StartsListItem(string s)
    {
        if (s.Length < 2) return false;
        if ("•·●○▪■-–—*".Contains(s[0])) return true;
        int i = 0;
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        return i is > 0 and < 3 && i + 1 < s.Length && s[i] is '.' or ')' && char.IsWhiteSpace(s[i + 1]);
    }

    public static bool IsCjk(char c) =>
        c is >= '\u3000' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or >= '\uff00' and <= '\uffef';

    static bool IsUnspaced(char c) => IsCjk(c) || c is >= '\u0e00' and <= '\u0fff' or >= '\u1000' and <= '\u109f' or >= '\u1780' and <= '\u17ff';

    public static bool IsRtl(string s)
    {
        int rtl = s.Count(c => c is >= '\u0590' and <= '\u08ff' or >= '\ufb1d' and <= '\ufdff' or >= '\ufe70' and <= '\ufeff');
        return rtl > 0 && rtl * 2 > s.Count(char.IsLetter);
    }

    public static string JoinLines(IEnumerable<string> lines)
    {
        var sb = new StringBuilder();
        foreach (var l in lines)
        {
            if (sb.Length > 0)
            {
                if (sb.Length > 1 && sb[^1] == '-' && char.IsLetter(sb[^2]) && char.IsLower(l[0])) sb.Length--;
                else if (!(IsUnspaced(sb[^1]) && IsUnspaced(l[0]))) sb.Append(' ');
            }
            sb.Append(l);
        }
        return sb.ToString();
    }

    /// <summary>Texto para copiar: respeta los saltos de línea y une los trozos de una misma fila.</summary>
    public static string PlainText(IEnumerable<OcrLine> lines)
    {
        var rows = new List<List<OcrLine>>();
        foreach (var l in lines.OrderBy(l => l.Box.Y + l.Box.H / 2))
        {
            float cy = l.Box.Y + l.Box.H / 2;
            var row = rows.LastOrDefault();
            if (row is not null && cy > row[0].Box.Y && cy < row[0].Box.Bottom) row.Add(l);
            else rows.Add([l]);
        }
        return string.Join(Environment.NewLine,
            rows.Select(r => string.Join(" ", r.OrderBy(l => l.Box.X).Select(l => l.Text))));
    }
}
