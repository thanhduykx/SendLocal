using System.Buffers.Binary;
using System.Text.Json;

namespace SendLocal.Core;

/// <summary>One file or directory in an offer. <see cref="Path"/> is relative and uses '/'.</summary>
public sealed record FileEntry(string Path, long Size, DateTime ModifiedUtc, DateTime CreatedUtc, bool IsDirectory);

/// <param name="Previews">Optional; version 1.0 neither sends nor notices it.</param>
public sealed record Offer(int Version, string SenderName, IReadOnlyList<FileEntry> Entries, IReadOnlyList<byte[]?>? Previews = null);

public sealed record Reply(bool Ok, string? Message = null);

/// <summary>
/// Wire format, inside TLS:
///   sender   -> Offer (length-prefixed JSON)
///   receiver -> Reply (accepted or declined)
///   sender   -> for every file, in offer order: exactly Size raw bytes, then their SHA-256 (32 bytes)
///   receiver -> Reply (every hash matched or not)
/// </summary>
internal static class Protocol
{
    public const int Version = 1;
    public const int BufferSize = 1024 * 1024;
    public const int MaxOfferBytes = 64 * 1024 * 1024;
    public const int MaxReplyBytes = 64 * 1024;

    /// <summary>Longest silence tolerated while bytes should be flowing.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);
    /// <summary>How long the receiving user has to answer; the sender waits slightly longer.</summary>
    public static readonly TimeSpan DecisionTimeout = TimeSpan.FromMinutes(3);

    public static async Task WriteMessageAsync<T>(Stream stream, T message, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<T> ReadMessageAsync<T>(Stream stream, int maxBytes, CancellationToken ct)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, ct).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (length <= 0 || length > maxBytes)
            throw new TransferException("Dữ liệu nhận được không đúng định dạng SendLocal.");

        var body = new byte[length];
        await stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<T>(body)
                ?? throw new TransferException("Dữ liệu nhận được bị rỗng.");
        }
        catch (JsonException ex)
        {
            throw new TransferException("Dữ liệu nhận được không đúng định dạng SendLocal.", ex);
        }
    }
}

/// <summary>Cancels when the caller cancels, or when <see cref="Reset"/> is not called in time.</summary>
internal sealed class IdleTimer : IDisposable
{
    private readonly CancellationTokenSource _cts;
    private readonly TimeSpan _timeout;

    public IdleTimer(TimeSpan timeout, CancellationToken caller)
    {
        _timeout = timeout;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(caller);
        Reset();
    }

    public CancellationToken Token => _cts.Token;
    public void Reset() => _cts.CancelAfter(_timeout);
    public void Dispose() => _cts.Dispose();
}
