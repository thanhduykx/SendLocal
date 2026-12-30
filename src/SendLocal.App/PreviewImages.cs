using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using SendLocal.Core;

namespace SendLocal.App;

/// <summary>Makes previews of outgoing files, and turns received ones into pictures for the screen.</summary>
internal static class PreviewImages
{
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(3);

    /// <summary>Uses Explorer's own thumbnails, so anything with one there (photos, videos, PDFs) gets a preview.</summary>
    public static async Task<IReadOnlyList<byte[]>> CreateAsync(SendPlan plan)
    {
        var sources = plan.Items.Where(i => !i.Entry.IsDirectory).Take(20).Select(i => i.Source).ToArray();
        try
        {
            return await Task.Run(() => sources.Select(TryCreate).OfType<byte[]>().Take(Previews.MaxCount).ToArray()).WaitAsync(TimeLimit);
        }
        catch (TimeoutException)
        {
            return []; // A slow thumbnail must not hold up the transfer.
        }
    }

    /// <summary>Only the JPEG decoder is used, and only on pictures of the expected size, as the data is not trusted.</summary>
    public static IReadOnlyList<BitmapSource> Decode(IReadOnlyList<byte[]> previews) =>
        [.. previews.Select(TryDecode).OfType<BitmapSource>()];

    private static BitmapSource? TryDecode(byte[] data)
    {
        try
        {
            var frame = new JpegBitmapDecoder(new MemoryStream(data), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth > Previews.MaxPixels || frame.PixelHeight > Previews.MaxPixels) return null;
            var image = new WriteableBitmap(frame);
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or InvalidOperationException or COMException or OverflowException)
        {
            return null;
        }
    }

    private static byte[]? TryCreate(string path)
    {
        var bitmap = nint.Zero;
        try
        {
            var id = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, 0, in id, out var factory);
            const int thumbnailOnly = 0x8; // No generic file-type icons.
            if (factory.GetImage(new NativeSize(Previews.MaxPixels, Previews.MaxPixels), thumbnailOnly, out bitmap) != 0) return null;

            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new JpegBitmapEncoder { QualityLevel = 75 };
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            if (bitmap != 0) DeleteObject(bitmap);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeSize(int width, int height)
    {
        public readonly int Width = width;
        public readonly int Height = height;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, int flags, out nint bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, in Guid id, out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);
}
