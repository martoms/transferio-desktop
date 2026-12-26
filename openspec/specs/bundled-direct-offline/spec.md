# Bundled direct offline workspace

## Purpose
Run the same verified offline WebRTC pairing and transfer experience as the web and mobile clients in Windows, while retaining the independent browser LAN workflow.

## Requirements

### Requirement: Pinned local web assets
The published Windows app SHALL embed the exact tested web source commit and manifest checksum, validate the complete bundled dist before opening it, and map only that verified dist to a dedicated secure local WebView2 origin. It SHALL NOT fall back to retrieving public assets, invoke online signaling or allow arbitrary external page resource requests in direct offline mode.

#### Scenario: Valid bundled package
- **WHEN** direct offline mode opens with the pinned verified web bundle and installed WebView2 runtime
- **THEN** the existing web app opens at its offline route under the dedicated local HTTPS origin without installing a root or opening a native LAN listener
- **AND** online browser data and native LAN history remain in their existing separate stores

#### Scenario: Missing, modified or redirected bundle
- **WHEN** bundled assets, manifest validation or WebView2 startup fail
- **THEN** the app explains the failure and offers explicit Browser LAN mode without silently loading a public page, weakening TLS or changing Windows network configuration

### Requirement: Shared offline WebRTC pairing
The Windows direct offline shell SHALL use the pinned web protocol rather than implement a second incompatible transfer format. Offline pairing SHALL exchange the full one-time offer and answer out-of-band and confirm the same verification digits on both devices before accepting text or files. Camera use SHALL be optional; the full-code import path SHALL remain available.

#### Scenario: Real cross-client QR roundtrip
- **WHEN** a Windows direct offline WebView and a phone-sized browser open the same pinned static offline app without an online signal endpoint
- **THEN** the rendered offer and answer QR data can be decoded and imported into each peer, both peers explicitly approve the matching verification digits, and text and file bytes transfer directly in both directions

### Requirement: Explicit compatible mode choices
The app SHALL retain online mode and the existing certificate-verified Browser LAN fallback alongside direct offline mode, remembering explicit choices only and warning before ending an active session.

#### Scenario: Browser LAN fallback
- **WHEN** a user selects Browser LAN instead of direct offline mode
- **THEN** the existing private network discovery, one-time verified setup, pairing code/QR and both-screen confirmation remain unchanged

