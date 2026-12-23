# Auxiliary AI worker usage

Record of the free coding agents used on this branch, what they produced, and how it was verified.
**Additional spending: $0.**

## Freebuff

- Version: CLI 0.2.39, installed with `npm install -g freebuff` (Node 22.23.5). The npm launcher downloads a
  checksummed 50 MB binary from codebuff.com into `~/.config/manicode/`.
- Sign-in: the owner completed `freebuff login` (a browser device flow) on 2026-12-19. The sign-in token is stored
  in `~/.config/manicode/credentials.json` (mode 0600) inside the container, never in the repo.
- Mode: there is **no headless mode**. The CLI accepts only `login`, `doctor`, `/import`, `--cwd`, `--continue`
  and `--trust-agents`. It is driven through tmux instead:
  ```
  tmux new-session -d -s fb1 -x 200 -y 50 -c <isolated-dir> freebuff
  tmux send-keys -t fb1 -l "<one-line prompt>"; tmux send-keys -t fb1 Enter
  tmux capture-pane -p -t fb1     # poll until the input box returns and a "• Ns •" timing appears
  ```
- Models seen in `/model`: **DeepSeek V4.1 Flash (labelled "Free")**, which is the one used, and
  DeepSeek V4.1 Flash Fast (the default, listed under "PREMIUM" with no Free label, so not used). Every other
  entry (GPT-6 Luna, Muse Spark 1.3, Claude Haiku 5.5, Muse Ember, GPT-6.1 Terra, ...) is marked "Paid plan" and
  was not selected.
- Data use: the picker shows "May use data for AI training". The repo is a public fork
  (`pikapikamf1904/lemonmelonloader`, parent `LemonLoader/MelonLoader`), so no private code was exposed. Workers
  receive only the files a task needs, copied into a scratch git repo outside the project.

### Assignments

| # | Task | Result | Independent verification |
|---|---|---|---|
| 1 | `tools/check-so-deps.sh`: checks the DT_NEEDED entries of `.so` files against NDK system libs and packaged libs, plus a test script using a fake `llvm-readelf` | Done in about 26 s; 16 tests | Code read in full. Ran it on the real `libBootstrap.so` and `libmain.so`: it correctly reports `libdobby.so` MISSING, and OK once the directory with the rebuilt Dobby is passed with `--lib-dir`. Found a defect: a non-ELF input exited 1 silently. |
| 1b | Fix for that review finding: print "cannot read ELF" and exit 2 | Done; 19 tests | Reran the tests (19/19) and the non-ELF case myself (exit 2, message printed). Checked the test script for unsafe operations: it only deletes its own `mktemp` dir. |
| 2 | Research: where is the source of Lemon's patched runtime, and is there a .NET 9/10 rebase? (web research, no repo code) | `FINDINGS.md` after about 18 min. Same branch and commits I had found in parallel, plus new facts: the shipped 8.0.6 binary is a **Debug** build, which is why it exports `m_class_*`; a .NET 9 preview port exists on LemonLoader/runtime `main` (`8c3bcfb`); the wiki's build command | Checked myself: `strings` on `BaseLibs/dotnet_fixed_gc/libcoreclr.so` shows `linux.arm64.Debug` paths; `git log` of `main` shows "Port Lemon thread checker" on top of the June 2024 main branch. Slow, and partly duplicated my own search. |
| 3 | `resolve_version_dir` / `parse_version` for picking the runtime version directory (Rust, std only), with 10 unit tests | Done in 49 s | Code read in full; reran `cargo test` (10/10) and `cargo clippy --all-targets -D warnings` in the isolated crate. Integrated as `Rust/Bootstrap/src/utils/dotnet_version.rs`; arm64 build passes. The Bootstrap crate can't run host tests (Android-only), so the tests ran in the isolated crate only. |
| 4 | Independent review of the runtime patch (async-signal safety, errno and hazard pointers, leaks, races) | 369-line review, 4 high, 7 medium, 4 low findings, in about 6 min | Spot-checked line references and three findings (all correct); corrected one overstated scenario. Stored as `Runtime/patches/REVIEW-0001.md`; fixes not applied (see its header). |
| 5 | `tools/package.sh`, `verify-package.sh`, `test-package.sh` | Done over several follow-ups (RID pruning, installer zip); 21 tests | Reran tests; ran the packager on the real tree; my own verifier run caught a glibc `libcapstone.so` the worker's tests missed (fixed by me); reproducibility and tamper tests run by me. |
| 6 | `tools/device/*`: probe, run, log analyzer, tests | Done; 135 tests | Reran tests. Found device-run assumed `run-as` for logs; follow-up fixed paths. Fake adb only; `adb exec-in` untested. |
| 7 | `Runtime/tests/signal-model/` host harness for REVIEW-0001 | Done; 5 hazards reproduced, 1 not | Checked every extracted line exists verbatim in the patched source; reran `make test`. It is a model, not the runtime. |
| 8 | Research: licensed Unity ARM64 fixtures; LemonLoader installer behaviour | `CANDIDATES.md`, `INSTALLER.md` | Verified NeonDrop licence, hash and arm64/v39 contents myself; installer claims partly unverified. |
| 9 | Capstone on Android: call-site analysis, Android arm64 build, optional packaging, tests | `CAPSTONE.md` findings and `build-capstone.sh`; package integration with 6 new tests (27 total) | Rebuilt the library via the repo script; checked ELF alignment, NEEDED, the 13 exports and the default-path claim. Found the worker had retyped the licence text from memory and it differed from Capstone's files; replaced with verbatim copies. |
| 10 | Headless installer driver for the patched APK | **Not delegated**: Freebuff reported "0:00/4:00 hours remaining" (daily free quota exhausted; no purchase or referral used), so I wrote the ~20-line driver myself | Ran it end to end, verified with apksig, tamper test fails as expected. |

Operational note: Freebuff has a daily free-hours quota (4 h on a proxy); when it is spent, prompts are refused until it resets. Freebuff allows 3 unlimited-model tabs at once; kill finished tmux sessions before starting more.

### Limitations

- A single interactive session per tmux pane; completion is detected by polling the screen. Three sessions ran
  concurrently without problems, each in its own scratch directory.
- Web research is slow (about 18 min) compared with coding tasks (under a minute).
- Ads are shown in the TUI; they don't affect the output.
- The worker's own claims ("all tests passed") are never taken as evidence; every result above was rerun here.

## Ruflo, OpenCode, NVIDIA NIM, OpenRouter

Not used. Freebuff covered every delegated task, and the owner asked to focus on Freebuff setup. None of these are
installed in this container, and no credentials for NIM or OpenRouter are present. Ruflo previously needed more disk
than available and provides no inference of its own; OpenCode would need verifying that its free model works without
sign-in.
