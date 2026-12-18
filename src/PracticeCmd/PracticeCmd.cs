#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using CS2MenuManager.API.Menu;

namespace PracticeCmd;

[MinimumApiVersion(381)]
public class PracticeCmdPlugin : BasePlugin
{
    public override string ModuleName => "PracticeCmd";
    public override string ModuleVersion => "1.4.0";

    private sealed class SavedLoc
    {
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
        public float Pitch { get; init; }
        public float Yaw { get; init; }
        public float Roll { get; init; }
    }

    private readonly HashSet<int> _godSlots = new();
    private readonly Dictionary<int, SavedLoc> _savedLocs = new();
    private readonly Dictionary<int, int> _lastTick = new();
    private readonly Dictionary<int, int> _lastHitFeedbackTick = new();

    private bool _practiceMode;
    private float _currentTimeScale = 1.0f;
    private bool _botsFrozen;

    // Lazily allocated single reusable native handles (avoids CSSharp #1486 NativeHandleTracker growth)
    private Vector? _scratchPos;
    private QAngle? _scratchAngles;

    public override void Load(bool hotReload)
    {
        AddCommandListener("say", OnSayCommand);
        AddCommandListener("say_team", OnSayCommand);

        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            _godSlots.Clear();
            _savedLocs.Clear();
            _lastTick.Clear();
            _lastHitFeedbackTick.Clear();
            _currentTimeScale = 1.0f;
            _botsFrozen = false;
        });

        RegisterListener<Listeners.OnClientDisconnect>(slot =>
        {
            _godSlots.Remove(slot);
            _savedLocs.Remove(slot);
            _lastTick.Remove(slot);
            _lastHitFeedbackTick.Remove(slot);
        });

        RegisterListener<Listeners.OnTick>(() =>
        {
            if (_godSlots.Count == 0 || !_practiceMode)
                return;

            foreach (int slot in _godSlots)
            {
                var player = Utilities.GetPlayerFromSlot(slot);
                if (player == null || !player.IsValid || !player.PawnIsAlive)
                    continue;

                var pawn = player.PlayerPawn.Value;
                if (pawn == null || !pawn.IsValid)
                    continue;

                if (!pawn.TakesDamage)
                    pawn.TakesDamage = true;

                if (pawn.Health < 1000)
                {
                    pawn.Health = 1000;
                    Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
                }
            }
        });

        RegisterListener<Listeners.OnEntityTakeDamagePre>((entity, damageInfo) =>
        {
            if (!_practiceMode || _godSlots.Count == 0 || entity == null || !entity.IsValid || damageInfo == null || entity.DesignerName != "player")
                return HookResult.Continue;

            var pawn = entity.As<CCSPlayerPawn>();
            if (pawn == null || !pawn.IsValid || !pawn.OriginalController.IsValid)
                return HookResult.Continue;

            var controller = pawn.OriginalController.Value;
            if (controller == null || !controller.IsValid || !_godSlots.Contains(controller.Slot))
                return HookResult.Continue;

            int tick = Server.TickCount;
            if (!_lastHitFeedbackTick.TryGetValue(controller.Slot, out int prev) || tick < prev || (tick - prev) >= 16)
            {
                _lastHitFeedbackTick[controller.Slot] = tick;
                int dmg = Math.Max(1, (int)MathF.Round(damageInfo.Damage));
                string src = damageInfo.Inflictor.IsValid ? (damageInfo.Inflictor.Value?.DesignerName ?? "unknown") : "unknown";
                controller.PrintToChat($" {ChatColors.Red}[GOD HIT] {ChatColors.White}Would have taken {ChatColors.Yellow}{dmg} dmg {ChatColors.Grey}({src})");
            }

            damageInfo.Damage = 0;
            return HookResult.Handled;
        });
    }

    public override void Unload(bool hotReload)
    {
        if (_practiceMode)
            DisablePracticeModeCleanup();

        _godSlots.Clear();
        _savedLocs.Clear();
        _lastTick.Clear();
        _lastHitFeedbackTick.Clear();
    }

    private HookResult OnSayCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid || player.IsBot || player.IsHLTV)
            return HookResult.Continue;

        string raw = info.GetArg(1).Trim().Trim('"').Trim();
        if (string.IsNullOrEmpty(raw) || (!raw.StartsWith("!") && !raw.StartsWith("/")))
            return HookResult.Continue;

        string[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string cmd = parts[0][1..].ToLowerInvariant();
        bool handled = raw.StartsWith("/");

        switch (cmd)
        {
            case "ze":
            case "practice":
            case "admin":
                if (CheckPracticeAccess(player, "@css/root"))
                    OpenMainMenu(player);
                return handled ? HookResult.Handled : HookResult.Continue;

            case "god":
                if (CheckPracticeAccess(player, "@css/cheats"))
                    ToggleGod(player);
                return handled ? HookResult.Handled : HookResult.Continue;

            case "noclip":
                if (CheckPracticeAccess(player, "@css/cheats"))
                    ToggleNoclip(player);
                return handled ? HookResult.Handled : HookResult.Continue;

            case "saveloc":
            case "save":
                if (CheckPracticeAccess(player, "@css/cheats"))
                    SaveLocation(player);
                return handled ? HookResult.Handled : HookResult.Continue;

            case "tele":
            case "load":
                if (CheckPracticeAccess(player, "@css/cheats"))
                    TeleportToSaved(player);
                return handled ? HookResult.Handled : HookResult.Continue;

            case "hp":
                if (CheckPracticeAccess(player, "@css/cheats"))
                {
                    int hp = 999999;
                    if (parts.Length > 1 && int.TryParse(parts[1], out int parsedHp) && parsedHp > 0)
                        hp = parsedHp;
                    SetHp(player, hp);
                }
                return handled ? HookResult.Handled : HookResult.Continue;

            case "slow":
                if (CheckPracticeAccess(player, "@css/root"))
                {
                    float? scale = null;
                    if (parts.Length > 1 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedScale))
                        scale = parsedScale;
                    ToggleSlow(player, scale);
                }
                return handled ? HookResult.Handled : HookResult.Continue;
        }

        return HookResult.Continue;
    }

    private bool CheckPracticeAccess(CCSPlayerController player, string requiredFlag, bool debounce = true)
    {
        if (!player.IsValid || player.IsBot || player.IsHLTV)
            return false;

        if (debounce)
        {
            int tick = Server.TickCount;
            if (_lastTick.TryGetValue(player.Slot, out int prev) && tick >= prev && (tick - prev) < 4)
                return false;
            _lastTick[player.Slot] = tick;
        }

        if (!AdminManager.PlayerHasPermissions(player, requiredFlag) && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            player.PrintToChat($" {ChatColors.Red}[ZE] {ChatColors.White}Admin permission ({requiredFlag}) required.");
            return false;
        }

        if (!_practiceMode)
        {
            player.PrintToChat($" {ChatColors.Yellow}[ZE] {ChatColors.White}Practice commands are disabled during live multiplayer (ze_practice_mode 0).");
            return false;
        }

        return true;
    }

    private void DisablePracticeModeCleanup()
    {
        _godSlots.Clear();
        _lastHitFeedbackTick.Clear();

        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || !p.PawnIsAlive)
                continue;

            var pawn = p.PlayerPawn.Value;
            if (pawn != null && pawn.IsValid && pawn.MoveType == MoveType_t.MOVETYPE_NOCLIP)
            {
                pawn.MoveType = MoveType_t.MOVETYPE_WALK;
                pawn.ActualMoveType = MoveType_t.MOVETYPE_WALK;
                Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
            }
        }

        if (MathF.Abs(_currentTimeScale - 1.0f) > 0.01f)
        {
            _currentTimeScale = 1.0f;
            Server.ExecuteCommand("host_timescale 1");
        }
    }

    [ConsoleCommand("ze_practice_mode", "Get or set ZE practice mode (0/1)")]
    [RequiresPermissions("@css/root")]
    public void OnPracticeModeConVar(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && (!player.IsValid || !AdminManager.PlayerHasPermissions(player, "@css/root")))
        {
            info.ReplyToCommand("[ZE] @css/root permission required.");
            return;
        }

        if (info.ArgCount > 1)
        {
            string val = info.GetArg(1).Trim().ToLowerInvariant();
            bool enabled = (val == "1" || val == "true" || val == "on");
            if (_practiceMode && !enabled)
                DisablePracticeModeCleanup();
            _practiceMode = enabled;
        }

        info.ReplyToCommand($"ze_practice_mode = {(_practiceMode ? "1" : "0")}");
    }

    [ConsoleCommand("css_ze", "Open ZE Practice Admin Menu")]
    [ConsoleCommand("css_practice", "Open ZE Practice Admin Menu")]
    [ConsoleCommand("css_admin", "Open ZE Practice Admin Menu")]
    [RequiresPermissions("@css/root")]
    public void OnMenuCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && player.IsValid && CheckPracticeAccess(player, "@css/root"))
            OpenMainMenu(player);
    }

    [ConsoleCommand("css_god", "Toggle godmode")]
    [RequiresPermissions("@css/cheats")]
    public void OnGodCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && player.IsValid && CheckPracticeAccess(player, "@css/cheats"))
            ToggleGod(player);
    }

    [ConsoleCommand("css_noclip", "Toggle noclip")]
    [RequiresPermissions("@css/cheats")]
    public void OnNoclipCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && player.IsValid && CheckPracticeAccess(player, "@css/cheats"))
            ToggleNoclip(player);
    }

    [ConsoleCommand("css_saveloc", "Save current location")]
    [RequiresPermissions("@css/cheats")]
    public void OnSaveLocCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && player.IsValid && CheckPracticeAccess(player, "@css/cheats"))
            SaveLocation(player);
    }

    [ConsoleCommand("css_tele", "Teleport to saved location")]
    [RequiresPermissions("@css/cheats")]
    public void OnTeleCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && player.IsValid && CheckPracticeAccess(player, "@css/cheats"))
            TeleportToSaved(player);
    }

    [ConsoleCommand("css_hp", "Set your HP")]
    [RequiresPermissions("@css/cheats")]
    public void OnHpCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid || !CheckPracticeAccess(player, "@css/cheats"))
            return;
        int hp = 999999;
        if (info.ArgCount > 1 && int.TryParse(info.GetArg(1), out int parsed) && parsed > 0)
            hp = parsed;
        SetHp(player, hp);
    }

    [ConsoleCommand("css_slow", "Toggle slow motion for laser practice")]
    [RequiresPermissions("@css/root")]
    public void OnSlowCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid || !CheckPracticeAccess(player, "@css/root"))
            return;
        float? scale = null;
        if (info.ArgCount > 1 && float.TryParse(info.GetArg(1), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            scale = parsed;
        ToggleSlow(player, scale);
    }

    private void OpenMainMenu(CCSPlayerController player)
    {
        if (!CheckPracticeAccess(player, "@css/root", debounce: false))
            return;

        bool godOn = _godSlots.Contains(player.Slot);
        var pawn = player.PlayerPawn.Value;
        bool noclipOn = pawn != null && pawn.IsValid && pawn.MoveType == MoveType_t.MOVETYPE_NOCLIP;

        var menu = new WasdMenu("ZE Practice Menu", this);
        menu.AddItem($"Godmode: {(godOn ? "[ON]" : "[OFF]")}", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/cheats", debounce: false)) return;
            ToggleGod(p);
            OpenMainMenu(p);
        });
        menu.AddItem($"Noclip: {(noclipOn ? "[ON]" : "[OFF]")}", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/cheats", debounce: false)) return;
            ToggleNoclip(p);
            OpenMainMenu(p);
        });
        menu.AddItem("Save Spot (!saveloc)", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/cheats", debounce: false)) return;
            SaveLocation(p);
            OpenMainMenu(p);
        });
        menu.AddItem("Teleport to Spot (!tele)", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/cheats", debounce: false)) return;
            TeleportToSaved(p);
            OpenMainMenu(p);
        });
        menu.AddItem("TP to Boss/Laser Arena", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/cheats", debounce: false)) return;
            TeleportToArena(p);
            OpenMainMenu(p);
        });
        menu.AddItem($"Timescale: [{_currentTimeScale:0.##}x]", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/root", debounce: false)) return;
            OpenSlowMenu(p, menu);
        });
        menu.AddItem("Set HP: 999,999", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/cheats", debounce: false)) return;
            SetHp(p, 999999);
            OpenMainMenu(p);
        });
        menu.AddItem("Switch Map (Beginner -> Adv)", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/root", debounce: false)) return;
            OpenMapMenu(p, menu);
        });
        menu.AddItem("Round & Bot Controls", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/root", debounce: false)) return;
            OpenServerMenu(p, menu);
        });

        menu.Display(player, 0);
    }

    private void OpenSlowMenu(CCSPlayerController player, WasdMenu prev)
    {
        var menu = new WasdMenu($"Timescale ({_currentTimeScale:0.##}x)", this) { PrevMenu = prev };
        float[] scales = { 5.0f, 3.0f, 1.0f, 0.85f, 0.7f, 0.5f, 0.35f };
        foreach (float s in scales)
        {
            float val = s;
            string label = val == 5.0f ? "5.0x (Turbo Hold Skip)"
                : val == 3.0f ? "3.0x (Fast-Forward)"
                : val == 1.0f ? "1.0x (Normal)"
                : val == 0.7f ? "0.7x (Laser Practice)"
                : $"{val:0.##}x";
            menu.AddItem(label, (p, _) =>
            {
                if (!CheckPracticeAccess(p, "@css/root", debounce: false)) return;
                ToggleSlow(p, val);
                OpenMainMenu(p);
            });
        }
        menu.Display(player, 0);
    }

    private void OpenMapMenu(CCSPlayerController player, WasdMenu prev)
    {
        var menu = new WasdMenu("Switch Laser Map", this) { PrevMenu = prev };
        (string Label, string Id)[] maps =
        {
            ("1. Santassination (Stages)", "3307061089"),
            ("2. Mako Reactor v6 (Stages)", "3273375829"),
            ("3. Offliner (Boss & Lasers)", "3255547370")
        };

        foreach (var m in maps)
        {
            var entry = m;
            menu.AddItem(entry.Label, (p, _) =>
            {
                if (!CheckPracticeAccess(p, "@css/root", debounce: false))
                    return;
                Server.PrintToChatAll($" {ChatColors.Green}[ZE] {ChatColors.White}Switching map to {ChatColors.Yellow}{entry.Label}...");
                Server.ExecuteCommand("host_workshop_map " + entry.Id);
            });
        }
        menu.Display(player, 0);
    }

    private void OpenServerMenu(CCSPlayerController player, WasdMenu prev)
    {
        var menu = new WasdMenu("Round & Bot Controls", this) { PrevMenu = prev };
        menu.AddItem("Restart Round", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/root", debounce: false))
                return;
            Server.ExecuteCommand("mp_restartgame 1");
            p.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}Restarting round...");
        });
        menu.AddItem($"Freeze Bots: {(_botsFrozen ? "[ON]" : "[OFF]")}", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/root", debounce: false))
                return;
            _botsFrozen = !_botsFrozen;
            Server.ExecuteCommand(_botsFrozen ? "bot_stop 1" : "bot_stop 0");
            p.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}Bots frozen: {(_botsFrozen ? "ON" : "OFF")}");
            OpenServerMenu(p, prev);
        });
        menu.AddItem("Kick All Bots (0)", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/root", debounce: false))
                return;
            Server.ExecuteCommand("bot_quota 0");
            p.PrintToChat($" {ChatColors.Yellow}[ZE] {ChatColors.White}Bots set to 0.");
            OpenServerMenu(p, prev);
        });
        menu.AddItem("Restore 5 Bots", (p, _) =>
        {
            if (!CheckPracticeAccess(p, "@css/root", debounce: false))
                return;
            Server.ExecuteCommand("bot_quota 5");
            p.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}Bots set to 5.");
            OpenServerMenu(p, prev);
        });
        menu.Display(player, 0);
    }

    private void ToggleGod(CCSPlayerController player)
    {
        if (_godSlots.Contains(player.Slot))
        {
            _godSlots.Remove(player.Slot);
            player.PrintToChat($" {ChatColors.Yellow}[ZE] {ChatColors.White}Godmode: {ChatColors.Red}OFF");
        }
        else
        {
            _godSlots.Add(player.Slot);
            player.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}Godmode: {ChatColors.Green}ON {ChatColors.Grey}(hit alerts enabled)");
        }
    }

    private void ToggleNoclip(CCSPlayerController player)
    {
        if (!player.PawnIsAlive)
            return;
        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid)
            return;

        if (pawn.MoveType == MoveType_t.MOVETYPE_NOCLIP)
        {
            pawn.MoveType = MoveType_t.MOVETYPE_WALK;
            pawn.ActualMoveType = MoveType_t.MOVETYPE_WALK;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
            player.PrintToChat($" {ChatColors.Yellow}[ZE] {ChatColors.White}Noclip: {ChatColors.Red}OFF");
        }
        else
        {
            pawn.MoveType = MoveType_t.MOVETYPE_NOCLIP;
            pawn.ActualMoveType = MoveType_t.MOVETYPE_NOCLIP;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
            player.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}Noclip: {ChatColors.Green}ON");
        }
    }

    private void SaveLocation(CCSPlayerController player)
    {
        if (!player.PawnIsAlive)
            return;
        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid || pawn.AbsOrigin == null)
            return;

        var o = pawn.AbsOrigin;
        var a = pawn.EyeAngles;
        _savedLocs[player.Slot] = new SavedLoc
        {
            X = o.X,
            Y = o.Y,
            Z = o.Z,
            Pitch = a.X,
            Yaw = a.Y,
            Roll = a.Z
        };
        player.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}Checkpoint saved! Use {ChatColors.Yellow}!tele {ChatColors.White}to return here.");
    }

    private void TeleportToSaved(CCSPlayerController player)
    {
        if (!player.PawnIsAlive)
            return;
        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid)
            return;

        if (!_savedLocs.TryGetValue(player.Slot, out var loc))
        {
            player.PrintToChat($" {ChatColors.Red}[ZE] {ChatColors.White}No saved spot yet. Use {ChatColors.Yellow}!saveloc {ChatColors.White}first.");
            return;
        }

        TeleportPawnReusable(pawn, loc.X, loc.Y, loc.Z, loc.Pitch, loc.Yaw, loc.Roll);
        player.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}Teleported to saved spot.");
    }

    private void TeleportToArena(CCSPlayerController player)
    {
        if (!player.PawnIsAlive)
            return;
        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid)
            return;

        string map = (Server.MapName ?? string.Empty).ToLowerInvariant();
        if (map.Contains("offliner"))
        {
            TeleportPawnReusable(pawn, 3904f, -2628f, -900f, 0f, 229f, 0f);
            player.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}Teleported to ze_offliner Boss/Laser Arena.");
            return;
        }

        CBaseEntity? match = null;
        foreach (var dest in Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("info_teleport_destination"))
        {
            if (!dest.IsValid || dest.AbsOrigin == null)
                continue;
            string name = (dest.Entity?.Name ?? string.Empty).ToLowerInvariant();
            if (name.Contains("zm") || name.Contains("zombie"))
                continue;
            if (name.Contains("boss") || name.Contains("laser") || name.Contains("arena"))
            {
                match = dest;
                break;
            }
        }

        if (match != null && match.AbsOrigin != null)
        {
            var o = match.AbsOrigin;
            var a = match.AbsRotation;
            TeleportPawnReusable(pawn, o.X, o.Y, o.Z + 8f, a?.X ?? 0f, a?.Y ?? 0f, a?.Z ?? 0f);
            player.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}Teleported to {ChatColors.Yellow}{match.Entity?.Name}");
        }
        else
        {
            player.PrintToChat($" {ChatColors.Yellow}[ZE] {ChatColors.White}No boss/laser destination found on {map}. Use Noclip + !saveloc.");
        }
    }

    private void TeleportPawnReusable(CCSPlayerPawn pawn, float x, float y, float z, float pitch, float yaw, float roll)
    {
        _scratchPos ??= new Vector();
        _scratchAngles ??= new QAngle();

        _scratchPos.X = x;
        _scratchPos.Y = y;
        _scratchPos.Z = z;
        _scratchAngles.X = pitch;
        _scratchAngles.Y = yaw;
        _scratchAngles.Z = roll;

        pawn.Teleport(_scratchPos, _scratchAngles, Vector.Zero);
    }

    private void SetHp(CCSPlayerController player, int hp)
    {
        if (!player.PawnIsAlive)
            return;

        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid)
            return;

        pawn.MaxHealth = hp;
        pawn.Health = hp;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
        player.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}HP set to {ChatColors.Green}{hp}{ChatColors.White}.");
    }

    private void ToggleSlow(CCSPlayerController player, float? requestedScale)
    {
        float target = requestedScale ?? (_currentTimeScale < 0.99f ? 1.0f : 0.5f);
        target = Math.Clamp(target, 0.1f, 5.0f);
        _currentTimeScale = target;

        Server.ExecuteCommand("host_timescale " + target.ToString("0.##", CultureInfo.InvariantCulture));
        player.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}Timescale set to {ChatColors.Yellow}{target:0.##}x");
    }
}
