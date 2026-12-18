# CS2 Zombie Escape Server & Custom Plugins

![CS2 Dedicated Server](https://img.shields.io/badge/CS2-Dedicated%20Server-orange)
![.NET 10](https://img.shields.io/badge/.NET-10.0-purple)
![CounterStrikeSharp](https://img.shields.io/badge/CounterStrikeSharp-v1.0.381%2B-blue)
![CS2Fixes](https://img.shields.io/badge/CS2Fixes-v2.2.1%2B-green)
![Windows](https://img.shields.io/badge/OS-Windows-lightgrey)
![MIT License](https://img.shields.io/badge/License-MIT-yellow)

Production-hardened Windows Counter-Strike 2 Zombie Escape (ZE) server configuration and **plug-and-play `.NET 10` CounterStrikeSharp plugins** built to solve real CS2 ZE pain points (`Ammo` item `Clip1` refills, unpicked EntWatch item glow, loopback `!hud` persistence, warmup-safe countdown audio, `!hshot`, and gated practice tools).

---

## Plug-and-Play Custom Plugins

| Plugin | Version | What It Fixes / Adds | Requires CS2Fixes? | Documentation |
| :--- | :--- | :--- | :--- | :--- |
| **AmmoFix** | `4.0.0` | Universal unlimited `Clip1` magazine refill for ZE Ammo items (`sv_cheats 0`) + `css_ammodebug` live trace | Yes (`v2.2.1+` EntWatch) | [src/AmmoFix/README.md](src/AmmoFix/README.md) |
| **ItemSpawnGlow** | `4.1.0` | Through-wall EntWatch color glow on **unpicked** map weapons before first pickup, handing off cleanly to `entwatch_glow 9999` | Yes (`v2.2.1+` EntWatch) | [src/ItemSpawnGlow/README.md](src/ItemSpawnGlow/README.md) |
| **UserPrefsLocal** | `1.0.2` | Loopback-only (`127.0.0.1:8787/prefs/`) JSON persistence & new-player default seeding for CS2Fixes `!hud` (`cs2f_user_prefs_api`) | Yes (`v2.2.1+` UserPrefs) | [src/UserPrefsLocal/README.md](src/UserPrefsLocal/README.md) |
| **HealthshotCmd** | `1.5.0` | `!hshot` / `css_hshot` command for alive Humans (3 per round, resets on round start) | No | [src/HealthshotCmd/README.md](src/HealthshotCmd/README.md) |
| **PracticeCmd** | `1.3.0` | Admin-only laser/map practice menu (`!ze`, `!god`, `!noclip`, `!saveloc`, `!tele`, `!hp`, `!slow`) gated behind `ze_practice_mode` | No (`CS2MenuManager` optional) | [src/PracticeCmd/README.md](src/PracticeCmd/README.md) |
| **ZrCountdownAudio** | `2.0.0` | Plays `10`→`1` infection countdown audio during real ZE rounds (skips Warmup and `< zr_infect_min_count_req` players) | Yes (`v2.2.1+` ZR) | [src/ZrCountdownAudio/README.md](src/ZrCountdownAudio/README.md) |

---

## Quick Start — Installing Any Plugin (Drop-In)

### Prerequisites
- **Metamod:Source** (`git1467+`)
- **CS2Fixes** (`v2.2.1+`)
- **CounterStrikeSharp** (`v1.0.381+`, `.NET 10` runtime)

### Option A (Easiest — Pre-Built Release Zip)
1. Download `<PluginName>-v<Version>.zip` (or `CS2ZE-CustomPlugins-Bundle.zip`) from **GitHub Releases**.
2. Extract the `addons/` folder directly into your server's `game/csgo/` directory.
3. Restart the server (or run `css_plugins load <PluginName>`).

### Option B (Build From Source)
```powershell
dotnet build src\<PluginName>\<PluginName>.csproj -c Release
```
Copy the compiled `<PluginName>.dll` into:
```text
game/csgo/addons/counterstrikesharp/plugins/<PluginName>/<PluginName>.dll
```

---

## Full Server Stack Overview (Optional)
- **Automated Quality Gates:** [tool/check_ze_gates.ps1](tool/check_ze_gates.ps1) validates JSON/JSONC/TOML syntax, builds all `.csproj` plugins, checks store/path hygiene, and scans for anti-patterns or leaked secrets.
- **Live Boot Smoke Test:** [tool/smoke_test_server.ps1](tool/smoke_test_server.ps1) boots `cs2.exe` + local MariaDB, queries live RCON (`meta list`, `css_plugins list`, ConVars), tests live map change, and checks `console.log` for fatal errors.
- **Release Packager:** [tool/package_plugins.ps1](tool/package_plugins.ps1) builds all `src/` plugins in `Release` mode and outputs per-plugin `.zip` files + `CS2ZE-CustomPlugins-Bundle.zip` into `dist/`.
- **Templates:** Secrets (`+sv_setsteamaccount`, `rcon_password`, DB credentials) and live `.bat` files are intentionally excluded from git—see [docs/1_start_ze.bat.example](docs/1_start_ze.bat.example), `core.example.json`, and `config.toml.example`.

---

## Important Gotchas & FAQ
- **All plugins work under `sv_cheats 0`.** Never enable `sv_cheats 1` on a public server.
- **`ItemSpawnGlow` coexists with CS2Fixes EntWatch:** Keep `entwatch_enable 1` and `entwatch_glow 9999` enabled in `cs2fixes.cfg`—`ItemSpawnGlow` handles unpicked spawn glow and hands off to `entwatch_glow` on first pickup.
- **`c_pushprefs` is a client command only:** Run `c_pushprefs` in your **in-game CS2 client console** (never in the dedicated server console, which will crash `cs2fixes.dll` with a null-player access violation).

---

## Credits & License
- [Source2ZE/CS2Fixes](https://github.com/Source2ZE/CS2Fixes)
- [roflmuffin/CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp)
- [gflze/CS2-ZE-Configs](https://github.com/gflze/CS2-ZE-Configs)

Licensed under the [MIT License](LICENSE).
