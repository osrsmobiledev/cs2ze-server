# Permanent Workspace Guardrails (`C:\cs2ze\`)

Non-negotiable operating rules for any agent or operator modifying this server:

1. **Tier 1 Gate Required:** Never declare a phase or config edit complete until `powershell -ExecutionPolicy Bypass -File .\tool\check_ze_gates.ps1` exits `0` (and always report the exact `[PASS]` / `[FAIL]` summary).
2. **Backups & Zero Secret Leaks:** Always create `.bak` backups before editing live server configs or `.bat` files; never print, copy, or commit raw GSLT tokens (`+sv_setsteamaccount`) or `rcon_password` values into `.md`, `.txt`, docs, logs, or exports.
3. **Fail-Closed Networking:** Never open inbound router ports or external TCP `27015` RCON, and never bind MariaDB (`mariadbd.exe`) to `0.0.0.0`. Keep MariaDB strictly on `127.0.0.1:3306` and rely on Valve SDR P2P for external player traffic.
4. **Post-Oct 2026 Config Paths Only:** Never place CS2Fixes or map `.cfg` files in deprecated `game\csgo\cfg\cs2fixes\` or `game\csgo\cfg\maps\`; always use `game\csgo\addons\cs2fixes\cfg\`.
5. **One Phase at a Time:** Complete strictly one roadmap phase per turn, stop, report Tier 1 gate output, and provide exact Tier 2/3 verification commands before moving to the next phase.
6. **Permanent Issue Tracking:** Every runtime bug, playtest failure, or regression fix must be recorded in `ISSUE_LOG.md` with its root cause and automated verification check before closing the task.
7. **Verbatim Code Handoff & Git Diff Reporting:** When complete drop-in code is provided in a prompt, apply it verbatim without improvising logic changes (only fix minor compiler signature/namespace mismatches if `dotnet build`/`csc` fails, and explicitly note any such tweak). Always back up existing files (`.bak`) before overwriting, log fixes in `ISSUE_LOG.md`, verify with `check_ze_gates.ps1` and `smoke_test_server.ps1`, commit cleanly to git once gates pass, and end every reply with `git status -s` and `git diff --stat` (plus any code diff for tweaked lines) so changes can be reviewed directly.
