using System;
using System.Collections.Generic;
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

    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public INPUTUNION u; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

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

    // ---- Uzaktan kontrol: gerçek fare ve klavye girdisi ----
    static void Send(params INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());

    static INPUT Mouse(int dx, int dy, uint data, uint flags)
        => new() { type = 0, u = new INPUTUNION { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } } };

    static INPUT Kb(ushort vk, ushort scan, uint flags)
        => new() { type = 1, u = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } } };

    public static void MouseMove(int dx, int dy) => Send(Mouse(dx, dy, 0, 0x0001));

    /// <summary>Ekranın oransal konumuna (0..1) gider.</summary>
    public static void MouseAbs(double x, double y)
        => Send(Mouse((int)(Math.Clamp(x, 0, 1) * 65535), (int)(Math.Clamp(y, 0, 1) * 65535), 0, 0x0001 | 0x8000));

    public static void MouseClick(bool right, int count = 1)
    {
        for (int i = 0; i < count; i++)
            Send(Mouse(0, 0, 0, right ? 0x0008u : 0x0002u), Mouse(0, 0, 0, right ? 0x0010u : 0x0004u));
    }

    public static void Wheel(int delta) => Send(Mouse(0, 0, unchecked((uint)delta), 0x0800));

    static ushort VkOf(string name)
    {
        name = name.Trim().ToLowerInvariant();
        switch (name)
        {
            case "enter": return 0x0D; case "esc": case "escape": return 0x1B; case "backspace": return 0x08; case "tab": return 0x09;
            case "space": return 0x20; case "delete": return 0x2E; case "home": return 0x24; case "end": return 0x23;
            case "pageup": return 0x21; case "pagedown": return 0x22; case "up": return 0x26; case "down": return 0x28;
            case "left": return 0x25; case "right": return 0x27; case "win": return 0x5B; case "ctrl": return 0x11;
            case "alt": return 0x12; case "shift": return 0x10; case "f5": return 0x74; case "f11": return 0x7A;
        }
        if (name.Length == 1 && char.IsLetterOrDigit(name[0])) return (ushort)char.ToUpperInvariant(name[0]);
        return 0;
    }

    /// <summary>"enter", "alt+tab", "ctrl+c" gibi tuş kombinasyonlarını basar.</summary>
    public static bool KeyCombo(string combo)
    {
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        var vks = new List<ushort>();
        foreach (var p in parts) { var v = VkOf(p); if (v == 0) return false; vks.Add(v); }
        foreach (var v in vks) Send(Kb(v, 0, 0));
        for (int i = vks.Count - 1; i >= 0; i--) Send(Kb(vks[i], 0, 2));
        return true;
    }

    /// <summary>Metni (Türkçe karakterler dahil) doğrudan yazar.</summary>
    public static void TypeText(string s)
    {
        foreach (var c in s)
        {
            if (c == '\n') { KeyCombo("enter"); continue; }
            Send(Kb(0, c, 0x0004), Kb(0, c, 0x0004 | 0x0002));
        }
    }

    /// <summary>Bilgisayarın dinlerken uykuya geçmesini engeller (Akıllı Bekleme).</summary>
    public static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000001u | 0x00000001u : 0x80000000u);
}
