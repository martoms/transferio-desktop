using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Transferio.Trust;
static void Check(bool ok,string label) { if(!ok) throw new Exception(label); Console.WriteLine("PASS: "+label); }
static void Reject(Action action,string label) { try { action(); } catch { Console.WriteLine("PASS: "+label); return; } throw new Exception(label); }
var endpoint = new LanEndpoint(Guid.NewGuid(),12,"Lab adapter",IPAddress.Parse("192.168.42.5"),24){ProfileId=Guid.NewGuid()};
Check(endpoint.ContainsPeer(IPAddress.Parse("192.168.42.100")) && endpoint.ContainsPeer(IPAddress.Parse("::ffff:192.168.42.100")), "same IPv4 subnet");
foreach(var no in new[]{"192.168.42.5","192.168.41.5","192.168.42.0","192.168.42.255","169.254.44.4","8.8.8.8","::1"})
    Check(!endpoint.ContainsPeer(IPAddress.Parse(no)),"reject self, off-network or reserved peer "+no);
Check(!PrivateLan.IsPrivateV4(IPAddress.Parse("172.32.0.1")) && PrivateLan.IsPrivateV4(IPAddress.Parse("172.31.255.254")),"RFC1918 boundary");
var id=endpoint.ProfileId;
Check(PrivateLan.EligibleProfile(new[]{(id,1)}),"private classified profile");
Check(!PrivateLan.EligibleProfile(new[]{(id,0)}) && !PrivateLan.EligibleProfile(new[]{(id,2)}) &&
      !PrivateLan.EligibleProfile(new[]{(id,1),(Guid.NewGuid(),1)}) && !PrivateLan.EligibleProfile(Array.Empty<(Guid,int)>()),"public, domain, ambiguous and unknown fail closed");

Check(PrivateLan.ClassifyBlockedProfile([(id,0)]) == LanIssue.PublicNetwork &&
      PrivateLan.ClassifyBlockedProfile([(id,2)]) == LanIssue.ManagedNetwork &&
      PrivateLan.ClassifyBlockedProfile([(id,0),(id,1)]) == LanIssue.ProfileUnavailable &&
      PrivateLan.ClassifyBlockedProfile([]) == LanIssue.ProfileUnavailable, "diagnose distinct blocked profiles without admitting them");
Check(PrivateLan.PhysicalFlags(1,71) && PrivateLan.PhysicalFlags(5,6) && !PrivateLan.PhysicalFlags(1,6) &&
      !PrivateLan.PhysicalFlags(0,71) && !PrivateLan.PhysicalFlags(7,71), "wireless does not require a wired connector; virtual and filters still excluded");
Check(new LanDiscovery([], [LanIssue.PublicNetwork]).Guidance.Contains("leave it Public") &&
      new LanDiscovery([], [LanIssue.ManagedNetwork]).Guidance.Contains("administrator"), "safe actionable blocked network guidance");

