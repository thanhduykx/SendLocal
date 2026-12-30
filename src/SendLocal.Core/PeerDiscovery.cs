using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace SendLocal.Core;

public sealed record Peer(string Id, string Name, IPEndPoint EndPoint);

/// <summary>Finds other SendLocal instances by broadcasting a small UDP announcement on every subnet.</summary>
public sealed class PeerDiscovery : IAsyncDisposable
{
    private const int UdpPort = 47820;
    private const string AppTag = "SendLocal/1";
    private static readonly TimeSpan AnnounceInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PeerLifetime = TimeSpan.FromSeconds(12);

    /// <summary>TcpPort 0 means the sender is shutting down.</summary>
    private sealed record Announcement(string App, string Id, string Name, int TcpPort);
    private sealed record Seen(Peer Peer, DateTime At);

    private readonly string _id;
    private readonly int _tcpPort;
    private readonly ConcurrentDictionary<string, Seen> _peers = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Socket _socket;
    private readonly Task _loops;
    private volatile string _name;

    public PeerDiscovery(string deviceId, string deviceName, int tcpPort)
    {
        _id = deviceId;
        _name = deviceName;
        _tcpPort = tcpPort;
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
        try
        {
            _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _socket.Bind(new IPEndPoint(IPAddress.Any, UdpPort));
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
        _loops = Task.WhenAll(Task.Run(AnnounceLoopAsync), Task.Run(ReceiveLoopAsync));
    }

    /// <summary>Raised on a background thread whenever <see cref="Peers"/> may have changed.</summary>
    public event Action? PeersChanged;

    public IReadOnlyList<Peer> Peers => [.. _peers.Values.Select(s => s.Peer).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];

    public string DeviceName { set => _name = value; }

    private async Task AnnounceLoopAsync()
    {
        using var timer = new PeriodicTimer(AnnounceInterval);
        try
        {
            do
            {
                Broadcast(_tcpPort);
                RemoveExpired();
            }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }
    }

    private void Broadcast(int tcpPort)
    {
        // Re-read the interfaces every time so switching Wi-Fi just works.
        foreach (var address in LocalNetwork.GetBroadcastAddresses()) Announce(address, tcpPort);
    }

    private void Announce(IPAddress address, int tcpPort)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Announcement(AppTag, _id, _name, tcpPort));
        try { _socket.SendTo(payload, new IPEndPoint(address, UdpPort)); }
        catch (SocketException) { /* that interface is down; the next round retries */ }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[2048];
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var result = await _socket.ReceiveFromAsync(
                    buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _stop.Token).ConfigureAwait(false);
                Handle(buffer.AsSpan(0, result.ReceivedBytes), ((IPEndPoint)result.RemoteEndPoint).Address);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is SocketException or JsonException)
            {
                // Oversized or foreign packets, or an ICMP reset from an earlier send.
            }
        }
    }

    private void Handle(ReadOnlySpan<byte> packet, IPAddress from)
    {
        var message = JsonSerializer.Deserialize<Announcement>(packet);
        if (message is not { App: AppTag } || string.IsNullOrEmpty(message.Id) || message.Id == _id) return;
        if (!LocalNetwork.IsLocal(from) || string.IsNullOrWhiteSpace(message.Name) || message.Name.Length > 100) return;

        if (message.TcpPort is <= 0 or > 65535)
        {
            if (_peers.TryRemove(message.Id, out _)) PeersChanged?.Invoke();
            return;
        }

        var known = _peers.TryGetValue(message.Id, out var seen);
        // A machine on both cable and Wi-Fi is heard twice; stay on the first address while it is alive.
        if (known && !seen!.Peer.EndPoint.Address.Equals(from) && !IsExpired(seen)) return;

        var peer = new Peer(message.Id, message.Name, new IPEndPoint(from, message.TcpPort));
        _peers[message.Id] = new Seen(peer, DateTime.UtcNow);
        if (!known) Announce(from, _tcpPort); // Introduce ourselves now instead of at the next interval.
        if (!known || seen!.Peer != peer) PeersChanged?.Invoke();
    }

    private static bool IsExpired(Seen seen) => DateTime.UtcNow - seen.At > PeerLifetime;

    private void RemoveExpired()
    {
        var removed = false;
        foreach (var pair in _peers)
            if (IsExpired(pair.Value)) removed |= _peers.TryRemove(pair);
        if (removed) PeersChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loops.ConfigureAwait(false);
        Broadcast(0);
        _socket.Dispose();
    }
}
