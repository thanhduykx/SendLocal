using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using SendLocal.Core;

namespace SendLocal.Tests;

public sealed class TransferTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("sendlocal-test-").FullName;
    private readonly string _source;
    private readonly string _inbox;
    private readonly DeviceIdentity _identity = DeviceIdentity.Create();

    public TransferTests()
    {
        _source = Directory.CreateDirectory(Path.Combine(_base, "source")).FullName;
        _inbox = Path.Combine(_base, "inbox");
    }

    public void Dispose()
    {
        _identity.Dispose();
        Directory.Delete(_base, recursive: true);
    }

    private sealed class Handler(Func<CancellationToken, Task<string?>> decide) : IIncomingHandler
    {
        public Handler(string? folder) : this(_ => Task.FromResult(folder)) { }
        public TaskCompletionSource<Exception?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IncomingTransfer> Offered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string?> DecideAsync(IncomingTransfer transfer, CancellationToken ct)
        {
            Offered.TrySetResult(transfer);
            return decide(ct);
        }
        public void Finished(IncomingTransfer transfer, Exception? error) => Done.TrySetResult(error);
    }

    private string AddFile(string relative, int size)
    {
        var path = Path.Combine(_source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(size));
        return path;
    }

    private Task SendAsync(FileReceiver receiver, SendPlan plan, string? id = null, CancellationToken ct = default) =>
        new FileSender("Máy gửi").SendAsync(
            new IPEndPoint(IPAddress.Loopback, receiver.Port), id ?? _identity.Id, plan, new TransferProgress(), ct);

    private static void AssertSameFile(string expected, string actual)
    {
        Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
        Assert.Equal(File.GetLastWriteTimeUtc(expected), File.GetLastWriteTimeUtc(actual));
        Assert.Equal(File.GetCreationTimeUtc(expected), File.GetCreationTimeUtc(actual));
    }

    private void AssertNoStagingLeft() =>
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(_inbox), p => Path.GetFileName(p).StartsWith(".sendlocal-"));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1024 * 1024 - 1)]
    [InlineData(1024 * 1024)]
    [InlineData(1024 * 1024 + 1)]
    [InlineData(20_000_003)]
    public async Task File_arrives_byte_identical_with_timestamps(int size)
    {
        var file = AddFile("ảnh gốc 📷.raw", size);
        File.SetLastWriteTimeUtc(file, new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc).AddTicks(1234567));
        File.SetCreationTimeUtc(file, new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var handler = new Handler(_inbox);
        await using var receiver = new FileReceiver(_identity, handler, 0);

        await SendAsync(receiver, SendPlan.Build([file]));

        Assert.Null(await handler.Done.Task);
        AssertSameFile(file, Path.Combine(_inbox, "ảnh gốc 📷.raw"));
        AssertNoStagingLeft();
    }

    [Fact]
    public async Task Folder_keeps_structure_hidden_files_and_empty_folders()
    {
        var visible = AddFile(@"album\2024\a.jpg", 5000);
        var hidden = AddFile(@"album\.hidden", 300);
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        Directory.CreateDirectory(Path.Combine(_source, "album", "trống"));
        var handler = new Handler(_inbox);
        await using var receiver = new FileReceiver(_identity, handler, 0);

        await SendAsync(receiver, SendPlan.Build([Path.Combine(_source, "album")]));

        Assert.Null(await handler.Done.Task);
        AssertSameFile(visible, Path.Combine(_inbox, "album", "2024", "a.jpg"));
        AssertSameFile(hidden, Path.Combine(_inbox, "album", ".hidden"));
        Assert.True(Directory.Exists(Path.Combine(_inbox, "album", "trống")));
    }

    [Fact]
    public async Task Existing_files_and_folders_are_never_overwritten()
    {
        var file = AddFile("a.txt", 10);
        AddFile(@"dir\b.txt", 20);
        string[] picks = [file, Path.Combine(_source, "dir")];
        await using (var receiver = new FileReceiver(_identity, new Handler(_inbox), 0))
        {
            await SendAsync(receiver, SendPlan.Build(picks));
            await SendAsync(receiver, SendPlan.Build(picks));
        }

        foreach (var name in new[] { "a.txt", "a (1).txt" }) AssertSameFile(file, Path.Combine(_inbox, name));
        Assert.True(File.Exists(Path.Combine(_inbox, "dir", "b.txt")));
        Assert.True(File.Exists(Path.Combine(_inbox, "dir (1)", "b.txt")));
    }

    [Fact]
    public async Task Same_name_from_two_folders_sends_both()
    {
        var one = AddFile(@"x\same.jpg", 100);
        var two = AddFile(@"y\same.jpg", 200);
        var handler = new Handler(_inbox);
        await using var receiver = new FileReceiver(_identity, handler, 0);

        await SendAsync(receiver, SendPlan.Build([one, two]));

        AssertSameFile(one, Path.Combine(_inbox, "same.jpg"));
        AssertSameFile(two, Path.Combine(_inbox, "same (1).jpg"));
    }

    [Fact]
    public async Task Slow_decision_still_transfers()
    {
        var file = AddFile("a.bin", 5000);
        var handler = new Handler(async ct => { await Task.Delay(1500, ct); return _inbox; });
        await using var receiver = new FileReceiver(_identity, handler, 0);

        await SendAsync(receiver, SendPlan.Build([file]));

        Assert.Null(await handler.Done.Task);
        AssertSameFile(file, Path.Combine(_inbox, "a.bin"));
    }

    [Fact]
    public async Task Declined_offer_writes_nothing()
    {
        var handler = new Handler((string?)null);
        await using var receiver = new FileReceiver(_identity, handler, 0);

        await Assert.ThrowsAsync<TransferException>(() => SendAsync(receiver, SendPlan.Build([AddFile("a.bin", 10)])));

        Assert.NotNull(await handler.Done.Task);
        Assert.False(Directory.Exists(_inbox));
    }

    [Fact]
    public async Task Sender_cancelling_before_the_answer_withdraws_the_offer()
    {
        var handler = new Handler(async ct => { await Task.Delay(Timeout.Infinite, ct); return null; });
        await using var receiver = new FileReceiver(_identity, handler, 0);
        using var cts = new CancellationTokenSource();

        var send = SendAsync(receiver, SendPlan.Build([AddFile("a.bin", 10)]), ct: cts.Token);
        await handler.Offered.Task;
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.NotNull(await handler.Done.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Wrong_device_is_refused_before_anything_is_sent()
    {
        var handler = new Handler(_inbox);
        await using var receiver = new FileReceiver(_identity, handler, 0);

        await Assert.ThrowsAnyAsync<Exception>(
            () => SendAsync(receiver, SendPlan.Build([AddFile("a.bin", 10)]), id: new string('0', 64)));

        Assert.False(handler.Offered.Task.IsCompleted);
    }

    [Fact]
    public async Task File_changed_after_planning_is_an_error_not_a_silent_truncation()
    {
        var file = AddFile("a.bin", 100);
        var plan = SendPlan.Build([file]);
        File.WriteAllBytes(file, new byte[50]);
        var handler = new Handler(_inbox);
        await using var receiver = new FileReceiver(_identity, handler, 0);

        await Assert.ThrowsAsync<TransferException>(() => SendAsync(receiver, plan));

        Assert.NotNull(await handler.Done.Task);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_inbox));
    }

    [Fact]
    public async Task Corrupted_file_is_discarded_and_reported()
    {
        var handler = new Handler(_inbox);
        await using var receiver = new FileReceiver(_identity, handler, 0);
        using var raw = await OfferRawAsync(receiver, new FileEntry("bad.bin", 4, default, default, false));
        Assert.True((await Protocol.ReadMessageAsync<Reply>(raw, 1000, default)).Ok);

        await raw.WriteAsync(new byte[] { 1, 2, 3, 4 });
        await raw.WriteAsync(SHA256.HashData([1, 2, 3, 5]));

        Assert.False((await Protocol.ReadMessageAsync<Reply>(raw, 1000, default)).Ok);
        Assert.NotNull(await handler.Done.Task);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_inbox));
    }

    [Fact]
    public async Task Dropped_connection_leaves_no_partial_file()
    {
        var handler = new Handler(_inbox);
        await using var receiver = new FileReceiver(_identity, handler, 0);
        using (var raw = await OfferRawAsync(receiver, new FileEntry("half.bin", 1000, default, default, false)))
        {
            await Protocol.ReadMessageAsync<Reply>(raw, 1000, default);
            await raw.WriteAsync(new byte[500]);
        }

        Assert.NotNull(await handler.Done.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_inbox));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("ok/../../evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("a\\..\\evil.txt")]
    [InlineData("file.txt:stream")]
    [InlineData("NUL")]
    [InlineData("trailing.")]
    [InlineData("")]
    public async Task Malicious_paths_are_rejected_without_asking_the_user(string path)
    {
        var handler = new Handler(_inbox);
        await using var receiver = new FileReceiver(_identity, handler, 0);
        using var raw = await OfferRawAsync(receiver, new FileEntry(path, 1, default, default, false));

        Assert.False((await Protocol.ReadMessageAsync<Reply>(raw, 1000, default)).Ok);
        Assert.False(handler.Offered.Task.IsCompleted);
    }

    [Fact]
    public async Task Offer_larger_than_the_disk_is_refused()
    {
        var handler = new Handler(_inbox);
        await using var receiver = new FileReceiver(_identity, handler, 0);
        using var raw = await OfferRawAsync(receiver, new FileEntry("huge", long.MaxValue, default, default, false));

        Assert.False((await Protocol.ReadMessageAsync<Reply>(raw, 1000, default)).Ok);
        Assert.NotNull(await handler.Done.Task);
    }

    private static async Task<SslStream> OfferRawAsync(FileReceiver receiver, FileEntry entry)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, receiver.Port);
        var stream = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
        await stream.AuthenticateAsClientAsync("SendLocal");
        await Protocol.WriteMessageAsync(stream, new Offer(Protocol.Version, "raw", [entry]), default);
        return stream;
    }
}
