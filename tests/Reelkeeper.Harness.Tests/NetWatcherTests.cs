using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Reelkeeper.TestKit;
using Xunit;

namespace Reelkeeper.Harness.Tests;

/// <summary>Proves the NF-N-001 watcher is not vacuous: it SEES a real
/// connection to a non-loopback address made by a child process, classifies a
/// loopback-only one correctly, and reports nothing for an idle process.</summary>
public class NetWatcherTests
{
    static Process Ps(string command) => Process.Start(new ProcessStartInfo("powershell",
        new[] { "-NoProfile", "-NonInteractive", "-Command", command })
    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;

    static NetWatcher.Endpoint[] Watch(string command, TimeSpan runFor, out NetWatcher w)
    {
        // `command` is the action to observe. The child signals (a file) once the action is DONE, then idles, so a slow
        // PowerShell start-up on a loaded machine cannot end the observation before the action ever happened; the
        // observation window of `runFor` starts at that signal.
        var ready = Path.Combine(Path.GetTempPath(), "dr-netwatch-" + Guid.NewGuid().ToString("N"));
        var p = Ps(command + $"; Set-Content -Path '{ready}' -Value 1; Start-Sleep 60");
        w = new NetWatcher(p);
        var sw = Stopwatch.StartNew();
        while (!File.Exists(ready) && !p.HasExited && sw.Elapsed < TimeSpan.FromSeconds(90)) Thread.Sleep(50);
        var ran = File.Exists(ready);
        try { File.Delete(ready); } catch { }
        if (!ran)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            w.Stop();
            Assert.Fail($"the child never reported that its action ran (exited: {p.HasExited}, after {sw.Elapsed.TotalSeconds:0} s)");
        }
        Thread.Sleep(runFor);
        try { p.Kill(entireProcessTree: true); } catch { }
        p.WaitForExit();
        w.Stop();
        return w.Observed.ToArray();
    }

    [Fact]
    public void SeesAConnectionToANonLoopbackAddress()
    {
        var lan = NetWatcher.LanAddress();
        Assert.True(lan != null, "this machine has no non-loopback IPv4 address: the watcher self-test cannot run");
        var l = new TcpListener(lan!, 0);
        l.Start();
        try
        {
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            Watch($"$c = New-Object Net.Sockets.TcpClient('{lan}', {port})", TimeSpan.FromSeconds(2), out var w);
            var hit = w.NonLoopback.FirstOrDefault(e => e.Remote == $"{lan}:{port}");
            Assert.True(hit != null, $"the connection to {lan}:{port} was not seen; observed: {string.Join("; ", w.Observed)}");
            Assert.Contains("powershell", hit!.Exe, StringComparison.OrdinalIgnoreCase);
        }
        finally { l.Stop(); }
    }

    [Fact]
    public void ClassifiesALoopbackOnlyConnectionAsLoopback()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try
        {
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            Watch($"$c = New-Object Net.Sockets.TcpClient('127.0.0.1', {port})", TimeSpan.FromSeconds(2), out var w);
            Assert.Contains(w.Loopback, e => e.Remote == $"127.0.0.1:{port}");
            Assert.Empty(w.NonLoopback);
        }
        finally { l.Stop(); }
    }

    [Fact]
    public void AListenerOnAllInterfacesCountsAsNetworkExposure()
    {
        var port = new Random().Next(40000, 60000);
        Watch($"$l = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Any, {port}); $l.Start()", TimeSpan.FromSeconds(2), out var w);
        Assert.Contains(w.NonLoopback, e => e.State == "LISTEN" && e.Local.EndsWith($":{port}"));
    }

    [Fact]
    public void AnIdleProcessHasNoNonLoopbackEndpoints()
    {
        Watch("$null", TimeSpan.FromSeconds(2), out var w);
        Assert.Empty(w.NonLoopback);
        Assert.True(w.Polls > 10, $"only {w.Polls} polls: the watcher is not polling");
    }
}
