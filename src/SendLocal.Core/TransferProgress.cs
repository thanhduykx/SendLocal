namespace SendLocal.Core;

/// <summary>Counters written by the transfer thread and polled by the UI, so nothing is posted per chunk.</summary>
public sealed class TransferProgress
{
    private long _bytes;
    private volatile string _currentFile = "";

    public long Bytes => Interlocked.Read(ref _bytes);
    public string CurrentFile => _currentFile;

    internal void Add(long count) => Interlocked.Add(ref _bytes, count);
    internal void StartFile(string path) => _currentFile = path;
}
