using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OneUIWidget.Models;

namespace OneUIWidget.Services;

public sealed class ScreenTimeTracker : IDisposable
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "LockApp", "SearchHost", "ShellHost",
        "ShellExperienceHost", "StartMenuExperienceHost",
        "OneUIWidget", "OneUI Widget", "UIWidget", "UI Widget"
    };

    private static readonly Dictionary<string, string> FriendlyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Chrome",
        ["msedge"] = "Edge",
        ["firefox"] = "Firefox",
        ["opera"] = "Opera",
        ["brave"] = "Brave",
        ["Telegram"] = "Telegram",
        ["Discord"] = "Discord",
        ["Code"] = "VS Code",
        ["devenv"] = "Visual Studio",
        ["explorer"] = "Проводник",
        ["WindowsTerminal"] = "Terminal",
        ["cmd"] = "Командная строка",
        ["powershell"] = "PowerShell",
        ["pwsh"] = "PowerShell",
        ["steam"] = "Steam",
        ["steamwebhelper"] = "Steam",
        ["Unity"] = "Unity",
        ["Spotify"] = "Spotify",
        ["Antigravity"] = "Antigravity",
        ["Taskmgr"] = "Диспетчер задач",
        ["notepad"] = "Блокнот"
    };

    private readonly object _lock = new();
    private readonly Dictionary<string, string> _descriptionCache = new(StringComparer.OrdinalIgnoreCase);
    private DailyScreenTime _data;
    private DateTime _lastTickUtc;
    private IntPtr _lastHwnd;
    private string? _lastAppName;
    private int _saveCounter;
    private readonly System.Threading.Timer _tickTimer;

    public ScreenTimeTracker()
    {
        _data = StateStorage.LoadTodayScreenTime();
        bool removed = false;
        foreach (var key in _data.AppSeconds.Keys.Where(k => IgnoredProcesses.Contains(k)).ToList())
        {
            _data.AppSeconds.Remove(key);
            removed = true;
        }
        if (removed)
        {
            StateStorage.SaveScreenTime(_data);
        }

        _lastTickUtc = DateTime.UtcNow;

        // 1-second accurate tick (GetForegroundWindow takes microseconds and keeps CPU ~0%).
        _tickTimer = new System.Threading.Timer(_ => OnTick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void OnTick()
    {
        var nowUtc = DateTime.UtcNow;
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var activeApp = ResolveActiveAppName(GetForegroundWindow());

        lock (_lock)
        {
            if (_data.Date != today)
            {
                StateStorage.SaveScreenTime(_data);
                _data = new DailyScreenTime { Date = today };
            }

            var elapsed = (long)Math.Round((nowUtc - _lastTickUtc).TotalSeconds);
            _lastTickUtc = nowUtc;

            // Cap single-tick delta to 5s so PC sleep/hibernate never inflates screen time.
            if (elapsed <= 0 || elapsed > 5)
                return;

            // Pause only after 5 minutes of complete inactivity.
            if (Win32DesktopHelper.GetIdleTime() > TimeSpan.FromMinutes(5))
                return;

            if (!string.IsNullOrWhiteSpace(activeApp))
            {
                _data.AppSeconds.TryGetValue(activeApp, out var prev);
                _data.AppSeconds[activeApp] = prev + elapsed;
            }

            _saveCounter++;
            if (_saveCounter >= 15)
            {
                _saveCounter = 0;
                StateStorage.SaveScreenTime(_data);
            }
        }
    }

    public (long TotalSeconds, List<(string Name, long Seconds)> TopApps) GetSnapshot(int maxApps = 4)
    {
        lock (_lock)
        {
            var top = _data.AppSeconds
                .OrderByDescending(kv => kv.Value)
                .Take(maxApps)
                .Select(kv => (kv.Key, kv.Value))
                .ToList();
            return (_data.TotalSeconds, top);
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            StateStorage.SaveScreenTime(_data);
        }
    }

    private string? ResolveActiveAppName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        if (hwnd == _lastHwnd) return _lastAppName;

        string? resolved = null;
        try
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;

            using var proc = Process.GetProcessById((int)pid);
            var name = proc.ProcessName;

            // Unwrap UWP / Windows Store apps hosted inside ApplicationFrameHost.
            if (name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                var realPid = FindChildProcessId(hwnd, pid);
                if (realPid != 0)
                {
                    using var childProc = Process.GetProcessById((int)realPid);
                    name = childProc.ProcessName;
                    resolved = IgnoredProcesses.Contains(name) ? null : GetPrettyProcessName(childProc, name);
                }
                else
                {
                    var title = GetWindowTitleText(hwnd);
                    resolved = string.IsNullOrWhiteSpace(title) ? null : title;
                }
            }
            else if (!string.IsNullOrWhiteSpace(name) && !IgnoredProcesses.Contains(name))
            {
                resolved = GetPrettyProcessName(proc, name);
            }
        }
        catch
        {
            resolved = null;
        }

        _lastHwnd = hwnd;
        _lastAppName = resolved;
        return resolved;
    }

    private string GetPrettyProcessName(Process proc, string rawName)
    {
        if (FriendlyNames.TryGetValue(rawName, out var friendly))
            return friendly;

        if (_descriptionCache.TryGetValue(rawName, out var cached))
            return cached;

        string resolved = rawName;
        try
        {
            var desc = proc.MainModule?.FileVersionInfo.FileDescription?.Trim();
            if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 28)
            {
                resolved = desc;
            }
        }
        catch
        {
            // Access denied for elevated processes; fall back to process name.
        }

        _descriptionCache[rawName] = resolved;
        return resolved;
    }

    private static uint FindChildProcessId(IntPtr parentHwnd, uint parentPid)
    {
        uint foundPid = 0;
        EnumChildWindows(parentHwnd, (child, _) =>
        {
            GetWindowThreadProcessId(child, out uint childPid);
            if (childPid != 0 && childPid != parentPid)
            {
                foundPid = childPid;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return foundPid;
    }

    private static string GetWindowTitleText(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        int len = GetWindowText(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString().Trim() : string.Empty;
    }

    public void Dispose()
    {
        _tickTimer.Dispose();
        Save();
    }
}
