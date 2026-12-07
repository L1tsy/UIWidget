using System.Text;
using System.Text.Json;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace OneUIWidget.Services;

/// <summary>
/// Official WinRT Bluetooth Classic RFCOMM (SPP) receiver for Windows 10 (19041+) and Windows 11.
/// </summary>
public sealed class BluetoothPhoneReceiver : IDisposable
{
    public static readonly Guid ServiceUuid = new("e8e10f95-1a70-4b27-9ccf-020102030405");

    private readonly Action<int, bool> _onBatteryReceived;
    private RfcommServiceProvider? _provider;
    private StreamSocketListener? _listener;

    public BluetoothPhoneReceiver(Action<int, bool> onBatteryReceived)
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

            // Advertise SDP service name attribute (0x0100) so Android discovers it reliably.
            var sdpWriter = new DataWriter();
            sdpWriter.WriteByte(0x25); // String type
            var nameBytes = Encoding.UTF8.GetBytes("OneUIWidget Battery Sync");
            sdpWriter.WriteByte((byte)nameBytes.Length);
            sdpWriter.WriteBytes(nameBytes);
            _provider.SdpRawAttributes.Add(0x0100, sdpWriter.DetachBuffer());

            _provider.StartAdvertising(_listener, true);
        }
        catch
        {
            // PC may not have Bluetooth hardware or Bluetooth is off; ignore gracefully.
        }
    }

    private async void OnConnectionReceived(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
    {
        try
        {
            using var socket = args.Socket;
            using var reader = new DataReader(socket.InputStream)
            {
                InputStreamOptions = InputStreamOptions.Partial
            };

            uint bytesRead = await reader.LoadAsync(512);
            if (bytesRead > 0)
            {
                var text = reader.ReadString(bytesRead).Trim();
                ParsePayload(text);
            }
        }
        catch
        {
            // Ignore transient read errors.
        }
    }

    private void ParsePayload(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        if (int.TryParse(text, out int plainBattery))
        {
            _onBatteryReceived(Math.Clamp(plainBattery, 0, 100), false);
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("battery", out var bProp) && bProp.TryGetInt32(out int bVal))
            {
                bool charging = doc.RootElement.TryGetProperty("charging", out var cProp) &&
                                cProp.ValueKind == JsonValueKind.True;
                _onBatteryReceived(Math.Clamp(bVal, 0, 100), charging);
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
