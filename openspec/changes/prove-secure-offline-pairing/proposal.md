## Why
The Windows app must support a browser on a phone with no cached Transferio assets and no WAN. Serving the page over unauthenticated HTTP would let someone impersonate the PC or modify the client before it verifies anything.

## What Changes
- Define a trusted, private-network-only pairing flow with explicit confirmation and cancellation.
- Require a separate on-device acceptance record before offering real transfers.

## Capabilities

### New Capabilities
- `offline-pairing`: authenticate a single fresh browser peer offline before any payload is sent.

## Impact
The desktop host, bundled browser interface and Windows network behavior; no change to the existing web repository or deployment.
