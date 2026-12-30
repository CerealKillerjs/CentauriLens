using System.Text.Json;

namespace CentauriLens;

sealed class Settings
{
    public string TargetLang { get; set; } = "es";
    public string? Hotkey { get; set; }
    public bool Welcomed { get; set; }

    public static string Folder => Path.Combine(Desktop.ConfigHome, "CentauriLens");
    static string FilePath => Path.Combine(Folder, "config.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Los 249 idiomas de Google Traductor, por orden alfabético en español.</summary>
    public static readonly (string Code, string Name)[] Languages = LoadLanguages();

    static readonly string[] Common = ["es", "en", "fr", "de", "it", "pt", "ca", "ja", "ko", "zh-CN", "ru", "ar"];

    static (string, string)[] LoadLanguages()
    {
        using var r = new StreamReader(typeof(Settings).Assembly.GetManifestResourceStream("idiomas.txt")!);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.TrimEnd('\r').Split('\t')).Select(c => (c[0], c[1])).ToArray();
    }

    public static string LangName(string code) => Languages.FirstOrDefault(l => l.Code == code).Name ?? code;

    static char Initial(string name) => name[0] switch { 'Á' => 'A', 'É' => 'E', 'Í' => 'I', 'Ó' => 'O', 'Ú' => 'U', var c => c };

    /// <summary>Menú de idiomas: los habituales a mano y el resto agrupado por letras.</summary>
    public static List<Entry> LanguageMenu(string current, Action<string> pick)
    {
        Entry Item(string code) => new(LangName(code), () => pick(code), code == current);
        var menu = new List<Entry>();
        if (!Common.Contains(current)) menu.Add(Item(current));
        menu.AddRange(Common.Select(Item));
        menu.Add(Entry.Separator);
        var groups = Languages.GroupBy(l => Initial(l.Name)).ToList();
        for (int i = 0; i < groups.Count;)
        {
            char first = groups[i].Key, last = first;
            var langs = new List<string>();
            do { langs.AddRange(groups[i].Select(l => l.Code)); last = groups[i].Key; i++; }
            while (i < groups.Count && langs.Count + groups[i].Count() <= 24);
            menu.Add(new(first == last ? $"{first}" : $"{first} – {last}", null, langs.Contains(current), langs.Select(Item).ToList()));
        }
        return menu;
    }
}
