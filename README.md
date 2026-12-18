# Transferio for Windows

Transferio is a standalone Windows x64 app for sharing on a private local network. This early **browser-pairing test build** can exchange short sample text between Windows and one phone browser. File transfer, persistent message history and resume are not available yet. The [Transferio web app](https://github.com/martoms/transferio) is a separate project and is not needed to run this app.

## Get the preview

Open [Windows desktop builds](https://github.com/martoms/transferio-desktop/actions/workflows/windows.yml), choose a successful manual run on **develop**, and download its Windows x64 artifact. Extract the artifact, check its app ZIP with `Get-FileHash <filename.zip> -Algorithm SHA256` against `SHA256SUMS.txt`, then extract the app ZIP and open **Transferio.exe**. Keep its neighboring files. There is no SDK or separate .NET runtime install.

## What to try

- **On this PC only:** choose the local preview. It opens an embedded page in the PC's browser and cannot receive anything.
- **Phone and PC:** open the browser-pairing window. Select a private Wi-Fi or Ethernet connection, prepare its identity, and follow the [one-time phone trust guide](docs/pairing-gate.md) before starting an invite. Copy only the public setup certificate over a trusted physical channel and check its full SHA-256. Never import a certificate received from an unverified page, install a private key on the phone, or continue past a browser certificate warning.
- Scan the invitation from the phone, compare the digits displayed by both devices, and confirm on each. Only then can they exchange short sample text. Invites are one-use and expire. End the session when finished; the guide explains how to remove trust later. No cloud relay, CDN, account, telemetry or internet connection is required at runtime.

**Validation boundary:** Windows CI checks the packaged app with synthetic data. It does not establish that the phone trust setup works on your handset, that Windows Firewall permits LAN traffic, or that either mobile platform passes the physical WAN-off test. Do not weaken the firewall to force a test. Begin with non-sensitive test text, not personal content.

## Contributing

Edit with VS Code or Visual Studio. Pull requests are stacked from `develop`. GitHub's Windows runner builds and tests the app; a manual run publishes the preview. For an optional local development run: `dotnet run --project src/Transferio.Desktop/Transferio.Desktop.csproj`.

See the [feature completion workflow](docs/feature-workflow.md), [parity checklist](docs/parity.md), and [pairing spec](openspec/changes/prove-secure-offline-pairing/). CI artifacts expire and are not formal releases. Application code is MIT-licensed; runtime and dependency notices accompany the build.
