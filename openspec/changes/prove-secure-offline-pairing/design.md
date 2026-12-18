## Context
Shipping a bundled page solves delivery, not authentication. Private IP addressing and Wi-Fi membership do not prove that the phone is talking to the intended PC.

## Goals / Non-Goals
Authenticate the endpoint and both participants; keep assets and data on the LAN. Do not invent a cryptographic protocol, bypass a certificate warning, auto-install a root or open a firewall rule on the user's behalf.

## Decisions
Until onboarding is approved, implement only a loopback preview. Document available trust models and verify device behavior before enabling a LAN listener; see [security and physical acceptance](../../../docs/pairing-gate.md).

## Risks / Trade-offs
A desktop-issued certificate without prior trust cannot authenticate arbitrary local HTTPS to a stock browser. An installed native peer changes the no-app requirement. Installing a private root changes the phone trust boundary; certificate scope, provisioning, lifetime and removal require independent review.

## Open Questions
Which onboarding compromise is acceptable? Which phone and browser versions have been tested on a genuinely WAN-disconnected network?
