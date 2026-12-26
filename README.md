# Transferio for Windows

A standalone Windows x64 app for sending files and text between a PC and one phone browser on the same private network. It has no public site, cloud relay, account, or telemetry dependency. The [Transferio web app](https://github.com/martoms/transferio) is a separate project.

## Download and run

1. Open [Windows desktop builds](https://github.com/martoms/transferio-desktop/actions/workflows/windows.yml), choose a successful manual run on **develop**, and download its Windows x64 artifact.
2. Extract the artifact. Compare the app ZIP's SHA-256 with `SHA256SUMS.txt` using `Get-FileHash <filename.zip> -Algorithm SHA256`. Extract that app ZIP to its own folder and launch **Transferio.exe**. Keep the supporting files beside it; no .NET SDK or separate runtime is needed.
3. The app opens directly to **Pair your devices** and checks connections without opening a listener. A single eligible network is preselected; choose explicitly if there are several. On a trusted home network marked Public, use **Open network settings**, select **Private** for that network yourself, then **Check again**. Never switch a public or guest network to Private to use this app. Select **Prepare certificate** and follow the [verified certificate setup](docs/pairing-gate.md). Verify the exact public certificate fingerprint over a physically controlled route. Never continue through a certificate warning and do not weaken your firewall.
4. Scan the invitation or enable manual entry on the PC and open the exact trusted HTTPS address in the phone browser. The separate entry code is one-use and attempt-limited. Compare the verification digits on both devices and confirm on both before sharing.

## Share and recover

- Pick or drop files. Review incoming offers and accept, choose a local folder, or decline. When you enable auto-accept, only future offers are eligible; anything already pending stays pending. Received items are not run or opened automatically.
- Files are bounded at 128 MiB each, 256 MiB offered per verified session, and up to 16 offers. Unfinished uploads recover from the confirmed offset while the same approved session remains live. Browser downloads use supported streaming/range or the browser download manager; a handoff to a download manager does not prove disk save. Closing the Windows app ends the session. A changed network, expired certificate or explicit disconnect revokes it. Sessions also have a 15-minute idle limit and an independent one-hour cap.
- Send multiline text with the button or Ctrl+Enter. Delivered means the receiving peer acknowledged the message, not merely that the local server accepted it. The phone shows its live browser workspace. Same-tab refresh can recover an encrypted unsent draft only during the original verified pairing. Windows keeps up to 100 completed entries locally and reveals native History on a new arrival without taking keyboard focus, with private details hidden until explicitly shown. That history stores unencrypted text and native file references in your Windows user profile. Removing or clearing entries does not delete transferred files.
- Windows and the phone page support explicit Light/Dark/System appearance. Preview controls are limited to supported formats and sizes; other items can be located without running them. Do not treat an arbitrary received file as trusted just because its sender was paired.

## Verification and development

This is an unsigned development preview, not a tagged release. Confirm the repository, commit and ZIP checksum. If local policy blocks the app, stop rather than removing a protection. The GitHub-hosted Windows job exercises the extracted executable, trusted browser journey and synthetic file/text transfers. It does not establish physical Android or iPhone acceptance, environment-specific firewall behavior or a clean machine's installed policies. Complete the [field checklist](docs/field-verification.md) with sample data before relying on it.

Edit using VS Code or Visual Studio. See the [web feature comparison](docs/parity.md), [specifications](openspec/), and [pull request and Graphify workflow](docs/feature-workflow.md). MIT-licensed application code; bundled runtime and third-party notices ship with the build.
