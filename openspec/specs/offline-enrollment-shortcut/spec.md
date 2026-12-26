# Offline enrollment shortcut

## Purpose
Make repeated offline browser pairing straightforward without weakening first-time HTTPS trust.

## Requirements

### Requirement: One-time verified setup
The app SHALL remember an explicit verified phone-setup acknowledgement only for the exact current stored PC certificate, adapter, Windows network profile and IP address. Remembered setup is not proof of any phone's current trust and SHALL NOT change either device's trust store or automatically open a LAN listener.

#### Scenario: Existing setup
- **WHEN** one eligible private connection has the same valid stored identity and acknowledgement
- **THEN** the workspace loads it, hides the repeated setup instructions and offers a single action to show the pairing code and QR
- **AND** normal phone HTTPS validation and separate peer verification remain mandatory

#### Scenario: First use, replacement or unavailable profile
- **WHEN** no exact remembered identity exists, its acknowledgement is corrupt or revoked, the address/profile changes, or the certificate cannot be validated
- **THEN** the app requires verified setup again before enabling the pairing action, with no automatic certificate install or Windows profile change

#### Scenario: Different phone
- **WHEN** the user reviews phone setup
- **THEN** the app clears the remembered acknowledgement and shows the existing public certificate verification instructions without replacing that certificate

### Requirement: Code and QR together
Selecting the explicit show pairing code and QR action SHALL open a private LAN invitation and issue its attempt-limited, one-use manual entry code; discovery or merely remembering enrollment SHALL NOT start it.

#### Scenario: Display invitation
- **WHEN** the user explicitly starts a secure invitation after verified setup
- **THEN** the short-lived QR and numeric code are both visible, along with the exact HTTPS address for manual entry
- **AND** the code does not replace browser certificate validation or subsequent comparison/approval on both devices
