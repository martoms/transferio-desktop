# Production release checklist

This is the Windows repository's maintainer process. Its normative rules live in [OpenSpec: production release](../openspec/specs/production-release/spec.md). The web/PWA/Android repository has its own versions and releases.

## Current state

`main` is a source-less repository bootstrap, not a production Windows application. The application and manual development previews are on `develop`. No desktop version has been intentionally established for production. The .NET SDK's implicit version is not a previous desktop release.

Before the first approved production promotion, agree on an initial SemVer version and include the actual application source, version, `CHANGELOG.md`, release policy and a reviewed means to verify the resulting `main` commit. The existing Windows manual preview workflow is deliberately restricted to `develop`; the first release PR must add a production verification path for `main` that does not automatically publish an installer. Do not make a separate policy/docs-only merge into bootstrap `main` or create a placeholder release.

## Every subsequent production PR, including hotfixes and docs-only changes

1. Begin from the current protected `main` or promote only the approved changes. Review the exact source and embedded web source pins. Verify the GitHub production release/tag history and the version in the latest production commit.
2. Set a higher, explicit SemVer `<Version>` in `src/Transferio.Desktop/Transferio.Desktop.csproj`. Use the major/minor/patch rule in OpenSpec; a backward-compatible security hotfix normally increments the patch version.
3. Create or update root `CHANGELOG.md` with the exact version, date in ISO format, actual changes and known limitations. The entry must be accurate for the entire proposed production diff, not merely the last commit.
4. Verify that the intended `v<Version>` tag and release do not conflict with any previous release. Open the scoped PR to protected `main`. Do not bypass branch protection, force-push, or reuse a tag.
5. Wait for all required checks, then merge normally. Record its exact merge commit SHA and verify the version/changelog again from that commit. Require passing specification/security/Windows build and integration verification for that exact production commit; repeat checks if the branch changes. Record physical-device testing separately from hosted checks, including anything unverified.
6. Once verified, create the immutable remote `v<Version>` tag at the recorded merged SHA and publish its matching GitHub Release. Use the changelog for the title/version and release notes, link CI and state tested and unverified scope. Verify that the tag points to the intended commit and the Release is published (not a draft and not a duplicate). Never move a tag. If publishing fails, retry safely for the same verified version/commit; if a conflict or failed check is discovered, stop and investigate.
7. Attach a Windows package only with explicit authorization for that distribution. Use the exact tagged source and verified offline web pin; check executable version, smoke test, icon, notices and SHA-256, and review the archive for unintended content. No installer, signing change or Android Play submission is implied by a source release.
8. Sync production changes, version and changelog back to `develop` through a reviewed PR. Preserve a newer development version when resolving any metadata conflict. Do not publish a second release for the backport.

## Development-only work

Normal features, regression fixes, previews and documentation land on `develop` under the [feature workflow](feature-workflow.md). They are not GitHub production releases. Security PRs into `develop` also follow this rule; shipping a security hotfix into `main` follows the complete production checklist above.
