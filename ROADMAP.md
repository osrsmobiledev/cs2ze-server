# CS2 Zombie Escape Production Roadmap (`C:\cs2ze\`)

Phased rollout from offline practice to a battle-tested 16-player online deployment. Execute strictly **one phase at a time**, passing Tier 1 before moving to Tier 2/3.

---

## Phase 0 — Quality-Gate Harness & Guardrails
- **Goal:** Establish automated Tier 1 gates, permanent operating guardrails, and baseline audit without mutating live server configs.
- **Files Touched:** `tool\ze_gate_rules.json`, `tool\check_ze_gates.ps1`, `ROADMAP.md`, `GUARDRAILS.md`.
- [x] **Tier 1 Automated Sign-Off:** `powershell -ExecutionPolicy Bypass -File .\tool\check_ze_gates.ps1` runs as baseline audit (read-only).
- [ ] **Tier 2 Local Smoke Test:** Review baseline `[PASS]`/`[FAIL]` report before approving Phase 1.

---

## Phase 1 — Network, SDR P2P & Auto-Patcher
- **Goal:** Protect `gameinfo.gi` / `gameinfo_branchspecific.gi` across CS2 updates, add crash-recovery restart loop, switch boot map to lightweight `ze_minecraft_p` (`3215084604`), clean `server.cfg`, and verify external SDR P2P joins (`[G:1:...]:0` vs `[A:1:...]:0`).
- **Files Touched:** `patch_gameinfo.ps1`, `game\bin\win64\1_start_ze.bat`, `game\csgo\cfg\server.cfg`, `game\csgo\gameinfo.gi`, `game\csgo\gameinfo_branchspecific.gi`.
- [x] **Implementation:** Created idempotent `patch_gameinfo.ps1`, updated `1_start_ze.bat` (`:restart_loop`, `3215084604`, `patch_gameinfo.ps1`), cleaned `server.cfg` (`sv_pure 0`, removed `sv_rcon_whitelist_address`).
- [ ] **Tier 1 Automated Sign-Off:** `powershell -ExecutionPolicy Bypass -File .\tool\check_ze_gates.ps1` exits `0` (Phase 1 items clean; remaining Gate 1C/1D items belong to Phases 2 & 4).
- [ ] **Tier 2 Local Smoke Test:** Launch `1_start_ze.bat`; verify `meta list`, `net_p2p_listen_dedicated` = `1`, `sv_pure` = `0`, and `connect 127.0.0.1:27015` spawns on `ze_minecraft_p`.
- [ ] **Tier 3 Live Remote Check:** Run `status` in server console; have an external friend test `connect "[G:1:...]:0"` (fallback: remove `+sv_setsteamaccount` and test `connect "[A:1:...]:0"`).

---

