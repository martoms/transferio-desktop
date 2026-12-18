## 1. Native and browser transfer
- [ ] Verify trusted offers, accept/decline, prospective-only auto-accept, multiple-file selection, empty files and exact bytes both ways.
- [ ] Verify safe names/collisions, no overwrite, bounded CPU/storage and reliable cleanup on cancel or close.
- [ ] Verify interrupted repeat upload, approved download Range and honest browser status; test authenticated offset recovery after refresh with explicit file reselection, no persistent browser payloads/credentials, and address reused by a different trusted PC; record browser-close limits.

## 2. Evidence
- [ ] Run the exact Windows GitHub build and synthetic negative tests with no private inputs.
- [ ] Check real Android and iPhone acceptance, decline, save, and recovery behavior or record limitations.
