# PracticeCmd (`v1.3.0`)

## Overview & Problem Solved
Provides an admin-only ZE laser/map practice toolkit (`!ze`, `!god`, `!noclip`, `!saveloc`, `!tele`, `!hp`, `!slow`) that stays **disabled in live multiplayer** unless an admin explicitly enables `ze_practice_mode 1`.

## Features
- Gated behind `ze_practice_mode` (defaults to `0`).
- Every command is guarded by `@css/cheats` or `@css/root` + explicit `AdminManager.PlayerHasPermissions` checks.
- Supports `CS2MenuManager` menu (`!ze` / `!practice` / `!admin`) if installed.

## Requirements
- CounterStrikeSharp `v1.0.381+` (`.NET 10`)
- Optional: `CS2MenuManager` for interactive menu

## Plug-and-Play Installation
### Drop-In Folder Tree
```text
game/csgo/
└── addons/
    └── counterstrikesharp/
        └── plugins/
            └── PracticeCmd/
                └── PracticeCmd.dll
```

### Build From Source
```powershell
dotnet build src\PracticeCmd\PracticeCmd.csproj -c Release
```

## Commands & Permissions
| Command | Permission | Arguments | Description |
| :--- | :--- | :--- | :--- |
| `ze_practice_mode` | `@css/root` | `0` \| `1` | Enables or disables practice commands |
| `css_ze` / `css_practice` / `css_admin` | `@css/root` | *(none)* | Opens the ZE Practice Admin Menu |
| `css_god` | `@css/cheats` | *(none)* | Toggles godmode |
| `css_noclip` | `@css/cheats` | *(none)* | Toggles noclip |
| `css_saveloc` / `css_tele` | `@css/cheats` | *(none)* | Saves or teleports to your saved location |
| `css_hp` | `@css/cheats` | `<amount>` | Sets your HP |
| `css_slow` | `@css/root` | *(none)* | Toggles slow motion for laser practice |

## 30-Second In-Game Verification
1. Run `ze_practice_mode 1` in server console/RCON.
2. In-game as an `@css/cheats` admin, type `!noclip` or `!saveloc` / `!tele`.
3. Set `ze_practice_mode 0` before public play.

## Troubleshooting
- **Commands say practice mode is disabled:** Run `ze_practice_mode 1` first.
- **Permission denied:** Ensure your SteamID64 has `@css/root` or `@css/cheats` in `admins.json`.
