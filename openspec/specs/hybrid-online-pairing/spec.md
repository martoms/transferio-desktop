# Hybrid online pairing specification

## Purpose

Provide QR-first pairing with the existing Transferio web app while retaining the independent offline LAN workflow.

## Requirements

### Requirement: Existing online protocol

The Windows app SHALL expose a clearly labeled online mode using the first-party HTTPS web application and its existing encrypted WebRTC pairing, invitations, verification, text, file, receipt and browser history behavior. It SHALL NOT exchange native offline history or credentials with the embedded page.

#### Scenario: First-time online pairing
- **WHEN** the application opens with default settings and the public website and WebView2 runtime are available
- **THEN** the existing web invitation is available without classifying Windows Wi-Fi as Private or preparing a local certificate
- **AND** a mobile browser can use its invitation and complete the existing verification before transfers begin

#### Scenario: Unavailable online service
- **WHEN** the browser runtime, internet, HTTP response or verified HTTPS navigation is unavailable
- **THEN** the app shows a recoverable failure and offers the offline LAN workspace without accepting a certificate warning or silently changing the mode

### Requirement: Explicit offline operation

The application SHALL preserve the local offline pairing and certificate trust gates, start no online browser when explicitly launched in offline mode, and remember successful explicit mode choices. Switching away from a live session SHALL require consent and terminate the original session.

#### Scenario: Switch with a session
- **WHEN** a user changes mode while a session or draft exists
- **THEN** the app warns that unfinished data may be lost and proceeds only on confirmation
- **AND** already saved files remain on disk

### Requirement: Branded desktop executable

The Windows executable SHALL include an icon generated from the original Transferio favicon, with multiple sizes and matching window icons.

#### Scenario: Packaged executable
- **WHEN** Windows extracts the published executable's associated icon
- **THEN** it shows the authentic Transferio identity rather than the generic executable icon
