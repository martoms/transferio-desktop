# Production release specification

## Purpose
Keep every production change and hotfix traceable to a tested desktop source commit, an explicit version, release notes, and a matching GitHub Release. Development previews are not production releases.

## Requirements

### Requirement: Version and changelog on every production change
Every pull request merging into `main`, including hotfixes and docs-only changes, SHALL include a new explicit SemVer `Version` in `src/Transferio.Desktop/Transferio.Desktop.csproj` and matching `CHANGELOG.md` entry. After the first release, the version SHALL increase: major for breaking changes, minor for backward-compatible additions, patch for fixes. The changelog SHALL accurately describe the full change and known limitations. Used versions and tags SHALL NOT be reused.

#### Scenario: Hotfix after a release
- **GIVEN** the latest production version is `1.2.3`
- **WHEN** a backward-compatible security fix is prepared for production
- **THEN** its protected pull request into `main` includes version `1.2.4` and the corresponding changelog entry before merge

#### Scenario: First actual desktop release
- **GIVEN** the current `main` is a repository bootstrap, with no application source or tagged desktop release
- **WHEN** the maintainer authorizes the first production promotion
- **THEN** the release pull request establishes a deliberate initial version, adds the changelog and release policy, and carries the complete approved application source and production verification path
- **AND** the repository's bootstrap commits and development previews are not retrospectively presented as desktop releases

### Requirement: Protected merge and verified production commit
Production changes SHALL use protected pull requests with all required checks passing. Before release, the exact merged `main` commit SHALL pass specification, applicable security (SAST/SCA) and Windows build/integration checks using the pinned web revision. Verification SHALL distinguish physical-device evidence from CI. If checks fail or the exact commit cannot be verified, publication SHALL stop until a corrective change passes verification.

#### Scenario: Verification fails
- **WHEN** the release candidate or resulting production commit fails a required check
- **THEN** the release is not published
- **AND** the next attempt uses a reviewed corrective change and fresh verification

### Requirement: Matching immutable tag and GitHub Release
Every verified production merge or hotfix SHALL produce exactly one GitHub Release with tag `v<Version>` at the exact merged `main` commit. Version, title and notes SHALL match the changelog and link verification evidence. Check both tag and release for conflicts before publishing. Retrying an identical completed release SHALL NOT create another release, increment the version again, or move the tag.

#### Scenario: Production release succeeds
- **WHEN** version `1.2.4` has been merged to `main` and verified
- **THEN** the remote tag `v1.2.4` points to that exact production commit
- **AND** exactly one published GitHub Release for `v1.2.4` contains the matching changes and verification evidence

#### Scenario: Retry or conflicting version
- **WHEN** release preparation is retried
- **THEN** an identical completed release is recorded as already published
- **AND** a conflicting tag or release is reported rather than overwritten

### Requirement: Separate release metadata from binary distribution
A production source release SHALL NOT automatically authorize an installer, signing change, Windows binary upload, or Android distribution. Only an explicitly approved desktop binary release SHALL include Windows packages, and those packages SHALL be generated and smoke-tested from the tagged commit, carry matching version metadata and checksum, and exclude test artifacts, secrets and private user data.

#### Scenario: Source release only
- **WHEN** the production source merge has been approved but a Windows binary release has not
- **THEN** publish the verified GitHub source release and notes without attaching a new executable or installer

### Requirement: Development and hotfix synchronization
Merges into `develop`, preview workflows and feature branches SHALL NOT create a production GitHub Release. A production hotfix and its version/changelog updates SHALL be synchronized back to `develop` through a protected pull request without issuing a second release. If `develop` has newer version metadata, synchronization SHALL preserve that greater version and incorporate the production changelog.

#### Scenario: Preview check or production hotfix backport
- **WHEN** development code or a hotfix backport passes checks on `develop`
- **THEN** preview builds may continue from `develop`, but no new production tag or GitHub Release is created
