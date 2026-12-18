# CS2Fixes Local User Preferences API (`v1.0.2`)

## Overview & Problem Solved
CS2Fixes's `!hud` (EntWatch HUD position/color/size) resets on every map change or reconnect unless `cs2f_user_prefs_api` points to a working REST endpoint. **UserPrefsLocal** runs an embedded, loopback-only (`127.0.0.1:8787/prefs/`) HTTP server inside CounterStrikeSharp—no external database, no IIS/nginx, and no Windows admin URL ACL required—and lets you promote your own `!hud` layout as the default for all new players.

## Features
- **Loopback-Only HTTP (`127.0.0.1:8787/prefs/`):** Never exposed to the internet.
- **Persistent JSON Storage:** Saves player preferences to `game/csgo/addons/cs2fixes/data/user_prefs_local.json`.
- **New-Player Default Seeding:** `css_userprefs_promote_defaults <SteamID64>` copies your saved `!hud` layout into `user_prefs_defaults.json` so every new player starts with a clean HUD.

## Requirements
- CounterStrikeSharp `v1.0.381+` (`.NET 10`)
- CS2Fixes `v2.2.1+` with the **trailing slash** in `cs2fixes.cfg`:
  ```cfg
  cs2f_user_prefs_api "http://127.0.0.1:8787/prefs/"
  ```

## Plug-and-Play Installation
### Drop-In Folder Tree
```text
game/csgo/
└── addons/
    └── counterstrikesharp/
        └── plugins/
            └── UserPrefsLocal/
                └── UserPrefsLocal.dll
```

### Build From Source
```powershell
dotnet build src\UserPrefsLocal\UserPrefsLocal.csproj -c Release
```

## Commands & Permissions
| Command | Permission | Arguments | Description |
| :--- | :--- | :--- | :--- |
| `css_userprefs_debug` | `@css/root` | *(none)* | Toggles HTTP debug logging for `cs2f_user_prefs_api` |
| `css_userprefs_promote_defaults` | `@css/root` | `<SteamID64>` | Copies `<SteamID64>`'s saved prefs into `user_prefs_defaults.json` for all new players |
| `css_userprefs_reload` | `@css/root` | *(none)* | Reloads `user_prefs_defaults.json` and `user_prefs_local.json` from disk |

## 30-Second In-Game Verification
1. Join the server, type `!hud` in chat, and adjust your EntWatch HUD position/color.
2. In your **in-game CS2 client console** (NEVER the server console), run:
   ```text
   c_pushprefs
   ```
3. In the server console, run:
   ```text
   css_userprefs_promote_defaults <YOUR_STEAMID64>
   ```
4. Change map or reconnect—your `!hud` placement persists automatically.

## Troubleshooting
- **Server crashed when running `c_pushprefs`:** `c_pushprefs` is a **client-only** command. Always run it in your in-game CS2 console, never in the dedicated server console.
- **Prefs not saving:** Verify `cs2f_user_prefs_api` in `cs2fixes.cfg` has the trailing slash (`"http://127.0.0.1:8787/prefs/"`).
