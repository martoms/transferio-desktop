# Browser pairing on a private LAN

## Status and design decision

Transferio is browser-first. A phone does not need a Transferio app or a prior visit to a public site. It does require a one-time, manually verified certificate setup **for this PC's current LAN identity**. Setup and subsequent transfers are intended to work with WAN and mobile data off. After the user confirms the exact verified phone setup and explicitly starts an invitation, the PC remembers that acknowledgement using current-user protected storage tied to the exact root, leaf, adapter, profile and IP. Returning users can start by selecting Show pairing code & QR; no listener starts just because a network was discovered. New phones must still trust that certificate, and reviewing phone setup clears only the acknowledgement. A dedicated Android app may be considered after the Windows app is stable; it will not replace the browser path.

A QR or manual invite locates the PC; it cannot establish browser trust by itself. The phone uses normal HTTPS validation. Transferio never asks users to proceed through a browser certificate error, install a root automatically, change firewall settings, disable Stolen Device Protection, or enroll in device management.

### What the trust installation means

Installing a custom root changes what the phone can trust in browsers and apps that honor user roots. It is **not** scoped by Settings to the Transferio app. Use this feature only on a phone you own or manage and with the intended PC in front of you. Use a distinct per-PC root to sign a server-only leaf for the exact private IP address; keep the leaf key on the PC and discard the root signing key after issuance. The root is not a reusable signing service. Transferio exports **only the public root certificate**, never a key, a PFX, or network contents.

