namespace CentauriLens.Core;

/// <summary>Buscador de idiomas: no distingue tildes ni mayúsculas y también entiende el código (en, ja…).</summary>
public static class LanguageSearch
{
    static readonly string[] Common = ["es", "en", "fr", "de", "it", "pt", "ca", "ja", "ko", "zh-CN", "ru", "ar"];

    /// <summary>Con la búsqueda vacía, primero los más habituales y después todos.</summary>
    public static List<(string Code, string Name)> Find(IReadOnlyList<(string Code, string Name)> all, string query)
    {
        string q = Fold(query.Trim());
        if (q.Length == 0) return [.. Common.Select(c => all.First(l => l.Code == c)), .. all.Where(l => !Common.Contains(l.Code))];
        return all.Select(l => (Lang: l, Rank: Rank(l, q))).Where(r => r.Rank >= 0).OrderBy(r => r.Rank).Select(r => r.Lang).ToList();
    }

    static int Rank((string Code, string Name) l, string q)
    {
        string name = Fold(l.Name);
        return name == q || l.Code.Equals(q, StringComparison.OrdinalIgnoreCase) ? 0
            : name.StartsWith(q, StringComparison.Ordinal) ? 1
            : name.Contains(" " + q, StringComparison.Ordinal) || name.Contains("(" + q, StringComparison.Ordinal) ? 2
            : name.Contains(q, StringComparison.Ordinal) ? 3 : -1;
    }

    // A mano, porque en Linux la aplicación no lleva los datos de Unicode que necesita Normalize.
    static string Fold(string s) => string.Concat(s.ToLowerInvariant().Select(c => c switch
    {
        'á' or 'à' or 'ä' or 'â' => 'a', 'é' or 'è' or 'ë' or 'ê' => 'e', 'í' or 'ì' or 'ï' or 'î' => 'i',
        'ó' or 'ò' or 'ö' or 'ô' => 'o', 'ú' or 'ù' or 'ü' or 'û' => 'u', 'ñ' => 'n', 'ç' => 'c', _ => c
    }));
}
