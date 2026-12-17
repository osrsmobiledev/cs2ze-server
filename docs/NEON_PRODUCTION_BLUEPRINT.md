# Battle-Test Audit and Production Blueprint: Windows CS2 Zombie Escape Online Server (Late 2026)

Taking your Windows CS2 Zombie Escape dedicated server (`C:\cs2ze\`) from offline practice to a battle-tested 16-player online deployment requires resolving four architectural conflicts before inviting external players. First, your startup script pairs Valve's native Steam Datagram Relay (SDR) P2P settings (`net_p2p_listen_dedicated 1`, `CreateListenSocketP2P 2`) with a Steam Game Server Login Token (`+sv_setsteamaccount`) while expecting friends to connect via `[A:1:...]:0`—a direct mismatch, because a GSLT assigns a persistent `[G:1:...]` SteamID3 rather than an anonymous `[A:1:...]` SteamID3, and verified community CS2 SDR P2P guides explicitly omit the GSLT. Second, a forensic re-audit of Steam Workshop reveals that the earlier reading of pack `3304608958`, map `3307061089`, and emote pack `3328582199` as "removed" was a false positive caused by a hidden CSS-toggled moderation banner that Steam injects into the raw HTML of live public Workshop pages—including flagship maps such as Aim Botz. Brand-new clients can auto-download live Workshop addons directly from Steam CDN, yet neither SDR nor MultiAddonManager can distribute files without Steam CDN, making a lean self-hosted addon the right production move both to replace the 1.838 GB first-join download of `3304608958` and to ship CS2Fixes v2.2's November 2026 Panorama EntWatch HUD.

Third, auditing your uploaded raw `cs2fixes.cfg` and `cs2-store` `config.toml` alongside your reported configuration highlights four critical blockers and three high-risk gaps—most notably `cs2f_fix_game_bans 0` (which allows one game-banned player to block all subsequent joins), `cs2f_drop_map_weapons 0`, `cs2f_prevent_using_players 0`, `cs2f_fix_pusher_solid_toggle 0`, `cs2f_block_nav_lookup 0`, unguarded custom `PracticeCmd` commands, and 413 unpruned store items competing for CS2's stringtable baseline buffer on heavy maps such as `ze_santassination_p`. Fourth, 16-player Windows stability on CounterStrikeSharp (`.NET 10`) in late 2026 requires pinning Metamod:Source build `1467+`, CounterStrikeSharp `v1.0.381+` (resolving Windows post-load crashes and nav-lookup regressions), CS2Fixes `v2.2.1`, MultiAddonManager `v1.7.5`, and StripperCS2 `v2.0.1`, paired with scheduled nightly restarts to mitigate open `.NET 10` native-handle and timer memory leaks (`#1486`, `#1487`).

**Audit Scope Caveat:** The raw text of `SERVER_AUDIT_EXPORT.txt` was not attached as a file in that session. This blueprint audits the raw `cs2fixes.cfg` and `cs2-store` `config.toml` uploaded previously, cross-referenced against every launch flag, ConVar, MariaDB binding, and plugin inventory item summarized from `SERVER_AUDIT_EXPORT.txt`.

---

## 1. Valve Native SDR P2P Architecture and Network Hardening

Valve's Steamworks Partner documentation distinguishes two SDR models: Valve-hosted dedicated servers (which require signed certificates, `SDR_LISTEN_PORT`, `SDR_IP`, and an unsolicited public UDP port forward) versus peer-to-peer SDR (`ISteamNetworkingSockets::CreateListenSocketP2P` and `ConnectP2P`), where Steam handles relay traversal automatically. Enabling `net_p2p_listen_dedicated "1"` inside `ConVars` and `CreateListenSocketP2P "2"` inside `NetworkSystem` activates this P2P SDR path on a CS2 dedicated server, routing all external gameplay traffic through Valve's relay PoPs while keeping your home public IP hidden. Crucially, however, SDR transports only real-time game packets; Workshop VPK downloads always travel directly from Steam's UGC/CDN infrastructure to each connecting player's Steam client.

### The `[A:1:...]:0` vs `[G:1:...]:0` and GSLT Conflict

Steam assigns a dedicated server one of two SteamID3 identities strictly based on whether `+sv_setsteamaccount` (your GSLT) is supplied at launch:

| Server Authentication Mode | Launch Parameter | SteamID3 Reported by `status` | Persistence Across Restarts | VAC Secure Mode | Community SDR P2P Evidence |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Anonymous Game Server** | Omit `+sv_setsteamaccount` | `[A:1:<id>:<instance>]` (SteamID64 `902...`) | Ephemeral (rotates on every restart) | Disabled (logs LAN-only notice, bypassed by SDR P2P) | Reported working across Reddit, Steam forum, and 5Stack guides via `connect "[A:1:...]:0"` |
| **Persistent GSLT Server** | `+sv_setsteamaccount <token>` | `[G:1:<id>]` (SteamID64 `855...`) | Persistent (bound to GSLT account) | Activated (`SV: VAC secure mode is activated`) | Unconfirmed for SDR P2P; community guides explicitly instruct removing `+sv_setsteamaccount` |

Because your current `1_start_ze.bat` retains `+sv_setsteamaccount`, running `status` yields a `[G:1:...]` address rather than `[A:1:...]`. Run a quick two-step live A/B test with one friend outside your LAN before opening the lobby:

1. **Test A (GSLT Active):** Launch `1_start_ze.bat` with your GSLT, verify `net_p2p_listen_dedicated` returns `1` in the server console, run `status` to copy `[G:1:...]`, and have your remote friend execute `connect "[G:1:...]:0"` (wrapping the SteamID3 in quotes prevents console parsing errors). If the join succeeds, you retain both a static connect string and VAC secure mode.
2. **Test B (Fallback — Remove GSLT):** If Test A times out, remove `+sv_setsteamaccount <token>` from `1_start_ze.bat`, reboot, copy the newly assigned `[A:1:...]` string from `status`, and have your friend run `connect "[A:1:...]:0"`.

### Auditing `-nomaster`, `+sv_lan 0`, Ports, IP Privacy, and Relay Rate Limits

Under native P2P SDR (`CreateListenSocketP2P 2`), **you do not need to open inbound UDP `27015` in Windows Firewall or forward any port on your router for remote players.** Keep `-port 27015` in `1_start_ze.bat` purely so your local host machine can dial `connect 127.0.0.1:27015`, leave TCP `27015` (RCON) closed everywhere, and **leave router port forwarding disabled**.

Keep `-nomaster` and `+sv_lan 0` active in `1_start_ze.bat`, and `tv_enable 0` in `server.cfg` (CSTV requires a separate `:1` virtual port, accelerates RAM growth, and triggers a tracked MultiAddonManager crash `#21`).

One practical ceiling for a 16-player ZE server over free SDR P2P is Valve's relay rate limiter (`ValveSoftware/GameNetworkingSockets` `#226`, observed around 1 MB/s). Monitor `Netchan` warnings and client loss during chaotic 16-player ZE boss fights; if relay throttling surfaces at peak player count, drop `-maxplayers` to `12` or migrate to a small VPS.

### MultiAddonManager Reconnects Over SDR and Automating `gameinfo` Preservation

Raise `mm_extra_addons_timeout 30` and set `mm_addon_connection_timeout 0`, paired with `mm_cache_clients_with_addons 1`, `mm_cache_clients_duration 0`, and `mm_block_disconnect_messages 1`.

Save an idempotent PowerShell pre-flight patcher (`C:\cs2ze\patch_gameinfo.ps1`) and invoke it inside `1_start_ze.bat` before launching `cs2.exe`:

```powershell
# C:\cs2ze\patch_gameinfo.ps1 — Idempotent Metamod + SDR pre-flight patcher
$gi = "C:\cs2ze\game\csgo\gameinfo.gi"
$bs = "C:\cs2ze\game\csgo\gameinfo_branchspecific.gi"

# 1. Keep Metamod SearchPath directly beneath Game_LowViolence csgo_lv in gameinfo.gi
$giText = Get-Content $gi -Raw
if ($giText -notmatch "csgo/addons/metamod") {
    $giText = $giText -replace "(Game_LowViolence\s+csgo_lv[^\r\n]*)", "`$1`r`n`t`t`tGame`tcsgo/addons/metamod"
    Set-Content -Path $gi -Value $giText -NoNewline
    Write-Host "[Patcher] Re-injected Metamod into gameinfo.gi"
}

