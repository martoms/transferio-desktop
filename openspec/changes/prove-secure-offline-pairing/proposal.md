## Why
The Windows app must support a browser on a phone with no cached Transferio assets and no WAN. Serving the page over unauthenticated HTTP would let someone impersonate the PC or modify the client before it verifies anything.

## What Changes
- Adopt a browser-first, manually verified, one-time phone trust setup for each PC's current LAN identity. Transferio neither installs trust nor bypasses browser errors.
- Define the trusted private-network pairing flow, explicit confirmation, cancellation, and removal of any temporary phone trust.
- Require separate physical Android and iPhone evidence before claiming those platforms. A native Android app is later work, not a requirement or a replacement for the browser.

## Capabilities

### New Capabilities
- `offline-pairing`: authenticate a single fresh browser peer offline before any payload is sent.

## Impact
The desktop host, bundled browser interface, Windows network behavior and optional phone trust setting chosen by the phone owner; no change to the existing web repository or deployment.
