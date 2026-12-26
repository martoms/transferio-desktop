using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.Versioning;
using System.Text;
namespace Transferio.Trust;

/// <summary>A per-Windows-user, per-LAN identity. This type never installs trust on either device.</summary>
public sealed class TrustIdentity : IDisposable
{
    public X509Certificate2 ServerCertificate { get; }
    private readonly X509Certificate2 root;
    public string RootLabel => root.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
    public string RootFingerprint => string.Join(":", root.GetCertHash(HashAlgorithmName.SHA256).Select(b => b.ToString("X2")));
    public DateTimeOffset ExpiresUtc => new(ServerCertificate.NotAfter.ToUniversalTime());
    private TrustIdentity(X509Certificate2 server, X509Certificate2 authority) => (ServerCertificate,root)=(server,authority);
    public void Dispose() { ServerCertificate.Dispose(); root.Dispose(); }

    /// <summary>Writes only the public DER authority, never replacing an existing file.</summary>
    public void ExportPublicRoot(string path) {
        if (!string.Equals(Path.GetExtension(path),".cer",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a new .cer file for the public certificate.");
        using var output = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(root.RawData);
    }

    private const string ServerAuth = "1.3.6.1.5.5.7.3.1";
    internal static string StorePath(LanEndpoint e,string? directory) {
        if (e.AdapterId == Guid.Empty || e.ProfileId == Guid.Empty || !PrivateLan.IsPrivateV4(e.Address))
            throw new ArgumentException("Select a recognized, private IPv4 network.");
        var dir=directory??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Transferio","identities");
        return Path.Combine(dir,$"{e.AdapterId:N}-{e.ProfileId:N}-{Convert.ToHexString(e.Address.GetAddressBytes())}.bin");
    }

    // Forget does not revoke a trusted root on the phone. Remove that root there separately.
    public static void Forget(LanEndpoint endpoint) => ForgetCore(endpoint,null);
    internal static void ForgetCore(LanEndpoint e,string? dir) {
        PhoneEnrollment.ForgetCore(e,dir);
        File.Delete(StorePath(e,dir));
    }

    // Examine an existing private identity without creating a directory, certificate or listener.
    [SupportedOSPlatform("windows")]
    public static TrustIdentity? OpenExisting(LanEndpoint endpoint) => OpenExistingCore(endpoint,null);
    [SupportedOSPlatform("windows")]
    internal static TrustIdentity? OpenExistingCore(LanEndpoint endpoint,string? directory) {
        var path=StorePath(endpoint,directory);
        return File.Exists(path) ? Load(path,endpoint.Address) : null;
    }

    [SupportedOSPlatform("windows")]
    public static TrustIdentity OpenOrCreate(LanEndpoint endpoint) => OpenCore(endpoint,null);
    [SupportedOSPlatform("windows")]
    internal static TrustIdentity OpenCore(LanEndpoint endpoint,string? directory) {
        var path=StorePath(endpoint,directory);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) return Load(path,endpoint.Address);

        using var fresh = Create(endpoint.Address, DateTimeOffset.UtcNow);
        var leaf=fresh.ServerCertificate.Export(X509ContentType.Pkcs12);
        byte[] clear=new byte[4+fresh.root.RawData.Length+leaf.Length], envelope;
        try {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(clear,fresh.root.RawData.Length);
            fresh.root.RawData.CopyTo(clear,4); leaf.CopyTo(clear,4+fresh.root.RawData.Length);
            envelope=UserProtection.Transform(clear,protect:true);
        } finally { CryptographicOperations.ZeroMemory(leaf); CryptographicOperations.ZeroMemory(clear); }
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { file.Write(envelope); file.Flush(true); }
            try { File.Move(temp,path,overwrite:false); }
            catch (IOException) when (File.Exists(path)) { /* Another explicitly started instance selected it first. */ }
        } finally { CryptographicOperations.ZeroMemory(envelope); if(File.Exists(temp)) File.Delete(temp); }
        // Always return the instance reconstructed from current-user DPAPI, not the exportable generation key.
        return Load(path,endpoint.Address);
    }

    internal static TrustIdentity Create(IPAddress address,DateTimeOffset now) {
        if (!PrivateLan.IsPrivateV4(address)) throw new ArgumentException("A private IPv4 SAN is required.");
        var start=now.AddMinutes(-5); var end=now.AddDays(90);
        var tag=Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        using var signingKey=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var issuer=new CertificateRequest("CN=Transferio phone trust "+tag,signingKey,HashAlgorithmName.SHA256);
        issuer.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,true,0,true));
        issuer.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign,true));
        issuer.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(ServerAuth) },false));
        issuer.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(issuer.PublicKey,false));
        using var ca=issuer.CreateSelfSigned(start,end);
        using var leafKey=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request=new CertificateRequest("CN=Transferio desktop "+tag,leafKey,HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(ServerAuth) },false));
        var names=new SubjectAlternativeNameBuilder(); names.AddIpAddress(address);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey,false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca,true,false));
        var serial=RandomNumberGenerator.GetBytes(16); serial[0]=(byte)((serial[0]&0x7F)|1);
        using var signed=request.Create(ca,start,end.AddMinutes(-1),serial);
        // CopyWithPrivateKey duplicates the key handle, so disposing leafKey here is correct.
        var tls=signed.CopyWithPrivateKey(leafKey);
        return new(tls,X509CertificateLoader.LoadCertificate(ca.RawData));
    }

    [SupportedOSPlatform("windows")]
    private static TrustIdentity Load(string path,IPAddress address) {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length is <= 0 or > 256*1024) throw new InvalidDataException("The saved identity is invalid. Forget it before creating another.");
        var enc=new byte[checked((int)file.Length)]; file.ReadExactly(enc);
        var bytes=UserProtection.Transform(enc,protect:false);
        X509Certificate2? r=null,cert=null;
        try {
            if(bytes.Length<6) throw new InvalidDataException("Invalid local identity.");
            var len=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes);
            if(len<1 || len>=bytes.Length-4) throw new InvalidDataException("Invalid local identity.");
            r=X509CertificateLoader.LoadCertificate(bytes.AsSpan(4,len));
            // Schannel may not accept ephemeral imported keys. UserKeySet gives it a provider-backed leaf key; no PersistKeySet, no exportability, no trust-store install.
            cert=X509CertificateLoader.LoadPkcs12(bytes.AsSpan(4+len),ReadOnlySpan<char>.Empty,X509KeyStorageFlags.UserKeySet);
            using var chain=new X509Chain();
            chain.ChainPolicy.TrustMode=X509ChainTrustMode.CustomRootTrust; chain.ChainPolicy.CustomTrustStore.Add(r);
            chain.ChainPolicy.RevocationMode=X509RevocationMode.NoCheck; chain.ChainPolicy.DisableCertificateDownloads=true;
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuth));
            if(r.HasPrivateKey || !cert.HasPrivateKey || !cert.MatchesHostname(address.ToString(),allowWildcards:false,allowCommonName:false) ||
                !chain.Build(cert) || chain.ChainElements.Count!=2 ||
                !chain.ChainElements[^1].Certificate.RawData.AsSpan().SequenceEqual(r.RawData))
                throw new InvalidDataException("The saved identity is invalid or expired. Forget it and remove the old trust from your phone.");
            var result=new TrustIdentity(cert,r); cert=null; r=null; return result;
        } finally {cert?.Dispose(); r?.Dispose(); CryptographicOperations.ZeroMemory(bytes); }
    }
}
