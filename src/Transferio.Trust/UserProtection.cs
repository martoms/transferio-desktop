using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
namespace Transferio.Trust;

[SupportedOSPlatform("windows")]
internal static class UserProtection
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Length; public IntPtr Data; }
    [DllImport("crypt32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptProtectData(ref Blob input,string? description,IntPtr entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("crypt32.dll",SetLastError=true,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptUnprotectData(ref Blob input,IntPtr description,IntPtr entropy,IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr value);

    internal static unsafe byte[] Transform(byte[] source,bool protect) {
        fixed(byte* p=source) {
            var input=new Blob { Length=source.Length, Data=(IntPtr)p };
            Blob output=default;
            try {
                const uint UiForbidden=1; // No machine scope, prompts, or ambient credential export.
                bool ok=protect?CryptProtectData(ref input,null,0,0,0,UiForbidden,out output):CryptUnprotectData(ref input,0,0,0,0,UiForbidden,out output);
                if(!ok) throw new Win32Exception(Marshal.GetLastWin32Error(),"Unable to protect or read this Windows user's Transferio identity.");
                if(output.Length<=0 || output.Length>262144 || output.Data==IntPtr.Zero) throw new InvalidDataException("Invalid Windows-protected identity.");
                return new ReadOnlySpan<byte>((void*)output.Data,output.Length).ToArray();
            } finally {
                if(output.Data!=IntPtr.Zero) {
                    if(output.Length>0) CryptographicOperations.ZeroMemory(new Span<byte>((void*)output.Data,output.Length));
                    LocalFree(output.Data);
                }
            }
        }
    }
}
