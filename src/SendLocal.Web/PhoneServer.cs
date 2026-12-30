using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using SendLocal.Core;

namespace SendLocal.Web;

/// <summary>How the application reacts to phones. Called on background threads.</summary>
public interface IPhoneHandler
{
    string DeviceName { get; }
    /// <summary>A phone wants to send. It waits until the upload is accepted or declined.</summary>
    void UploadOffered(PhoneUpload upload);
    /// <summary>Called exactly once per offered upload. No error means every chunk matched its hash.</summary>
    void UploadFinished(PhoneUpload upload, Exception? error);
}

/// <summary>
/// Serves the page a phone opens in its browser. The address contains a random key that only the QR code on the
/// PC's screen reveals, so scanning it is what authorises the phone.
/// </summary>
public sealed class PhoneServer : IAsyncDisposable
{
    public const int DefaultPort = 47822;
    internal const int MaxChunkBytes = 4 * 1024 * 1024;
    private const string KeyAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
    private const int KeyLength = 8;
    private const int MaxFilesPerUpload = 20_000;
    private const int MaxOpenUploads = 32;
    private static readonly TimeSpan DecisionTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan UploadLifetime = TimeSpan.FromMinutes(30);
    /// <summary>Generous, because browsers slow down the polling of a page in the background.</summary>
    private static readonly TimeSpan VisitorLifetime = TimeSpan.FromSeconds(12);
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private readonly IPhoneHandler _handler;
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, PhoneUpload> _uploads = new();
    private readonly ConcurrentDictionary<int, PhoneShare> _shares = new();
    private readonly ConcurrentDictionary<IPAddress, (PhoneVisitor Visitor, DateTime SeenUtc)> _visitors = new();
    private readonly Timer _cleanup;
    private int _nextShareId;

    private sealed record UploadFile(string? Name, long Size, long Modified);
    private sealed record UploadRequest(IReadOnlyList<UploadFile>? Files, IReadOnlyList<byte[]?>? Previews);

    private volatile string _key;

    private PhoneServer(IPhoneHandler handler, string key, int port)
    {
        _key = key;
        _handler = handler;
        _app = Build(port);
        _cleanup = new Timer(_ => RemoveStale(), null, CleanupInterval, CleanupInterval);
    }

    public string Key => _key;
    public int Port { get; private set; }
    /// <summary>Phones with the page open, judged by its regular polling.</summary>
    public IReadOnlyList<PhoneVisitor> Visitors =>
        [.. _visitors.Values
            .Where(v => DateTime.UtcNow - v.SeenUtc < VisitorLifetime)
            .Select(v => v.Visitor)
            .OrderBy(v => v.Address.ToString(), StringComparer.Ordinal)];

    public string GetUrl(IPAddress address) => $"http://{address}:{Port}/{Key}/";

    /// <summary>Letters and digits that are hard to confuse, so the address can also be typed.</summary>
    public static string CreateKey() => RandomNumberGenerator.GetString(KeyAlphabet, KeyLength);

    public static bool IsValidKey(string? key) => key?.Length == KeyLength && key.All(KeyAlphabet.Contains);

    /// <summary>Locks out every phone that knows the old address.</summary>
    public void ReplaceKey(string key)
    {
        if (!IsValidKey(key)) throw new ArgumentException("Invalid key.", nameof(key));
        _key = key;
        _visitors.Clear();
    }

