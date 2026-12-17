#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

namespace AmmoFix;

public class AmmoFixPlugin : BasePlugin
{
    public override string ModuleName => "AmmoFix";
    public override string ModuleVersion => "1.2.0";

    private readonly Dictionary<int, double> _ammoBuffUntil = new();
    private readonly HashSet<string> _ammoHammerIds = new(StringComparer.OrdinalIgnoreCase);

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnMapStart>(mapName =>
        {
            _ammoBuffUntil.Clear();
            LoadEntWatchAmmoIds(mapName);
        });

        HookEntityOutput("game_player_equip", "TriggerForActivatedPlayer", (output, name, activator, caller, value, delay) =>
        {
            if (activator != null && activator.IsValid)
                GrantAmmoTick(activator, 1.5);
            return HookResult.Continue;
        });

        HookEntityOutput("game_player_equip", "TriggerForAllPlayers", (output, name, activator, caller, value, delay) =>
        {
            foreach (var player in Utilities.GetPlayers())
            {
                if (player != null && player.IsValid && player.PawnIsAlive && player.Team == CsTeam.CounterTerrorist)
                    GrantAmmoToPlayer(player, 1.5);
            }
            return HookResult.Continue;
        });

        HookEntityOutput("trigger_multiple", "OnStartTouch", OnAmmoOutput);
        HookEntityOutput("trigger_multiple", "OnTrigger", OnAmmoOutput);
        HookEntityOutput("func_button", "OnPressed", OnAmmoOutput);
        HookEntityOutput("logic_relay", "OnTrigger", OnAmmoOutput);
        HookEntityOutput("math_counter", "OnHitMax", OnAmmoOutput);
        HookEntityOutput("logic_compare", "OnEqualTo", OnAmmoOutput);
        HookEntityOutput("logic_branch", "OnTrue", OnAmmoOutput);

        RegisterEventHandler<EventRoundStart>((ev, info) =>
        {
            _ammoBuffUntil.Clear();
            return HookResult.Continue;
        });

        RegisterEventHandler<EventPlayerDisconnect>((ev, info) =>
        {
            if (ev.Userid != null)
                _ammoBuffUntil.Remove(ev.Userid.Slot);
            return HookResult.Continue;
        });

        AddTimer(0.15f, () =>
        {
            if (_ammoBuffUntil.Count == 0)
                return;

            double now = Server.CurrentTime;
            var expired = new List<int>();
            foreach (var kvp in _ammoBuffUntil)
            {
                if (kvp.Value <= now)
                {
                    expired.Add(kvp.Key);
                    continue;
                }
                var p = Utilities.GetPlayerFromSlot(kvp.Key);
                if (p != null && p.IsValid && p.PawnIsAlive)
                    RefillPlayerWeapons(p);
            }
            foreach (var s in expired)
                _ammoBuffUntil.Remove(s);
        }, TimerFlags.REPEAT);

