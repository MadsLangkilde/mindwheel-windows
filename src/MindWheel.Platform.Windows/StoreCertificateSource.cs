using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MindWheel.Client.Phones;

namespace MindWheel.Platform.Windows;

/// <summary>
/// The phones' TLS certificate (engine-host.md, Phones on Windows): made once, ECDSA P-256, CN MindWheel, 10 years, kept
/// in <c>CurrentUser\My</c> with a private key that can't be exported. Phones pin its fingerprint, so it is reused for
/// as long as it is valid.
/// </summary>
public sealed class StoreCertificateSource : ICertificateSource
{
    public const string FriendlyName = "MindWheel phones";
    private X509Certificate2? _cert;

    public X509Certificate2 GetOrCreate()
    {
        if (_cert is not null) return _cert;
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        var now = DateTime.Now;
        var existing = store.Certificates
            .Find(X509FindType.FindBySubjectDistinguishedName, PhoneCertificates.Subject, validOnly: false)
            .Where(c => c.FriendlyName == FriendlyName && c.HasPrivateKey && c.NotBefore <= now && c.NotAfter > now.AddDays(30))
            .OrderByDescending(c => c.NotAfter)
            .FirstOrDefault();
        if (existing is not null) return _cert = existing;

        var key = CngKey.Create(CngAlgorithm.ECDsaP256, "MindWheel-phones-" + Guid.NewGuid().ToString("N"), new CngKeyCreationParameters
        {
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Signing,
            Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
        });
        using var ecdsa = new ECDsaCng(key);
        var cert = PhoneCertificates.CreateSelfSigned(ecdsa);
        cert.FriendlyName = FriendlyName;
        store.Add(cert);
        return _cert = cert;
    }
}
