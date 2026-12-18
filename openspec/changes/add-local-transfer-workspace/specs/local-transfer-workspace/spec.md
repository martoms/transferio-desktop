## ADDED Requirements

### Requirement: Accessible local sharing controls
Participants SHALL be able to select media and send explicit plain text with visible labels, keyboard operation, focus and meaningful status on Windows and the phone browser.

#### Scenario: Keyboard, touch and narrow screen
- **WHEN** a person uses the keyboard or enlarges text on a small viewport
- **THEN** invite, send, accept, decline, copy and history controls remain reachable, without relying on color or a camera

#### Scenario: Clipboard unavailable
- **WHEN** a copy action fails or browser clipboard access is unavailable
- **THEN** selectable content and manual instructions remain available without false success

### Requirement: History is local and safe
History SHALL distinguish file and text counts, list each completed transfer once and preserve saved copies when a local row is removed. Supported previews SHALL not execute or navigate untrusted content.

#### Scenario: New receipt or duplicate
- **WHEN** a new receipt arrives, or an existing receipt is reprocessed
- **THEN** only the new arrival opens closed History and increases its count; duplicate arrivals do not steal focus or restore removed rows

#### Scenario: Local removal and reveal
- **WHEN** a user removes a row or asks to reveal a saved copy
- **THEN** removal affects only history; a supported reveal is local, and unavailable actions explain the platform limitation

### Requirement: Readable appearance preferences
The UI SHALL offer System, Light and Dark, keep an explicit selection locally, and remain readable in every supported mode.

#### Scenario: Appearance changes
- **WHEN** the OS theme changes and the user has selected either System or a specific mode
- **THEN** only System follows the OS and the QR stays classically dark on light