## Phase 2 — Security & Core ZE Hardening
- **Goal:** Enable critical multiplayer CS2Fixes flags (`cs2f_fix_game_bans 1`, `cs2f_block_nav_lookup 1`, `cs2f_drop_map_weapons 1`, `cs2f_cvarwhitelist_enable 1`), lock down `gamemode_casual_server.cfg` (`sv_legacy_jump 1`, anti-loop `mp_endmatch_votenextmap 0`), harden `PracticeCmd` (`[RequiresPermissions]` + `ze_practice_mode 0`) & `HealthshotCmd` (per-round cap), and tune `multiaddonmanager.cfg` SDR timeouts (`mm_extra_addons_timeout 30`, `mm_addon_connection_timeout 0`).
- **Files Touched:** `game\csgo\addons\cs2fixes\cfg\cs2fixes.cfg`, `game\csgo\cfg\gamemode_casual_server.cfg`, `game\csgo\cfg\multiaddonmanager\multiaddonmanager.cfg`, `PracticeCmd` & `HealthshotCmd` sources/DLLs.
- [x] **Implementation:** Hardened `cs2fixes.cfg`, `gamemode_casual_server.cfg`, `multiaddonmanager.cfg`, `cs2-HitMark.json` (`max_active_particles_per_player: 20`), and rebuilt `PracticeCmd.dll` + `HealthshotCmd.dll` from `src\`.
- [ ] **Tier 1 Automated Sign-Off:** `powershell -ExecutionPolicy Bypass -File .\tool\check_ze_gates.ps1` exits `0` (Gates 1A, 1B, 1D pass; only Phase 4 `cs2-store.json` item count remains in Gate 1C).
- [ ] **Tier 2 Local Smoke Test:** Connect on `127.0.0.1:27015`; verify `!hshot` caps per round, non-admin cannot run practice commands, and `sv_legacy_jump 1` movement feels crisp.
- [ ] **Tier 3 Live Remote Check:** Verify an external friend joins cleanly with `mm_extra_addons_timeout 30`, no `loop shutdown` disconnect traps, and normal infection/EntWatch behavior.

---

## Phase 3 — Maps, GFL Configs & Anti-Loop Rotation
- **Goal:** Configure the 16-map starter `maplist.jsonc`, sync `gflze/CS2-ZE-Configs` strictly into `addons\cs2fixes\cfg\maps\`, `entwatch\maps\`, `BossHud\maps\`, and `StripperCS2\maps\`, enable `cs2f_votemanager_enable 1` (`cs2f_vote_bypass_cd_max_count 6`), and check `sv_temp_baseline_string_table_buffer_size` for `ze_santassination_p`.
- **Files Touched:** `game\csgo\addons\cs2fixes\configs\maplist.jsonc`, `game\csgo\addons\cs2fixes\cfg\cs2fixes.cfg`, `game\csgo\gameinfo_branchspecific.gi`, synced GFL map configs.
- [x] **Implementation:** Synced `gflze/CS2-ZE-Configs` (218 EntWatch, 199 BossHud, 21 Stripper, 61 MapCfg, `cvar_whitelist.jsonc`), populated 16-map `maplist.jsonc`, added `PracticeCmd.csproj` + `HealthshotCmd.csproj`, and wired Gate 1B active build.
- [ ] **Tier 1 Automated Sign-Off:** `powershell -ExecutionPolicy Bypass -File .\tool\check_ze_gates.ps1` exits `0` (Gates 1A, 1B, 1D pass; only Phase 4 `cs2-store.json` item count remains in Gate 1C).
- [ ] **Tier 2 Local Smoke Test:** Smoke-test `host_workshop_map <id>` on starter maps; verify `!nominate` / `!rtv` populates from `maplist.jsonc` and transitions without looping.
- [ ] **Tier 3 Live Remote Check:** External friend stays connected across a live map transition (`ze_minecraft_p` → `ze_santassination_p`) without baseline overflow or `MultiAddonManager` extra-addon drops.

---

## Phase 4 — Store Pruning & Asset Delivery
- **Goal:** Prune `cs2-store.json` from 413 items down to ~60–120 AG2-verified items (`<= MaxStoreItems 150`), set `Model0Model1Flag = ""` and `EnableConfirmMenu = false` in `cs2-store\config.toml`, verify `MySqlConnector.dll` `2.6.1+` + MariaDB `my.ini` pool sizing (`max_connections = 100`, `innodb_buffer_pool_size = 256M`), and resolve `3328582199` / CS2Fixes v2.2 Panorama EntWatch HUD delivery.
- **Files Touched:** `game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\cs2-store.json`, `game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\config.toml`, `mariadb\data\my.ini`, `game\csgo\cfg\multiaddonmanager\multiaddonmanager.cfg`.
- [x] **Tier 1 Automated Sign-Off:** `powershell -ExecutionPolicy Bypass -File .\tool\check_ze_gates.ps1` exits `0` (with `-MaxStoreItems 150`).
- [ ] **Tier 2 Local Smoke Test:** Verify `!store`, `!inv`, `!model0`, and `!model1` work without `ERROR` boxes or AG2 glove/hand glitches, and equipped skins persist across reconnect.
- [ ] **Tier 3 Live Remote Check:** External friend sees custom skins, hitmarkers, countdown audio, and Panorama EntWatch HUD on first join without `3304608958` timeout.

---

## Phase 5 — Binary Alignment & Windows Host Hardening
- **Goal:** Verify minimum late-2026 Windows builds (Metamod `1467+`, CSSharp `v1.0.381+`, CS2Fixes `v2.2.1`, MAM `v1.7.5`, StripperCS2 `v2.0.1`), evaluate `AcceleratorCS2` (removed `v3.1` due to `0xC0000005` startup fault — see `ISSUE_LOG.md` ISS-008), generate `tool\harden_windows_host.ps1` (Defender exclusions, High Performance power plan, optional 05:00 restart task, QuickEdit reminder), and run full EntWatch/map-item/particle verification.
- **Files Touched:** `ISSUE_LOG.md`, `GUARDRAILS.md`, `tool\ze_gate_rules.json`, `tool\smoke_test_server.ps1`, `tool\harden_windows_host.ps1`, `game\csgo\cfg\gamemode_casual_server.cfg`.
- [x] **Tier 1 Automated Sign-Off:** `powershell -ExecutionPolicy Bypass -File .\tool\check_ze_gates.ps1` exits `0`.
- [x] **Tier 2 Local Smoke Test:** `smoke_test_server.ps1 -TestMapChange` exits `0` (`4/4` Metamod, `9/9` CSSharp, `mp_weapons_allow_map_placed = 1`, `cs2f_block_particle_msgs = 0`, `entwatch_*` active, zero `console.log` errors).
- [ ] **Tier 3 Live Remote Check:** Multi-round 16-player stress test confirming stable frame times, zero RAM/handle runaway, and clean map voting.
