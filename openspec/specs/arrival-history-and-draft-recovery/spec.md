# arrival-history-and-draft-recovery Specification

## Purpose
Reveal newly received transfers without exposing private details or interrupting input. Recover an unsent draft only in the original verified phone session.

## Requirements
### Requirement: Visible incoming history without stealing focus
A newly completed incoming transfer SHALL make its native history visible on the relevant category when history is not already visible. New arrivals SHALL not activate the owner, interrupt preview/audio, change an already-open category or selection, or reopen due to duplicated events or an initial history load.

#### Scenario: First arrival and subsequent receipt
- **WHEN** the PC has received and recorded the first fully completed incoming message or file
- **THEN** a non-activating owned history view opens at the relevant category; subsequent arrivals update the existing view

### Requirement: Private draft recovery within the confirmed browser tab
The phone MAY preserve a bounded unsent text draft across same-tab refresh within the same confirmed pairing. The browser SHALL use standard authenticated encryption with a unique nonce and a key available only to that pairing after both peers consent. No file bytes, plaintext draft, key, or pairing credential SHALL be written to browser storage by this feature. A stored item SHALL never be sent automatically.

#### Scenario: Original paired phone tab refreshes
- **WHEN** the live confirmed browser refreshes and retains its session cookie
- **THEN** it can retrieve its in-memory pairing key over trusted HTTPS and restore the encrypted draft only to the input box

#### Scenario: No authentication, invalid storage or a new pairing
- **WHEN** consent is absent, the pairing ended, browser storage is blocked, or another PC owns the old HTTPS origin
- **THEN** no prior draft is restored or sent and normal sharing remains available after verified pairing
