using System.Text;
using System.Text.Json;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace OneUIWidget.Services;

/// <summary>
/// Official WinRT Bluetooth Classic RFCOMM (SPP) receiver & pull client for Windows 10 (19041+) and Windows 11.
/// </summary>
public sealed class BluetoothPhoneReceiver : IDisposable
{
    public static readonly Guid ServiceUuid = new("e8e10f95-1a70-4b27-9ccf-020102030405");
    public static readonly Guid PullServiceUuid = new("e8e10f95-1a70-4b27-9ccf-020102030406");

    private readonly Action<int, bool, string?> _onBatteryReceived;
    private RfcommServiceProvider? _provider;
    private StreamSocketListener? _listener;

    public string Status { get; private set; } = "Инициализация BT...";

    public BluetoothPhoneReceiver(Action<int, bool, string?> onBatteryReceived)
    {
        _onBatteryReceived = onBatteryReceived;
        _ = Task.Run(StartAsync);
    }

    private async Task StartAsync()
    {
        try
        {
            var serviceId = RfcommServiceId.FromUuid(ServiceUuid);
            _provider = await RfcommServiceProvider.CreateAsync(serviceId);

            _listener = new StreamSocketListener();
            _listener.ConnectionReceived += OnConnectionReceived;

            await _listener.BindServiceNameAsync(
                _provider.ServiceId.AsString(),
                SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication);

            _provider.StartAdvertising(_listener);
            Status = "BT-приёмник активен";
        }
        catch (Exception ex)
        {
            Status = $"BT ошибка: {ex.Message}";
        }
    }

    private async void OnConnectionReceived(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
    {
        try
        {
            using var socket = args.Socket;
            string? remoteHost = socket.Information?.RemoteAddress?.CanonicalName;

            using var reader = new DataReader(socket.InputStream)
            {
                InputStreamOptions = InputStreamOptions.Partial
            };

            uint bytesRead = await reader.LoadAsync(512);
            if (bytesRead > 0)
            {
                var text = reader.ReadString(bytesRead).Trim();
                ParsePayload(text, remoteHost);

                using var writer = new DataWriter(socket.OutputStream);
                writer.WriteString("OK\n");
                await writer.StoreAsync();
            }
        }
        catch
        {
            // Ignore transient read errors.
        }
    }

    /// <summary>
    /// Actively requests the current battery level from the phone over Bluetooth RFCOMM
    /// when the user clicks the Refresh button on the laptop.
    /// </summary>
    public async Task<bool> RequestBatteryFromPhoneAsync(string? phoneBluetoothHost)
    {
        if (string.IsNullOrWhiteSpace(phoneBluetoothHost))
            return false;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var btDevice = await BluetoothDevice.FromHostNameAsync(new HostName(phoneBluetoothHost));
            if (btDevice is null) return false;

            var rfcommResult = await btDevice.GetRfcommServicesForIdAsync(
                RfcommServiceId.FromUuid(PullServiceUuid),
                BluetoothCacheMode.Uncached);

            var service = rfcommResult.Services.FirstOrDefault();
            if (service is null) return false;

            using var socket = new StreamSocket();
            await socket.ConnectAsync(service.ConnectionHostName, service.ConnectionServiceName)
                .AsTask(cts.Token);

            using var reader = new DataReader(socket.InputStream)
            {
                InputStreamOptions = InputStreamOptions.Partial
            };
            uint bytesRead = await reader.LoadAsync(512).AsTask(cts.Token);
            if (bytesRead > 0)
            {
                var text = reader.ReadString(bytesRead).Trim();
                ParsePayload(text, phoneBluetoothHost);
                return true;
            }
        }
        catch
        {
            // Phone may be out of range or Auto-Sync service is off.
        }

        return false;
    }

    private void ParsePayload(string text, string? remoteHost)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        if (int.TryParse(text, out int plainBattery))
        {
            _onBatteryReceived(Math.Clamp(plainBattery, 0, 100), false, remoteHost);
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("battery", out var bProp) && bProp.TryGetInt32(out int bVal))
            {
                bool charging = doc.RootElement.TryGetProperty("charging", out var cProp) &&
                                cProp.ValueKind == JsonValueKind.True;
                _onBatteryReceived(Math.Clamp(bVal, 0, 100), charging, remoteHost);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        try { _provider?.StopAdvertising(); } catch { }
        try { _listener?.Dispose(); } catch { }
        _provider = null;
        _listener = null;
    }
}
