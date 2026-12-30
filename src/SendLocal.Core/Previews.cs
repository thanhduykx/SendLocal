namespace SendLocal.Core;

/// <summary>Small JPEG pictures sent along with an offer, so the receiver can see what it is before accepting.</summary>
public static class Previews
{
    public const int MaxCount = 4;
    public const int MaxPixels = 320;
    private const int MaxBytes = 100 * 1024;

    /// <summary>Previews come from another machine and are only decoration: anything unexpected is dropped, not reported.</summary>
    public static IReadOnlyList<byte[]> Sanitize(IReadOnlyList<byte[]?>? received) =>
        received is null ? [] : [.. received.OfType<byte[]>().Where(IsSmallJpeg).Take(MaxCount)];

    private static bool IsSmallJpeg(byte[] data) => data.Length is > 3 and <= MaxBytes && data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);
}
