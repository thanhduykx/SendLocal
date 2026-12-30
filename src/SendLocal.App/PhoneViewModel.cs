using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;
using SendLocal.Core;
using SendLocal.Web;

namespace SendLocal.App;

public sealed record AddressChoice(LocalAddress Address)
{
    public override string ToString() => $"{Address.Address} ({Address.NetworkName})";
}

/// <summary>The QR code and link a phone uses to open the page.</summary>
public sealed partial class PhoneViewModel : ObservableObject
{
    private readonly PhoneServer _server;

    private readonly Action<string> _saveKey;

    public PhoneViewModel(PhoneServer server, Action<string> saveKey)
    {
        _saveKey = saveKey;
        _server = server;
        Choices = [.. LocalNetwork.GetReachableAddresses().Select(a => new AddressChoice(a))];
        Selected = Choices.FirstOrDefault();
    }

    public IReadOnlyList<AddressChoice> Choices { get; }
    public bool HasNetwork => Choices.Count > 0;
    public bool HasSeveralNetworks => Choices.Count > 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Url), nameof(QrCode))]
    public partial AddressChoice? Selected { get; set; }

    public string Url => Selected is null ? "" : _server.GetUrl(Selected.Address.Address);
    public string PortWarning => _server.Port == PhoneServer.DefaultPort
        ? ""
        : $"Cổng {PhoneServer.DefaultPort} đang bị chương trình khác dùng, nên địa chỉ này chỉ đúng đến khi đóng SendLocal.";

    [RelayCommand]
    private void ReplaceKey()
    {
        var key = PhoneServer.CreateKey();
        _server.ReplaceKey(key);
        _saveKey(key);
        OnPropertyChanged(nameof(Url));
        OnPropertyChanged(nameof(QrCode));
    }

    public BitmapSource? QrCode => Selected is null ? null : DrawQrCode(Url);

    private static BitmapImage DrawQrCode(string text)
    {
        using var data = QRCodeGenerator.GenerateQrCode(text, QRCodeGenerator.ECCLevel.M);
        using var code = new PngByteQRCode(data);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(code.GetGraphic(12));
        image.EndInit();
        image.Freeze();
        return image;
    }
}
