using System.Text.Json;
using Microsoft.Win32;

namespace CentauriLens;

sealed class Settings : Core.IUpdateSettings
{
    public string TargetLang { get; set; } = "es";
    public string? Hotkey { get; set; }
    public bool CheckUpdates { get; set; } = true;
    public DateTime LastUpdateCheck { get; set; }
    public string? UpdateNotified { get; set; }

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

    static (string, string)[] LoadLanguages()
    {
        using var r = new StreamReader(typeof(Settings).Assembly.GetManifestResourceStream("idiomas.txt")!);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.TrimEnd('\r').Split('\t')).Select(c => (c[0], c[1])).ToArray();
    }

    public static string LangName(string code) => Languages.FirstOrDefault(l => l.Code == code).Name ?? code;
}
