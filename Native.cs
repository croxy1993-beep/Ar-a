using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Aria;

public static class Native
{
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

    public const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 1, MOD_CONTROL = 2;

    static void Tap(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
    }

    public static async Task MediaAsync(string action)
    {
        byte vk = action switch
        {
            "play_pause" => 0xB3, "next" => 0xB0, "previous" => 0xB1, "stop" => 0xB2,
            "mute" => 0xAD, "volume_up" => 0xAF, "volume_down" => 0xAE, _ => 0
        };
        if (vk == 0) throw new ArgumentException("Bilinmeyen medya komutu: " + action);
        int times = action.StartsWith("volume") ? 5 : 1;
        for (int i = 0; i < times; i++) { Tap(vk); await Task.Delay(15); }
    }

    public static async Task SetVolumeAsync(int level)
    {
        level = Math.Clamp(level, 0, 100);
        for (int i = 0; i < 50; i++) { Tap(0xAE); await Task.Delay(6); }
        for (int i = 0; i < level / 2; i++) { Tap(0xAF); await Task.Delay(6); }
    }

    /// <summary>Ctrl+tuş (V yapıştır, C kopyala).</summary>
    public static async Task CtrlAsync(byte key)
    {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 2, UIntPtr.Zero);
        keybd_event(0x11, 0, 2, UIntPtr.Zero);
        await Task.Delay(80);
    }

    /// <summary>Ön plandaki pencerenin işlem adı ve ekran dikdörtgeni.</summary>
    public static (string process, RECT rect)? Foreground()
    {
        try
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return null;
            GetWindowThreadProcessId(h, out var pid);
            GetWindowRect(h, out var r);
            return (Process.GetProcessById((int)pid).ProcessName, r);
        }
        catch { return null; }
    }
}
