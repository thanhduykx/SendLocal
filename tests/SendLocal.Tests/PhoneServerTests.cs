using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using SendLocal.Core;
using SendLocal.Web;

namespace SendLocal.Tests;

public sealed class PhoneServerTests : IAsyncLifetime, IPhoneHandler
{
    private const int Chunk = PhoneServer.MaxChunkBytes;

    private readonly string _base = Directory.CreateTempSubdirectory("sendlocal-phone-").FullName;
    private readonly ConcurrentQueue<Exception?> _finished = new();
    private Func<PhoneUpload, Task> _decide;
    private PhoneServer _server = null!;
    private HttpClient _phone = null!;

    private sealed record Started(string Id, int ChunkSize);
    private sealed record State(int Index, long Offset, bool Waiting, bool Done, string? Error);

    public PhoneServerTests() => _decide = upload => upload.AcceptAsync(InboxFolder);

    public string DeviceName => "PC";
    private string InboxFolder => Path.Combine(_base, "inbox");
    void IPhoneHandler.UploadOffered(PhoneUpload upload) => _decide(upload).GetAwaiter().GetResult();
    void IPhoneHandler.UploadFinished(PhoneUpload upload, Exception? error) => _finished.Enqueue(error);

    public async Task InitializeAsync()
    {
        _server = await PhoneServer.StartAsync(this, PhoneServer.CreateKey(), 0);
        _phone = new HttpClient { BaseAddress = new Uri(_server.GetUrl(IPAddress.Loopback)) };
    }

    public async Task DisposeAsync()
    {
        _phone.Dispose();
        await _server.DisposeAsync();
        Directory.Delete(_base, recursive: true);
    }

