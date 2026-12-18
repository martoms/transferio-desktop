## Context
Development uses a local GitHub stack and hosted Windows runners for heavy builds/tests. The default branch registers the manual workflow, which then builds the exact selected develop commit.

## Decisions
Publish the portable Windows x64 ZIP and SHA-256 file from Windows CI, smoke-checking the bundled entrypoint and identifying its commit. Use separate, clean Windows hardware/runtime validation before claiming normal launch without .NET. Keep private keys, produced Graphify output and any user workspace/session data out of packages. Use first-party bundled assets, minimal workflow permissions and relevant license notices. CI artifact distribution is not a tagged release.

## Risks / Trade-offs
An unsigned build may trigger normal Windows policy. Never instruct bypassing protection. A physical router/phone cannot be reproduced by desktop CI. Continued development is allowed before field proof; a release or compatible-device claim is not.
