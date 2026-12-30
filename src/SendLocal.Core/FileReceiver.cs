using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace SendLocal.Core;

/// <summary>An offer from another machine, from the moment it arrives until it finishes.</summary>
public sealed class IncomingTransfer : IDisposable
{
    private readonly CancellationTokenSource _cts;

    internal IncomingTransfer(Offer offer, IPAddress address, CancellationToken stop)
    {
        SenderName = offer.SenderName;
        Address = address;
        Entries = offer.Entries;
        Previews = Core.Previews.Sanitize(offer.Previews);
        FileCount = offer.Entries.Count(e => !e.IsDirectory);
        TotalBytes = offer.Entries.Sum(e => e.Size);
        _cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Token = _cts.Token;
    }

    public string SenderName { get; }
    public IPAddress Address { get; }
    public IReadOnlyList<FileEntry> Entries { get; }
    public IReadOnlyList<byte[]> Previews { get; }
    public int FileCount { get; }
    public long TotalBytes { get; }
    public TransferProgress Progress { get; } = new();
    public bool IsCancelled => Token.IsCancellationRequested;
    internal CancellationToken Token { get; }

    public void Cancel()
    {
        try { _cts.Cancel(); }
        catch (ObjectDisposedException) { /* already finished */ }
    }

    public void Dispose() => _cts.Dispose();
}

/// <summary>How the application reacts to incoming offers. Called on background threads.</summary>
public interface IIncomingHandler
{
    /// <summary>Returns the folder to save into, or null to decline. Cancelled if the sender goes away.</summary>
    Task<string?> DecideAsync(IncomingTransfer transfer, CancellationToken ct);

    /// <summary>Called exactly once per offer passed to <see cref="DecideAsync"/>. No error means every hash matched.</summary>
    void Finished(IncomingTransfer transfer, Exception? error);
}

/// <summary>Listens for offers and writes accepted ones to disk.</summary>
public sealed class FileReceiver : IAsyncDisposable
{
    public const int DefaultPort = 47821;
    private const int MaxConnections = 16;

    private readonly DeviceIdentity _identity;
    private readonly IIncomingHandler _handler;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(MaxConnections);
    private readonly Task _acceptLoop;