# 2. Keep SDR P2P entries in gameinfo_branchspecific.gi without overwriting Valve's SteamAppId block
$bsText = Get-Content $bs -Raw
$changed = $false
if ($bsText -notmatch '"net_p2p_listen_dedicated"') {
    $bsText = $bsText -replace "(ConVars\s*\{)", "`$1`r`n`t`t`"net_p2p_listen_dedicated`" `"1`""
    $changed = $true
}
if ($bsText -notmatch '"CreateListenSocketP2P"') {
    $bsText = $bsText -replace "(\}\s*)$", "`tNetworkSystem`r`n`t{`r`n`t`t`"CreateListenSocketP2P`" `"2`"`r`n`t}`r`n`$1"
    $changed = $true
}
if ($changed) {
    Set-Content -Path $bs -Value $bsText -NoNewline
    Write-Host "[Patcher] Re-injected SDR P2P settings into gameinfo_branchspecific.gi"
}
```

Confirm both patches took effect on every boot by checking `meta list` and verifying `net_p2p_listen_dedicated` prints `1` in the server console.

---

## 2. Client Auto-Downloads, Workshop Pack Audit, and Self-Hosted Addon Pipeline

### Can SDR or MultiAddonManager Distribute Files Without Steam CDN?

**No.** CS2 eliminated Source 1's FastDL (`sv_downloadurl`). Both CS2's base engine and MultiAddonManager send only numeric Workshop IDs during the connection handshake (`S2C_CONNECTION [addons:'<id1>,<id2>']`), instructing the client's Steam app to download compiled `.vpk` packages directly from Steam's UGC/CDN servers.

### Forensic Correction on Late-2026 Workshop Asset Packs (`3304608958`, `3157463861`, `3328582199`)

Automated HTML parsers routinely misreport **live, public** Steam Workshop items as "removed" because Steam renders hidden CSS-toggled notice divs in the raw HTML of normal live Workshop pages. When an item is genuinely deleted or privatized, Steam replaces the page with `"Sorry! There was a problem accessing the item"`.

| Workshop ID | Pack Title & Author | Size & Updated Date | Dec 2026 Public Page Check | Production Verdict for New Online Players |
| :--- | :--- | :--- | :--- | :--- |
| **`3304608958`** | ZOMBIE ESCAPE ASSET PACK cOLa TeaM | **1.838 GB** (Nov 30, 2026) | Public metadata resolves (no `"Sorry!"` error); downloaded cleanly on Dec 11 | **Functional today, operationally fragile:** 1.838 GB creates heavy join friction and timeout risk, mixes legacy/broken models, and gives zero protection if cOLa-TeaM hides or alters it. |
| **`3157463861`** | Custom Asset Pack — Source 2 Zombie Escape | **68.752 MB** (Oct 24, 2026) | Public metadata resolves cleanly | **Live base pack, but predates v2.2 HUD:** Updated Oct 24—nearly a month *before* CS2Fixes v2.2 merged Panorama EntWatch (`#481`) on Nov 22. |
| **`3328582199`** | CS2 Fortnite Emotes & Dances — Cruze03 / Kolka / GoldKingZ | **22.386 MB** (Jan 28, 2026) | Public metadata resolves cleanly | **Mandatory if keeping `FortniteEmotesNDances`:** Required in `mm_extra_addons` by the plugin. Verify live that emote skeletons do not T-pose. |
| **`3224259044` / `3774458513` / `3730505929`** | Third-party Hitmark Packs (Dowzy 7.56 MB; SoulCheese 1.41 MB; SKZ 20.18 MB) | 1.4–20.2 MB | Public metadata resolves | **Avoid third-party hitmark dependencies:** `DearCrazyLeaf/cs2-HitMark` advises hosting your own `.vpcf` Workshop addon. |

