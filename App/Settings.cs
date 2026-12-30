using System.Text.Json;
using Microsoft.Win32;

namespace CentauriLens;

sealed class Settings
{
    public string TargetLang { get; set; } = "es";
    public string? Hotkey { get; set; }
    public bool Welcomed { get; set; }

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CentauriLens", "config.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool RunAtLogin
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("CentauriLens") is not null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("CentauriLens", $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue("CentauriLens", false);
        }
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

    /// <summary>Rellena un menú: los habituales a mano y el resto agrupado por letras.</summary>
    public static void FillLanguageMenu(ToolStripItemCollection menu, string current, Action<string> pick)
    {
        while (menu.Count > 0) { var old = menu[0]; menu.RemoveAt(0); old.Dispose(); }
        ToolStripMenuItem Item(string code) => new(LangName(code), null, (_, _) => pick(code)) { Checked = code == current };
        if (!Common.Contains(current)) menu.Add(Item(current));
        foreach (var c in Common) menu.Add(Item(c));
        menu.Add(new ToolStripSeparator());
        var groups = Languages.GroupBy(l => l.Name.Normalize(System.Text.NormalizationForm.FormD)[0]).ToList();
        for (int i = 0; i < groups.Count;)
        {
            char first = groups[i].Key, last = first;
            var langs = new List<string>();
            do { langs.AddRange(groups[i].Select(l => l.Code)); last = groups[i].Key; i++; }
            while (i < groups.Count && langs.Count + groups[i].Count() <= 24);
            var sub = new ToolStripMenuItem(first == last ? $"{first}" : $"{first} – {last}") { Checked = langs.Contains(current) };
            foreach (var c in langs) sub.DropDownItems.Add(Item(c));
            menu.Add(sub);
        }
    }
}
