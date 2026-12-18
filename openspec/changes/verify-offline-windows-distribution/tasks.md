## 1. Hosted package
- [x] Smoke-test the extracted native workspace executable on a [hosted Windows run](https://github.com/martoms/transferio-desktop/actions/runs/50308262991); this is not a clean host without a .NET runtime.
- [x] Verify exact commit, ZIP and SHA-256 from a manual Windows develop run and inspect archive safety. [Hosted packaging](https://github.com/martoms/transferio-desktop/actions/runs/50310415964).
- [ ] Verify dependency notices, no secrets or graph contents, and normal OS security behavior.

## 2. Physical validation
- [ ] On a clean Windows x64 configuration with no .NET SDK/runtime, unpack and run the ZIP.
- [ ] Record Android and iPhone browser hardware results and remaining limits in the field verification record without publishing any sensitive fixture data.
