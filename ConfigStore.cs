using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Aria;

public static class ConfigStore
{
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aria");
    static string KeyFile => Path.Combine(Dir, "gemini.key");
    static string ModelFile => Path.Combine(Dir, "model.txt");

    public static string? LoadKey()
    {
        try
        {
            if (!File.Exists(KeyFile)) return null;
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(KeyFile), null, DataProtectionScope.CurrentUser));
        }
        catch { return null; }
    }

    public static void SaveKey(string key)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllBytes(KeyFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
    }

    static string SettingsFile => Path.Combine(Dir, "settings.txt");
    public static string? Get(string key)
    {
        try
        {
            if (!File.Exists(SettingsFile)) return null;
            foreach (var l in File.ReadAllLines(SettingsFile))
            {
                var i = l.IndexOf('=');
                if (i > 0 && l[..i] == key) return l[(i + 1)..];
            }
        }
        catch { }
        return null;
    }
    public static void Set(string key, string value)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var lines = File.Exists(SettingsFile) ? new System.Collections.Generic.List<string>(File.ReadAllLines(SettingsFile)) : new System.Collections.Generic.List<string>();
            lines.RemoveAll(l => l.StartsWith(key + "="));
            lines.Add(key + "=" + value.Replace("\r", " ").Replace("\n", " "));
            File.WriteAllLines(SettingsFile, lines);
        }
        catch { }
    }

    public static string? LoadModel() { try { return File.Exists(ModelFile) ? File.ReadAllText(ModelFile).Trim() : null; } catch { return null; } }
    public static void SaveModel(string m) { try { Directory.CreateDirectory(Dir); File.WriteAllText(ModelFile, m); } catch { } }
}
