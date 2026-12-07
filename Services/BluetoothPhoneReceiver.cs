using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace OneUIWidget.Services;

/// <summary>
/// Lightweight Win32 Winsock Bluetooth Classic RFCOMM (SPP) receiver.
/// Works on Windows 10 and Windows 11 without extra dependencies.
/// </summary>
public sealed class BluetoothPhoneReceiver : IDisposable
{
    public static readonly Guid ServiceUuid = new("e8e10f95-1a70-4b27-9ccf-020102030405");

    private const int AF_BTH = 32;
    private const int SOCK_STREAM = 1;
    private const int BTHPROTO_RFCOMM = 3;
    private const uint BT_PORT_ANY = 0xFFFFFFFF;
    private const int NS_BTH = 16;
    private const int RNRSERVICE_REGISTER = 0;
    private const int RNRSERVICE_DELETE = 2;
    private static readonly IntPtr INVALID_SOCKET = new(-1);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SOCKADDR_BTH
    {
        public ushort addressFamily;
        public ulong btAddr;
        public Guid serviceClassId;
        public uint port;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SOCKET_ADDRESS
    {
        public IntPtr lpSockaddr;
        public int iSockaddrLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CSADDR_INFO
    {
        public SOCKET_ADDRESS LocalAddr;
        public SOCKET_ADDRESS RemoteAddr;
        public int iSocketType;
        public int iProtocol;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WSAQUERYSET
    {
        public uint dwSize;
        public string? lpszServiceInstanceName;
        public IntPtr lpServiceClassId;
        public IntPtr lpVersion;
        public string? lpszComment;
        public uint dwNameSpace;
        public IntPtr lpNSProviderId;
        public string? lpszContext;
        public uint dwNumberOfProtocols;
        public IntPtr lpafpProtocols;
        public string? lpszQueryString;
        public uint dwNumberOfCsAddrs;
        public IntPtr lpcsaBuffer;
        public uint dwOutputFlags;
        public IntPtr lpBlob;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WSAData
    {
        public ushort wVersion;
        public ushort wHighVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)]
        public string szDescription;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)]
        public string szSystemStatus;
        public ushort iMaxSockets;
        public ushort iMaxUdpDg;
        public IntPtr lpVendorInfo;
    }

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int WSAStartup(ushort wVersionRequested, out WSAData lpWSAData);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern IntPtr socket(int af, int type, int protocol);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int bind(IntPtr s, ref SOCKADDR_BTH addr, int addrlen);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int getsockname(IntPtr s, ref SOCKADDR_BTH addr, ref int addrlen);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int listen(IntPtr s, int backlog);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern IntPtr accept(IntPtr s, IntPtr addr, IntPtr addrlen);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int recv(IntPtr s, byte[] buf, int len, int flags);

    [DllImport("ws2_32.dll", SetLastError = true)]
    private static extern int closesocket(IntPtr s);

    [DllImport("ws2_32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int WSASetService(ref WSAQUERYSET lpqsRegInfo, int essoperation, uint dwControlFlags);

    private readonly Action<int, bool> _onBatteryReceived;
    private readonly CancellationTokenSource _cts = new();
    private IntPtr _listenSocket = INVALID_SOCKET;

    public BluetoothPhoneReceiver(Action<int, bool> onBatteryReceived)
    {
        _onBatteryReceived = onBatteryReceived;
        Task.Run(RunServerLoop);
    }

    private void RunServerLoop()
    {
        try
        {
            if (WSAStartup(0x0202, out _) != 0)
                return;

            _listenSocket = socket(AF_BTH, SOCK_STREAM, BTHPROTO_RFCOMM);
            if (_listenSocket == INVALID_SOCKET)
                return;

            var localAddr = new SOCKADDR_BTH
            {
                addressFamily = AF_BTH,
                btAddr = 0,
                serviceClassId = ServiceUuid,
                port = BT_PORT_ANY
            };

            int addrSize = Marshal.SizeOf<SOCKADDR_BTH>();
            if (bind(_listenSocket, ref localAddr, addrSize) != 0)
                return;

            if (getsockname(_listenSocket, ref localAddr, ref addrSize) != 0)
                return;

            RegisterSdpService(localAddr, addrSize, RNRSERVICE_REGISTER);

            if (listen(_listenSocket, 4) != 0)
                return;

            var buffer = new byte[512];
            while (!_cts.IsCancellationRequested)
            {
                var client = accept(_listenSocket, IntPtr.Zero, IntPtr.Zero);
                if (client == INVALID_SOCKET)
                    break;

                try
                {
                    int bytesRead = recv(client, buffer, buffer.Length, 0);
                    if (bytesRead > 0)
                    {
                        var text = Encoding.UTF8.GetString(buffer, 0, bytesRead).Trim();
                        ParsePayload(text);
                    }
                }
                catch { }
                finally
                {
                    closesocket(client);
                }
            }
        }
        catch
        {
            // PC may not have a Bluetooth radio; silently ignore.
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

    private static void RegisterSdpService(SOCKADDR_BTH addr, int addrSize, int operation)
    {
        IntPtr addrPtr = Marshal.AllocHGlobal(addrSize);
        IntPtr uuidPtr = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
        IntPtr csaPtr = Marshal.AllocHGlobal(Marshal.SizeOf<CSADDR_INFO>());
        try
        {
            Marshal.StructureToPtr(addr, addrPtr, false);
            Marshal.StructureToPtr(ServiceUuid, uuidPtr, false);

            var csa = new CSADDR_INFO
            {
                LocalAddr = new SOCKET_ADDRESS { lpSockaddr = addrPtr, iSockaddrLength = addrSize },
                RemoteAddr = new SOCKET_ADDRESS { lpSockaddr = addrPtr, iSockaddrLength = addrSize },
                iSocketType = SOCK_STREAM,
                iProtocol = BTHPROTO_RFCOMM
            };
            Marshal.StructureToPtr(csa, csaPtr, false);

            var qs = new WSAQUERYSET
            {
                dwSize = (uint)Marshal.SizeOf<WSAQUERYSET>(),
                lpszServiceInstanceName = "OneUIWidget Battery Sync",
                lpServiceClassId = uuidPtr,
                lpszComment = "Sync phone battery to OneUIWidget",
                dwNameSpace = NS_BTH,
                dwNumberOfCsAddrs = 1,
                lpcsaBuffer = csaPtr
            };

            WSASetService(ref qs, operation, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(addrPtr);
            Marshal.FreeHGlobal(uuidPtr);
            Marshal.FreeHGlobal(csaPtr);
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_listenSocket != INVALID_SOCKET)
        {
            closesocket(_listenSocket);
            _listenSocket = INVALID_SOCKET;
        }
        _cts.Dispose();
    }
}
