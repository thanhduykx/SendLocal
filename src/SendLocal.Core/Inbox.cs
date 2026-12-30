namespace SendLocal.Core;

/// <summary>Disk rules shared by every way of receiving: stage first, publish under a free name, never overwrite.</summary>
internal static class Inbox
{
    private static readonly DateTime OldestFileTime = new(1601, 1, 2, 0, 0, 0, DateTimeKind.Utc);

    public static string CreateStagingFolder(string root)
    {
        var staging = Path.Combine(root, $".sendlocal-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging).Attributes |= FileAttributes.Hidden;
        return staging;
    }

    public static void DeleteStagingFolder(string staging)
    {
        try { Directory.Delete(staging, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* leftover is hidden and harmless */ }
    }

    /// <summary>Moves a verified file to its final name, or to "name (1).ext" and so on when that is taken.</summary>
    public static void Publish(string part, string folder, string name, DateTime modifiedUtc, DateTime? createdUtc = null)
    {
        if (createdUtc > OldestFileTime) File.SetCreationTimeUtc(part, createdUtc.Value);
        if (modifiedUtc > OldestFileTime) File.SetLastWriteTimeUtc(part, modifiedUtc);

        Directory.CreateDirectory(folder);
        foreach (var candidate in SafePath.Candidates(name))
        {
            var target = Path.Combine(folder, candidate);
            if (Path.Exists(target)) continue;
            try
            {
                File.Move(part, target, overwrite: false);
                return;
            }
            catch (IOException) when (Path.Exists(target))
            {
                // Another transfer took this name in between; try the next one.
            }
        }
    }

    public static void EnsureFreeSpace(string root, long needed)
    {
        long free;
        try
        {
            free = new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return; // Network shares have no DriveInfo; a full disk then surfaces while writing.
        }
        if (free < needed)
            throw new TransferException(
                $"Ổ đĩa không đủ chỗ trống (cần {ByteSize.Format(needed)}, còn {ByteSize.Format(free)}).");
    }
}
