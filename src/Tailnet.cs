using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace APImagen;

// Keep only the local adapter and node identities needed for access checks.
internal sealed record Tailnet(IPAddress Address, string Device, int Index, string Node,
    IReadOnlyDictionary<IPAddress, string> Peers)
{
    internal record Adapter(string Name, int Index, IPAddress Address, bool Up);

    internal bool SameHost(Tailnet? next) => next != null && Address.Equals(next.Address) &&
        Node == next.Node && Device == next.Device && Index == next.Index;

    internal string? Identify(IPAddress peer) => peer.Equals(Address) ? Node : Peers.GetValueOrDefault(peer);

    internal static async Task<Tailnet?> DetectAsync(CancellationToken cancellation)
    {
        try
        {
            string executable;
            if (OperatingSystem.IsWindows())
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!Path.IsPathFullyQualified(root)) return null;
                executable = Path.Combine(root, "Tailscale", "tailscale.exe");
            }
            else if (OperatingSystem.IsLinux())
            {
                executable = Path.Combine("/", "usr", "bin", "tailscale");
                if (!File.Exists(executable))
                    executable = Path.Combine("/", "usr", "local", "bin", "tailscale");
            }
            else return null;
            if (!File.Exists(executable)) return null;

            // Never resolve the CLI via PATH, a shell or the current directory.
            var start = new ProcessStartInfo(executable, "status --json")
            {
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment.Clear();
            if (OperatingSystem.IsWindows())
                start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var process = Process.Start(start);
            if (process == null) return null;
            // Cancelling a pending read on a redirected pipe isn't sufficient on
            // every platform. Close the read-only probe even if the CLI hangs.
            using var terminate = timeout.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception) { }
            });
            try
            {
                var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
                using var status = await JsonDocument.ParseAsync(process.StandardOutput.BaseStream,
                    cancellationToken: timeout.Token).ConfigureAwait(false);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                await error.ConfigureAwait(false);
                timeout.Token.ThrowIfCancellationRequested();
                return process.ExitCode == 0 ? Verify(status.RootElement, Adapters()) : null;
            }
            finally
            {
                if (!process.HasExited) process.Kill();
            }
        }
        catch (Exception) when (!cancellation.IsCancellationRequested) { return null; }
    }

    internal static Tailnet? Verify(JsonElement status, IEnumerable<Adapter> adapters)
    {
        if (!status.TryGetProperty("BackendState", out var state) || state.GetString() != "Running" ||
            !status.TryGetProperty("Self", out var self) || Id(self) is not { } node ||
            Addresses(status).ToArray() is not [var ip] || !Addresses(self).Contains(ip))
            return null;
        var matches = adapters.Where(a => a.Up && a.Address.Equals(ip)).ToArray();
        if (matches.Length != 1 || matches[0].Index <= 0 ||
            !matches[0].Name.Equals(OperatingSystem.IsWindows() ? "Tailscale" : "tailscale0",
                StringComparison.OrdinalIgnoreCase)) return null;
        var peers = new Dictionary<IPAddress, string>();
        if (status.TryGetProperty("Peer", out var list) && list.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in list.EnumerateObject())
            {
                if (Id(entry.Value) is not { } id || id == node) continue;
                foreach (var address in Addresses(entry.Value))
                    if (address.Equals(ip) || !peers.TryAdd(address, id)) return null;
            }
        }
        return new(ip, matches[0].Name, matches[0].Index, node, peers);
    }

    private static string? Id(JsonElement entry) =>
        entry.TryGetProperty("ID", out var key) && key.GetString() is { Length: > 0 } id ? id : null;

    private static IEnumerable<IPAddress> Addresses(JsonElement entry)
    {
        if (!entry.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array) yield break;
        foreach (var ip in ips.EnumerateArray())
            if (IPAddress.TryParse(ip.GetString(), out var address) &&
                address.GetAddressBytes() is [100, >= 64 and <= 127, _, _]) yield return address;
    }

    private static IEnumerable<Adapter> Adapters()
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                !adapter.Supports(NetworkInterfaceComponent.IPv4)) continue;
            var properties = adapter.GetIPProperties();
            int index = properties.GetIPv4Properties().Index;
            if (OperatingSystem.IsWindows())
            {
                // Windows normally uses strong host mode. Refuse remote access if
                // packets can arrive for another adapter's IP on this interface.
                var row = new InterfaceRow { Family = (ushort)AddressFamily.InterNetwork, Index = index };
                if (GetIpInterfaceEntry(ref row) != 0 || row.WeakSend != 0 || row.WeakReceive != 0)
                    throw new InvalidOperationException();
            }
            foreach (var address in properties.UnicastAddresses)
                yield return new(adapter.Name, index, address.Address, true);
        }
    }

    // MIB_IPINTERFACE_ROW, native Windows x64 layout with space for the unused fields.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct InterfaceRow
    {
        [FieldOffset(0)] public ushort Family;
        [FieldOffset(16)] public int Index;
        [FieldOffset(42)] public byte WeakSend;
        [FieldOffset(43)] public byte WeakReceive;
    }

    [DllImport("iphlpapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetIpInterfaceEntry(ref InterfaceRow row);

    internal static Socket Bind(EndPoint endpoint, Tailnet? network)
    {
        if (endpoint is not IPEndPoint ip || !ip.Address.Equals(network?.Address ?? IPAddress.Loopback))
            throw new InvalidOperationException();
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // Linux accepts local addresses on other interfaces by default.
                // Constrain the socket itself before bind. Never retry unpinned.
                const int solSocket = 1, bindToDevice = 25;
                socket.SetRawSocketOption(solSocket, bindToDevice, Encoding.ASCII.GetBytes((network?.Device ?? "lo") + "\0"));
            }
            else if (OperatingSystem.IsWindows()) socket.ExclusiveAddressUse = true;
            else throw new PlatformNotSupportedException();
            socket.Bind(ip);
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }
}
