## ADDED Requirements

### Requirement: Non-camera invitation path
A participant SHALL be able to open a copyable or typed local address and complete verification by keyboard/touch without camera, cloud lookup or a prior website visit.

#### Scenario: No camera
- **WHEN** a verified local trust anchor is installed and the browser user cannot scan a QR
- **THEN** entering the local address offers the same bounded consent path and rejects invalid invitations

#### Scenario: Opt-in typed code
- **WHEN** the desktop user opts in and the phone opens the exact displayed local HTTPS URL with the verified PC trust in place
- **THEN** a separately typed valid code can start the pending request but cannot locate the server, establish trust or skip consent from both participants

#### Scenario: Code fails or exceeds claim limit
- **WHEN** repeated claims arrive or the code is wrong, expired or unavailable
- **THEN** enforce the same attempt limit before lookup, give the same public refusal for invalid codes and preserve any already approved connection

#### Scenario: Invite expires
- **WHEN** a single-use invitation nears expiry
- **THEN** its accessible remaining time or replacement guidance is available without repeatedly announcing each tick

### Requirement: Safe local recovery
Recovery SHALL be limited to the original verified session. If the app cannot restore a draft, browser handle, file or accepted position safely, it SHALL say what cannot continue and ask before discarding recoverable local work.

#### Scenario: Reopen or disconnect
- **WHEN** a user refreshes, disconnects or starts over
- **THEN** stale sessions do not regain access; reset confirms loss beforehand and separately saved files survive

#### Scenario: The same origin now reaches another PC
- **WHEN** the IP address and port move to another valid HTTPS identity
- **THEN** that endpoint cannot access prior phone payloads or credentials because the browser does not persist them; only the original authenticated live PC session can report its confirmed offsets
