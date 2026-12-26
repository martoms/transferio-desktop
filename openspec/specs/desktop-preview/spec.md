# Desktop preview specification

## Purpose
Describe the intentionally local-only preview while browser trust on a fresh phone is unresolved.

## Requirements

### Requirement: Offline preview
The desktop application SHALL provide a native Windows interface and a bundled preview of the phone interface without fetching assets from the public web.

#### Scenario: Preview without internet
- **WHEN** a user opens the preview while disconnected from the internet
- **THEN** the phone interface assets are served by the application on loopback

### Requirement: Closed to peers before trust setup
The preview SHALL NOT listen on a LAN address, accept text or files, or present real phone pairing as available.

#### Scenario: Another device tries to connect
- **WHEN** a device other than the PC attempts to visit the preview
- **THEN** the application exposes no LAN endpoint and does not receive its content

### Requirement: Branded offline pairing workspace
When offline mode is selected, the desktop application SHALL open to a bundled Transferio workspace and discover eligible local connections without starting a listener, producing invitations, or modifying Windows network settings.

#### Scenario: Public home Wi-Fi
- **WHEN** a physical Wi-Fi adapter has a Public profile
- **THEN** the workspace identifies the Public profile and offers to open Windows settings and recheck without making the adapter selectable

#### Scenario: Private connections
- **WHEN** exactly one safe adapter/address is available
- **THEN** it is preselected; multiple connections require an explicit choice, and invitation startup still requires confirmed certificate trust

#### Scenario: Narrow window or offline startup
- **WHEN** offline mode opens disconnected or its window is narrow
- **THEN** the connection workspace remains readable without web assets or a separate setup launcher
