## ADDED Requirements

### Requirement: Traceable portable artifact
The release workflow SHALL build, test and smoke-check the self-contained Windows x64 package on GitHub and expose a ZIP, commit identifier and SHA-256 value without exposing test/private configuration.

#### Scenario: Manual develop workflow
- **WHEN** the manual workflow runs on a selected develop commit
- **THEN** the artifacts identify that commit, include a usable executable and checksum, and omit private keys, generated graphs and user data

### Requirement: Distinct physical acceptance
Release readiness and device claims SHALL remain open until the relevant clean Windows and WAN-off physical checks pass for that artifact.

#### Scenario: Hosted checks only
- **WHEN** all workflow jobs pass but clean PC or physical phone checks remain missing
- **THEN** report hosted checks separately and do not claim Android/iPhone compatibility or release completion