An IP address in an HTTPS URL must match the certificate's IP subject alternative name, not the common name. If the address changes, the certificate expires or the key is reset, existing phone trust does not authorize a new identity. Stop sharing, remove the old root and repeat verified setup with a new identity. Do not retry with HTTP. See [TLS service identifiers and IP-ID matching](https://www.rfc-editor.org/rfc/rfc9525.html#section-6.4) and [Apple's TLS certificate requirements](https://support.apple.com/en-us/103769).

## Verify the exported certificate before installing

1. On the trusted Windows PC, request the public DER `.cer` export explicitly. Note the certificate label and **full SHA-256 fingerprint displayed by Transferio on that PC**. This is the independent comparison value. Do not take the expected fingerprint from the staging media, a QR link, a network page or a message from someone else.
2. Transfer the public export over a trusted physical USB connection, not from a page served over unauthenticated Wi-Fi. Use a fresh name/location; do not use a previously downloaded or similarly named file. Compare the full SHA-256 digest of the exact DER file to be installed. On Windows, run `Get-FileHash -Algorithm SHA256 -LiteralPath <path-to-certificate>` (replace the placeholder with the verified file path). [Microsoft's Get-FileHash reference](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.utility/get-filehash).
3. If the phone cannot display the fingerprint before installation, use the platform's byte-verification route below. If you cannot independently check the exact certificate, the hashes differ, or the intended profile is ambiguous, **stop**. Do not use the browser, file name, or a matching phone/PC code as a substitute for certificate verification.

### Android: direct USB from the Windows PC

1. Unlock the phone and choose **File transfer** for the cable connected directly to your trusted PC. Copy the export into a local folder you can identify on the phone. [Android USB file transfer](https://support.google.com/android/answer/9064445/transfer-files-between-computer-and-Android-device).
2. If there is no trusted SHA-256 view before import, use the same direct USB session to copy the **phone's staged file back** into a new Windows folder, with a distinct filename. Hash that read-back copy on Windows and compare every digit with the app's fingerprint. Do not hash the original copy by mistake. Import that exact staged phone file immediately, not another file with a similar name. Do not enable USB debugging.
3. In Android Settings look under **Security & privacy → More security settings → Encryption & credentials → Install a certificate → CA certificate**. Menu wording depends on manufacturer and version. Use the CA certificate option, not Wi-Fi or VPN identity certificates. Accept the platform's custom-root notice only after checking the fingerprint and understanding its scope. If OEM or employer policy does not allow a manual CA, do not work around it. [Android Developers: manual CA installation in Settings](https://developer.android.com/work/versions/android-11#security) and [Pixel credential management](https://support.google.com/pixelphone/answer/2844832).

### iPhone / iPad: verified optional Apple Configurator route

This is a **candidate physical verification path**, not a verified Windows-only iPhone onboarding claim. Apple's documented wired installation uses Apple Configurator for **Mac**. Skip iPhone onboarding if you don't have an already trusted Mac with Configurator or a separately verified, approved USB route; do not download the root from Transferio's untrusted LAN endpoint. [Apple Devices file sharing on Windows](https://support.apple.com/guide/apple-devices-windows/transfer-files-to-and-from-your-device-mchl4a398a3a/windows) is not a certificate profile installer.

1. Carry the Windows public DER export on trusted USB media to your trusted Mac. Use `shasum -a 256` to compare that exact file against the expected fingerprint you read from the Windows app before making a profile.
2. In Apple Configurator, create a plainly named profile carrying **only that public root certificate** in the certificate payload. Inspect it before adding it: no private identity, proxies, VPNs, Wi-Fi settings, management enrollment or other payloads. Connect the unsupervised iPhone directly via USB, select that verified profile, and confirm the installation on the phone. Apple says a Configurator-installed certificate payload may be automatically SSL-trusted: the verified certificate, trusted Mac and explicit manual install are the consent boundary. [Create profiles](https://support.apple.com/guide/apple-configurator-mac/pmd85719196/mac), [add or remove profiles via USB](https://support.apple.com/guide/apple-configurator-mac/cadb67fcd4f/mac), and [Apple certificate trust](https://support.apple.com/en-us/102390).
3. A verified profile installed manually outside Configurator may require its root to be enabled specifically under **Settings → General → About → Certificate Trust Settings**. Do not enable an unidentified root or turn off a phone security feature to install it. This does not make an unverified import acceptable.

## Disconnect and remove trust

Stop sharing and close the browser before removing a certificate. Remove only the per-PC root/profile named at export; never clear all credentials or remove unrelated Wi-Fi, work or system certificates.

- **Android:** Find the installed Transferio root in the user credentials / user-trusted certificates area under **Encryption & credentials** and remove that entry only. The UI varies. If you cannot identify it, stop and consult the device's manual rather than deleting other roots. [Pixel credential removal](https://support.google.com/pixelphone/answer/2844832).
- **iPhone / iPad:** In **Settings → General → VPN & Device Management**, remove the Transferio-only profile. If exposed under **Certificate Trust Settings**, turn off trust for that entry. Apple Configurator can also remove the identified profile over trusted USB. [Apple's profile guide](https://support.apple.com/guide/iphone/install-or-remove-configuration-profiles-iph6c493b19/ios).
- Delete the exported public setup files after installation/use. Resetting the Windows identity does not remove trust from any previously provisioned phone. Start a fresh browser connection after removal; it must not accept the previous private certificate. Do not click through any warning.

## WAN-off acceptance card

Run on physical devices and report Android/Chrome and iPhone/Safari separately. Start from no prior install, no cached Transferio page and no previous trust for the PC. Record the tested commit, build, Windows version, phone OS/browser versions, and pass/fail. Use a private Wi-Fi access point with WAN physically disconnected. Turn off mobile data and VPN, leave Wi-Fi on, and do not route through another internet-connected adapter. Test entries record outcomes only, not real codes, links, IPs, device names or shared content.

1. **Before setup:** The untrusted endpoint cannot normally open as valid HTTPS. Confirm the app does not offer HTTP or active share controls on an untrusted session. Do not continue through the browser's warning.
2. **Setup:** Export only the public root, verify receipt fingerprint over trusted USB, then manually install the correct root. Repeat with a wrong digest as a procedural negative check: stop before import. Do not use a phone's cached file.
3. **Success:** From the fresh browser, scan the invite and obtain the bundled page with no warnings or public requests. Verify both peers; exchange fresh synthetic text containing Unicode in both directions. Check manual invite access as well once implemented.
4. **Failures:** Wrong code, expired, canceled, consumed, third peer and a claimed but unapproved session are rejected. Try a mismatched LAN IP and interrupted/reconfigured adapter with existing sessions; sharing must stop, not change transport or choose another interface. Do not modify or disable Windows Firewall for testing. If existing policy blocks the port, record the block.
5. **Remove trust:** Remove only the tested root/profile, close existing browser connections and repeat with no WAN. A new connection must be rejected. Do not treat a CI loopback/self-test as any of this physical evidence.

No physical acceptance is recorded here. A Windows runner can verify local TLS behavior and application checks, but cannot prove stock Android/iPhone trust behavior, private Wi-Fi or firewall compatibility.
