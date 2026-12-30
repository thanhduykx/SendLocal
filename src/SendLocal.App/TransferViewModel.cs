using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SendLocal.Core;
using SendLocal.Web;

namespace SendLocal.App;

public enum TransferState { Waiting, Running, Succeeded, Failed }

/// <summary>One card in the transfer list, for either direction.</summary>
public sealed partial class TransferViewModel : ObservableObject
{
    private readonly TransferProgress _progress;
    private readonly Action _cancel;
    private readonly TaskCompletionSource<bool>? _decision;
    private readonly long _totalBytes;
    private readonly Stopwatch _clock = new();
    private double _speed;
    private long _lastBytes;
    private TimeSpan _lastSample;

    private TransferViewModel(
        string title, string summary, long totalBytes, TransferProgress progress, Action cancel,
        TaskCompletionSource<bool>? decision)
    {
        Title = title;
        Summary = summary;
        _totalBytes = totalBytes;
        _progress = progress;
        _cancel = cancel;
        _decision = decision;
        Status = decision is null ? "Đang chờ máy nhận đồng ý…" : "Bạn có muốn nhận không?";
    }

    public static TransferViewModel Outgoing(string peer, SendPlan plan, TransferProgress progress, Action cancel) =>
        new($"Gửi tới {peer}", Describe(plan.FileCount, plan.TotalBytes), plan.TotalBytes, progress, cancel, null);

    public static TransferViewModel Incoming(IncomingTransfer transfer, TaskCompletionSource<bool> decision)
    {
        var names = transfer.Entries.Select(e => e.Path.Split('/')[0]).Distinct().Take(4).ToList();
        var preview = string.Join(", ", names.Take(3)) + (names.Count > 3 ? "…" : "");
        return new($"Nhận từ {transfer.SenderName} ({transfer.Address})",
            $"{Describe(transfer.FileCount, transfer.TotalBytes)} · {preview}",
            transfer.TotalBytes, transfer.Progress, transfer.Cancel, decision)
        { Previews = PreviewImages.Decode(transfer.Previews) };
    }

    public static TransferViewModel FromPhone(PhoneUpload upload, TaskCompletionSource<bool> decision)
    {
        var names = upload.Files.Take(3).Select(f => f.Name);
        var preview = string.Join(", ", names) + (upload.Files.Count > 3 ? "…" : "");
        return new($"Nhận từ {upload.Sender.Name} ({upload.Sender.Address})", $"{Describe(upload.Files.Count, upload.TotalBytes)} · {preview}",
            upload.TotalBytes, upload.Progress, upload.Cancel, decision)
        { Previews = PreviewImages.Decode(upload.Previews) };
    }

    /// <summary>Stays active until the user stops sharing; its progress counts downloaded files, not bytes.</summary>
    public static TransferViewModel ForPhone(PhoneShare share, string? phone, Action stop) =>
        new(phone is null ? "Cho điện thoại tải" : $"Gửi tới {phone}", Describe(share.Plan.FileCount, share.Plan.TotalBytes), 0, new TransferProgress(), stop, null)
        { _share = share, CancelText = "Ngừng chia sẻ" };

    private PhoneShare? _share;

    public string CancelText { get; private init; } = "Hủy";
    public IReadOnlyList<BitmapSource> Previews { get; private init; } = [];
    public string Title { get; }
    public string Summary { get; }
    public string? SavedTo { get; private set; }

    [ObservableProperty] public partial string Status { get; private set; }
    [ObservableProperty] public partial double Percent { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAnswer), nameof(CanCancel), nameof(IsActive), nameof(IsFinished), nameof(IsFailed), nameof(CanOpen))]
    public partial TransferState State { get; private set; } = TransferState.Waiting;

    public bool NeedsAnswer => State == TransferState.Waiting && _decision is { Task.IsCompleted: false };
    public bool IsActive => State is TransferState.Waiting or TransferState.Running;
    public bool CanCancel => IsActive && !NeedsAnswer;
    public bool IsFinished => !IsActive;
    public bool IsFailed => State == TransferState.Failed;
    public bool CanOpen => State == TransferState.Succeeded && SavedTo is not null;

    public static string Describe(int files, long bytes) => $"{files:N0} file · {ByteSize.Format(bytes)}";

    public void Accepted(string folder) => SavedTo = folder;

    /// <summary>Called a few times per second by the window's timer.</summary>
    public void Refresh()
    {
        if (_share is not null)
        {
            RefreshShare(_share);
            return;
        }
        var bytes = _progress.Bytes;
        if (!IsActive || (_progress.CurrentFile.Length == 0 && bytes == 0)) return;
        State = TransferState.Running;
        if (!_clock.IsRunning) _clock.Start();

        var elapsed = _clock.Elapsed - _lastSample;
        if (elapsed.TotalSeconds >= 0.5)
        {
            var current = (bytes - _lastBytes) / elapsed.TotalSeconds;
            _speed = _speed == 0 ? current : _speed * 0.7 + current * 0.3;
            (_lastBytes, _lastSample) = (bytes, _clock.Elapsed);
        }

        Percent = _totalBytes == 0 ? 0 : 100.0 * bytes / _totalBytes;
        if (bytes >= _totalBytes)
        {
            Status = "Đang kiểm tra SHA-256…";
            return;
        }
        var remaining = _speed > 0 ? $" · còn {FormatTime((_totalBytes - bytes) / _speed)}" : "";
        Status = $"{ByteSize.Format(bytes)} / {ByteSize.Format(_totalBytes)} · {ByteSize.Format(_speed)}/s{remaining} · {Path.GetFileName(_progress.CurrentFile)}";
    }

    private void RefreshShare(PhoneShare share)
    {
        if (!IsActive) return;
        var (done, total) = (share.DownloadedCount, share.Plan.FileCount);
        Percent = total == 0 ? 0 : 100.0 * done / total;
        Status = done == 0
            ? "Đã hiện trên trang web, đang chờ bấm tải trên điện thoại…"
            : $"Điện thoại đã tải {done:N0}/{total:N0} file. File vẫn tải được đến khi bạn ngừng chia sẻ.";
    }

    public void Finish(string? error, string success = "Hoàn tất – mọi file khớp SHA-256 với bản gốc.")
    {
        _decision?.TrySetResult(false);
        Status = error ?? success;
        if (error is null) Percent = 100;
        State = error is null ? TransferState.Succeeded : TransferState.Failed;
    }

    [RelayCommand] private void Accept() => Answer(true);
    [RelayCommand] private void Decline() => Answer(false);
    [RelayCommand] private void Cancel() => _cancel();

    [RelayCommand]
    private void Open()
    {
        if (SavedTo is not null) Shell.OpenFolder(SavedTo);
    }

    private void Answer(bool accept)
    {
        if (_decision?.TrySetResult(accept) != true) return;
        Status = accept ? "Đang bắt đầu nhận…" : "Đang từ chối…";
        OnPropertyChanged(nameof(NeedsAnswer));
        OnPropertyChanged(nameof(CanCancel));
    }

    private static string FormatTime(double seconds) => seconds switch
    {
        < 60 => $"{Math.Ceiling(seconds):0} giây",
        < 3600 => $"{seconds / 60:0} phút",
        _ => $"{seconds / 3600:0.#} giờ",
    };
}

internal static class Shell
{
    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        using var process = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }
}
