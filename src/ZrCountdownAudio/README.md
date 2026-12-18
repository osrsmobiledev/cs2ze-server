# ZR 10-to-1 Countdown Audio (`v2.0.0`)

## Overview & Problem Solved
Plays the `10`→`1` Zombie:Reborn infection countdown audio (`soundevents/soundevents_cola_countdown.vsndevts`) before Mother Zombies spawn, while **skipping Warmup** and **skipping low-pop rounds** (`< zr_infect_min_count_req` players) so countdown audio never overlaps Warmup.

## Features
- Waits `0.25s` after `EventRoundStart` so `cs_gamerules.WarmupPeriod` and team counts settle.
- Cancels timers cleanly on `EventRoundEnd`, `EventWarmupEnd`, and map change.
- Reads `zr_infect_min_count_req` and `zr_infect_spawn_time_min` dynamically from CS2Fixes.

## Requirements
- CounterStrikeSharp `v1.0.381+` (`.NET 10`)
- CS2Fixes `v2.2.1+` (`zr_enable 1`)
- Mounted Workshop soundevent pack containing `soundevents/soundevents_cola_countdown.vsndevts` (e.g. `3304608958`)

## Plug-and-Play Installation
### Drop-In Folder Tree
```text
game/csgo/
└── addons/
    └── counterstrikesharp/
        └── plugins/
            └── ZrCountdownAudio/
                └── ZrCountdownAudio.dll
```

### Build From Source
```powershell
dotnet build src\ZrCountdownAudio\ZrCountdownAudio.csproj -c Release
```

## Commands & Permissions
*(None — runs automatically on `EventRoundStart`.)*

## 30-Second In-Game Verification
1. Join with 2+ players (or 1+ bot) and let Warmup finish.
2. When Round 1 starts, the `10`→`1` audio countdown plays `10` seconds before Mother Zombie infection.

## Troubleshooting
- **No audio heard:** Verify the soundevent Workshop addon is mounted in `multiaddonmanager.cfg` and `zr_infect_min_count_req` is met.
