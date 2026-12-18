# Secure offline phone pairing: unresolved gate

**Today:** the PC can preview its bundled phone page on **loopback only**. Another device cannot reach loopback. This is deliberate. No real phone transfer, secure first pairing or Android/iPhone compatibility is claimed.

The intended first peer is a browser with no cached Transferio code, with both mobile data and the router WAN disconnected. A QR containing a private-IP URL can locate the PC; it does not change the browser's TLS trust rules. HTTP lets an active LAN attacker change the very code which would check a pairing code. A visible matching number on an unauthenticated page is not sufficient. Do not proceed through certificate warnings.

## Decision before enabling LAN transfers

1. **Keep a phone browser:** an administrator can provision a private, correctly scoped and browser-trusted TLS identity matching the offline hostname/IP; any trust installation must use an independently verified provisioning channel. It changes device trust and requires platform-specific setup, renewal and removal. Never distribute a CA private key or install a root automatically. Evaluate the effect on all sites on that phone.
2. **Keep explicit app-scoped trust:** a future installed phone client can authenticate the PC's standard TLS identity against an out-of-band public-key fingerprint in a QR. This avoids changing system-wide trust but no longer meets the no-phone-app criterion.
3. A previously provisioned public Web-PKI certificate and functioning offline local name resolution are possible in managed networks; they introduce prior online provisioning, per-host key management and expiry. A generic per-installation, zero-setup LAN IP cannot rely on this.

Until an option is accepted, no LAN listener, user contents, or firewall changes. When one is accepted: only bind an explicitly selected private interface, never all adapters; refuse public networks and fail closed if the network changes. A QR credential must expire, permit one peer once and never be logged. Block third-party navigation/embedding, require the right origin and host and explicit desktop/phone consent, and store no user data in CI runs.

## Physical acceptance card

1. Record commit SHA, Windows version, phone OS and browser. Use an unused browser profile; disable mobile data, VPN and router WAN while keeping private Wi-Fi connected. Guest networks may block client-to-client traffic.
2. Confirm no phone app or prior site visit unless a revised requirement explicitly allows one. Check that the browser accepts the endpoint normally. Stop on any certificate warning.
3. Pair, verify both devices and exchange synthetic text in both directions. Try a second device, wrong verification, expiry and cancellation; each must refuse. Disconnect the PC's adapter and confirm the service stops rather than switching interfaces.
4. Repeat on Android and iPhone separately. Record pass/fail and blockers; omit URLs with tokens, network names/addresses and user payloads. No device result has been recorded yet.

References: [secure contexts](https://developer.mozilla.org/en-US/docs/Web/Security/Defenses/Secure_Contexts), [local certificates](https://letsencrypt.org/docs/certificates-for-localhost/), [Apple: manually installed certificates](https://support.apple.com/en-us/102390).
