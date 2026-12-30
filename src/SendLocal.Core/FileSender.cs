using System.Buffers;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace SendLocal.Core;

public sealed class FileSender(string senderName)
{
    /// <summary>
    /// Sends the plan and returns only once the receiver confirmed every SHA-256.
    /// Throws <see cref="TransferException"/> when declined or when verification fails.
    /// </summary>
    /// <param name="expectedDeviceId">Id from discovery, or null for an address typed by hand.</param>
    public async Task SendAsync(
        IPEndPoint target, string? expectedDeviceId, SendPlan plan, TransferProgress progress, CancellationToken ct,
        IReadOnlyList<byte[]>? previews = null)
    {
        if (!LocalNetwork.IsLocal(target.Address))
            throw new TransferException("SendLocal chỉ gửi tới địa chỉ trong mạng nội bộ.");
        if (plan.Items.Count == 0)
            throw new TransferException("Không có file nào để gửi.");

        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            using var stream = await ConnectAsync(client, target, expectedDeviceId, ct).ConfigureAwait(false);
            using var idle = new IdleTimer(Protocol.IdleTimeout, ct);

            var offer = new Offer(Protocol.Version, senderName, [.. plan.Items.Select(i => i.Entry)], previews);
            await Protocol.WriteMessageAsync(stream, offer, idle.Token).ConfigureAwait(false);
            await WaitForAcceptanceAsync(stream, ct).ConfigureAwait(false);

            await SendFilesAsync(stream, plan, progress, idle).ConfigureAwait(false);

            idle.Reset();
            var result = await Protocol.ReadMessageAsync<Reply>(stream, Protocol.MaxReplyBytes, idle.Token).ConfigureAwait(false);
            if (!result.Ok) throw new TransferException(result.Message ?? "Máy nhận báo dữ liệu không khớp.");
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TransferException(TransferException.Describe(ex), ex);
        }
    }

    private static async Task<SslStream> ConnectAsync(
        TcpClient client, IPEndPoint target, string? expectedDeviceId, CancellationToken ct)
    {
        using var timer = new IdleTimer(Protocol.HandshakeTimeout, ct);
        await client.ConnectAsync(target, timer.Token).ConfigureAwait(false);

        // Certificates are self-signed, so trust comes from matching the announced id, not from a CA.
        var stream = new SslStream(client.GetStream(), false, (_, certificate, _, _) =>
            certificate is not null &&
            (expectedDeviceId is null || DeviceIdentity.GetId(certificate) == expectedDeviceId));
        try
        {
            await stream.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions { TargetHost = "SendLocal" }, timer.Token).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task WaitForAcceptanceAsync(Stream stream, CancellationToken ct)
    {
        using var timer = new IdleTimer(Protocol.DecisionTimeout + TimeSpan.FromSeconds(15), ct);
        var decision = await Protocol.ReadMessageAsync<Reply>(stream, Protocol.MaxReplyBytes, timer.Token).ConfigureAwait(false);
        if (!decision.Ok) throw new TransferException(decision.Message ?? "Máy nhận đã từ chối.");
    }

    private static async Task SendFilesAsync(Stream stream, SendPlan plan, TransferProgress progress, IdleTimer idle)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Protocol.BufferSize);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var (entry, source) in plan.Items)
            {
                if (entry.IsDirectory) continue;
                progress.StartFile(entry.Path);
                await SendFileAsync(stream, entry, source, buffer, hash, progress, idle).ConfigureAwait(false);
            }
            await stream.FlushAsync(idle.Token).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task SendFileAsync(
        Stream stream, FileEntry entry, string source, byte[] buffer,
        IncrementalHash hash, TransferProgress progress, IdleTimer idle)
    {
        // FileShare.Read keeps other programs from changing the file while it is being sent.
        await using var file = new FileStream(source, new FileStreamOptions
        {
            Access = FileAccess.Read,
            Share = FileShare.Read,
            BufferSize = 0,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        });
        if (file.Length != entry.Size)
            throw new TransferException($"File vừa bị thay đổi, hãy gửi lại: {entry.Path}");

        for (var remaining = entry.Size; remaining > 0;)
        {
            idle.Reset();
            var wanted = (int)Math.Min(remaining, buffer.Length);
            var read = await file.ReadAsync(buffer.AsMemory(0, wanted), idle.Token).ConfigureAwait(false);
            if (read == 0) throw new TransferException($"File bị ngắn đi khi đang gửi: {entry.Path}");
            hash.AppendData(buffer, 0, read);
            await stream.WriteAsync(buffer.AsMemory(0, read), idle.Token).ConfigureAwait(false);
            remaining -= read;
            progress.Add(read);
        }
        idle.Reset();
        await stream.WriteAsync(hash.GetHashAndReset(), idle.Token).ConfigureAwait(false);
    }
}
