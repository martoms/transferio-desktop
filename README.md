# Transferio for Windows

A standalone Windows desktop app for sharing on a local network. Built with C#, .NET 10 and WPF. The [Transferio web app](https://github.com/martoms/transferio) is a separate project; this build neither downloads nor embeds its public website.

## Try the first preview

1. On GitHub, open **Actions → Windows desktop**. Choose a successful manual run on **develop** and download its Windows x64 artifact.
2. Extract the artifact; it contains a versioned app ZIP and `SHA256SUMS.txt`. You can verify the ZIP with `Get-FileHash <filename.zip> -Algorithm SHA256`. Extract that ZIP into one folder and open **Transferio.exe**. Keep its supporting files alongside it. No SDK is needed.
3. Choose **Start local preview**, then open the listed address on the **same PC**. Stopping the preview or closing the app shuts down its listener. It can display its bundled phone interface even with the internet disconnected.

**This is not yet a file-transfer build.** The preview intentionally accepts no phone connections or files. A QR code pointing to an untrusted local HTTPS page is not secure pairing. Do not install a certificate or bypass a browser warning to try this preview.

## Development

Edit using VS Code or Visual Studio. The Windows CI runner builds, runs integration checks and starts the published executable in self-test mode. Local build commands, if desired:

```powershell
dotnet run --project src/Transferio.Desktop/Transferio.Desktop.csproj
dotnet run --project tests/Transferio.Checks/Transferio.Checks.csproj
```

Publish a build by manually choosing **develop** in Windows desktop. CI artifacts are short-lived previews, not public releases. Desktop application code is MIT-licensed; bundled runtime components retain their own notices.
