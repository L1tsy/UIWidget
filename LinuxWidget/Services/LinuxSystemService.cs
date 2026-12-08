using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace OneUIWidget.Linux.Services;

public sealed class LinuxWidgetConfig
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public bool IsLocked { get; set; }
    public double Scale { get; set; } = 1.0;
    public bool ShowMiniPlayer { get; set; }
    public string Theme { get; set; } = "linux-cachyos";
    public int PhoneHttpPort { get; set; } = 18765;
    public int? LastPhoneBattery { get; set; }
    public bool LastPhoneCharging { get; set; }
}

public sealed class LinuxScreenTime
{
    public string Date { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public Dictionary<string, long> AppSeconds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public long TotalSeconds => AppSeconds.Values.Sum();
}

public sealed record LinuxBatterySnapshot(
    bool HasSystemBattery, int SystemPercent, bool SystemCharging,
    bool HasPhoneBattery, int PhonePercent, bool PhoneCharging,
    bool HasHeadphones, int HeadphonesPercent, string HeadphonesName);

public sealed record LinuxMediaInfo(string Title, string Artist, bool IsPlaying);

public static class LinuxStorage
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static string ConfigDir
    {
        get
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var dir = Path.Combine(baseDir, "OneUIWidget");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string ConfigPath => Path.Combine(ConfigDir, "config.json");
    private static string ScreenTimePath => Path.Combine(ConfigDir, "screentime.json");

    public static LinuxWidgetConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<LinuxWidgetConfig>(File.ReadAllText(ConfigPath), JsonOpts) ?? new();
        }
        catch { }
        return new LinuxWidgetConfig();
    }

    public static void SaveConfig(LinuxWidgetConfig cfg)
    {
        try { File.WriteAllText(ConfigPath, JsonSerializer.Serialize(cfg, JsonOpts)); } catch { }
    }

    public static LinuxScreenTime LoadScreenTime()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        try
        {
            if (File.Exists(ScreenTimePath))
            {
                var data = JsonSerializer.Deserialize<LinuxScreenTime>(File.ReadAllText(ScreenTimePath), JsonOpts);
                if (data is not null && data.Date == today) return data;
            }
        }
        catch { }
        return new LinuxScreenTime { Date = today };
    }

    public static void SaveScreenTime(LinuxScreenTime data)
    {
        try { File.WriteAllText(ScreenTimePath, JsonSerializer.Serialize(data, JsonOpts)); } catch { }
    }
}

public sealed class LinuxSystemService : IDisposable
{
    private readonly LinuxWidgetConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;

    public event Action? PhoneUpdated;

    public LinuxSystemService(LinuxWidgetConfig config)
    {
        _config = config;
        StartPhoneHttpReceiver();
    }

