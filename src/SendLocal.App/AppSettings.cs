using System.IO;
using System.Text.Json;
using System.Runtime.InteropServices;
using SendLocal.Web;

namespace SendLocal.App;

/// <summary>User preferences, stored per Windows account.</summary>
/// <param name="PhoneKey">Secret part of the phone page's address; null until the user first connects a phone.</param>
public sealed record AppSettings(string DeviceName, string InboxFolder, string? PhoneKey = null)
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SendLocal", "settings.json");

    private static AppSettings Default => new(Environment.MachineName, Path.Combine(DownloadsFolder(), "SendLocal"));

    public static AppSettings Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
            if (saved is null) return Default;
            return new AppSettings(
                string.IsNullOrWhiteSpace(saved.DeviceName) ? Default.DeviceName : saved.DeviceName,
                Path.IsPathFullyQualified(saved.InboxFolder ?? "") ? saved.InboxFolder! : Default.InboxFolder,
                PhoneServer.IsValidKey(saved.PhoneKey) ? saved.PhoneKey : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Default; // First run, or an unreadable file: preferences are safe to reset.
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
    }

    /// <summary>The real Downloads folder, which the user may have moved to another drive.</summary>
    private static string DownloadsFolder()
    {
        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        return SHGetKnownFolderPath(downloads, 0, 0, out var path) == 0
            ? path
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, nint token, out string path);
}
