using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Reelkeeper.TestKit;

/// <summary>NF-N-001 (runtime half): watches the TCP and UDP endpoints owned by
/// a process and all its descendants while a scenario runs. Polls the OS
/// tables (GetExtendedTcpTable/GetExtendedUdpTable, IPv4 and IPv6) every few
/// milliseconds. An endpoint is "loopback" when its local AND remote
/// addresses are loopback; anything else (including a socket listening on
/// 0.0.0.0 or ::) counts as network exposure and fails the check; loopback
/// endpoints are listed. A very short-lived connection can fall between two
/// polls, which is why the static scan is the backstop (SDD 4.13).</summary>
public sealed class NetWatcher : IDisposable
{
    public sealed record Endpoint(string Proto, string Local, string Remote, string State, int Pid, string Exe)
    {
        public override string ToString() => $"{Proto} {Local} -> {Remote} {State} (pid {Pid} {Exe})";
    }

    readonly int _root;
    readonly Thread _thread;
    volatile bool _stop;
    readonly object _gate = new();
    readonly Dictionary<string, Endpoint> _seen = new();
    public int Polls { get; private set; }

    public NetWatcher(Process root, int intervalMs = 20)
    {
        _root = root.Id;
        _thread = new Thread(() =>
        {
            while (!_stop) { Poll(); Thread.Sleep(intervalMs); }
            Poll();
        }) { IsBackground = true, Name = "NetWatcher" };
        _thread.Start();
    }

    public void Stop() { _stop = true; _thread.Join(); }
    public void Dispose() { if (!_stop) Stop(); }

    public IReadOnlyList<Endpoint> Observed { get { lock (_gate) return _seen.Values.ToList(); } }
    public IReadOnlyList<Endpoint> NonLoopback => Observed.Where(e => !IsLoopbackPair(e)).ToList();
    public IReadOnlyList<Endpoint> Loopback => Observed.Where(IsLoopbackPair).ToList();

    static bool IsLoopbackPair(Endpoint e)
    {
        static bool Lo(string hostport)
        {
            var host = hostport[..hostport.LastIndexOf(':')].Trim('[', ']');
            return IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
        }
        // a UDP socket has no remote ("*"): loopback only if bound to loopback
        return Lo(e.Local) && (e.Remote == "*" || Lo(e.Remote) || e.Remote.StartsWith("0.0.0.0:0") && Lo(e.Local));
    }

    void Poll()
    {
        HashSet<int> tree;
        try { tree = Tree(_root); } catch { return; }
        Polls++;
        foreach (var e in Table(tree))
            lock (_gate) _seen.TryAdd($"{e.Proto}|{e.Local}|{e.Remote}|{e.Pid}", e);
    }

    // ---- process tree (toolhelp snapshot) ------------------------------------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr h, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr h, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    static readonly Dictionary<int, string> ExeNames = new();

