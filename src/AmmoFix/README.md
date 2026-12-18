# ZE Universal AmmoFix (`v4.1.0`)

## Overview & Problem Solved
In CS2 Zombie Escape, ported CS:GO **Ammo** items (such as `ze_shroomforest2_p`'s Ammo item) fire their particle and EntWatch cooldown, but CS2's engine no longer refills active weapon magazines (`m_iClip1`) from legacy `game_player_equip` / `trigger_multiple` setups under `sv_cheats 0`. **AmmoFix** solves this universally across ZE maps using a 3-layer `Clip1` refill system without requiring `sv_cheats 1`.

## Features
- **Layer 1 (`trigger_multiple` / `trigger_once`):** Tracks players inside `*ammo*`-named or EntWatch-linked triggers (`OnStartTouch`, `OnEndTouch`, `OnEndTouchAll`).
- **Layer 2 (EntWatch Aura + Owner-Verified Button Fallback):** Reads `addons/cs2fixes/configs/entwatch/maps/<map>.jsonc` (or `.json`) and activates a `12s` (`400`-unit radius) `Clip1` aura when Ammo relays, filters, timers, or owner-verified `func_button`s fire.
- **Layer 3 (`EventWeaponFire` + `Server.NextFrame` + `0.10s` Sync):** Keeps `Clip1` topped up to `VData.MaxClip1` and syncs `m_iClip1` / `m_pReserveAmmo` via `Utilities.SetStateChanged` for all alive Humans (`CounterTerrorist`) in range.
- **Live 15-Second Entity Tracer (`css_ammodebug`):** Inspects loaded EntWatch Ammo items, map `game_player_equip` / `point_servercommand` entities, and traces live entity outputs for 15 seconds.

## Requirements
- CounterStrikeSharp `v1.0.381+` (`.NET 10`)
- CS2Fixes `v2.2.1+` with:
  ```cfg
  entwatch_enable 1
  cs2f_infinite_reserve_ammo 1
  ```
- Per-map EntWatch configs in `game/csgo/addons/cs2fixes/configs/entwatch/maps/<map>.jsonc`

## Plug-and-Play Installation
### Drop-In Folder Tree
```text
game/csgo/
└── addons/
    └── counterstrikesharp/
        └── plugins/
            └── AmmoFix/
                └── AmmoFix.dll
```

### Build From Source
```powershell
dotnet build src\AmmoFix\AmmoFix.csproj -c Release
```

## Commands & Permissions
| Command | Permission | Arguments | Description |
| :--- | :--- | :--- | :--- |
| `css_ammodebug` | `@css/root` | *(none)* | Prints EntWatch Ammo config, map entities, active weapon `Clip1`, and starts a 15s live entity output trace |
| `css_ammodebug test` | `@css/root` | `test` | Grants a 5s direct `Clip1` refill buff to the calling player to verify `m_iClip1` sync |
| `css_ammodebug stop` | `@css/root` | `stop` | Stops the 15s live entity trace early |

## 30-Second In-Game Verification
1. Load a map with an Ammo item (e.g. `ze_shroomforest2_p`).
2. Run `css_ammodebug` in your client console (or `css_ammodebug test` to test `Clip1` lock directly).
3. Expected output: `ResolvedEntWatchFile='...\ze_shroomforest2_p.jsonc'` and `ConfiguredAmmoItems=1` (or more).
4. Pick up the Ammo item, press `E`, and fire—your magazine `Clip1` stays full while inside the aura.

## Troubleshooting
- **`ConfiguredAmmoItems=0` / `<NOT FOUND>`:** Ensure the map's `.jsonc` exists under `game/csgo/addons/cs2fixes/configs/entwatch/maps/`.
- **`css_ammodebug` says no permission:** Grant your SteamID64 `@css/root` in `addons/counterstrikesharp/configs/admins.json`.
