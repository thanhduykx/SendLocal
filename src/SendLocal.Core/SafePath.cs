namespace SendLocal.Core;

/// <summary>Maps relative paths chosen by a remote machine onto disk without ever leaving the target folder.</summary>
internal static class SafePath
{
    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();

    /// <summary>Splits a wire path into names, rejecting anything Windows would reinterpret.</summary>
    public static string[] Split(string relativePath)
    {
        var names = (relativePath ?? "").Split('/');
        foreach (var name in names)
            if (!IsValidName(name))
                throw new TransferException($"Tên file không hợp lệ trên Windows: \"{relativePath}\"");
        return names;
    }

    private static bool IsValidName(string name)
    {
        if (name.Length == 0 || name.IndexOfAny(InvalidChars) >= 0) return false;
        // Normalisation rewrites "..", trailing dots or spaces, and device names such as NUL.
        // A name that survives it unchanged is a plain child of its parent folder.
        const string probe = @"C:\p\";
        return Path.GetFullPath(probe + name) == probe + name;
    }

    /// <summary>"photo.jpg", "photo (1).jpg", "photo (2).jpg", ...</summary>
    public static IEnumerable<string> Candidates(string name)
    {
        yield return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        if (stem.Length == 0) (stem, extension) = (name, "");
        for (var i = 1; ; i++) yield return $"{stem} ({i}){extension}";
    }
}
