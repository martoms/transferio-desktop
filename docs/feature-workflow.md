# Complete a desktop feature

1. Start the local stack from an up-to-date `develop`. Keep the first PR based on `develop` and each next PR based on the preceding branch. State the OpenSpec capability/change ID and observable scenarios.
2. Review the diff; require passing Windows and specification checks on each active layer. Squash bottom-up, then retarget/restack and recheck each remaining layer. No direct feature pushes to `develop`.
3. After landing, manually run **Windows desktop** on `develop`. The independent **Desktop specifications** workflow runs on pushes to `develop` as well as pull requests. Its pinned OpenSpec 2.4.1 command is `npx --yes --package=@fission-ai/openspec@2.4.1 -- openspec validate --all --strict --no-interactive`. It also runs `node --test tools/feature-complete.test.mjs`. Building and testing .NET are hosted runner jobs.
4. With a clean checkout of that exact published `develop` commit, run **`node tools/feature-complete.mjs <feature-id>`** after accepting the scenarios. For the PC-only preview use `desktop-preview`; do **not** complete `prove-secure-offline-pairing` before real phone evidence. An active change must have a completed task checklist; otherwise a named existing capability must be present.

The final command is the *feature-completion hook*. No post-commit or editor-stop hooks are installed. It queries GitHub for both green runs for the exact commit, not a PR's temporary merge hash. Then it checks Graphify 0.9.95 and invokes `graphify update .` on a private snapshot of allowlisted tracked source files, never on the developer's whole workspace. This Graphify command performs local source extraction and deterministic hub-based labels, not an LLM call or cloud upload. The hook uses a fixed hash seed, strips provider credentials and disables Graphify's automatic skill/plugin refresh. Only success writes a local receipt. Repeating the command for the same completed feature/commit does not refresh the graph. Failures leave the feature incomplete and are retryable. If a stale lock is reported, verify no updater is active before clearing it. Artifacts and public releases never include graph output.

Requirements for the completion step: a contributor-controlled clean clone, Git, GitHub CLI read access to the repository and its Actions runs, Node, and the exact Graphify version available on PATH. Specs can be validated locally with a contributor's own pinned OpenSpec or on GitHub. No global hooks, certificate installation or changes to firewall rules are needed.

Generated graph and receipt are private to this clone under Git's private directory. The command prints the graph's local path. Its graph covers source only; read OpenSpec and the parity ledger for non-code requirements.

## Production releases

This feature-completion process applies to development and previews only. Every merge into production `main`, including hotfixes, follows the [production release checklist](production-release.md) and its [OpenSpec requirements](../openspec/specs/production-release/spec.md).
