## 1. Trust and consent
- [x] Agree on browser-first, manually verified USB-based one-time trust for the PC's current LAN identity; defer the native Android app until after stable desktop.
- [x] Validate per-PC root generation, signing key disposal, protected leaf-only private key persistence and explicit public certificate export matching the displayed full SHA-256.
- [x] Implement a selected private adapter, one peer, expiring single-use invitations and two-sided consent; fail closed otherwise.
- [x] Review the trust documentation and demonstrate that an unverified or third device, a canceled invite, and a replay cannot obtain content.

Engineering evidence: [Windows checks and packaged executable smoke test](https://github.com/martoms/transferio-desktop/actions/runs/50303054995) include scoped trust, wrong/untrusted certificates, two-sided consent, replay, third-device rejection, and session revocation. Physical acceptance is separate.

## 2. Physical proof
- [ ] With no prior visit or trust, router WAN disconnected and mobile data off, verify manual trust setup/removal and exchange synthetic text both ways on physical Android.
- [ ] On physical iPhone, verify the supported USB import, normal Safari HTTPS, synthetic text in both directions and trust removal; report the device-specific blocker if provisioning is unavailable.
- [ ] Record exact commit, Windows version, phone/browser versions and pass/fail per platform; never include live invites, names or payloads.
