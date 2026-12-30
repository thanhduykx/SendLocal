using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SendLocal.Core;

/// <summary>
/// A self-signed certificate created for each run. Its SHA-256 is the device id announced on the network,
/// so a sender can check that it reached the device the user picked.
/// </summary>
public sealed class DeviceIdentity : IDisposable
{
    private DeviceIdentity(X509Certificate2 certificate)
    {
        Certificate = certificate;
        Id = GetId(certificate);
    }

    public X509Certificate2 Certificate { get; }
    public string Id { get; }

    public static DeviceIdentity Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=SendLocal", key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        using var ephemeral = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));
        // Schannel cannot use an ephemeral key directly; round-tripping through PKCS#12 gives it a usable one.
        return new DeviceIdentity(X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pkcs12), null));
    }

    public static string GetId(X509Certificate certificate) =>
        certificate.GetCertHashString(HashAlgorithmName.SHA256);

    public void Dispose() => Certificate.Dispose();
}
