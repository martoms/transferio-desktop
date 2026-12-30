# Contributing to Transferio for Windows

Transferio shares text and files between devices. This repository contains the Windows shell and its pairing and transfer code. The [web, PWA and Android project](https://github.com/martoms/transferio) lives separately. This is a development preview; open ordinary feature and fix PRs against **develop**, not `main`.

## First contribution

1. Check [existing issues](https://github.com/martoms/transferio-desktop/issues) or [open a bug report or feature request](https://github.com/martoms/transferio-desktop/issues/new/choose). Documentation corrections, keyboard/accessibility checks, Windows onboarding and regression tests are useful places to start. Discuss large behavior or protocol changes first.
2. Fork this repository and clone **your fork**. From that checkout, use the commands below. They also work when GitHub copied only `main` into your fork.

```powershell
git remote add upstream https://github.com/martoms/transferio-desktop.git
git fetch upstream develop
git switch -c feature/my-change FETCH_HEAD
```

3. Make one focused change. For behavior changes, check the [OpenSpec scenarios](https://github.com/martoms/transferio-desktop/tree/develop/openspec) and add or update a test. Use synthetic text and files, never personal transfer data.
4. Run the relevant checks, commit the named files and push `git push -u origin feature/my-change`. Open a PR with base **martoms/transferio-desktop:develop**. Explain what you tried, what passed and anything you could not test. No maintainer tokens, signing credentials or global hooks are required to submit a PR.

## Build and run

Use Windows x64 and the .NET 10 SDK. For the embedded Online/Offline direct interface, install the Microsoft Edge WebView2 Evergreen Runtime if it isn't already present. From the repository root on `develop`:

```powershell
dotnet build src/Transferio.Desktop/Transferio.Desktop.csproj -c Release
dotnet run --project src/Transferio.Desktop/Transferio.Desktop.csproj -c Release
```

A plain source build is useful for shell development; it does not package the pinned offline web assets. To test Offline direct end to end, use a [successful manual development build](https://github.com/martoms/transferio-desktop/actions/workflows/windows.yml) from `develop`. The Windows workflow builds the pinned web fixture and verifies the bundle before packaging. Use dummy data on your own devices. Do not weaken firewall or certificate settings.

## Check your change

```powershell
dotnet run --project tests/Transferio.Checks/Transferio.Checks.csproj -c Release
dotnet run --project tests/Transferio.PairingChecks/Transferio.PairingChecks.csproj -c Release
```

Run the matching [file, history or trust checks](https://github.com/martoms/transferio-desktop/tree/develop/tests) when those behaviors change. With Node.js 24 available, `node --test tools/feature-complete.test.mjs` checks the feature-completion tooling. Record whether you used a real device or an automated browser. See [the Windows field checklist](https://github.com/martoms/transferio-desktop/blob/develop/docs/field-verification.md) and [maintainer workflow](https://github.com/martoms/transferio-desktop/blob/develop/docs/feature-workflow.md) for the full verification path.

Follow the [code of conduct](CODE_OF_CONDUCT.md) and [security policy](SECURITY.md). Project code is [MIT licensed](LICENSE).

## Production release policy

Contributors continue to target `develop`. Maintainers must follow the [production release checklist](docs/production-release.md) for every merge into `main`, including hotfixes. A development preview is not a tagged production release.
