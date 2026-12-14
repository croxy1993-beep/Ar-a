using System;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using System.Threading.Tasks;

namespace Aria;

public sealed record WeatherInfo(string City, double Temp, double Feels, int Humidity, double Wind, string Desc, double Max, double Min, string Icon);

public static class InfoService
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Bilgisayarın internet konumundan (şehir düzeyinde) hava durumu. Harita yok.</summary>
    public static async Task<WeatherInfo?> GetWeatherAsync()
    {
        try
        {
            using var g = JsonDocument.Parse(await Http.GetStringAsync("https://ipwho.is/"));
            var r = g.RootElement;
            if (!r.GetProperty("success").GetBoolean()) return null;
            var city = r.GetProperty("city").GetString() ?? "";
            var lat = r.GetProperty("latitude").GetDouble();
            var lon = r.GetProperty("longitude").GetDouble();
            var url = string.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&current=temperature_2m,apparent_temperature,relative_humidity_2m,wind_speed_10m,weather_code&daily=temperature_2m_max,temperature_2m_min&timezone=auto",
                lat, lon);
            using var w = JsonDocument.Parse(await Http.GetStringAsync(url));
            var c = w.RootElement.GetProperty("current");
            var daily = w.RootElement.GetProperty("daily");
            int code = c.GetProperty("weather_code").GetInt32();
            return new WeatherInfo(city, c.GetProperty("temperature_2m").GetDouble(),
                c.GetProperty("apparent_temperature").GetDouble(),
                (int)c.GetProperty("relative_humidity_2m").GetDouble(),
                c.GetProperty("wind_speed_10m").GetDouble(),
                Describe(code),
                daily.GetProperty("temperature_2m_max")[0].GetDouble(),
                daily.GetProperty("temperature_2m_min")[0].GetDouble(),
                IconFor(code));
        }
        catch { return null; }
    }

    static string IconFor(int code) => code switch
    {
        0 => "☀️", 1 or 2 => "⛅", 3 => "☁️", 45 or 48 => "🌫️",
        >= 51 and <= 67 => "🌧️", >= 71 and <= 77 => "❄️", >= 80 and <= 82 => "🌦️", >= 95 => "⛈️", _ => "☁️"
    };

    static string Describe(int code) => code switch
    {
        0 => "Açık", 1 or 2 => "Parçalı bulutlu", 3 => "Kapalı", 45 or 48 => "Sisli",
        >= 51 and <= 57 => "Çisenti", >= 61 and <= 67 => "Yağmurlu", >= 71 and <= 77 => "Karlı",
        >= 80 and <= 82 => "Sağanak", >= 95 => "Fırtına", _ => "Bulutlu"
    };
}

public static class SystemStats
{
    [StructLayout(LayoutKind.Sequential)] struct FILETIME { public uint Lo, Hi; }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
    static ulong U(FILETIME f) => ((ulong)f.Hi << 32) | f.Lo;
    static ulong _pi, _pk, _pu;

    public static double Cpu()
    {
        if (!GetSystemTimes(out var i, out var k, out var u)) return 0;
        ulong ii = U(i), kk = U(k), uu = U(u);
        ulong di = ii - _pi, dt = (kk - _pk) + (uu - _pu);
        _pi = ii; _pk = kk; _pu = uu;
        return dt == 0 ? 0 : Math.Clamp(100.0 * (dt - di) / dt, 0, 100);
    }

    [StructLayout(LayoutKind.Sequential)]
    class MemStatus
    {
        public uint Length = (uint)Marshal.SizeOf(typeof(MemStatus));
        public uint Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx([In, Out] MemStatus m);

    public static (int percent, double usedGb, double totalGb) Ram()
    {
        var m = new MemStatus();
        if (!GlobalMemoryStatusEx(m)) return (0, 0, 0);
        double gb = 1024.0 * 1024 * 1024;
        return ((int)m.Load, (m.TotalPhys - m.AvailPhys) / gb, m.TotalPhys / gb);
    }
}


/// <summary>CPU/GPU sıcaklığı (LibreHardwareMonitor). CPU için bazı bilgisayarlarda yönetici izni gerekir.</summary>
public static class TempService
{
    static Computer? _pc;
    static bool _failed;
    public static string? CpuName, GpuName;
    public static double? GpuLoad, LastCpu, LastGpu;

    public static (double? cpu, double? gpu) Read()
    {
        if (_failed) return (null, null);
        try
        {
            if (_pc is null)
            {
                _pc = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
                _pc.Open();
            }
            double? cpu = null, gpu = null;
            foreach (var hw in _pc.Hardware)
            {
                bool isCpu = hw.HardwareType == HardwareType.Cpu;
                bool isGpu = hw.HardwareType == HardwareType.GpuNvidia || hw.HardwareType == HardwareType.GpuAmd || hw.HardwareType == HardwareType.GpuIntel;
                if (!isCpu && !isGpu) continue;
                hw.Update();
                if (isCpu) CpuName = hw.Name; else GpuName = hw.Name;
                foreach (var s in hw.Sensors)
                {
                    if (isGpu && s.SensorType == SensorType.Load && s.Value is not null && s.Name.Contains("Core")) GpuLoad = s.Value.Value;
                    if (s.SensorType != SensorType.Temperature || s.Value is null) continue;
                    double v = s.Value.Value;
                    if (v <= 0) continue;
                    if (isCpu) { if (cpu is null || s.Name.Contains("Package")) cpu = v; }
                    else if (gpu is null || s.Name.Contains("Core")) gpu = v;
                }
            }
            LastCpu = cpu; LastGpu = gpu;
            return (cpu, gpu);
        }
        catch { _failed = true; return (null, null); }
    }

    public static void Close() { try { _pc?.Close(); } catch { } }
}
