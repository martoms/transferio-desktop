using System.ComponentModel;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Transferio.Trust;

/// <summary>Remembers only the user's prior phone-setup acknowledgement. TLS validation,
/// current private-network eligibility, an explicit invitation and peer confirmation still apply.</summary>
public static class PhoneEnrollment
{
    private static string Marker(LanEndpoint endpoint,string? directory) =>
        Path.ChangeExtension(TrustIdentity.StorePath(endpoint,directory),".enrollment");

    private static byte[] Value(LanEndpoint endpoint,TrustIdentity identity,string? directory) =>
        SHA256.HashData(Encoding.UTF8.GetBytes("transferio-enrollment-v1\n" +
            Path.GetFileName(TrustIdentity.StorePath(endpoint,directory)) + "\n" +
            identity.RootFingerprint + "\n" +
            Convert.ToHexString(identity.ServerCertificate.GetCertHash(HashAlgorithmName.SHA256))));

    [SupportedOSPlatform("windows")]
    public static bool IsRemembered(LanEndpoint endpoint,TrustIdentity identity) => IsRememberedCore(endpoint,identity,null);
    [SupportedOSPlatform("windows")]
    internal static bool IsRememberedCore(LanEndpoint endpoint,TrustIdentity identity,string? directory)
    {
        if (identity.ExpiresUtc <= DateTimeOffset.UtcNow) return false;
        try
        {
            using var input = new FileStream(Marker(endpoint,directory),FileMode.Open,FileAccess.Read,FileShare.Read);
            if (input.Length is <= 0 or > 16*1024) return false;
            var envelope = new byte[checked((int)input.Length)];
            input.ReadExactly(envelope);
            var saved = UserProtection.Transform(envelope,protect:false);
            try { return CryptographicOperations.FixedTimeEquals(saved,Value(endpoint,identity,directory)); }
            finally { CryptographicOperations.ZeroMemory(saved); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or CryptographicException)
        { return false; }
    }

    [SupportedOSPlatform("windows")]
    public static void Remember(LanEndpoint endpoint,TrustIdentity identity) => RememberCore(endpoint,identity,null);
    [SupportedOSPlatform("windows")]
    internal static void RememberCore(LanEndpoint endpoint,TrustIdentity identity,string? directory)
    {
        // Do not acknowledge a newly generated or replaced identity, or a different adapter/profile/address.
        using var saved = TrustIdentity.OpenExistingCore(endpoint,directory);
        if (saved is null || identity.ExpiresUtc <= DateTimeOffset.UtcNow ||
            !CryptographicOperations.FixedTimeEquals(Value(endpoint,saved,directory),Value(endpoint,identity,directory)))
            throw new InvalidOperationException("The stored identity changed. Verify the current certificate before pairing.");
        var path = Marker(endpoint,directory);
        var envelope = UserProtection.Transform(Value(endpoint,identity,directory),protect:true);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { output.Write(envelope); output.Flush(true); }
            File.Move(temp,path,overwrite:true);
        }
        finally { CryptographicOperations.ZeroMemory(envelope); if(File.Exists(temp)) File.Delete(temp); }
    }

    public static void Forget(LanEndpoint endpoint) => ForgetCore(endpoint,null);
    internal static void ForgetCore(LanEndpoint endpoint,string? directory) => File.Delete(Marker(endpoint,directory));
}
