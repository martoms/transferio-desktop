# verified-manual-invites Specification

## Purpose
Offer keyboard-only access to the same offline pairing without replacing normal HTTPS trust or peer consent.

## Requirements
### Requirement: Optional one-use code
A PC owner SHALL explicitly enable manual entry for an active invitation, including when the owner selects the action that explicitly starts and shows both the QR and pairing code. A phone SHALL open the exact trusted HTTPS address and enter a separate random eight-digit entry code. This code SHALL never carry an IP address, replace the previously verified certificate, bypass normal TLS checks, or become the later peer verification code.

#### Scenario: Manual entry succeeds after an incorrect attempt
- **WHEN** a trusted fresh browser opens the bare address, submits an incorrect code and then the enabled correct code within the remaining attempt budget
- **THEN** the first attempt conveys no session; the second starts comparison but allows neither text nor files before both approvals

#### Scenario: Replays, exhaustion and extension
- **WHEN** a code is accepted, disabled, expired or exhausts its five attempts
- **THEN** the manual code cannot be reused or regenerated for that invitation, while an unconsumed QR route can still be used. A one-time QR extension does not extend a manual code.

### Requirement: Recovery stays scoped
A verified session SHALL expire after fifteen minutes without committed activity and no later than one hour after approval, with an absolute certificate deadline. Pending staging SHALL be removed on orderly stop. Completed desktop file receipts SHALL be drained only into the native history, not exposed to a later browser or lost solely because the receipt precedes disconnect.

#### Scenario: Disconnect immediately after a save
- **WHEN** a file is atomically saved and the peer immediately disconnects before the normal UI poll
- **THEN** the local history collector can record the completed receipt exactly once and saved bytes are retained; the old browser cannot resume
