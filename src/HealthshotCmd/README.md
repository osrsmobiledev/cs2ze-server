# HealthshotCmd (`v1.5.0`)

## Overview & Problem Solved
Gives alive Humans (`CounterTerrorist`) a simple `!hshot` / `css_hshot` command to receive a Medi-Shot (`weapon_healthshot`), capped at **3 uses per round** and reset cleanly on every round start.

## Features
- Restricted to alive Humans (`CounterTerrorist` only; Zombies cannot use it).
- Enforces a **3-per-round** cap per player, resetting on `EventRoundStart`.

## Requirements
- CounterStrikeSharp `v1.0.381+` (`.NET 10`)

## Plug-and-Play Installation
### Drop-In Folder Tree
```text
game/csgo/
└── addons/
    └── counterstrikesharp/
        └── plugins/
            └── HealthshotCmd/
                └── HealthshotCmd.dll
```

### Build From Source
```powershell
dotnet build src\HealthshotCmd\HealthshotCmd.csproj -c Release
```

## Commands & Permissions
| Command | Permission | Arguments | Description |
| :--- | :--- | :--- | :--- |
| `css_hshot` / `!hshot` | *(public)* | *(none)* | Gives a `weapon_healthshot` to an alive Human (3 per round) |

## 30-Second In-Game Verification
1. Join CT (Human) during a round and type `!hshot` in chat.
2. You receive a Medi-Shot; after 3 uses in one round, it replies that you reached the 3-per-round limit.

## Troubleshooting
- **No healthshot received:** Ensure you are alive on the CT team and haven't already used 3 this round.