    public LinuxBatterySnapshot ReadBatteries()
    {
        bool hasSys = false;
        int sysPct = 100;
        bool sysCharging = false;

        bool hasHeadphones = false;
        int hpPct = 0;
        string hpName = "Наушники";

        try
        {
            const string powerDir = "/sys/class/power_supply";
            if (Directory.Exists(powerDir))
            {
                foreach (var dir in Directory.GetDirectories(powerDir))
                {
                    var name = Path.GetFileName(dir);
                    var capFile = Path.Combine(dir, "capacity");
                    if (!File.Exists(capFile)) continue;
                    if (!int.TryParse(File.ReadAllText(capFile).Trim(), out int cap)) continue;

                    var statusFile = Path.Combine(dir, "status");
                    var status = File.Exists(statusFile) ? File.ReadAllText(statusFile).Trim() : "";

                    if (name.StartsWith("BAT", StringComparison.OrdinalIgnoreCase))
                    {
                        hasSys = true;
                        sysPct = Math.Clamp(cap, 0, 100);
                        sysCharging = status.Equals("Charging", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (!hasHeadphones && (name.Contains("head", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("bluez", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("hid-", StringComparison.OrdinalIgnoreCase)))
                    {
                        hasHeadphones = true;
                        hpPct = Math.Clamp(cap, 0, 100);
                        hpName = name;
                    }
                }
            }
        }
        catch { }

        // Fallback for Bluetooth headphones/mice via UPower (works on CachyOS/Arch/Ubuntu/Fedora)
        if (!hasHeadphones)
        {
            var upower = ReadHeadphonesFromUPower();
            if (upower.HasValue)
            {
                hasHeadphones = true;
                hpPct = upower.Value.Percent;
                hpName = upower.Value.Name;
            }
        }

        return new LinuxBatterySnapshot(
            hasSys, sysPct, sysCharging,
            _config.LastPhoneBattery.HasValue,
            _config.LastPhoneBattery ?? 0,
            _config.LastPhoneCharging,
            hasHeadphones, hpPct, hpName);
    }

    private static (int Percent, string Name)? ReadHeadphonesFromUPower()
    {
        try
        {
            var list = RunCommand("upower", "-e");
            if (string.IsNullOrWhiteSpace(list)) return null;

            foreach (var dev in list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!dev.Contains("head", StringComparison.OrdinalIgnoreCase) &&
                    !dev.Contains("bluez", StringComparison.OrdinalIgnoreCase) &&
                    !dev.Contains("mouse", StringComparison.OrdinalIgnoreCase))
                    continue;

                var info = RunCommand("upower", $"-i {dev}");
                if (string.IsNullOrWhiteSpace(info)) continue;

                int? pct = null;
                string model = "Bluetooth";
                foreach (var line in info.Split('\n'))
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("percentage:", StringComparison.OrdinalIgnoreCase))
                    {
                        var num = trimmed["percentage:".Length..].Trim().TrimEnd('%');
                        if (int.TryParse(num, out var p)) pct = Math.Clamp(p, 0, 100);
                    }
                    else if (trimmed.StartsWith("model:", StringComparison.OrdinalIgnoreCase))
                    {
                        model = trimmed["model:".Length..].Trim();
                    }
                }

                if (pct.HasValue) return (pct.Value, model);
            }
        }
        catch { }
        return null;
    }

    public LinuxMediaInfo ReadMedia()
    {
        try
        {
            var status = RunCommand("playerctl", "status");
            if (!string.IsNullOrWhiteSpace(status))
            {
                bool playing = status.Trim().Equals("Playing", StringComparison.OrdinalIgnoreCase);
                var title = RunCommand("playerctl", "metadata xesam:title")?.Trim();
                var artist = RunCommand("playerctl", "metadata xesam:artist")?.Trim() ?? "";
                return new LinuxMediaInfo(string.IsNullOrWhiteSpace(title) ? "Без названия" : title, artist, playing);
            }

            // Fallback: built-in D-Bus MPRIS query (works on CachyOS/KDE/GNOME even without playerctl)
            var mprisDest = FindActiveMprisBusName();
            if (!string.IsNullOrWhiteSpace(mprisDest))
            {
                var props = RunCommand("gdbus", $"call --session --dest {mprisDest} --object-path /org/mpris/MediaPlayer2 --method org.freedesktop.DBus.Properties.GetAll org.mpris.MediaPlayer2.Player");
                if (!string.IsNullOrWhiteSpace(props))
                {
                    bool playing = props.Contains("'Playing'", StringComparison.OrdinalIgnoreCase);
                    var title = ExtractGdbusValue(props, "xesam:title") ?? "Без названия";
                    var artist = ExtractGdbusValue(props, "xesam:artist") ?? "";
                    return new LinuxMediaInfo(title, artist, playing);
                }
            }
        }
        catch { }
        return new LinuxMediaInfo("Нет активного трека", "", false);
    }

    public void MediaCommand(string cmd)
    {
        _ = Task.Run(() =>
        {
            var res = RunCommand("playerctl", cmd);
            if (res is null)
            {
                var dest = FindActiveMprisBusName();
                if (!string.IsNullOrWhiteSpace(dest))
                {
                    var method = cmd switch
                    {
                        "previous" => "Previous",
                        "next" => "Next",
                        _ => "PlayPause"
                    };
                    RunCommand("gdbus", $"call --session --dest {dest} --object-path /org/mpris/MediaPlayer2 --method org.mpris.MediaPlayer2.Player.{method}");
                }
            }
        });
    }

    private static string? FindActiveMprisBusName()
    {
        var names = RunCommand("gdbus", "call --session --dest org.freedesktop.DBus --object-path /org/freedesktop/DBus --method org.freedesktop.DBus.ListNames");
        if (string.IsNullOrWhiteSpace(names)) return null;
        foreach (var token in names.Split('\'', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith("org.mpris.MediaPlayer2.", StringComparison.Ordinal))
                return token;
        }
        return null;
    }

    private static string? ExtractGdbusValue(string text, string key)
    {
        int idx = text.IndexOf($"'{key}':", StringComparison.Ordinal);
        if (idx < 0) return null;
        int start = text.IndexOf('<', idx);
        int end = start >= 0 ? text.IndexOf('>', start) : -1;
        if (start < 0 || end <= start) return null;
        var raw = text[(start + 1)..end].Trim().Trim('\'', '"', '[', ']');
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
    }

    public static string? GetActiveAppName()
    {
        try
        {
            // 1. Hyprland (Wayland - popular on CachyOS)
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE")))
            {
                var json = RunCommand("hyprctl", "activewindow -j");
                if (!string.IsNullOrWhiteSpace(json))
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("class", out var clsProp))
                    {
                        var cls = clsProp.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(cls) && !cls.Contains("UIWidget", StringComparison.OrdinalIgnoreCase))
                            return cls;
                    }
                }
            }

