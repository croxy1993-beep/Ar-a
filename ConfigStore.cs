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

    public static string? LoadModel() { try { return File.Exists(ModelFile) ? File.ReadAllText(ModelFile).Trim() : null; } catch { return null; } }
    public static void SaveModel(string m) { try { Directory.CreateDirectory(Dir); File.WriteAllText(ModelFile, m); } catch { } }
}
