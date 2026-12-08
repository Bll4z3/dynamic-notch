using System.Runtime.InteropServices;

namespace DynamicNotch.NotchLink;

/// <summary>
/// Advertises <c>_notchlink._tcp</c> over mDNS / DNS-SD with Windows' own responder (DnsServiceRegister in dnsapi.dll,
/// Windows 10+). Windows answers the queries itself, so the app needs no UDP 5353 socket, no extra library and no
/// extra firewall rule (the built-in "mDNS (UDP-In)" rules already cover it). TXT records: pcId, pcName, v.
/// </summary>
public sealed class MdnsAdvertiser : IDisposable
{
    private const uint DnsQueryRequestVersion1 = 1;
    private const uint DnsRequestPending = 9506;

    private IntPtr _instance, _request;
    private TaskCompletionSource<uint>? _pending;
    // Kept in a field so the GC never collects the delegate Windows calls back.
    private readonly RegisterComplete _callback;

    public bool IsAdvertising { get; private set; }

    public MdnsAdvertiser() => _callback = OnComplete;

    /// <summary>Registers the service. Never throws: a failure is logged and the phone can still use the IP.</summary>
    public async Task StartAsync(string pcName, string pcId, int port, int version)
    {
        if (IsAdvertising) return;
        try
        {
            string label = Sanitize(pcName);
            string serviceName = $"{label}.{Protocol.ProtocolInfo.ServiceType}.local";
            string hostName = $"{Environment.MachineName}.local";
            string[] keys = { "pcId", "pcName", "v" };
            string[] values = { pcId, pcName, version.ToString() };

            _instance = DnsServiceConstructInstance(serviceName, hostName, IntPtr.Zero, IntPtr.Zero,
                (ushort)port, 0, 0, (uint)keys.Length, keys, values);
            if (_instance == IntPtr.Zero) { NotchLinkLog.Warn("mDNS: couldn't build the service record"); return; }

            _request = Marshal.AllocHGlobal(Marshal.SizeOf<RegisterRequest>());
            Marshal.StructureToPtr(new RegisterRequest
            {
                Version = DnsQueryRequestVersion1,
                InterfaceIndex = 0, // every interface
                ServiceInstance = _instance,
                Callback = Marshal.GetFunctionPointerForDelegate(_callback),
            }, _request, false);

            _pending = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
            uint result = DnsServiceRegister(_request, IntPtr.Zero);
            if (result != DnsRequestPending) { NotchLinkLog.Warn($"mDNS: register failed ({result})"); Free(); return; }

            var done = await Task.WhenAny(_pending.Task, Task.Delay(5000));
            uint status = done == _pending.Task ? _pending.Task.Result : 0;
            if (done != _pending.Task) NotchLinkLog.Warn("mDNS: no answer from Windows yet, assuming registered");
            if (status != 0) { NotchLinkLog.Warn($"mDNS: register failed ({status})"); Free(); return; }
            IsAdvertising = true;
            NotchLinkLog.Info($"mDNS: advertising \"{serviceName}\" on port {port} (host {hostName})");
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            NotchLinkLog.Warn("mDNS: this version of Windows can't advertise services; phones need the PC's IP");
            Free();
        }
        catch (Exception ex)
        {
            NotchLinkLog.Error("mDNS: start failed", ex);
            Free();
        }
    }

    public async Task StopAsync()
    {
        if (!IsAdvertising) { Free(); return; }
        IsAdvertising = false;
        try
        {
            _pending = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
            uint result = DnsServiceDeRegister(_request, IntPtr.Zero);
            if (result == DnsRequestPending) await Task.WhenAny(_pending.Task, Task.Delay(2000));
            NotchLinkLog.Info("mDNS: stopped advertising");
        }
        catch (Exception ex) { NotchLinkLog.Error("mDNS: stop failed", ex); }
        Free();
    }

    private void OnComplete(uint status, IntPtr context, IntPtr instance) => _pending?.TrySetResult(status);

    private void Free()
    {
        if (_instance != IntPtr.Zero) { try { DnsServiceFreeInstance(_instance); } catch { } _instance = IntPtr.Zero; }
        if (_request != IntPtr.Zero) { Marshal.FreeHGlobal(_request); _request = IntPtr.Zero; }
    }

    /// <summary>A DNS label: at most 63 bytes, no dots (they'd split the name).</summary>
    private static string Sanitize(string name)
    {
        var s = name.Replace('.', '-').Trim();
        if (s.Length == 0) s = "Dynamic Notch";
        return s.Length > 60 ? s[..60] : s;
    }

    public void Dispose() => StopAsync().GetAwaiter().GetResult();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void RegisterComplete(uint status, IntPtr queryContext, IntPtr instance);

    [StructLayout(LayoutKind.Sequential)]
    private struct RegisterRequest
    {
        public uint Version;
        public uint InterfaceIndex;
        public IntPtr ServiceInstance;
        public IntPtr Callback;
        public IntPtr QueryContext;
        public IntPtr Credentials;
        public int UnicastEnabled;
    }

    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr DnsServiceConstructInstance(string serviceName, string hostName, IntPtr ip4, IntPtr ip6,
        ushort port, ushort priority, ushort weight, uint propertiesCount, string[] keys, string[] values);

    [DllImport("dnsapi.dll", ExactSpelling = true)] private static extern void DnsServiceFreeInstance(IntPtr instance);
    [DllImport("dnsapi.dll", ExactSpelling = true)] private static extern uint DnsServiceRegister(IntPtr request, IntPtr cancel);
    [DllImport("dnsapi.dll", ExactSpelling = true)] private static extern uint DnsServiceDeRegister(IntPtr request, IntPtr cancel);
}
