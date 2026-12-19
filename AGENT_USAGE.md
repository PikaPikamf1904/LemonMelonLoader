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

### Limitations

- A single interactive session per tmux pane; completion is detected by polling the screen.
- Ads are shown in the TUI; they don't affect the output.
- The worker's own claims ("all tests passed") are never taken as evidence; every result above was rerun here.

## Ruflo, OpenCode, NVIDIA NIM, OpenRouter

Not installed in this container (see PROGRESS.md for current status).