        if (hotReload && !string.IsNullOrEmpty(Server.MapName))
            LoadEntWatchAmmoIds(Server.MapName);
    }

    private HookResult OnAmmoOutput(CEntityIOOutput output, string name, CEntityInstance activator, CEntityInstance caller, CVariant value, float delay)
    {
        var callerBase = caller as CBaseEntity;
        if (callerBase == null || !callerBase.IsValid)
            return HookResult.Continue;

        string callerName = callerBase.Entity?.Name ?? string.Empty;
        string hid = callerBase.UniqueHammerID ?? string.Empty;

        bool isNamedAmmo = callerName.Contains("ammo", StringComparison.OrdinalIgnoreCase);
        bool isEntWatchAmmo = !string.IsNullOrEmpty(hid) && _ammoHammerIds.Contains(hid);

        if (!isNamedAmmo && !isEntWatchAmmo)
            return HookResult.Continue;

        if (isEntWatchAmmo)
        {
            // Grant 10s infinite magazine ammo to Humans within 350 units of the caller/activator
            var origin = callerBase.AbsOrigin;
            if (activator is CCSPlayerPawn actPawn && actPawn.IsValid && actPawn.AbsOrigin != null)
                origin = actPawn.AbsOrigin;

            if (origin != null)
            {
                foreach (var p in Utilities.GetPlayers())
                {
                    if (p == null || !p.IsValid || !p.PawnIsAlive || p.Team != CsTeam.CounterTerrorist)
                        continue;
                    var pawn = p.PlayerPawn.Value;
                    if (pawn == null || !pawn.IsValid || pawn.AbsOrigin == null)
                        continue;
                    float dx = pawn.AbsOrigin.X - origin.X;
                    float dy = pawn.AbsOrigin.Y - origin.Y;
                    float dz = pawn.AbsOrigin.Z - origin.Z;
                    if ((dx * dx + dy * dy + dz * dz) <= 350f * 350f)
                        GrantAmmoToPlayer(p, 10.0);
                }
            }
        }
        else if (activator != null && activator.IsValid)
        {
            GrantAmmoTick(activator, 1.5);
        }

        return HookResult.Continue;
    }

    private void LoadEntWatchAmmoIds(string mapName)
    {
        _ammoHammerIds.Clear();
        if (string.IsNullOrWhiteSpace(mapName))
            return;

        string cfgPath = Path.Combine(
            Server.GameDirectory,
            "csgo", "addons", "cs2fixes", "configs", "entwatch", "maps", $"{mapName}.jsonc");

        if (!File.Exists(cfgPath))
            return;

        try
        {
            string raw = File.ReadAllText(cfgPath);
            string clean = Regex.Replace(raw, @"/\*[\s\S]*?\*/", string.Empty);
            clean = Regex.Replace(clean, @"(?m)//(?=(?:[^""]*""[^""]*"")*[^""]*$)[^\r\n]*", string.Empty);

            using var doc = JsonDocument.Parse(clean, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return;

            foreach (var itemEl in doc.RootElement.EnumerateArray())
            {
                string itemName = itemEl.TryGetProperty("name", out var np) ? (np.GetString() ?? string.Empty) : string.Empty;
                string shortName = itemEl.TryGetProperty("shortname", out var sp) ? (sp.GetString() ?? string.Empty) : string.Empty;
                if (!itemName.Contains("ammo", StringComparison.OrdinalIgnoreCase) &&
                    !shortName.Contains("ammo", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (itemEl.TryGetProperty("handlers", out var hp) && hp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var hEl in hp.EnumerateArray())
                    {
                        if (!hEl.TryGetProperty("hammerid", out var hProp)) continue;
                        string hid = hProp.ValueKind == JsonValueKind.Number
                            ? hProp.GetRawText()
                            : (hProp.GetString() ?? string.Empty).Trim();
                        if (!string.IsNullOrEmpty(hid))
                            _ammoHammerIds.Add(hid);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AmmoFix] Failed to parse {cfgPath}: {ex.Message}");
        }
    }

    private void GrantAmmoTick(CEntityInstance activator, double durationSec)
    {
        var pawn = activator as CCSPlayerPawn;
        if (pawn == null || !pawn.IsValid)
            return;

        var ctrl = pawn.OriginalController.Value;
        if (ctrl != null && ctrl.IsValid && ctrl.PawnIsAlive)
            GrantAmmoToPlayer(ctrl, durationSec);
    }

    private void GrantAmmoToPlayer(CCSPlayerController player, double durationSec)
    {
        _ammoBuffUntil[player.Slot] = Server.CurrentTime + durationSec;
        RefillPlayerWeapons(player);
    }

    private static void RefillPlayerWeapons(CCSPlayerController player)
    {
        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid || pawn.WeaponServices == null)
            return;

        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var weapon = handle.Value;
            if (weapon == null || !weapon.IsValid)
                continue;

            var vdata = weapon.As<CCSWeaponBase>().VData;
            if (vdata != null && vdata.MaxClip1 > 0 && weapon.Clip1 < vdata.MaxClip1)
            {
                weapon.Clip1 = vdata.MaxClip1;
                Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_iClip1");
            }
        }
    }
}