    static HashSet<int> Tree(int root)
    {
        var snap = CreateToolhelp32Snapshot(2, 0);
        var parent = new Dictionary<int, int>();
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (var ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
            {
                parent[(int)e.th32ProcessID] = (int)e.th32ParentProcessID;
                lock (ExeNames) ExeNames[(int)e.th32ProcessID] = e.szExeFile;
            }
        }
        finally { CloseHandle(snap); }
        var tree = new HashSet<int> { root };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var (pid, ppid) in parent)
                if (!tree.Contains(pid) && tree.Contains(ppid)) { tree.Add(pid); grew = true; }
        }
        return tree;
    }

    // ---- TCP / UDP tables ------------------------------------------------------
    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int cls, uint reserved);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int cls, uint reserved);

    const int AF_INET = 2, AF_INET6 = 23, TCP_OWNER_PID_ALL = 5, UDP_OWNER_PID = 1;
    static readonly string[] TcpStates = { "", "CLOSED", "LISTEN", "SYN_SENT", "SYN_RCVD", "ESTABLISHED", "FIN_WAIT1", "FIN_WAIT2", "CLOSE_WAIT", "CLOSING", "LAST_ACK", "TIME_WAIT", "DELETE_TCB" };

    static byte[] Get(bool tcp, int af)
    {
        int size = 0;
        for (int i = 0; i < 8; i++)
        {
            var buf = Marshal.AllocHGlobal(Math.Max(size, 16));
            try
            {
                var r = tcp ? GetExtendedTcpTable(buf, ref size, false, af, TCP_OWNER_PID_ALL, 0)
                            : GetExtendedUdpTable(buf, ref size, false, af, UDP_OWNER_PID, 0);
                if (r == 0) { var o = new byte[size]; Marshal.Copy(buf, o, 0, size); return o; }
                if (r != 122) return Array.Empty<byte>();     // not ERROR_INSUFFICIENT_BUFFER
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return Array.Empty<byte>();
    }

    static int Port(uint netOrder) => (int)(((netOrder & 0xFF) << 8) | ((netOrder >> 8) & 0xFF));
    static string V4(uint a) => new IPAddress(a).ToString();
    static string V6(byte[] b, int off, uint scope) => new IPAddress(b.AsSpan(off, 16).ToArray(), scope).ToString();

    IEnumerable<Endpoint> Table(HashSet<int> pids)
    {
        string Exe(int pid) { lock (ExeNames) return ExeNames.GetValueOrDefault(pid, "?"); }
        var t4 = Get(true, AF_INET);
        if (t4.Length >= 4)
            for (int i = 0, n = BitConverter.ToInt32(t4, 0); i < n; i++)
            {
                int o = 4 + i * 24;
                var pid = (int)BitConverter.ToUInt32(t4, o + 20);
                if (!pids.Contains(pid)) continue;
                var st = (int)BitConverter.ToUInt32(t4, o);
                yield return new Endpoint("TCP", $"{V4(BitConverter.ToUInt32(t4, o + 4))}:{Port(BitConverter.ToUInt32(t4, o + 8))}",
                    $"{V4(BitConverter.ToUInt32(t4, o + 12))}:{Port(BitConverter.ToUInt32(t4, o + 16))}",
                    st < TcpStates.Length ? TcpStates[st] : st.ToString(), pid, Exe(pid));
            }
        var t6 = Get(true, AF_INET6);
        if (t6.Length >= 4)
            for (int i = 0, n = BitConverter.ToInt32(t6, 0); i < n; i++)
            {
                int o = 4 + i * 56;
                var pid = (int)BitConverter.ToUInt32(t6, o + 52);
                if (!pids.Contains(pid)) continue;
                var st = (int)BitConverter.ToUInt32(t6, o + 48);
                yield return new Endpoint("TCP", $"[{V6(t6, o, BitConverter.ToUInt32(t6, o + 16))}]:{Port(BitConverter.ToUInt32(t6, o + 20))}",
                    $"[{V6(t6, o + 24, BitConverter.ToUInt32(t6, o + 40))}]:{Port(BitConverter.ToUInt32(t6, o + 44))}",
                    st < TcpStates.Length ? TcpStates[st] : st.ToString(), pid, Exe(pid));
            }
        var u4 = Get(false, AF_INET);
        if (u4.Length >= 4)
            for (int i = 0, n = BitConverter.ToInt32(u4, 0); i < n; i++)
            {
                int o = 4 + i * 12;
                var pid = (int)BitConverter.ToUInt32(u4, o + 8);
                if (!pids.Contains(pid)) continue;
                yield return new Endpoint("UDP", $"{V4(BitConverter.ToUInt32(u4, o))}:{Port(BitConverter.ToUInt32(u4, o + 4))}", "*", "", pid, Exe(pid));
            }
        var u6 = Get(false, AF_INET6);
        if (u6.Length >= 4)
            for (int i = 0, n = BitConverter.ToInt32(u6, 0); i < n; i++)
            {
                int o = 4 + i * 28;
                var pid = (int)BitConverter.ToUInt32(u6, o + 24);
                if (!pids.Contains(pid)) continue;
                yield return new Endpoint("UDP", $"[{V6(u6, o, BitConverter.ToUInt32(u6, o + 16))}]:{Port(BitConverter.ToUInt32(u6, o + 20))}", "*", "", pid, Exe(pid));
            }
    }

    /// <summary>This machine's first non-loopback IPv4 address (for self-tests), or null.</summary>
    public static IPAddress? LanAddress() =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                        n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
}