### Workflow to Compile, Publish, and Mount a Clean Self-Hosted Workshop Addon

Observe **Steam Subscriber Agreement Section 6.D** (only include assets you authored, open-source plugin assets such as CS2Fixes's `assets_source/panorama/`, or models/sounds you have permission to publish).

| Asset Category | Strict Addon Folder Path (`content\csgo_addons\<addon>\`) | Compilation & Runtime Requirements |
| :--- | :--- | :--- |
| **CS2Fixes v2.2 EntWatch Panorama HUD** | `panorama\layout\custom_game\cs2fixes\` and `panorama\styles\custom_game\cs2fixes\` | Exact `custom_game` paths are mandatory; no `<script>` or disallowed attributes. |
| **Hitmarker `.vpcf` Particles** | `particles\<your_namespace>\*.vpcf` | Must be precached externally in `OnServerPrecacheResources` (omitting `_c`). |
| **Countdown & Hitsound Audio** | `soundevents\*.vsndevts` and `sounds\...\*.vsnd` | Precache the `.vsndevts` file (omitting `_c`) in `OnServerPrecacheResources`. |
| **Custom Player & Weapon Models** | `agents\models\...\*.vmdl` and `weapons\models\...\*.vmdl` | Must target **AnimGraph2** (`worldmodel.vnmgraph` + `worldmodel.vnmskel`); legacy AG1 models T-pose. |

Pipeline steps:
1. Install **Counter-Strike 2 Workshop Tools** DLC (~10 GB).
2. Port any legacy AG1 player models to AnimGraph2 via `SergeantCS2/CS2-AG2-Model-Porter`.
3. Verify the Workshop Tools `gameinfo.gi` patch before building (otherwise `.vpk` compiles with zero models).
4. Compile assets with `resourcecompiler.exe` (`game\bin\win64\resourcecompiler.exe -i <file>`).
5. Upload via **CS2 Workshop Manager** as **Hidden**, switch to **Unlisted** (or Public), and **wait several hours for Steam moderation approval** before adding the ID to `mm_extra_addons`.
6. Keep one unified ID in `mm_extra_addons` (do not split into `mm_client_extra_addons` due to `#75`/`#90`).

---

## 3. Verified CS2 Zombie Escape Maps, GFL Configs, and Anti-Loop Rotation

### Verification of `3307061089` (`ze_santassination_p`) and Starter Rotation Footprint

Workshop ID **`3307061089` (`ze_santassination_p`, `462.252 MB`)** resolves cleanly on Steam Workshop. For Santassination-class maps, if clients disconnect with baseline overflow errors, raise `sv_temp_baseline_string_table_buffer_size` above `524288` (e.g., `1048576` or `1280000`) inside `gameinfo_branchspecific.gi`'s `ConVars` block.

### Curated 16-Map Starter ZE Rotation (December 2026)

Smoke-test each ID once via `c_rcon host_workshop_map <id>` and verify exact internal `.vpk` map name via `status` before activating in `maplist.jsonc`.

| Rotation Tier | Map Title | Workshop ID | File Size | Gameplay Profile & Server Notes |
| :--- | :--- | :--- | :--- | :--- |
| **Classic Boss & Item** | `ze_santassination_p` | `3307061089` | 462.25 MB | 3-Act + Extreme boss/item/laser legend; raise stringtable baseline buffer. |
| **Classic Boss & Item** | `ze_FFXII_Ridorana_Cataract` | `3838013659` | 536.38 MB | 2026 Kuroki/Lolop/Tenshi remaster; Nov 2026 GFL EntWatch + BossHud configs. |
| **Classic Boss & Item** | `ze_FFVII_Mako_Reactor_v6_p` | `3273375829` | 534.28 MB | Source2ZE port; benchmark materia, Bahamut boss, and Sephiroth lasers. |
| **Classic Boss & Item** | `ze_Pirates_Port_Royal` | `3381572627` (alt `3387492829`) | 434.58 MB | 6 levels, 4 bosses, 7 items; Nov 2026 GFL BossHud update. |
| **Classic Boss & Item** | `ze_Serpentis_Temple` | `3357015378` | 376.69 MB | Ayano port of Nostar & Moltard classic; multi-stage bosses and parkour. |
| **Classic Boss & Item** | `ze_FFXII_Paramina_Rift` | `3353405580` | 253.18 MB | CS:GO `a8t` port by Ayano/IntimateLover; active in GFL collection. |
| **Classic Boss & Item** | `ze_fapescape_rote_p` | `3231280179` | Unlisted | Source2ZE port; multi-stage Lego bosses and high item variety. |
| **Classic Boss & Item** | `ze_mist_p` | `3318559672` | 174.82 MB | Source2ZE port; atmospheric multi-stage holds and bosses. |
| **Laser & Bhop Practice** | `ze_offliner` | `3255547370` | 178.54 MB | 7ychu5/M4dara laser and bhop trainer; active in GFL collection. |
| **Laser & Bhop Practice** | `ze_grau_p` | `3246171131` | 291.07 MB | Source2ZE port; elite bullet-hell and laser progression. |
| **Laser & Bhop Practice** | `ze_gris` | `3389982625` | 296.86 MB | Minimalist boss and multi-pattern laser classic by k4mor1 K.. |
| **Laser & Bhop Practice** | `ze_immortal_flame` | `3292773390` | Unlisted | Music-synced laser spam map by Charta. |
| **Beginner / Low-Pop** | `ze_minecraft_p` | `3215084604` | 47.33 MB | Fast 47 MB download; ideal default boot and warmup map. |
| **Beginner / Low-Pop** | `ze_tilex_escape_p` | `3109957993` | 80.87 MB | Lightweight, clean holds and introductory lasers. |
| **Beginner / Low-Pop** | `ze_ShroomForest2_p` | `3258673372` | 194.44 MB | Forgiving multi-stage classic with accessible bosses. |
| **Beginner / Low-Pop** | `ze_Boatescape888` | `3169214837` | 341.81 MB | Ayano port with 16 boatescape variants; lively at 6–12 players. |

Optional: `ze_omochiX` (`3280980480`, requires `cs2f_use_old_push 1`), `ze_Diddle` (`3758028511`). Exclude `ze_Pirates_Port_Royal_Xmas` (`3839631167`, author warns removal Dec 27).

### Pairing `gflze/CS2-ZE-Configs` and Production `maplist.jsonc` Anti-Loop Design

| GFL Repository Folder | Exact Windows Server Destination | Format & Compatibility Rule |
| :--- | :--- | :--- |
| `entwatch/` | `C:\cs2ze\game\csgo\addons\cs2fixes\configs\entwatch\maps\` | `.jsonc` array matching exact map name |
| `bosshud/` | `C:\cs2ze\game\csgo\addons\counterstrikesharp\configs\plugins\BossHud\maps\` | CS2 JSON array (`name`, `breakable`, `counter`, `iterator`, `backup`, `trigger`) |
| `stripper/` | `C:\cs2ze\game\csgo\addons\StripperCS2\maps\` | 3-level `<map>\<world>\<lump>.jsonc` tree |
| `mapcfg/` | `C:\cs2ze\game\csgo\addons\cs2fixes\cfg\maps\` | **Never place in `csgo\cfg\maps\`** post-Oct 14, 2026 CS2Fixes update |
| `cs2fixes/` | `C:\cs2ze\game\csgo\addons\cs2fixes\configs\` | Reference `cvar_whitelist.jsonc` when `cs2f_cvarwhitelist_enable 1` |

```jsonc
// C:\cs2ze\game\csgo\addons\cs2fixes\configs\maplist.jsonc
{
  "Maps": {
    "ze_minecraft_p":             { "enabled": true, "workshop_id": 3215084604, "min_players": 0, "cooldown": 2 },
    "ze_tilex_escape_p":          { "enabled": true, "workshop_id": 3109957993, "min_players": 0, "cooldown": 2 },
    "ze_shroomforest2_p":         { "enabled": true, "workshop_id": 3258673372, "min_players": 0, "cooldown": 3 },
    "ze_boatescape888":           { "enabled": true, "workshop_id": 3169214837, "min_players": 0, "cooldown": 2 },
    "ze_offliner":                { "enabled": true, "workshop_id": 3255547370, "min_players": 0, "cooldown": 2 },
    "ze_immortal_flame":          { "enabled": true, "workshop_id": 3292773390, "min_players": 0, "cooldown": 3 },
    "ze_gris":                    { "enabled": true, "workshop_id": 3389982625, "min_players": 0, "cooldown": 3 },
    "ze_grau_p":                  { "enabled": true, "workshop_id": 3246171131, "min_players": 4, "cooldown": 4 },
    "ze_mist_p":                  { "enabled": true, "workshop_id": 3318559672, "min_players": 4, "cooldown": 3 },
    "ze_fapescape_rote_p":        { "enabled": true, "workshop_id": 3231280179, "min_players": 4, "cooldown": 4 },
    "ze_ffxii_paramina_rift":     { "enabled": true, "workshop_id": 3353405580, "min_players": 4, "cooldown": 4 },
    "ze_serpentis_temple":        { "enabled": true, "workshop_id": 3357015378, "min_players": 6, "cooldown": 4 },
    "ze_pirates_port_royal":      { "enabled": true, "workshop_id": 3381572627, "min_players": 6, "cooldown": 4 },
    "ze_ffvii_mako_reactor_v6_p": { "enabled": true, "workshop_id": 3273375829, "min_players": 6, "cooldown": 4 },
    "ze_ffxii_ridorana_cataract": { "enabled": true, "workshop_id": 3838013659, "min_players": 6, "cooldown": 4 },
    "ze_santassination_p":        { "enabled": true, "workshop_id": 3307061089, "min_players": 8, "cooldown": 5 }
  }
}
```

---

## 4. File-by-File Multiplayer Battle-Testing Audit and 16-Player Windows Stability

### Startup Script, `server.cfg`, `gamemode_casual_server.cfg`
- `1_start_ze.bat`: Invoke `patch_gameinfo.ps1` before `cs2.exe`; resolve GSLT vs `[A:1:...]:0`; boot on lightweight `ze_minecraft_p` (`3215084604`); wrap `cs2.exe` in a `:restart_loop`.
- `server.cfg`: Add `sv_pure 0` and keep `sv_hibernate_when_empty 0`, `sv_lan 0`, `sv_cheats 0`, `tv_enable 0`, strong `rcon_password`.
- `gamemode_casual_server.cfg`:
```cfg
mp_endmatch_votenextmap 0
mp_match_end_restart 0
mp_match_end_changelevel 1
bot_quota 0
mp_limitteams 0
mp_autoteambalance 0
mp_solid_teammates 0
mp_friendlyfire 0
mp_warmuptime 20
mp_freezetime 2
mp_roundtime 30
mp_buy_anywhere 1
mp_buytime 9999
mp_maxmoney 65535
mp_startmoney 65535
mp_afterroundmoney 65535
sv_infinite_ammo 2
sv_legacy_jump 1
sv_enablebunnyhopping 1
sv_autobunnyhopping 1
sv_staminajumpcost 0
sv_staminalandcost 0
sv_airaccelerate 150
sv_maxvelocity 3500
```

### CS2Fixes (`addons\cs2fixes\cfg\cs2fixes.cfg`)
```cfg
cs2f_fix_game_bans              1
cs2f_block_nav_lookup           1
cs2f_fix_pusher_solid_toggle    1
cs2f_drop_map_weapons           1
cs2f_prevent_using_players      1
cs2f_cvarwhitelist_enable       1
cs2f_block_particle_msgs        0
cs2f_commands_enable            1
cs2f_admin_commands_enable      1
cs2f_weapons_enable             1
cs2f_stopsound_enable           1
cs2f_noblock_enable             1
cs2f_noblock_grenades           1
cs2f_hide_enable                1
cs2f_trigger_timer_enable       1
cs2f_infinite_reserve_ammo      1
cs2f_movement_unlocker_enable   1
cs2f_use_old_push               1
cs2f_allow_duck_spam            1
cs2f_noshake_enable             1
cs2f_topdefender_enable         1
cs2f_leader_enable              1
cs2f_enable_button_watch        1
cs2f_thirdperson_enable         1
entwatch_enable                 1
entwatch_hud                    1
cs2f_votemanager_enable         1
cs2f_vote_maps_cooldown         3.0
cs2f_vote_bypass_cd_max_count   6
cs2f_vote_max_maps              6
cs2f_vote_max_nominations       5
cs2f_extend_mode                2
cs2f_extends                    2
cs2f_extend_time                20
cs2f_idle_kick_time             10.0
cs2f_idle_kick_min_players      12
zr_enable                       1
zr_knockback_scale              5.0
zr_infect_spawn_time_min        15
zr_infect_spawn_time_max        15
zr_infect_spawn_mz_ratio        7
zr_infect_min_count_req         2
cs2f_mapmigrations_20260121     2
cs2f_mapmigrations_20260420     2
cs2f_mapmigrations_20260922     2
cs2f_fix_hud_flashing           0
cs2f_disable_hud_outside_round  0
cs2f_hud_duration_leeway        2
```

### MultiAddonManager & Store & Plugins
- `multiaddonmanager.cfg`: Pin `v1.7.5`, set `mm_extra_addons_timeout 30`, `mm_addon_connection_timeout 0`, `mm_addon_mount_download 0`, `mm_cache_clients_with_addons 1`, `mm_cache_clients_duration 0`, `mm_block_disconnect_messages 1`.
- `cs2-store`: Set `Model0Model1Flag = ""`, `EnableConfirmMenu = false`, `ApplyPlayerskinDelay = 0.25` if needed, prune `cs2-store.json` from 413 items down to ~60–120 AG2-verified items, verify `MySqlConnector.dll` `2.6.1+`, and add `max_connections = 100` + `innodb_buffer_pool_size = 256M` to `my.ini`.
- `PracticeCmd` & `HealthshotCmd`: Gate practice commands behind `@css/root`/`@css/cheats` and add a per-round cap on `!hshot` (e.g., 1 per round) for multiplayer.
- `FortniteEmotesNDances`: Restrict to Warmup/FreezeTime or 30–60s cooldown + block Zombies; requires `3328582199` in `mm_extra_addons`.
- `cs2-HitMark`: Cap `hm_max_particles_per_player` at `15`–`25`.

### Windows Binary Compatibility & Host Hardening

| Component | Minimum Verified Windows Build (Dec 2026) | Key Late-2026 Fixes & Open Watchlist |
| :--- | :--- | :--- |
| **Metamod:Source** | **`2.0-dev` Build `1467` or newer** | KHook ABI required by MAM `v1.6+`, StripperCS2 `v2.0+`, CSSharp `v1.0.375+`. |
| **CounterStrikeSharp** | **`v1.0.381` (`with-runtime-windows`, `.NET 10`)** | Fixes `v1.0.379` crash (`#1491`), nav lookup (`#1493`), schema OOB (`#1499`). Watch `#1486`, `#1487`, `#1508`, `#1510`. |
| **CS2Fixes** | **`v2.2.1`** (Nov 24, 2026) | Panorama EntWatch (`#481`), mover push-trace fix, `addons/cs2fixes/cfg` migration. |
| **MultiAddonManager** | **`v1.7.5-windows.zip`** | Fixes Steam-logon download retry (`#78`), `mm_client_extra_addons` (`#75`). Watch `#88`, `#90`. |
| **StripperCS2** | **`v2.0.1-windows.zip`** | KHook-migrated for Metamod `1461+` with 2026-09-22 lump offset update. |
| **AcceleratorCS2** | **Latest release (`Source2ZE/AcceleratorCS2`)** | Recommended for native crash minidumps. |

Host checklist:
1. Install current Visual Studio C++ x64 Redistributables.
2. Disable Windows Console QuickEdit Mode on `1_start_ze.bat`.
3. Exclude `C:\cs2ze\` and `C:\cs2ze\mariadb\data\` from Windows Defender real-time scanning.
4. Set Windows Power Plan to High Performance.
5. Schedule a clean nightly restart via Windows Task Scheduler.
