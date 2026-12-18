# ZE Unpicked Item Spawn Glow (`v4.1.0`)

## Overview & Problem Solved
CS2Fixes's built-in `entwatch_glow 9999` only glows **dropped** EntWatch items—unpicked map-spawned weapons do not glow through walls at round start. **ItemSpawnGlow** attaches a crash-safe `prop_dynamic` glow proxy (`GlowType = 3`, `kRenderNormal` `alpha = 255`) in each item's EntWatch RGB color at spawn, then removes it on first pickup so CS2Fixes `entwatch_glow 9999` takes over cleanly.

## Features
- **Crash-Safe Entity Lifecycle (`v4.1.0`):** Calls `DispatchSpawn()` *before* `SetModel()`, defers round-start scanning by `1.5s`, and keeps forced `CheckTransmit` off by default (`_forceTransmit = false`) to prevent `EF_IN_STAGING_LIST` / `WriteEnterPVS` engine crashes.
- **Full EntWatch Color Support:** Parses hex (`#RRGGBB`), RGB (`R G B`), and all 19 GFL/CS2Fixes color aliases (`darkred`, `olive`, `blue`, `gold`, etc.).
- **Clean Handoff:** Detaches immediately on `OnPlayerPickup` / `EventItemPickup` / `OwnerEntity` valid so CS2Fixes `entwatch_glow 9999` handles dropped-item glow with zero conflict.
- **Live Inspector (`css_glowdebug`):** Prints matched weapons, HammerIDs, model paths, and proxy entity states.

## Requirements
- CounterStrikeSharp `v1.0.381+` (`.NET 10`)
- CS2Fixes `v2.2.1+` with:
  ```cfg
  entwatch_enable 1
  entwatch_glow 9999
  entwatch_glow_team 0
  ```
- **Do NOT disable** `entwatch_enable 1` or `entwatch_glow 9999`.

## Plug-and-Play Installation
### Drop-In Folder Tree
```text
game/csgo/
└── addons/
    └── counterstrikesharp/
        └── plugins/
            └── ItemSpawnGlow/
                └── ItemSpawnGlow.dll
```

### Build From Source
```powershell
dotnet build src\ItemSpawnGlow\ItemSpawnGlow.csproj -c Release
```

## Commands & Permissions
| Command | Permission | Arguments | Description |
| :--- | :--- | :--- | :--- |
| `css_glowdebug` | `@css/root` | *(none)* | Prints EntWatch config path, configured weapons, active glow proxies, and matched `weapon_*` entities |
| `css_glowdebug all` | `@css/root` | `all` | Lists all live `weapon_*` entities on the map (up to 35) |
| `css_glowdebug rescan` | `@css/root` | `rescan` | Reloads EntWatch config and re-attaches spawn glows |
| `css_glowdebug mode` | `@css/root` | `relay` \| `direct` | Switches between 2-entity `RelayFollow` and 1-entity `DirectFollow` |
| `css_glowdebug transmit` | `@css/root` | `on` \| `off` | Toggles forced `CheckTransmit` (default `off`) |
| `css_glowdebug verbose` | `@css/root` | `verbose` | Toggles verbose console logging |

## 30-Second In-Game Verification
1. Load any EntWatch map (e.g. `ze_shroomforest2_p` or `ze_santassination_p`).
2. Wait `2s` after round start, then run `css_glowdebug` in your client console.
3. Expected output: `ResolvedEntWatchFile='...\<map>.jsonc'`, `ActiveGlows > 0`, and unpicked item pistols glowing through walls in their EntWatch colors.

## Troubleshooting
- **`ActiveGlows=0`:** Make sure the map has an EntWatch `.jsonc` file in `game/csgo/addons/cs2fixes/configs/entwatch/maps/` and `entwatch_glow` is `> 0`.
- **No glow after pickup/drop:** Confirm `entwatch_enable 1` and `entwatch_glow 9999` are set in `cs2fixes.cfg`.
