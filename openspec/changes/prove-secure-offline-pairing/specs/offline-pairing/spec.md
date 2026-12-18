## ADDED Requirements

### Requirement: Secure offline browser pairing
The application SHALL verify the desktop endpoint with trusted transport and both peers with explicit consent before exchanging content, without internet or remote signaling. A browser certificate warning SHALL NOT be a supported onboarding step.

#### Scenario: No suitable trust path
- **WHEN** the phone does not already trust the endpoint and no approved onboarding mechanism is available
- **THEN** pairing remains unavailable and no content is exposed

#### Scenario: Successful private-network pairing
- **WHEN** a fresh phone with mobile data off uses the approved trust path and both participants confirm the same invitation on an isolated LAN with no WAN
- **THEN** exactly one verified peer can exchange synthetic text in both directions

#### Scenario: Expired or reused invitation
- **WHEN** a client presents an expired, canceled or already-consumed invite
- **THEN** it cannot exchange content, even if the local page has already loaded