    private async Task<string> StartAsync(params (string Name, long Size)[] files)
    {
        var response = await _phone.PostAsJsonAsync("api/uploads",
            new { files = files.Select(f => new { name = f.Name, size = f.Size, modified = 1_600_000_000_123 }) });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Started>())!.Id;
    }

    private async Task<(HttpStatusCode Status, State? State)> PutAsync(string id, int index, long offset, byte[] data, byte[]? hashOf = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"api/uploads/{id}/{index}/{offset}") { Content = new ByteArrayContent(data) };
        request.Headers.Add("X-Sha256", Convert.ToHexStringLower(SHA256.HashData(hashOf ?? data)));
        var response = await _phone.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<State>());
    }

    private string Inbox(string name) => Path.Combine(InboxFolder, name);

    private PhoneShare ShareFolder(out byte[] content)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_base, "gốc")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "rỗng"));
        content = RandomNumberGenerator.GetBytes(300_000);
        File.WriteAllBytes(Path.Combine(folder, "ảnh 1.jpg"), content);
        File.WriteAllText(Path.Combine(folder, "b.txt"), "xin chào");
        return _server.Share(SendPlan.Build([folder]));
    }

    [Theory]
    [InlineData("", "text/html")]
    [InlineData("app.js", "text/javascript")]
    [InlineData("app.css", "text/css")]
    public async Task Page_is_served_with_its_key(string path, string type)
    {
        var response = await _phone.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(type, response.Content.Headers.ContentType!.MediaType);
        Assert.NotEmpty(await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/api/shares")]
    [InlineData("/aaaaaaaa/")]
    [InlineData("/aaaaaaaa/api/shares")]
    [InlineData("//")]
    public async Task Nothing_is_served_without_the_key(string path) =>
        Assert.Equal(HttpStatusCode.NotFound, (await _phone.GetAsync($"http://127.0.0.1:{_server.Port}{path}")).StatusCode);

    [Fact]
    public async Task Address_works_without_its_final_slash() =>
        Assert.Equal(HttpStatusCode.OK, (await _phone.GetAsync($"http://127.0.0.1:{_server.Port}/{_server.Key}")).StatusCode);

    [Fact]
    public async Task Replacing_the_key_locks_out_the_old_address()
    {
        await _phone.GetAsync("api/shares");
        _server.ReplaceKey(PhoneServer.CreateKey());

        Assert.Empty(_server.Visitors);
        Assert.Equal(HttpStatusCode.NotFound, (await _phone.GetAsync("api/shares")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _phone.GetAsync(_server.GetUrl(IPAddress.Loopback))).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("../../ab")]
    [InlineData("ABCDEFGH")]
    public void Damaged_saved_keys_are_not_accepted(string? key) => Assert.False(PhoneServer.IsValidKey(key));

    [Fact]
    public async Task Batch_arrives_byte_identical()
    {
        var big = RandomNumberGenerator.GetBytes(2 * Chunk + 17);
        var id = await StartAsync(("Ảnh 📷.heic", big.Length), ("rỗng.txt", 0), ("a:b?.jpg", 3));

        for (var offset = 0; offset < big.Length; offset += Chunk)
            Assert.Equal(HttpStatusCode.OK, (await PutAsync(id, 0, offset, big[offset..Math.Min(offset + Chunk, big.Length)])).Status);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(id, 1, 0, [])).Status);
        var last = await PutAsync(id, 2, 0, [1, 2, 3]);

        Assert.True(last.State!.Done);
        Assert.Equal([null], _finished);
        Assert.Equal(big, File.ReadAllBytes(Inbox("Ảnh 📷.heic")));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_600_000_000_123).UtcDateTime, File.GetLastWriteTimeUtc(Inbox("Ảnh 📷.heic")));
        Assert.Empty(File.ReadAllBytes(Inbox("rỗng.txt")));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Inbox("a_b_.jpg")));
        Assert.Equal(3, Directory.GetFileSystemEntries(InboxFolder).Length);
    }

    [Fact]
    public async Task Corrupted_chunk_is_refused_and_can_be_sent_again()
    {
        var id = await StartAsync(("a.bin", 3));

        var bad = await PutAsync(id, 0, 0, [1, 2, 9], hashOf: [1, 2, 3]);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, 0L), (bad.Status, bad.State!.Offset));
        Assert.True((await PutAsync(id, 0, 0, [1, 2, 3])).State!.Done);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(Inbox("a.bin")));
    }

    [Fact]
    public async Task Repeated_chunk_after_a_lost_answer_is_not_written_twice()
    {
        var id = await StartAsync(("a.bin", 6));
        await PutAsync(id, 0, 0, [1, 2, 3]);

        var repeat = await PutAsync(id, 0, 0, [1, 2, 3]);
        Assert.Equal((HttpStatusCode.Conflict, 3L), (repeat.Status, repeat.State!.Offset));

        await PutAsync(id, 0, 3, [4, 5, 6]);
        var repeatLast = await PutAsync(id, 0, 3, [4, 5, 6]);
        Assert.True(repeatLast.State!.Done);
        Assert.Equal([1, 2, 3, 4, 5, 6], File.ReadAllBytes(Inbox("a.bin")));
        Assert.Single(_finished);
    }

    [Fact]
    public async Task Cancelled_upload_leaves_no_partial_file()
    {
        var id = await StartAsync(("done.bin", 1), ("half.bin", 6));
        await PutAsync(id, 0, 0, [7]);
        await PutAsync(id, 1, 0, [1, 2, 3]);

        await _phone.PostAsync($"api/uploads/{id}/cancel", null);

        Assert.Equal(HttpStatusCode.Gone, (await PutAsync(id, 1, 3, [4, 5, 6])).Status);
        Assert.NotNull(Assert.Single(_finished));
        Assert.Equal([Inbox("done.bin")], Directory.GetFileSystemEntries(InboxFolder));
    }

    [Fact]
    public async Task Unreadable_file_is_skipped_and_reported()
    {
        var id = await StartAsync(("cloud.jpg", 5), ("ok.jpg", 1));
        await _phone.PostAsync($"api/uploads/{id}/skip/0", null);
        await PutAsync(id, 1, 0, [9]);

        Assert.Contains("cloud.jpg", Assert.Single(_finished)!.Message);
        Assert.Equal([Inbox("ok.jpg")], Directory.GetFileSystemEntries(InboxFolder));
    }

    [Theory]
    [InlineData("../../evil.txt")]
    [InlineData("C:\\evil.txt")]
    [InlineData("..")]
    [InlineData("NUL")]
    [InlineData("")]
    public async Task Hostile_names_stay_inside_the_inbox(string name)
    {
        var id = await StartAsync((name, 1));
        Assert.True((await PutAsync(id, 0, 0, [1])).State!.Done);
        Assert.Single(Directory.GetFiles(InboxFolder));
        Assert.Equal([InboxFolder], Directory.GetFileSystemEntries(_base));
    }

    [Fact]
    public async Task Nothing_is_written_before_the_user_accepts()
    {
        PhoneUpload? offered = null;
        _decide = upload => { offered = upload; return Task.CompletedTask; };
        var id = await StartAsync(("a.bin", 3));

        Assert.True((await StateAsync(id)).Waiting);
        var early = await PutAsync(id, 0, 0, [1, 2, 3]);
        Assert.Equal((HttpStatusCode.Conflict, 0L, true), (early.Status, early.State!.Offset, early.State.Waiting));
        Assert.False(Directory.Exists(InboxFolder));

        await offered!.AcceptAsync(InboxFolder);
        Assert.False((await StateAsync(id)).Waiting);
        Assert.True((await PutAsync(id, 0, 0, [1, 2, 3])).State!.Done);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Inbox("a.bin")));
    }

    [Fact]
    public async Task Previews_reach_the_user_before_accepting()
    {
        PhoneUpload? offered = null;
        _decide = upload => { offered = upload; return Task.CompletedTask; };
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 9];
        await _phone.PostAsJsonAsync("api/uploads",
            new { files = new[] { new { name = "a.jpg", size = 1, modified = 0 } }, previews = new[] { jpeg, [1, 2, 3, 4] } });
        Assert.Equal([jpeg], offered!.Previews);
        Assert.False(Directory.Exists(InboxFolder));
    }

    [Fact]
    public async Task Declined_upload_tells_the_phone_and_writes_nothing()
    {
        _decide = upload => upload.DeclineAsync();
        var id = await StartAsync(("a.bin", 3));

        Assert.Contains("từ chối", (await StateAsync(id)).Error);
        Assert.Equal(HttpStatusCode.Gone, (await PutAsync(id, 0, 0, [1, 2, 3])).Status);
        Assert.NotNull(Assert.Single(_finished));
        Assert.False(Directory.Exists(InboxFolder));
    }

    [Fact]
    public async Task Upload_larger_than_the_disk_is_refused()
    {
        var id = await StartAsync(("x", long.MaxValue));

        Assert.Contains("không đủ chỗ", (await StateAsync(id)).Error);
        Assert.Empty(Directory.GetFileSystemEntries(InboxFolder));
    }

    private async Task<State> StateAsync(string id) => (await _phone.GetFromJsonAsync<State>($"api/uploads/{id}"))!;

    [Fact]
    public async Task Shared_file_downloads_byte_identical_and_can_resume()
    {
        var share = ShareFolder(out var content);
        var listing = await _phone.GetStringAsync("api/shares");
        Assert.Contains("b.txt", listing);
        var id = share.Files.Single(f => f.Entry.Path.EndsWith(".jpg")).Id;

        var response = await _phone.GetAsync($"files/1/{id}");
        Assert.Equal(content, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("ảnh 1.jpg", response.Content.Headers.ContentDisposition.FileNameStar);

        using var resume = new HttpRequestMessage(HttpMethod.Get, $"files/1/{id}") { Headers = { Range = new RangeHeaderValue(100_000, null) } };
        var rest = await _phone.SendAsync(resume);
        Assert.Equal(HttpStatusCode.PartialContent, rest.StatusCode);
        Assert.Equal(content[100_000..], await rest.Content.ReadAsByteArrayAsync());
        await WaitUntilAsync(() => share.DownloadedCount == 1);

        share.Stop();
        Assert.Equal(HttpStatusCode.NotFound, (await _phone.GetAsync($"files/1/{id}")).StatusCode);
    }

    [Fact]
    public async Task Open_page_makes_the_phone_selectable_and_a_targeted_share_stays_private()
    {
        Assert.Empty(_server.Visitors);
        _phone.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Linux; Android 15; K) Chrome/140.0");
        await _phone.GetAsync("api/shares");
        Assert.Equal(new PhoneVisitor(IPAddress.Loopback, "Điện thoại Android"), Assert.Single(_server.Visitors));

        var file = Path.Combine(_base, "riêng.txt");
        File.WriteAllText(file, "x");
        _server.Share(SendPlan.Build([file]), IPAddress.Parse("192.168.1.99"));
        Assert.DoesNotContain("ri", (await _phone.GetStringAsync("api/shares")).Split("shares")[1]);
        Assert.Equal(HttpStatusCode.NotFound, (await _phone.GetAsync("files/1/0")).StatusCode);

        _server.Share(SendPlan.Build([file]), IPAddress.Loopback);
        Assert.Equal("x", await _phone.GetStringAsync("files/2/0"));
    }

    [Fact]
    public async Task Zip_holds_every_file_unchanged()
    {
        var share = ShareFolder(out var content);

        using var zip = new ZipArchive(new MemoryStream(await _phone.GetByteArrayAsync("files/1/all.zip")));

        using var photo = new MemoryStream();
        await using (var entry = zip.GetEntry("gốc/ảnh 1.jpg")!.Open()) await entry.CopyToAsync(photo);
        Assert.Equal(content, photo.ToArray());
        Assert.NotNull(zip.GetEntry("gốc/b.txt"));
        Assert.NotNull(zip.GetEntry("gốc/rỗng/"));
        await WaitUntilAsync(() => share.DownloadedCount == 2);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }
}