            // 2. X11 / XWayland via xdotool
            var pidStr = RunCommand("xdotool", "getactivewindow getwindowpid")?.Trim();
            if (int.TryParse(pidStr, out int pid) && pid > 0)
            {
                var commPath = $"/proc/{pid}/comm";
                if (File.Exists(commPath))
                {
                    var name = File.ReadAllText(commPath).Trim();
                    if (!name.Contains("UIWidget", StringComparison.OrdinalIgnoreCase))
                        return name;
                }
            }
        }
        catch { }
        return null;
    }

    private static string? RunCommand(string file, string args)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null) return null;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(400);
            return output;
        }
        catch
        {
            return null;
        }
    }

    private void StartPhoneHttpReceiver()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, _config.PhoneHttpPort);
            _listener.Start();
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }
        catch { }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(ct);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);

                var reqLine = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(reqLine)) continue;

                int contentLength = 0;
                while (true)
                {
                    var line = await reader.ReadLineAsync(ct);
                    if (string.IsNullOrEmpty(line)) break;
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(line.AsSpan("Content-Length:".Length).Trim(), out var len))
                    {
                        contentLength = Math.Min(len, 8192);
                    }
                }

                string body = "";
                if (contentLength > 0)
                {
                    var buf = new char[contentLength];
                    int read = await reader.ReadBlockAsync(buf, 0, contentLength);
                    body = new string(buf, 0, read);
                }

                ParsePhoneRequest(reqLine, body);
                var resp = Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n{\"ok\":true}");
                await stream.WriteAsync(resp, ct);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private void ParsePhoneRequest(string reqLine, string body)
    {
        int? battery = null;
        bool charging = false;

        var parts = reqLine.Split(' ');
        if (parts.Length >= 2 && parts[1].Contains('?'))
        {
            foreach (var pair in parts[1].Split('?', 2)[1].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                if (kv.Length != 2) continue;
                if (kv[0].Equals("battery", StringComparison.OrdinalIgnoreCase) && int.TryParse(kv[1], out var b))
                    battery = b;
                if (kv[0].Equals("charging", StringComparison.OrdinalIgnoreCase) && bool.TryParse(kv[1], out var c))
                    charging = c;
            }
        }

        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("battery", out var bp) && bp.TryGetInt32(out var bv))
                    battery = bv;
                if (doc.RootElement.TryGetProperty("charging", out var cp) &&
                    (cp.ValueKind == JsonValueKind.True || cp.ValueKind == JsonValueKind.False))
                    charging = cp.GetBoolean();
            }
            catch { }
        }

        if (battery.HasValue)
        {
            _config.LastPhoneBattery = Math.Clamp(battery.Value, 0, 100);
            _config.LastPhoneCharging = charging;
            LinuxStorage.SaveConfig(_config);
            PhoneUpdated?.Invoke();
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
        _cts.Dispose();
    }
}
