# CS2 Zombie Escape (cOLa-TeaM Style) — Roadmap & Lessons Learned

Local Windows CS2 ZE practice server in `C:\cs2ze\` (`connect 127.0.0.1:27015`).

---

## 1. Completed & Verified Setup

### Core Plugins & Frameworks
- **Metamod:Source + CS2Fixes (Zombie:Reborn) + MultiAddonManager**
  - Workshop Pack `3304608958` mounted in `game\csgo\cfg\multiaddonmanager\multiaddonmanager.cfg`.
- **CounterStrikeSharp** (`game\csgo\addons\counterstrikesharp\configs\core.json`)
  - `FollowCS2ServerGuidelines = false` (required for `cs2-store` `customweapon` module).
  - `@css/root` admin configured in `configs\admins.json` (`76561198660739935`).
- **5 CounterStrikeSharp Plugins Installed** (`game\csgo\addons\counterstrikesharp\plugins\`):
  1. `cs2-store` (24 modules loaded)
  2. `CS2MenuManager_MenuManager` (`WasdMenu`: `W/S` scroll, `D` select, `A` back, `Tab` exit)
  3. `FortniteEmotesNDances` v1.1.8 (80 emotes/dances wired to `models/otakku/emote/otakku_emotes.vmdl` & `soundevents/soundevents_emote.vsndevts`, `0` cooldown, `1.0` volume)
  4. `HealthBar-HitMark-GoldKingZ` v1.0.1 (Zombie HealthBar enabled, Style `2`, original CS2 hit/headshot sounds preserved)
  5. `HealthshotCmd` v1.3.0 (custom compiled `.dll` supporting `say !hshot`, `/hshot`, and `css_hshot`)

### Database & Persistence
- **Portable MariaDB 11.4.0** installed in `C:\cs2ze\mariadb\`
  - Database `cs2store` on `127.0.0.1:3306` (`User = "root"`, `Pass = "<REDACTED_DB_PASS>"`).
  - Wired into `game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\config.toml`.
  - Auto-starts minimized and cleanly shuts down via `game\bin\win64\1_start_ze.bat`.

### Store Inventory (`cs2-store.json`)
- Extracted directly from `3304608958_dir.vpk` and decompiled `scripts/weapons.vdata_c` (`"price": "0"` on all items):
  - **Player Model Skins** → **Humans** (206 models across Wuthering Waves, Gacha & Blue Archive, Anime & Vocaloid, Fortnite, Videojuegos & Movies, Memes & Misc; `"team": "CounterTerrorist"`, `"slot": "3"`) & **Zombies** (25 models; `"team": "Terrorist"`, `"slot": "2"`).
  - **Skin color** (7 `coloredskin` tints).
  - **Wings** (17 wings, gliders, and attachments).
  - **Custom Weapons** (143 real `Class:Subclass` entries from `weapons.vdata_c` across 21 weapon categories).
  - **Buy Weapon** (14 quick-buy ZE weapons, grenades, and Healthshot).

### Zombie:Reborn & Offline Practice Gameplay
- **`playerclass.jsonc`:** `Default Human` (100 HP), `Classic Zombie` (5000 HP, 100 HP/5s regen), `MotherZombie` (10000 HP, 200 HP/5s regen, 0.85 knockback).
- **`weapons.jsonc`:** Balanced ZE knockback (`p90: 1.35`, `bizon: 1.25`, `negev: 1.45`, `m249: 1.5`, `xm1014: 1.6`, `awp: 2.5`, `hegrenade: 3.5`, `molotov/incgrenade: 5.0`, `healthshot: enabled`).
- **`cs2fixes.cfg`:** `cs2f_stopsound_enable 1`, `cs2f_flashlight_enable 2`, `cs2f_free_armor 2`, `cs2f_noshake_enable 1`, `cs2f_block_molotov_self_dmg 1`, `cs2f_topdefender_enable 1`, `zr_ztele_allow_humans 1`, `cs2f_fix_hud_flashing 1`, `cs2f_leader_mute_player_pings 0`.
- **`gamemode_casual_server.cfg`:** 5 test bots (`bot_quota 5`), `mp_friendlyfire 0`, `ff_damage_reduction_* 0`, `ammo_item_limit_healthshot 10`, `mp_weapons_allow_typecount -1` (unlimited weapon buys), `ammo_grenade_limit_total 10`.

---

## 2. Hard Lessons Learned ("What We Thought Was Good vs. Reality")

| What We Tried / Assumed | What Actually Happened | Actual Solution |
| --- | --- | --- |
| Filter out `_nohitbox` models from `cs2-store.json` | Hid ~90% of cOLa's Human skins (Wuthering Waves, Blue Archive, Fortnite, Anime) | cOLa-TeaM uses `_nohitbox.vmdl` for all Human ZE skins; keep `_nohitbox`, only filter `_arms`/`_body`/`_barrel`/`_mag` |
| Leave `FollowCS2ServerGuidelines = true` in `core.json` | Crashed `cs2-store` on `Item_CustomWeapon` (`m_OriginalOwnerXuidLow`) | Must be `false` for `cs2-store` `customweapon` |
| Add `"team": "3"` / `"2"` onto individual `playerskin` items | `cs2-store` filtered every skin out (`No available options in this menu`) | Put `"team": "CounterTerrorist"` / `"Terrorist"` **only on the category**, and use `"slot": "3"` (CT) / `"slot": "2"` (T) on items |
| Use `"weapon": "weapon_ak47:path.vmdl"` or `"weapon_ak47"` for `customweapon` | Custom gun skins didn't apply | `cs2-store` v33 requires `base_class:vdata_subclass` (extracted by decompiling `scripts/weapons.vdata_c` with `Source2Viewer-CLI`) |
| Write `playerclass.jsonc` with string array `"models": ["...vmdl"]` and omit `"enabled"` / `"color"` / `"skins"` | `CS2Fixes` threw `unspecified model entry key: modelname` or crashed on startup | Use official `Source2ZE/CS2Fixes` schema: `"enabled": true`, `"models": [{"modelname": "...", "color": "255 255 255", "skins": [0]}]` |
| Configure bots/limits only in `server.cfg` | `gamemode_casual.cfg` executed *after* `server.cfg` and reset `bot_quota`, `mp_friendlyfire 1`, `mp_weapons_allow_typecount 2` | Override them in `gamemode_casual_server.cfg`, which executes **last** |
| Mount dead workshop ID `3446191649` for hitmark particles | Failed download and forced double map reload on startup | Removed `3446191649`; kept `HealthBar` + original CS2 hit sounds |
| Rely on `[ConsoleCommand("css_hshot")]` alone for `bind x "say !hshot"` | `say !hshot` binds didn't trigger `[ConsoleCommand]` reliably | Added `AddCommandListener("say", ...)` and `AddCommandListener("say_team", ...)` in `HealthshotCmd.dll` |
| Disable Windows `Default Beep` globally for the server console chime | Mutes alerts for all Windows apps | Mute only **Console Window Host** / dedicated server `cs2.exe` in Windows Volume Mixer; set `mmsys.cpl` → Communications → **Do nothing** |
| Send prompts to Gemini via browser automation for every lookup | Takes ~2–3 minutes per prompt (browser navigation + waiting for full generation) | Reserve browser Gemini prompts strictly for high-level deep-dive synthesis; pull GitHub repos/releases, decompile VPKs, and compile `.NET 10` plugins directly locally |

---

## 3. Known Quirks & Things Left to Polish

- **Zombie Bots Swinging After You're Infected:** Because `server.cfg` has `mp_ignore_round_win_conditions 1`, rounds don't end when all Humans turn Zombie, so bots keep swinging at their cached `m_enemy` (deals 0 damage). Set `mp_ignore_round_win_conditions 0` in `server.cfg` for normal ZE rounds, or use `rcon bot_zombie 1` when testing solo.
- **10..1 Numeric Voice Countdown:** `3304608958_dir.vpk` includes `sounds/zr/countdown/1..10.vsnd_c`, but `CS2Fixes` does not have a built-in countdown voice player — needs a dedicated CounterStrikeSharp countdown plugin (or map VScript) if desired.
- **Custom Weapon Switch/Reload Sounds:** Most custom `.vmdl` gun ports in `3304608958` only have firing sounds (`__single`) and no reload/draw AnimGraph2 sound events; stock guns (no custom skin equipped in `!inv`) have full CS2 sounds.
- **Saysounds (`sounds/cola/says_cola/`):** Available in `3304608958_dir.vpk` if you ever want a `"Sounds"` category in `!store`.
- **Backup Cleanup:** `.bak` files exist alongside edited configs; safe to delete once you're happy with everything.

---

## 4. Next Stage Roadmap — ZE Maps & Laser Practice

1. **Test MariaDB Persistence:** Join `connect 127.0.0.1:27015`, equip Human skin + Zombie skin (once T) + Wings + Custom Weapons, reconnect/change map, and confirm they persist.
2. **Switch to Normal ZE Rounds (Optional):** Set `mp_ignore_round_win_conditions 0` in `game\csgo\cfg\server.cfg` when ready for full round-reset gameplay.
3. **Add & Load ZE Workshop Maps:**
   - Find ZE map Workshop IDs (e.g. Mako Reactor, Santassination, Frostdrake, Lasers/Boss maps).
   - Load via `rcon host_workshop_map <workshop_id>`.
   - Optionally populate `game\csgo\addons\cs2fixes\configs\maplist.jsonc` and enable `cs2f_votemanager_enable 1` for `!rtv` / `!nominate`.
4. **Laser & Boss Practice Setup:**
   - `rcon bot_quota 0` (solo) or `rcon bot_zombie 1`
   - `rcon host_timescale 0.6` (slow-motion for learning laser patterns; `1.0` for normal speed)
   - `noclip` (or `!noclip`) to reach the laser/boss room
   - `getpos` / `setpos ...` in client console (`~`) to checkpoint right before lasers and repeat infinitely.

---

## 5. Official Source2ZE / Community Ecosystem Backlog (To Add & Polish)

Based on `Source2ZE` and community CS2 ZE server guidelines:

### A. Hitmarkers (Little "X" Marks for Zombies & Bosses)
- [x] **cOLa `.vpcf` Hitmarkers & Digits Wired & Precached:** `3304608958_dir.vpk` contains `cola_hitmarker.vpcf`, `cola_hitmarker_head.vpcf`, `cola_boss_crosshair_diamond.vpcf`, and `0.vpcf`..`9.vpcf` — all precached by `ZrCountdownAudio`.
- [x] **Replaced `HealthBar-HitMark-GoldKingZ` with `DearCrazyLeaf/cs2-HitMark`:** Compiled `cs2-HitMarkApi.dll` + `cs2-HitMark.dll` for `.NET 10`, wired to MariaDB `cs2store` (`!hitmark` / `!hitsound` persistent toggles) and original CS2 hit sounds.
- [x] **Boss Entity Hitmarkers (`BossHitMarkBridge.dll`):** Compiled bridge hooking `Listeners.OnEntityTakeDamagePre` on `func_breakable` / `func_physbox` / `func_physbox_multiplayer` filtered by `BossHud` map configs, calling `IHitMarkApi.StartHitMark`.

### B. BossHP & EntWatch (Essential for Real ZE Maps)
- [x] **Installed `NVedsted/cs2-BossHud`** into `addons/counterstrikesharp/plugins/BossHud/`.
- [x] **Synced `gflze/CS2-ZE-Configs`:** Imported 199 `BossHud` configs, 218 `EntWatch` configs, and 26 `StripperCS2` map configs.

### C. Map Port Fixes (`Source2ZE/StripperCS2`)
- [x] **Installed `Source2ZE/StripperCS2` v2.0.1** into `addons/StripperCS2/` + `addons/metamod/StripperCS2.vdf`.

### D. Movement & Audio Polish
- [x] **CS:GO ZE Movement Feel:** Enabled `cs2f_movement_unlocker_enable 1`, `cs2f_use_old_push 1`, `cs2f_allow_duck_spam 1`, `cs2f_fix_pusher_solid_toggle 1`, and `cs2f_prevent_using_players 1` in `cs2fixes.cfg`.
- [x] **10..1 Voice Countdown:** Compiled `ZrCountdownAudio.dll` (`Sound.10`..`Sound.1` from `soundevents/soundevents_cola_countdown.vsndevts`), synced to `EventRoundFreezeEnd` + `zr_infect_spawn_time_min`.
- [ ] **Back Up `3304608958` Workshop Folder:** Copy `C:\cs2ze\game\bin\win64\steamapps\workshop\content\730\3304608958\` outside Steam (`mm_addon_mount_download 0` is already locked).
- [ ] **Normal ZE Round Flow:** Switch `mp_ignore_round_win_conditions 0` in `server.cfg` once done testing solo.
