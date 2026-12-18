## ADDED Requirements

### Requirement: Verified file offer and consent
An approved participant SHALL be able to queue selected files in either direction. The receiving side SHALL not accept file bytes before acceptance by a previously configured automatic preference or a per-offer user decision. A preference change SHALL apply only to future offers.

#### Scenario: New and pending offers
- **WHEN** a verified user selects multiple files and the recipient enables auto-accept with an older manual offer pending
- **THEN** the older offer stays pending, future offers follow the new preference, and decline advances the queue without saving a file

#### Scenario: Lost or absent trust
- **WHEN** a request is unauthenticated, belongs to a prior session or refers to a declined offer
- **THEN** the host refuses file bytes and cannot disclose pending private metadata

### Requirement: Safe bounded writes
The host SHALL validate offer metadata, byte ranges and limits before allocating space, stage incomplete bytes locally, and save only to a user-selected destination without overwrite or execution.

#### Scenario: Safe exact save
- **WHEN** an approved offer completes, including a zero-byte file or the same name as an existing file
- **THEN** the destination contains the exact bytes at a contained, collision-safe name without replacing the original

#### Scenario: Invalid input or unavailable space
- **WHEN** length, offset, quota, file count, name or available storage violates the desktop limit
- **THEN** the transfer fails clearly, leaves no final-looking partial file and does not break text sharing

### Requirement: Truthful same-session recovery
Transfer recovery SHALL use the receiver-confirmed offset and the same accepted offer. The desktop SHALL distinguish a completed verified PC write from a browser download handoff that cannot confirm the phone save.

#### Scenario: Repeated part or interrupted browser
- **WHEN** the approved peer retries after interruption or requests an allowed download Range in the same session
- **THEN** acknowledged bytes are not duplicated, and unsupported resume is reported rather than simulated

#### Scenario: Tab refreshed or origin held by a different PC
- **WHEN** a phone tab refreshes, or the LAN address and port are now served by a different PC
- **THEN** the browser has no persisted local file bytes, drafts or credentials to send; only the original authenticated session can return its approved offset, and resume requires explicit reselection and validation of the original source

#### Scenario: Stop or app close
- **WHEN** the app closes or either side ends trust
- **THEN** pending bytes and capabilities are revoked while completed user-saved copies stay intact