var dir=Directory.CreateTempSubdirectory("transferio-fixture-");
try {
    var path=Path.Combine(dir.FullName,"public.cer");
    using var identity=TrustIdentity.Create(endpoint.Address,DateTimeOffset.UtcNow);
    identity.ExportPublicRoot(path);
    Reject(()=>identity.ExportPublicRoot(path),"public export refuses overwrite");
    using var anchor=X509CertificateLoader.LoadCertificateFromFile(path);
    Check(!anchor.HasPrivateKey && anchor.Extensions.OfType<X509BasicConstraintsExtension>().Single().CertificateAuthority,"export is public CA only");
    Check(identity.RootLabel.StartsWith("Transferio phone trust ",StringComparison.Ordinal) && identity.RootLabel == anchor.GetNameInfo(X509NameType.SimpleName,forIssuer:false),"removal label matches the public CA subject");
    Check(identity.RootFingerprint.Replace(":","")==Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),"fingerprint matches exported DER bytes");
    var leaf=identity.ServerCertificate;
    Check(leaf.HasPrivateKey && leaf.MatchesHostname("192.168.42.5",false,false) && !leaf.MatchesHostname("192.168.42.6",false,false),"server has a private key and exact IP SAN");
    Check(identity.ExpiresUtc>DateTimeOffset.UtcNow.AddDays(89) && identity.ExpiresUtc<=DateTimeOffset.UtcNow.AddDays(90),"bounded certificate lifetime");
    using var chain=new X509Chain();
    chain.ChainPolicy.TrustMode=X509ChainTrustMode.CustomRootTrust; chain.ChainPolicy.CustomTrustStore.Add(anchor);
    chain.ChainPolicy.RevocationMode=X509RevocationMode.NoCheck; chain.ChainPolicy.DisableCertificateDownloads=true;
    chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
    Check(chain.Build(leaf) && chain.ChainElements.Count==2,"server-auth chain verified against exported anchor only");
    using var outsider=TrustIdentity.Create(endpoint.Address,DateTimeOffset.UtcNow);
    Check(!chain.Build(outsider.ServerCertificate),"unrelated per-device issuer rejected");
    if(OperatingSystem.IsWindows()) {
        var store=Path.Combine(dir.FullName,"appstore");
        Check(TrustIdentity.OpenExistingCore(endpoint,store) is null && !Directory.Exists(store),"looking for existing setup creates no identity");
        using var first=TrustIdentity.OpenCore(endpoint,store);
        using var second=TrustIdentity.OpenCore(endpoint,store);
        Check(first.RootFingerprint==second.RootFingerprint && first.ServerCertificate.RawData.AsSpan().SequenceEqual(second.ServerCertificate.RawData),"protected identity reused on same profile and IP");
        Check(!PhoneEnrollment.IsRememberedCore(endpoint,first,store),"valid certificate alone does not acknowledge phone setup");
        PhoneEnrollment.RememberCore(endpoint,first,store);
        using var reopened = TrustIdentity.OpenExistingCore(endpoint,store);
        Check(reopened is not null && PhoneEnrollment.IsRememberedCore(endpoint,reopened,store),"explicit prior phone acknowledgement is remembered for the exact stored certificate");
        Check(!PhoneEnrollment.IsRememberedCore(endpoint,outsider,store),"different root never inherits remembered setup");
        string marker=Path.ChangeExtension(TrustIdentity.StorePath(endpoint,store),".enrollment");
        var movedProfile=endpoint with { ProfileId=Guid.NewGuid() };
        using var moved=TrustIdentity.OpenCore(movedProfile,store);
        File.Copy(marker,Path.ChangeExtension(TrustIdentity.StorePath(movedProfile,store),".enrollment"));
        Check(!PhoneEnrollment.IsRememberedCore(movedProfile,moved,store),"copied marker does not acknowledge a different network profile");
        TrustIdentity.ForgetCore(movedProfile,store);
        PhoneEnrollment.ForgetCore(endpoint,store);
        Check(!PhoneEnrollment.IsRememberedCore(endpoint,first,store) && File.Exists(TrustIdentity.StorePath(endpoint,store)),"reviewing setup clears only the acknowledgement, not the existing identity");
        File.WriteAllBytes(marker,new byte[] { 1,2,3,4 });
        Check(!PhoneEnrollment.IsRememberedCore(endpoint,first,store),"unreadable marker fails closed");
        PhoneEnrollment.RememberCore(endpoint,first,store);
        // Real Windows Schannel round-trip using a fixture .cer and a numeric SAN, not a permissive callback.
        var caPath=Path.Combine(dir.FullName,"fixture-trust.cer"); first.ExportPublicRoot(caPath);
        using var clientRoot=X509CertificateLoader.LoadCertificateFromFile(caPath);
        var policy=new X509ChainPolicy {TrustMode=X509ChainTrustMode.CustomRootTrust,RevocationMode=X509RevocationMode.NoCheck,DisableCertificateDownloads=true};
        policy.CustomTrustStore.Add(clientRoot);
        using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12)))
        using(var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0)) {
            listener.Start();
            var server=Task.Run(async () => {
                using var connection=await listener.AcceptTcpClientAsync(timeout.Token);
                using var tls=new System.Net.Security.SslStream(connection.GetStream(),false);
                await tls.AuthenticateAsServerAsync(new System.Net.Security.SslServerAuthenticationOptions {ServerCertificate=first.ServerCertificate},timeout.Token);
                await tls.WriteAsync(new byte[]{42},timeout.Token);
            });
            using var tcp=new System.Net.Sockets.TcpClient(); await tcp.ConnectAsync(IPAddress.Loopback,((IPEndPoint)listener.LocalEndpoint).Port,timeout.Token);
            using var clientTls=new System.Net.Security.SslStream(tcp.GetStream(),false);
            await clientTls.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions {TargetHost=endpoint.Address.ToString(),CertificateChainPolicy=policy},timeout.Token);
            var one=new byte[1]; await clientTls.ReadExactlyAsync(one,timeout.Token); await server;
            Check(one[0]==42,"Windows TLS uses protected leaf and explicit fixture trust with IP name verification");
        }

        var envelope=File.ReadAllBytes(Directory.GetFiles(store,"*.bin").Single());
        Check(envelope.AsSpan().IndexOf(second.ServerCertificate.RawData)<0,"identity envelope is not plaintext");
        var other=endpoint with { ProfileId=Guid.NewGuid() };
        using var changed=TrustIdentity.OpenCore(other,store);
        Check(changed.RootFingerprint!=first.RootFingerprint,"different LAN profile does not reuse identity");
        TrustIdentity.ForgetCore(endpoint,store);
        Check(!File.Exists(marker),"forget identity removes remembered setup");
        using var replacement=TrustIdentity.OpenCore(endpoint,store);
        Check(replacement.RootFingerprint!=first.RootFingerprint && !PhoneEnrollment.IsRememberedCore(endpoint,replacement,store),"explicit reset requires newly verified phone trust");
    }
} finally {
    // The temporary directory belongs only to this test process.
    dir.Delete(recursive:true);
}
