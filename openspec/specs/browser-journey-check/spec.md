# browser-journey-check Specification

## Purpose
Check the shipped phone interface in a real browser on a disposable Windows build machine, without using a person's devices or importing its keys on a developer workstation.

## Requirements
### Requirement: Verified browser journey
The test SHALL open the real bundled phone page using a fresh browser profile and normal TLS validation, show the user a matching number before granting access, and exercise both directions of sample text exchange without an external site or a certificate warning bypass.

#### Scenario: Runner does not yet trust test identity
- **WHEN** the browser opens the local TLS endpoint before the ephemeral fixture root is trusted
- **THEN** the secure page is rejected and no pairing payload is accepted

#### Scenario: Both devices verify the displayed code
- **WHEN** the disposable Edge browser is given a temporary issuer policy limited to the exact loopback address, opens a fresh browser, and both the desktop fixture and browser confirm the same displayed number
- **THEN** the bundled page can exchange synthetic text with the desktop and removes the invite from the browser address

### Requirement: Guarded validation
The test SHALL refuse to run without all hosted-Windows guards, remove only the exact temporary browser policy on exit, avoid permanent OS trust changes, and record no secret, private key, live invitation or message payload.

#### Scenario: Ordinary developer machine
- **WHEN** the developer runs the browser check without explicit GitHub-hosted CI opt-in
- **THEN** it stops before generating keys, installing trust or launching a browser

#### Scenario: Physical coverage
- **WHEN** the hosted browser test passes
- **THEN** physical phone onboarding, trust removal, disconnected-WAN networking and mobile compatibility remain separate manual acceptance items
