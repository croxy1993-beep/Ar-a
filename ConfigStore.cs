using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Aria;

/// <summary>API anahtarı Windows hesabına bağlı şifreyle (DPAPI) saklanır, düz metin yazılmaz.</summary>
public static class ConfigStore
{
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aria");
    static string KeyFile => Path.Combine(Dir, "gemini.key");

    public static string? LoadKey()
    {
        try
        {
            if (!File.Exists(KeyFile)) return null;
            var raw = File.ReadAllBytes(KeyFile);
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(raw, null, DataProtectionScope.CurrentUser));
        }
        catch { return null; }
    }

    public static void SaveKey(string key)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllBytes(KeyFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
    }
}
