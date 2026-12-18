## Why
The browser-first Windows app needs to exchange files in addition to text without granting filesystem access to an unapproved peer.

## What Changes
- Add explicit file offers, bounded local staging, consent and streaming on the already verified session.
- Add same-session resume with platform-appropriate confirmation and cleanup.
- Document the first desktop limits and browser download differences in the parity ledger.

## Capabilities

### New Capabilities
- `verified-file-sharing`: exchange files between a verified Windows desktop and its approved browser.

## Impact
Desktop application, bundled browser, HTTPS host and temporary local storage. No external service or automatic execution.
