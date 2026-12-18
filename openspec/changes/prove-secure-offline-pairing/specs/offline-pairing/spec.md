## ADDED Requirements

### Requirement: Local certificate identity and export
The application SHALL use a per-PC TLS identity, with a server-only leaf for the selected private IP and a discarded CA signing key. It SHALL export only a public trust anchor after an explicit user request and display the SHA-256 fingerprint independently of the exported file.

#### Scenario: User requests a public certificate export
- **WHEN** the Windows user explicitly requests export for the PC's current private address
- **THEN** the app displays the full SHA-256 fingerprint and exports only the public DER certificate; no private key is exported

### Requirement: Verified manual trust onboarding
The phone owner SHALL independently verify the exact public certificate received over a trusted USB connection before manually installing it. Transferio SHALL NOT automatically change device settings, grant trust, open a firewall rule, require a native mobile app, or offer an insecure transport fallback.

#### Scenario: Certificate cannot be verified or installed safely
- **WHEN** the received fingerprint differs, the user cannot verify it, or the browser does not trust the endpoint normally
- **THEN** setup stops with no completed pairing, without bypassing a browser certificate warning or using HTTP

#### Scenario: Endpoint or trust changes
- **WHEN** the selected IP changes, the identity expires or is replaced, or the phone owner removes that certificate's trust
- **THEN** sharing does not continue by accepting the wrong identity; a fresh HTTPS connection requires the correct manual trust

### Requirement: Secure offline browser pairing
The application SHALL verify the desktop endpoint with trusted HTTPS and both peers with explicit consent before exchanging content, without requiring internet, a prior public page visit, or remote signaling.

#### Scenario: Successful private-network pairing
- **WHEN** a fresh phone with mobile data off uses manually verified trust and both participants confirm the same invitation on an isolated LAN with no WAN
- **THEN** exactly one verified peer can exchange synthetic text in both directions

#### Scenario: Expired or reused invitation
- **WHEN** a client presents an expired, canceled or already-consumed invite
- **THEN** it cannot exchange content, even if the local page has already loaded

#### Scenario: Unapproved browser or changed network
- **WHEN** an extra peer requests content, the pending peer is not confirmed on both sides, or the selected adapter ceases to be valid
- **THEN** the server refuses transfer or stops sharing, without failing over to another interface
