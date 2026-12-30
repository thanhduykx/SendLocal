using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SendLocal.Core;
using SendLocal.Web;

namespace SendLocal.App;

public sealed record PickedItem(string Path)
{
    public string Name => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;
    public string Icon => Directory.Exists(Path) ? "\uE8B7" : "\uE8A5";
}

public sealed partial class MainViewModel : ObservableObject, IIncomingHandler, IPhoneHandler, IAsyncDisposable
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DeviceIdentity _identity = DeviceIdentity.Create();
    private readonly FileReceiver _receiver;
    private readonly PeerDiscovery? _discovery;
    private readonly DispatcherTimer _refresh;
    private readonly Dictionary<IncomingTransfer, TransferViewModel> _incoming = [];
    private readonly Dictionary<PhoneUpload, TransferViewModel> _phoneUploads = [];
    private CancellationTokenSource _scan = new();
    private Task<PhoneServer>? _phone;
    private string? _phoneKey;
    // Read by web requests on background threads.
    private volatile string _phoneDeviceName = "";

    public MainViewModel()
    {
        var settings = AppSettings.Load();
        DeviceName = settings.DeviceName;
        InboxFolder = settings.InboxFolder;
        _phoneKey = settings.PhoneKey;

        _receiver = new FileReceiver(_identity, this);
        try
        {
            _discovery = new PeerDiscovery(_identity.Id, DeviceName, _receiver.Port);
            _discovery.PeersChanged += () => _dispatcher.InvokeAsync(RefreshTargets);
        }
        catch (SocketException)
        {
            Notice = "Không tự tìm được máy khác (cổng UDP 47820 đang bị chiếm). Vẫn gửi được bằng cách nhập IP.";
        }

        _refresh = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Tick(), _dispatcher);
        Tick();
        // A phone that was connected before has the address saved, so the page must be there without any click.
        if (_phoneKey is not null) _ = GetPhoneServerAsync();
    }

    /// <summary>Raised when an offer needs the user's attention.</summary>
    public event Action? AttentionNeeded;

    /// <summary>Raised when the QR code for phones should be shown.</summary>
    public event Action<PhoneViewModel>? PhonePageRequested;

    public ObservableCollection<SendTarget> Targets { get; } = [];
    public ObservableCollection<PickedItem> Items { get; } = [];
    public ObservableCollection<TransferViewModel> Transfers { get; } = [];
    public bool HasActiveTransfers => Transfers.Any(t => t.IsActive);

    [ObservableProperty] public partial string DeviceName { get; set; }
    [ObservableProperty] public partial string InboxFolder { get; private set; }
    [ObservableProperty] public partial string OwnAddress { get; private set; } = "";
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial string Notice { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial SendTarget? SelectedTarget { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string ManualAddress { get; set; } = "";

    partial void OnDeviceNameChanged(string value)
    {
        _phoneDeviceName = EffectiveName(value);
        if (_discovery is null || EffectiveName(value) is not { } name) return;
        _discovery.DeviceName = name;
        SaveSettings();
    }

    partial void OnSelectedTargetChanged(SendTarget? value)
    {
        if (value is not null) ManualAddress = "";
    }

    partial void OnManualAddressChanged(string value)
    {
        if (value.Length > 0) SelectedTarget = null;
    }

    private static string EffectiveName(string value) =>
        string.IsNullOrWhiteSpace(value) ? Environment.MachineName : value.Trim();

    private void SaveSettings()
    {
        try { new AppSettings(EffectiveName(DeviceName), InboxFolder, _phoneKey).Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = $"Không lưu được cài đặt: {ex.Message}";
        }
    }

    private int _ticks;

    private void Tick()
    {
        foreach (var transfer in Transfers) transfer.Refresh();
        RefreshTargets();
        if (_ticks++ % 25 != 0) return;
        var addresses = string.Join(", ", LocalNetwork.GetAddresses());
        var port = _receiver.Port == FileReceiver.DefaultPort ? "" : $" (cổng {_receiver.Port})";
        OwnAddress = addresses.Length == 0 ? "Chưa kết nối mạng" : addresses + port;
    }

    private void RefreshTargets()
    {
        SendTarget[] found = [
            .. (_discovery?.Peers ?? []).Select(p => new PcTarget(p)),
            .. (PhoneServerIfRunning?.Visitors ?? []).Select(v => new PhoneTarget(v))];
        if (found.SequenceEqual(Targets)) return; // Rebuilding would disturb the list while the user is choosing.

        var selectedId = SelectedTarget?.Id;
        Targets.Clear();
        foreach (var target in found) Targets.Add(target);
        SelectedTarget = Targets.FirstOrDefault(t => t.Id == selectedId)
            ?? (Targets.Count == 1 && ManualAddress.Length == 0 ? Targets[0] : null);
    }

    // ---- Choosing what to send ----

    public void AddPaths(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            if (!Items.Any(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)))
                Items.Add(new PickedItem(path));
        _ = UpdateSummaryAsync();
    }

    [RelayCommand]
    private void AddFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Chọn file để gửi", DereferenceLinks = false };
        if (dialog.ShowDialog() == true) AddPaths(dialog.FileNames);
    }

    [RelayCommand]
    private void AddFolder()
    {
        var dialog = new OpenFolderDialog { Multiselect = true, Title = "Chọn thư mục để gửi" };
        if (dialog.ShowDialog() == true) AddPaths(dialog.FolderNames);
    }

    [RelayCommand]
    private void Remove(PickedItem item)
    {
        Items.Remove(item);
        _ = UpdateSummaryAsync();
    }

    [RelayCommand]
    private void Clear()
    {
        Items.Clear();
        _ = UpdateSummaryAsync();
    }

    private async Task UpdateSummaryAsync()
    {
        SendCommand.NotifyCanExecuteChanged();
        SendToPhoneCommand.NotifyCanExecuteChanged();
        await _scan.CancelAsync();
        _scan = new CancellationTokenSource();
        var token = _scan.Token;
        if (Items.Count == 0) { Summary = ""; return; }

        Summary = "Đang đếm…";
        try
        {
            var paths = Items.Select(i => i.Path).ToArray();
            var plan = await Task.Run(() => SendPlan.Build(paths, token), token);
            if (token.IsCancellationRequested) return;
            Summary = TransferViewModel.Describe(plan.FileCount, plan.TotalBytes)
                + (plan.SkippedLinks > 0 ? $" · bỏ qua {plan.SkippedLinks} liên kết (symlink/junction)" : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Summary = TransferException.Describe(ex);
        }
    }

    // ---- Sending ----

    private bool CanSend() => Items.Count > 0 && (SelectedTarget is not null || ManualAddress.Trim().Length > 0);

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        Notice = "";
        if (SelectedTarget is PhoneTarget { Visitor: var phone })
        {
            await ShareWithPhonesAsync(phone);
            return;
        }
        if (ResolveTarget() is not var (endPoint, id, name))
        {
            Notice = "Địa chỉ IP không hợp lệ. Ví dụ: 192.168.1.20";
            return;
        }

        if (await TakePlanAsync() is { } plan) _ = RunSendAsync(endPoint, id, name, plan);
    }

    /// <summary>Scans the chosen items and empties the list, or explains why that failed and returns null.</summary>
    private async Task<SendPlan?> TakePlanAsync()
    {
        try
        {
            var paths = Items.Select(i => i.Path).ToArray();
            var plan = await Task.Run(() => SendPlan.Build(paths));
            Items.Clear();
            _ = UpdateSummaryAsync();
            return plan;
        }
        catch (Exception ex)
        {
            Notice = TransferException.Describe(ex);
            return null;
        }
    }

    private (IPEndPoint EndPoint, string? Id, string Name)? ResolveTarget()
    {
        if (SelectedTarget is PcTarget { Peer: var peer }) return (peer.EndPoint, peer.Id, peer.Name);
        if (!IPEndPoint.TryParse(ManualAddress.Trim(), out var parsed) || parsed.AddressFamily != AddressFamily.InterNetwork)
            return null;
        if (parsed.Port == 0) parsed.Port = FileReceiver.DefaultPort;
        return (parsed, null, parsed.Address.ToString());
    }

    private async Task RunSendAsync(IPEndPoint endPoint, string? id, string name, SendPlan plan)
    {
        using var cts = new CancellationTokenSource();
        var progress = new TransferProgress();
        var finished = false;
        var card = TransferViewModel.Outgoing(name, plan, progress, () => { if (!finished) cts.Cancel(); });
        Show(card);

        string? error = null;
        try
        {
            var sender = new FileSender(EffectiveName(DeviceName));
            var previews = await PreviewImages.CreateAsync(plan);
            await Task.Run(() => sender.SendAsync(endPoint, id, plan, progress, cts.Token, previews));
        }
        catch (Exception) when (cts.IsCancellationRequested)
        {
            error = "Bạn đã hủy.";
        }
        catch (Exception ex)
        {
            error = TransferException.Describe(ex);
        }
        finished = true;
        Finish(card, error);
    }

    // ---- Receiving (called on background threads) ----

    async Task<string?> IIncomingHandler.DecideAsync(IncomingTransfer transfer, CancellationToken ct)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var folder = await _dispatcher.InvokeAsync(() =>
        {
            var card = TransferViewModel.Incoming(transfer, decision);
            card.Accepted(InboxFolder);
            _incoming[transfer] = card;
            Show(card);
            AttentionNeeded?.Invoke();
            return InboxFolder;
        });
        return await decision.Task.WaitAsync(ct) ? folder : null;
    }

    void IIncomingHandler.Finished(IncomingTransfer transfer, Exception? error)
    {
        var cancelled = error is not null && transfer.IsCancelled;
        var message = cancelled ? "Bạn đã hủy." : error is null ? null : TransferException.Describe(error);
        _dispatcher.InvokeAsync(() =>
        {
            if (_incoming.Remove(transfer, out var card)) Finish(card, message);
        });
    }

    // ---- Phones ----

    private PhoneServer? PhoneServerIfRunning => _phone is { IsCompletedSuccessfully: true } ? _phone.Result : null;

    /// <summary>The web server never runs for someone who has not asked for the phone page at least once.</summary>
    private async Task<PhoneServer?> GetPhoneServerAsync()
    {
        if (_phoneKey is null)
        {
            _phoneKey = PhoneServer.CreateKey();
            SaveSettings();
        }
        try
        {
            var key = _phoneKey;
            return await (_phone ??= Task.Run(() => PhoneServer.StartAsync(this, key)));
        }
        catch (Exception ex)
        {
            _phone = null;
            Notice = $"Không mở được trang cho điện thoại: {ex.Message}";
            return null;
        }
    }

    [RelayCommand]
    private async Task OpenPhonePageAsync()
    {
        Notice = "";
        if (await GetPhoneServerAsync() is { } server) PhonePageRequested?.Invoke(new PhoneViewModel(server, SavePhoneKey));
    }

    [RelayCommand(CanExecute = nameof(CanSendToPhone))]
    private Task SendToPhoneAsync() => ShareWithPhonesAsync(null);

    /// <summary>Puts the files on the web page, for one phone or (null) for every phone that opens it.</summary>
    private async Task ShareWithPhonesAsync(PhoneVisitor? phone)
    {
        Notice = "";
        if (await GetPhoneServerAsync() is not { } server || await TakePlanAsync() is not { } plan) return;
        if (plan.FileCount == 0)
        {
            Notice = "Không có file nào để gửi.";
            return;
        }

        var share = server.Share(plan, phone?.Address);
        TransferViewModel? card = null;
        card = TransferViewModel.ForPhone(share, phone is null ? null : $"{phone.Name} ({phone.Address})", () =>
        {
            share.Stop();
            if (card is { IsActive: true }) Finish(card, null, "Đã ngừng chia sẻ.");
        });
        Show(card);
        if (server.Visitors.Count == 0) PhonePageRequested?.Invoke(new PhoneViewModel(server, SavePhoneKey));
    }

    private void SavePhoneKey(string key)
    {
        _phoneKey = key;
        SaveSettings();
    }

    private bool CanSendToPhone() => Items.Count > 0;

    string IPhoneHandler.DeviceName => _phoneDeviceName;

    void IPhoneHandler.UploadOffered(PhoneUpload upload) => _dispatcher.InvokeAsync(async () =>
    {
        var decision = new TaskCompletionSource<bool>();
        var card = TransferViewModel.FromPhone(upload, decision);
        _phoneUploads[upload] = card;
        Show(card);
        AttentionNeeded?.Invoke();

        if (!await decision.Task)
        {
            await upload.DeclineAsync();
            return;
        }
        card.Accepted(InboxFolder);
        await upload.AcceptAsync(InboxFolder);
    });

    void IPhoneHandler.UploadFinished(PhoneUpload upload, Exception? error) => _dispatcher.InvokeAsync(() =>
    {
        if (_phoneUploads.Remove(upload, out var card))
            Finish(card, error is null ? null : TransferException.Describe(error), "Hoàn tất – mọi file khớp SHA-256 với file điện thoại đã gửi.");
    });

    // ---- Transfer list ----

    private void Show(TransferViewModel card)
    {
        Transfers.Insert(0, card);
        SleepBlocker.Set(true);
    }

    private void Finish(TransferViewModel card, string? error, string? success = null)
    {
        if (success is null) card.Finish(error);
        else card.Finish(error, success);
        SleepBlocker.Set(HasActiveTransfers);
    }

    [RelayCommand]
    private void Dismiss(TransferViewModel card)
    {
        if (card.IsFinished) Transfers.Remove(card);
    }

    // ---- Inbox ----

    [RelayCommand]
    private void OpenInbox()
    {
        try { Shell.OpenFolder(InboxFolder); }
        catch (Exception ex) { Notice = $"Không mở được thư mục: {ex.Message}"; }
    }

    [RelayCommand]
    private void ChangeInbox()
    {
        var dialog = new OpenFolderDialog { Title = "Chọn nơi lưu file nhận được" };
        if (dialog.ShowDialog() != true) return;
        InboxFolder = dialog.FolderName;
        SaveSettings();
    }

    public async ValueTask DisposeAsync()
    {
        _refresh.Stop();
        if (PhoneServerIfRunning is { } phone) await phone.DisposeAsync().ConfigureAwait(false);
        if (_discovery is not null) await _discovery.DisposeAsync().ConfigureAwait(false);
        await _receiver.DisposeAsync().ConfigureAwait(false);
        _identity.Dispose();
    }
}
