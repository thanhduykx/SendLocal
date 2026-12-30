using System.Collections.Concurrent;
using System.Net;
using SendLocal.Core;

namespace SendLocal.Web;

internal sealed record SharedFile(int Id, FileEntry Entry, string Source);

/// <summary>A phone that has the page open right now.</summary>
public sealed record PhoneVisitor(IPAddress Address, string Name);

/// <summary>Files the PC has put on the page for a phone to download, until <see cref="Stop"/> is called.</summary>
public sealed class PhoneShare
{
    private readonly ConcurrentDictionary<int, bool> _downloaded = new();
    private readonly Action<PhoneShare> _stop;

    internal PhoneShare(int id, SendPlan plan, IPAddress? target, Action<PhoneShare> stop)
    {
        Id = id;
        Plan = plan;
        Target = target;
        _stop = stop;
        Files = [.. plan.Items.Where(i => !i.Entry.IsDirectory).Select((item, n) => new SharedFile(n, item.Entry, item.Source))];
    }

    internal int Id { get; }
    internal IReadOnlyList<SharedFile> Files { get; }
    public SendPlan Plan { get; }
    /// <summary>The only phone that may see these files, or null for every phone that has the page open.</summary>
    public IPAddress? Target { get; }
    public int DownloadedCount => _downloaded.Count;

    internal bool IsVisibleTo(IPAddress? phone) => Target is null || Target.Equals(phone);
    internal void MarkDownloaded(int fileId) => _downloaded[fileId] = true;
    public void Stop() => _stop(this);
}