    public static async Task<PhoneServer> StartAsync(IPhoneHandler handler, string key, int preferredPort = DefaultPort)
    {
        if (!IsValidKey(key)) throw new ArgumentException("Invalid key.", nameof(key));
        var server = new PhoneServer(handler, key, preferredPort);
        try
        {
            await server._app.StartAsync().ConfigureAwait(false);
        }
        catch (IOException) when (preferredPort != 0)
        {
            await server.DisposeAsync().ConfigureAwait(false);
            return await StartAsync(handler, key, 0).ConfigureAwait(false); // Port taken: the QR code carries whichever one we get.
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        server.Port = new Uri(server._app.Urls.First()).Port;
        return server;
    }

    public PhoneShare Share(SendPlan plan, IPAddress? target = null)
    {
        var share = new PhoneShare(Interlocked.Increment(ref _nextShareId), plan, target, s => _shares.TryRemove(s.Id, out _));
        _shares[share.Id] = share;
        return share;
    }

    private WebApplication Build(int port)
    {
        // The empty builder reads no environment variables, config files or console signals from the host PC.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = MaxChunkBytes;
            kestrel.Limits.MaxConcurrentConnections = 100;
            kestrel.Listen(IPAddress.Any, port);
        });
        builder.Services.AddRoutingCore();

        var app = builder.Build();
        app.Use(GuardAsync);
        app.UseRouting();

        app.MapGet("/", context => SendAssetAsync(context, "index.html", "text/html; charset=utf-8"));
        app.MapGet("/app.css", context => SendAssetAsync(context, "app.css", "text/css; charset=utf-8"));
        app.MapGet("/icon.png", context => SendAssetAsync(context, "icon.png", "image/png"));
        app.MapGet("/app.js", context => SendAssetAsync(context, "app.js", "text/javascript; charset=utf-8"));

        app.MapGet("/api/shares", ListShares);
        app.MapGet("/files/{share:int}/{file:int}", DownloadAsync);
        app.MapGet("/files/{share:int}/all.zip", DownloadZipAsync);

