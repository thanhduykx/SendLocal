namespace SendLocal.Core;

/// <summary>Everything a send will transmit: the offer entries paired with where each one lives on disk.</summary>
public sealed class SendPlan
{
    private SendPlan(IReadOnlyList<(FileEntry Entry, string Source)> items, int skippedLinks)
    {
        Items = items;
        SkippedLinks = skippedLinks;
        FileCount = items.Count(i => !i.Entry.IsDirectory);
        TotalBytes = items.Sum(i => i.Entry.Size);
    }

    public IReadOnlyList<(FileEntry Entry, string Source)> Items { get; }
    public int FileCount { get; }
    public long TotalBytes { get; }
    /// <summary>Symbolic links and junctions are not followed (they can loop); the UI reports how many.</summary>
    public int SkippedLinks { get; }

    /// <summary>Scans the chosen files and folders, including hidden files and empty folders.</summary>
    public static SendPlan Build(IEnumerable<string> paths, CancellationToken ct = default)
    {
        var items = new List<(FileEntry, string)>();
        var skipped = 0;
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            // Two picks from different folders may share a name; a drive root has none.
            var baseName = Path.GetFileName(full) is { Length: > 0 } n ? n : $"Drive_{full[0]}";
            var name = SafePath.Candidates(baseName).First(usedNames.Add);

            if (Directory.Exists(full)) AddDirectory(new DirectoryInfo(full), name);
            else if (File.Exists(full)) AddFile(new FileInfo(full), name);
            else throw new TransferException($"Không tìm thấy: {full}");
        }

        return new SendPlan(items, skipped);

        void AddFile(FileInfo file, string relative)
        {
            if (file.LinkTarget is not null) { skipped++; return; }
            SafePath.Split(relative);
            items.Add((new FileEntry(relative, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc, false), file.FullName));
        }

        void AddDirectory(DirectoryInfo directory, string relative)
        {
            ct.ThrowIfCancellationRequested();
            if (directory.LinkTarget is not null) { skipped++; return; }
            SafePath.Split(relative);
            items.Add((new FileEntry(relative, 0, directory.LastWriteTimeUtc, directory.CreationTimeUtc, true), directory.FullName));
            // The parameterless overload neither hides system/hidden entries nor ignores access errors.
            foreach (var child in directory.EnumerateFileSystemInfos())
            {
                var childPath = $"{relative}/{child.Name}";
                if (child is DirectoryInfo d) AddDirectory(d, childPath);
                else AddFile((FileInfo)child, childPath);
            }
        }
    }
}
