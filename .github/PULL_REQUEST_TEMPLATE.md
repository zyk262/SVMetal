## Summary
Describe the changes in this PR and the issue(s) addressed.

## Verification Checklist
- [ ] Ran `python -X utf8 scripts/Audit-PublicRelease.py` (0 leaks, 0 forbidden files, PS 5.1 BOM OK)
- [ ] Ran `python -X utf8 core/tests/test_v082_stability_guard.py`
- [ ] Ran `manager/source/Build-Manager.ps1` + `SVMetalManager.exe --hub-self-test`
- [ ] Verified no personal paths, GPU UUIDs, tokens, Apple SMC OSK keys, or macOS images were introduced
- [ ] Clearly separated CI / host simulation tests from real GPU and real macOS verification
- [ ] Preserved upstream license headers & `core/patches/` licensing