    public FileReceiver(DeviceIdentity identity, IIncomingHandler handler, int preferredPort = DefaultPort)
    {
        _identity = identity;
        _handler = handler;
        _listener = Listen(preferredPort);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    private static TcpListener Listen(int preferredPort)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Any, preferredPort) { ExclusiveAddressUse = true };
            listener.Start();
            return listener;
        }
        catch (SocketException) when (preferredPort != 0)
        {
            return Listen(0); // Port taken: discovery announces whichever one we get.
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                continue; // The peer vanished before we accepted it.
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }

            if (!_slots.Wait(0)) { client.Dispose(); continue; }
            _ = HandleAsync(client);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                var address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
                if (!LocalNetwork.IsLocal(address)) return;
                client.NoDelay = true;

                await using var stream = new SslStream(client.GetStream());
                var offer = await ReadOfferAsync(stream).ConfigureAwait(false);
                using var transfer = new IncomingTransfer(offer, address, _stop.Token);
                await RunTransferAsync(client.Client, stream, transfer).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Port scans, unrelated clients, malformed offers: nothing was shown to the user yet, so drop the connection.
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<Offer> ReadOfferAsync(SslStream stream)
    {
        using var timer = new IdleTimer(Protocol.HandshakeTimeout, _stop.Token);
        await stream.AuthenticateAsServerAsync(
            new SslServerAuthenticationOptions { ServerCertificate = _identity.Certificate }, timer.Token).ConfigureAwait(false);
        var offer = await Protocol.ReadMessageAsync<Offer>(stream, Protocol.MaxOfferBytes, timer.Token).ConfigureAwait(false);

        try
        {
            Validate(offer);
        }
        catch (TransferException ex)
        {
            await Protocol.WriteMessageAsync(stream, new Reply(false, ex.Message), timer.Token).ConfigureAwait(false);
            throw;
        }
        return offer;
    }

    private static void Validate(Offer offer)
    {
        if (offer.Version != Protocol.Version)
            throw new TransferException("Hai máy đang dùng hai phiên bản SendLocal khác nhau.");
        if (string.IsNullOrWhiteSpace(offer.SenderName) || offer.SenderName.Length > 100 || offer.Entries is not { Count: > 0 })
            throw new TransferException("Yêu cầu gửi không hợp lệ.");

        long total = 0;
        foreach (var entry in offer.Entries)
        {
            if (entry is null || entry.Size < 0 || (entry.IsDirectory && entry.Size != 0) || entry.Size > long.MaxValue - total)
                throw new TransferException("Yêu cầu gửi không hợp lệ.");
            total += entry.Size;
            SafePath.Split(entry.Path);
        }
    }

    private async Task RunTransferAsync(Socket socket, SslStream stream, IncomingTransfer transfer)
    {
        Exception? error = null;
        try
        {
            var folder = await DecideAsync(socket, stream, transfer).ConfigureAwait(false);
            if (folder is null)
            {
                await ReplyAsync(stream, new Reply(false, "Máy nhận đã từ chối."), transfer.Token).ConfigureAwait(false);
                throw new TransferException("Đã từ chối.");
            }
            await ReceiveAsync(stream, transfer, folder).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex;
        }
        _handler.Finished(transfer, error);
    }

    private async Task<string?> DecideAsync(Socket socket, Stream stream, IncomingTransfer transfer)
    {
        using var decision = new IdleTimer(Protocol.DecisionTimeout, transfer.Token);
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(decision.Token);
        var answer = _handler.DecideAsync(transfer, watch.Token);
        while (await Task.WhenAny(answer, Task.Delay(300, watch.Token)).ConfigureAwait(false) != answer)
        {
            // The sender stays silent until we reply, so a readable socket here means it hung up.
            var hungUp = !decision.Token.IsCancellationRequested && socket.Poll(0, SelectMode.SelectRead);
            if (!hungUp && !decision.Token.IsCancellationRequested) continue;
            await watch.CancelAsync().ConfigureAwait(false);
            transfer.Token.ThrowIfCancellationRequested();
            if (hungUp) throw new TransferException("Máy gửi đã hủy.");
            await ReplyAsync(stream, new Reply(false, "Không ai bấm nhận ở máy bên kia."), transfer.Token).ConfigureAwait(false);
            throw new TransferException("Hết thời gian chờ xác nhận.");
        }
        return await answer.ConfigureAwait(false);
    }

    private static async Task ReceiveAsync(SslStream stream, IncomingTransfer transfer, string folder)
    {
        using var idle = new IdleTimer(Protocol.IdleTimeout, transfer.Token);
        IncomingWriter writer;
        try
        {
            writer = new IncomingWriter(folder, transfer);
        }
        catch (Exception ex)
        {
            await ReplyAsync(stream, new Reply(false, $"Máy nhận không lưu được: {TransferException.Describe(ex)}"), transfer.Token)
                .ConfigureAwait(false);
            throw;
        }

        using (writer)
        {
            await ReplyAsync(stream, new Reply(true), transfer.Token).ConfigureAwait(false);
            var corrupted = await writer.ReceiveAllAsync(stream, idle).ConfigureAwait(false);
            var error = corrupted.Count == 0
                ? null
                : $"{corrupted.Count} file sai mã SHA-256 và đã bị loại bỏ: {string.Join(", ", corrupted.Take(3))}";
            await ReplyAsync(stream, new Reply(error is null, error), transfer.Token).ConfigureAwait(false);
            if (error is not null) throw new TransferException(error);
        }
    }

    private static async Task ReplyAsync(Stream stream, Reply reply, CancellationToken ct)
    {
        using var timer = new IdleTimer(Protocol.HandshakeTimeout, ct);
        await Protocol.WriteMessageAsync(stream, reply, timer.Token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Dispose();
        await _acceptLoop.ConfigureAwait(false);
        // Wait for running transfers so their temporary files are cleaned up before the process exits.
        for (var i = 0; i < MaxConnections; i++)
            if (!await _slots.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false)) break;
    }
}
