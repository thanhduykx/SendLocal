using System.Security.Cryptography;
using SendLocal.Core;

namespace SendLocal.Web;

public sealed record PhoneFile(string Name, long Size, DateTime ModifiedUtc);

/// <summary>Where the server is in a batch. The page follows this after every answer, which is what makes resuming work.</summary>
internal sealed record UploadState(int Index, long Offset, bool Waiting, bool Done, string? Error);

internal enum ChunkResult { Accepted, OutOfStep, Corrupted, Closed }

/// <summary>
/// A batch of files offered by a phone. Nothing touches the disk until <see cref="AcceptAsync"/>.
/// Files are then received in order, as chunks that each carry their own SHA-256.
/// A chunk is only written when its hash and position are right, so a lost connection can continue where it stopped.
/// </summary>
public sealed class PhoneUpload
{
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Action<PhoneUpload, Exception?> _finished;
    private readonly List<string> _skipped = [];
    private string? _folder;
    private string? _staging;
    private FileStream? _part;
    private int _index;
    private long _offset;
    private bool _closed;
    private Exception? _error;

    internal PhoneUpload(PhoneVisitor sender, IReadOnlyList<PhoneFile> files, IReadOnlyList<byte[]> previews, Action<PhoneUpload, Exception?> finished)
    {
        Sender = sender;
        Files = files;
        Previews = previews;
        TotalBytes = files.Sum(f => f.Size);
        _finished = finished;
    }

    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal DateTime LastActivityUtc { get; private set; } = DateTime.UtcNow;
    internal DateTime CreatedUtc { get; } = DateTime.UtcNow;
    internal bool IsClosed => _closed;
    internal bool IsWaiting => !_closed && _staging is null;

    public PhoneVisitor Sender { get; }
    public IReadOnlyList<PhoneFile> Files { get; }
    public IReadOnlyList<byte[]> Previews { get; }
    public long TotalBytes { get; }
    public TransferProgress Progress { get; } = new();

    internal UploadState State => new(_index, _offset, IsWaiting, _closed && _error is null, _error?.Message);

    /// <summary>Lets the phone start sending. A full or unwritable disk ends the upload with that reason.</summary>
    public async Task AcceptAsync(string folder)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsWaiting) return;
            LastActivityUtc = DateTime.UtcNow;
            _folder = Directory.CreateDirectory(folder).FullName;
            Inbox.EnsureFreeSpace(_folder, TotalBytes);
            _staging = Inbox.CreateStagingFolder(_folder);
        }
        catch (Exception ex) when (ex is TransferException or IOException or UnauthorizedAccessException)
        {
            await CloseAsync(new TransferException($"Máy tính không lưu được: {TransferException.Describe(ex)}", ex)).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task DeclineAsync() => AbortAsync("Máy tính đã từ chối nhận.");

    internal async Task<ChunkResult> WriteAsync(int index, long offset, ReadOnlyMemory<byte> data, byte[] sha256)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            LastActivityUtc = DateTime.UtcNow;
            if (_closed) return _error is null ? ChunkResult.OutOfStep : ChunkResult.Closed;
            if (IsWaiting || index != _index || offset != _offset) return ChunkResult.OutOfStep;

            var file = Files[_index];
            if (data.Length > file.Size - _offset || (data.Length == 0 && file.Size != 0)) return ChunkResult.Corrupted;
            if (!SHA256.HashData(data.Span).AsSpan().SequenceEqual(sha256)) return ChunkResult.Corrupted;

            _part ??= OpenPart(file);
            await _part.WriteAsync(data).ConfigureAwait(false);
            _offset += data.Length;
            Progress.Add(data.Length);
            if (_offset == file.Size) await PublishAsync(file).ConfigureAwait(false);
            return ChunkResult.Accepted;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await CloseAsync(new TransferException(TransferException.Describe(ex), ex)).ConfigureAwait(false);
            return ChunkResult.Closed;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The phone could not read this file (deleted, or only in the cloud); carry on with the next one.</summary>
    internal async Task SkipAsync(int index)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closed || IsWaiting || index != _index) return;
            LastActivityUtc = DateTime.UtcNow;
            await ClosePartAsync().ConfigureAwait(false);
            _skipped.Add(Files[index].Name);
            await AdvanceAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task AbortAsync(string reason)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await CloseAsync(new TransferException(reason)).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>Stops the batch from the PC. Files already completed are kept.</summary>
    public void Cancel() => _ = AbortAsync("Máy tính đã hủy nhận.");

    private FileStream OpenPart(PhoneFile file)
    {
        Progress.StartFile(file.Name);
        return new FileStream(Path.Combine(_staging!, "part"), new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 0,
            PreallocationSize = file.Size,
            Options = FileOptions.Asynchronous,
        });
    }

    private async Task PublishAsync(PhoneFile file)
    {
        var path = _part!.Name;
        await ClosePartAsync().ConfigureAwait(false);
        Inbox.Publish(path, _folder!, file.Name, file.ModifiedUtc);
        await AdvanceAsync().ConfigureAwait(false);
    }

    private async Task AdvanceAsync()
    {
        _index++;
        _offset = 0;
        if (_index < Files.Count) return;
        await CloseAsync(_skipped.Count == 0
            ? null
            : new TransferException($"Điện thoại không đọc được {_skipped.Count} file: {string.Join(", ", _skipped.Take(3))}. Các file còn lại đã nhận đủ."))
            .ConfigureAwait(false);
    }

    private async Task ClosePartAsync()
    {
        if (_part is not null) await _part.DisposeAsync().ConfigureAwait(false);
        _part = null;
    }

    private async Task CloseAsync(Exception? error)
    {
        if (_closed) return;
        _closed = true;
        _error = error;
        try { await ClosePartAsync().ConfigureAwait(false); }
        catch (IOException) { /* the disk problem is already being reported */ }
        if (_staging is not null) Inbox.DeleteStagingFolder(_staging);
        _finished(this, error);
    }
}
