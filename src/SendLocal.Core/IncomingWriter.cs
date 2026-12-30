using System.Buffers;
using System.Security.Cryptography;

namespace SendLocal.Core;

/// <summary>
/// Writes one transfer to disk. Each file is written to a hidden staging folder and only moved to its final
/// name after its SHA-256 matches, so a half-received or corrupted file never looks like a finished one.
/// </summary>
internal sealed class IncomingWriter : IDisposable
{
    private static readonly Lock FolderNaming = new();

    private readonly string _root;
    private readonly string _staging;
    private readonly IncomingTransfer _transfer;
    private readonly Dictionary<string, string> _topFolders = new(StringComparer.OrdinalIgnoreCase);

    public IncomingWriter(string folder, IncomingTransfer transfer)
    {
        _transfer = transfer;
        _root = Directory.CreateDirectory(folder).FullName;
        Inbox.EnsureFreeSpace(_root, transfer.TotalBytes);
        _staging = Inbox.CreateStagingFolder(_root);
    }

    /// <summary>Returns the paths whose content did not match the sender's hash.</summary>
    public async Task<IReadOnlyList<string>> ReceiveAllAsync(Stream stream, IdleTimer idle)
    {
        var corrupted = new List<string>();
        var buffer = ArrayPool<byte>.Shared.Rent(Protocol.BufferSize);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var expected = new byte[SHA256.HashSizeInBytes];
            foreach (var entry in _transfer.Entries)
            {
                var names = SafePath.Split(entry.Path);
                if (entry.IsDirectory)
                {
                    Directory.CreateDirectory(MapFolder(names));
                    continue;
                }

                _transfer.Progress.StartFile(entry.Path);
                var part = Path.Combine(_staging, "part");
                await WriteFileAsync(stream, entry.Size, part, buffer, hash, idle).ConfigureAwait(false);
                idle.Reset();
                await stream.ReadExactlyAsync(expected, idle.Token).ConfigureAwait(false);

                if (hash.GetHashAndReset().AsSpan().SequenceEqual(expected)) Publish(part, entry, names);
                else
                {
                    File.Delete(part);
                    corrupted.Add(entry.Path);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return corrupted;
    }

    private async Task WriteFileAsync(
        Stream stream, long size, string path, byte[] buffer, IncrementalHash hash, IdleTimer idle)
    {
        await using var file = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 0,
            PreallocationSize = size,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        });
        for (var remaining = size; remaining > 0;)
        {
            var wanted = (int)Math.Min(remaining, buffer.Length);
            await FillAsync(stream, buffer.AsMemory(0, wanted), idle).ConfigureAwait(false);
            hash.AppendData(buffer, 0, wanted);
            await file.WriteAsync(buffer.AsMemory(0, wanted), idle.Token).ConfigureAwait(false);
            remaining -= wanted;
        }
    }

    /// <summary>TLS hands out at most 16 KB per read; collecting full buffers avoids thousands of tiny disk writes.</summary>
    private async Task FillAsync(Stream stream, Memory<byte> buffer, IdleTimer idle)
    {
        while (buffer.Length > 0)
        {
            idle.Reset();
            var read = await stream.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException();
            _transfer.Progress.Add(read);
            buffer = buffer[read..];
        }
        idle.Reset();
    }

    private void Publish(string part, FileEntry entry, string[] names)
    {
        var folder = names.Length == 1 ? _root : MapFolder(names[..^1]);
        Inbox.Publish(part, folder, names[^1], entry.ModifiedUtc, entry.CreatedUtc);
    }

    /// <summary>Resolves a folder path, giving the top folder a fresh name if one like it already exists.</summary>
    private string MapFolder(string[] names)
    {
        if (!_topFolders.TryGetValue(names[0], out var top))
        {
            lock (FolderNaming)
            {
                top = SafePath.Candidates(names[0]).Select(n => Path.Combine(_root, n)).First(p => !Path.Exists(p));
                Directory.CreateDirectory(top);
            }
            _topFolders[names[0]] = top;
        }
        return Path.Combine([top, .. names[1..]]);
    }

    public void Dispose() => Inbox.DeleteStagingFolder(_staging);
}
