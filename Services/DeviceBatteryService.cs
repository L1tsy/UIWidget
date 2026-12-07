using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using OneUIWidget.Models;

namespace OneUIWidget.Services;

public sealed class DeviceBatteryService : IDisposable
{
    private const int DIGCF_PRESENT = 0x00000002;
    private const int DIGCF_ALLCLASSES = 0x00000004;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(
        ref Guid ClassGuid, string? Enumerator, IntPtr hwndParent, uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(
        IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceProperty(
        IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData,
        ref DEVPROPKEY PropertyKey, out uint PropertyType,
        byte[]? PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize, uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    // GUID_DEVCLASS_SYSTEM / Bluetooth class {e0cbf06c-cd8b-4647-bb8a-263b43f0f974}
    private static readonly Guid BluetoothClassGuid = new("e0cbf06c-cd8b-4647-bb8a-263b43f0f974");
    private static DEVPROPKEY BatteryPropKey = new()
    {
        fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBf425bba5"),
        pid = 2
    };
    private static DEVPROPKEY FriendlyNamePropKey = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14
    };

    private readonly WidgetConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private readonly BluetoothPhoneReceiver _btReceiver;

    public string BluetoothStatus => _btReceiver.Status;

    public event Action? PhoneBatteryUpdated;

    public DeviceBatteryService(WidgetConfig config)
    {
        _config = config;
        StartPhoneReceiver();
        _btReceiver = new BluetoothPhoneReceiver(UpdatePhoneBattery);
    }

    public Task<bool> RequestPhoneBatteryAsync()
    {
        return _btReceiver.RequestBatteryFromPhoneAsync(_config.LastPhoneBluetoothHost);
    }

    public BatteryStatusSnapshot ReadSnapshot()
    {
        var snap = new BatteryStatusSnapshot();

        // 1. System battery (laptop / UPS)
        var ps = SystemInformation.PowerStatus;
        if (ps.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery && ps.BatteryLifePercent <= 1.0f)
        {
            snap.HasSystemBattery = true;
            snap.SystemPercent = Math.Clamp((int)Math.Round(ps.BatteryLifePercent * 100), 0, 100);
            snap.SystemCharging = ps.PowerLineStatus == PowerLineStatus.Online;
        }

        // 2. Bluetooth headphones / peripherals battery via SetupAPI
        var bt = ReadFirstBluetoothBattery();
        if (bt.HasValue)
        {
            snap.HasHeadphonesBattery = true;
            snap.HeadphonesPercent = bt.Value.Percent;
            snap.HeadphonesName = bt.Value.Name;
        }

        // 3. Phone battery (received via Wi-Fi / MacroDroid / Samsung Routines)
        if (_config.LastPhoneBattery.HasValue)
        {
            snap.HasPhoneBattery = true;
            snap.PhonePercent = Math.Clamp(_config.LastPhoneBattery.Value, 0, 100);
            snap.PhoneCharging = _config.LastPhoneCharging;
        }

        return snap;
    }

    private static (int Percent, string Name)? ReadFirstBluetoothBattery()
    {
        IntPtr devInfo = IntPtr.Zero;
        try
        {
            var emptyGuid = Guid.Empty;
            devInfo = SetupDiGetClassDevs(ref emptyGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (devInfo == INVALID_HANDLE_VALUE || devInfo == IntPtr.Zero)
                return null;

            var devData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            var buf = new byte[512];

            for (uint i = 0; SetupDiEnumDeviceInfo(devInfo, i, ref devData); i++)
            {
                if (SetupDiGetDeviceProperty(devInfo, ref devData, ref BatteryPropKey,
                        out _, buf, (uint)buf.Length, out uint reqSize, 0) && reqSize >= 1)
                {
                    int pct = buf[0];
                    if (pct is >= 0 and <= 100)
                    {
                        string name = "Наушники";
                        if (SetupDiGetDeviceProperty(devInfo, ref devData, ref FriendlyNamePropKey,
                                out _, buf, (uint)buf.Length, out uint nameBytes, 0) && nameBytes >= 2)
                        {
                            name = Encoding.Unicode.GetString(buf, 0, (int)nameBytes).TrimEnd('\0');
                        }
                        return (pct, name);
                    }
                }
            }
        }
        catch
        {
            // Ignore PnP query errors.
        }
        finally
        {
            if (devInfo != IntPtr.Zero && devInfo != INVALID_HANDLE_VALUE)
                SetupDiDestroyDeviceInfoList(devInfo);
        }

        return null;
    }

    private void StartPhoneReceiver()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, _config.PhoneHttpPort);
            _listener.Start();
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }
        catch
        {
            // Port might be busy; widget still runs normally.
        }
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

                var requestLine = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(requestLine)) continue;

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

                string body = string.Empty;
                if (contentLength > 0)
                {
                    var charBuf = new char[contentLength];
                    int read = await reader.ReadBlockAsync(charBuf, 0, contentLength);
                    body = new string(charBuf, 0, read);
                }

                HandlePhoneHttpRequest(requestLine, body);

                var resp = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n{\"ok\":true}";
                var bytes = Encoding.UTF8.GetBytes(resp);
                await stream.WriteAsync(bytes, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep listening.
            }
        }
    }

    private void HandlePhoneHttpRequest(string requestLine, string body)
    {
        int? battery = null;
        bool charging = false;

        // Support query string: GET /phone?battery=84&charging=true
        var parts = requestLine.Split(' ');
        if (parts.Length >= 2 && parts[1].Contains('?'))
        {
            var query = parts[1].Split('?', 2)[1];
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                if (kv.Length != 2) continue;
                if (kv[0].Equals("battery", StringComparison.OrdinalIgnoreCase) && int.TryParse(kv[1], out var b))
                    battery = b;
                if (kv[0].Equals("charging", StringComparison.OrdinalIgnoreCase) && bool.TryParse(kv[1], out var c))
                    charging = c;
            }
        }

        // Support JSON body: {"battery": 84, "charging": true}
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("battery", out var bProp) && bProp.TryGetInt32(out var bVal))
                    battery = bVal;
                if (doc.RootElement.TryGetProperty("charging", out var cProp) &&
                    (cProp.ValueKind == JsonValueKind.True || cProp.ValueKind == JsonValueKind.False))
                    charging = cProp.GetBoolean();
            }
            catch
            {
                // Ignore malformed JSON.
            }
        }

        if (battery.HasValue)
        {
            UpdatePhoneBattery(battery.Value, charging, null);
        }
    }

    private void UpdatePhoneBattery(int battery, bool charging, string? bluetoothHost)
    {
        _config.LastPhoneBattery = Math.Clamp(battery, 0, 100);
        _config.LastPhoneCharging = charging;
        _config.LastPhoneUpdatedUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(bluetoothHost))
        {
            _config.LastPhoneBluetoothHost = bluetoothHost;
        }
        StateStorage.SaveConfig(_config);
        PhoneBatteryUpdated?.Invoke();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
        _btReceiver.Dispose();
        _cts.Dispose();
    }
}