        app.MapPost("/api/uploads", StartUpload);
        app.MapGet("/api/uploads/{id}", (string id) =>
            _uploads.TryGetValue(id, out var upload) ? Results.Json(upload.State) : Results.NotFound());
        app.MapPut("/api/uploads/{id}/{index:int}/{offset:long}", WriteChunkAsync);
        app.MapPost("/api/uploads/{id}/skip/{index:int}", SkipFileAsync);
        app.MapPost("/api/uploads/{id}/cancel", CancelUploadAsync);
        return app;
    }

    private async Task GuardAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Connection.RemoteIpAddress is not { } remote || !LocalNetwork.IsLocal(remote))
        {
            context.Abort();
            return;
        }

        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers.ContentSecurityPolicy = "default-src 'self'; media-src blob:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        headers["Referrer-Policy"] = "no-referrer"; // The address holds the key.
        headers.XContentTypeOptions = "nosniff";

        // Take the key off the front of the path, so that the routes do not depend on it.
        var path = context.Request.Path.Value ?? "/";
        var end = path.IndexOf('/', 1);
        var key = end < 0 ? path[1..] : path[1..end];
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(_key)))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            context.Response.ContentType = "text/plain; charset=utf-8";
            await context.Response.WriteAsync("SendLocal: địa chỉ không đúng hoặc đã được đổi. Hãy quét lại mã QR trên máy tính.");
            return;
        }
        if (end < 0)
        {
            context.Response.Redirect($"/{key}/");
            return;
        }
        context.Request.PathBase = path[..end];
        context.Request.Path = path[end..];
        await next(context);
    }

    private static async Task SendAssetAsync(HttpContext context, string name, string contentType)
    {
        await using var asset = typeof(PhoneServer).Assembly.GetManifestResourceStream(name)!;
        context.Response.ContentType = contentType;
        context.Response.ContentLength = asset.Length;
        await asset.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    // ---- PC -> phone ----

    private IResult ListShares(HttpContext context)
    {
        var phone = context.Connection.RemoteIpAddress!;
        _visitors[phone] = (Identify(context), DateTime.UtcNow);
        return Results.Json(new
        {
            device = _handler.DeviceName,
            shares = _shares.Values.Where(s => s.IsVisibleTo(phone)).OrderByDescending(s => s.Id).Select(s => new
            {
                id = s.Id,
                files = s.Files.Select(f => new { id = f.Id, name = f.Entry.Path, size = f.Entry.Size }),
            }),
        });
    }

    private static PhoneVisitor Identify(HttpContext context)
    {
        var userAgent = context.Request.Headers.UserAgent.ToString();
        var name =
            userAgent.Contains("iPhone") ? "iPhone" :
            userAgent.Contains("iPad") ? "iPad" :
            userAgent.Contains("Android") ? "Điện thoại Android" : "Trình duyệt web";
        return new PhoneVisitor(context.Connection.RemoteIpAddress!, name);
    }

    private bool TryGetShare(HttpContext context, int id, [NotNullWhen(true)] out PhoneShare? share) =>
        _shares.TryGetValue(id, out share) && share.IsVisibleTo(context.Connection.RemoteIpAddress);

    private async Task DownloadAsync(HttpContext context, int share, int file)
    {
        if (!TryGetShare(context, share, out var found) || file < 0 || file >= found.Files.Count)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var (_, entry, source) = found.Files[file];
        var name = entry.Path[(entry.Path.LastIndexOf('/') + 1)..];
        if (!ContentTypes.TryGetContentType(name, out var type)) type = "application/octet-stream";
        try
        {
            // FileShare.Read keeps other programs from changing the file while the phone is downloading it.
            var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
            await Results.File(stream, type, name, new DateTimeOffset(entry.ModifiedUtc), enableRangeProcessing: true)
                .ExecuteAsync(context);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !context.Response.HasStarted)
        {
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            return;
        }

        if (!context.RequestAborted.IsCancellationRequested && ReachesEnd(context.Response)) found.MarkDownloaded(file);
    }

    /// <summary>Browsers may fetch one file in several ranges; the one covering the last byte finishes it.</summary>
    private static bool ReachesEnd(HttpResponse response) => response.StatusCode switch
    {
        StatusCodes.Status200OK => true,
        StatusCodes.Status206PartialContent =>
            response.GetTypedHeaders().ContentRange is { HasRange: true, HasLength: true } range && range.To == range.Length - 1,
        _ => false,
    };

    private async Task DownloadZipAsync(HttpContext context, int share)
    {
        if (!TryGetShare(context, share, out var found))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // ZipArchive writes the headers of folders and empty files synchronously, even through its async API.
        context.Features.GetRequiredFeature<IHttpBodyControlFeature>().AllowSynchronousIO = true;
        context.Response.ContentType = "application/zip";
        context.Response.Headers.ContentDisposition = $"attachment; filename=\"SendLocal-{DateTime.Now:yyyyMMdd-HHmm}.zip\"";
        try
        {
            await WriteZipAsync(context.Response.Body, found.Plan, context.RequestAborted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            context.Abort(); // The size was never announced, so only a broken connection tells the phone it is incomplete.
            return;
        }
        foreach (var file in found.Files) found.MarkDownloaded(file.Id);
    }

    private static async Task WriteZipAsync(Stream output, SendPlan plan, CancellationToken ct)
    {
        await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8, ct);
        foreach (var (entry, source) in plan.Items)
        {
            // Deflate is lossless, and unlike "stored" entries every unzip tool accepts it in a streamed archive.
            // The faster setting makes photos and videos, which are already compressed, about 5% larger.
            var item = zip.CreateEntry(entry.IsDirectory ? entry.Path + "/" : entry.Path, CompressionLevel.Optimal);
            if (entry.ModifiedUtc.Year is >= 1980 and <= 2107) item.LastWriteTime = entry.ModifiedUtc.ToLocalTime();
            if (entry.IsDirectory) continue;
            await using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
            await using var target = await item.OpenAsync(ct);
            await file.CopyToAsync(target, ct);
        }
    }

    // ---- Phone -> PC ----

    private IResult StartUpload(HttpContext context, UploadRequest request)
    {
        if (request.Files is not { Count: > 0 and <= MaxFilesPerUpload } || request.Files.Any(f => f is null || f.Size < 0))
            return Results.BadRequest(new { error = "Danh sách file không hợp lệ." });
        if (_uploads.Values.Count(u => !u.IsClosed) >= MaxOpenUploads)
            return Results.Json(new { error = "Đang có quá nhiều lượt gửi cùng lúc." }, statusCode: StatusCodes.Status429TooManyRequests);

        PhoneUpload upload;
        try
        {
            upload = new PhoneUpload(Identify(context), [.. request.Files.Select(ToPhoneFile)],
                Previews.Sanitize(request.Previews), _handler.UploadFinished);
        }
        catch (OverflowException)
        {
            return Results.BadRequest(new { error = "Danh sách file không hợp lệ." });
        }
        _uploads[upload.Id] = upload;
        _handler.UploadOffered(upload);
        return Results.Json(new { id = upload.Id, chunkSize = MaxChunkBytes });
    }

    private static PhoneFile ToPhoneFile(UploadFile file)
    {
        var milliseconds = Math.Clamp(file.Modified, 0, DateTimeOffset.MaxValue.ToUnixTimeMilliseconds());
        return new PhoneFile(SafePath.Sanitize(file.Name), file.Size, DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime);
    }

    private async Task<IResult> WriteChunkAsync(HttpContext context, string id, int index, long offset)
    {
        if (!_uploads.TryGetValue(id, out var upload)) return Results.NotFound();
        if (context.Request.ContentLength is not { } length || length > MaxChunkBytes || !TryGetHash(context.Request, out var hash))
            return Results.BadRequest();

        var buffer = ArrayPool<byte>.Shared.Rent((int)length);
        try
        {
            var chunk = buffer.AsMemory(0, (int)length);
            await context.Request.Body.ReadExactlyAsync(chunk, context.RequestAborted);
            var result = await upload.WriteAsync(index, offset, chunk, hash);
            return Results.Json(upload.State, statusCode: result switch
            {
                ChunkResult.Accepted => StatusCodes.Status200OK,
                ChunkResult.OutOfStep => StatusCodes.Status409Conflict,
                ChunkResult.Corrupted => StatusCodes.Status422UnprocessableEntity,
                _ => StatusCodes.Status410Gone,
            });
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            return Results.BadRequest(); // The phone dropped off mid-chunk; it will send this one again.
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool TryGetHash(HttpRequest request, out byte[] hash)
    {
        hash = [];
        var text = request.Headers["X-Sha256"].ToString();
        if (text.Length != SHA256.HashSizeInBytes * 2 || !text.All(char.IsAsciiHexDigit)) return false;
        hash = Convert.FromHexString(text);
        return true;
    }

    private async Task<IResult> SkipFileAsync(string id, int index)
    {
        if (!_uploads.TryGetValue(id, out var upload)) return Results.NotFound();
        await upload.SkipAsync(index);
        return Results.Json(upload.State);
    }

    private async Task<IResult> CancelUploadAsync(string id)
    {
        if (!_uploads.TryGetValue(id, out var upload)) return Results.NotFound();
        await upload.AbortAsync("Điện thoại đã ngừng gửi.");
        return Results.NoContent();
    }

    private void RemoveStale()
    {
        foreach (var visitor in _visitors)
            if (DateTime.UtcNow - visitor.Value.SeenUtc > VisitorLifetime) _visitors.TryRemove(visitor);
        foreach (var upload in _uploads.Values)
        {
            if (upload.IsWaiting && DateTime.UtcNow - upload.CreatedUtc > DecisionTimeout)
                _ = upload.AbortAsync("Không ai bấm nhận trên máy tính.");
            if (DateTime.UtcNow - upload.LastActivityUtc < UploadLifetime) continue;
            _uploads.TryRemove(upload.Id, out _);
            _ = upload.AbortAsync("Điện thoại không gửi tiếp.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cleanup.DisposeAsync().ConfigureAwait(false);
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
        {
            try { await _app.StopAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* open downloads are cut off */ }
        }
        foreach (var upload in _uploads.Values) await upload.AbortAsync("Máy tính đã đóng SendLocal.").ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
