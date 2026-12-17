#nullable enable
using System;
using System.Collections.Generic;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;

namespace HealthshotCmd;

public class HealthshotCmdPlugin : BasePlugin
{
    public override string ModuleName => "HealthshotCmd";
    public override string ModuleVersion => "1.5.0";

    private readonly Dictionary<int, int> _lastTick = new();
    private readonly Dictionary<int, int> _usedThisRound = new();
    private const int MaxPerRound = 3;

    public override void Load(bool hotReload)
    {
        AddCommandListener("say", OnSayCommand);
        AddCommandListener("say_team", OnSayCommand);

        RegisterEventHandler<EventRoundStart>((ev, info) =>
        {
            _usedThisRound.Clear();
            return HookResult.Continue;
        });

        RegisterEventHandler<EventPlayerDisconnect>((ev, info) =>
        {
            if (ev.Userid != null)
                _usedThisRound.Remove(ev.Userid.Slot);
            return HookResult.Continue;
        });

        RegisterEventHandler<EventItemRemove>((ev, info) =>
        {
            if (ev.Userid != null && ev.Userid.IsValid && ev.Defindex == 57)
            {
                ev.Userid.EmitSound("Healthshot.Success");
            }
            return HookResult.Continue;
        });
    }

    private HookResult OnSayCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid)
            return HookResult.Continue;

        string msg = info.GetArg(1).Trim().Trim('"').Trim();
        if (msg.Equals("!hshot", StringComparison.OrdinalIgnoreCase) ||
            msg.Equals("/hshot", StringComparison.OrdinalIgnoreCase))
        {
            TryGiveHealthshot(player);
            return msg.StartsWith("/") ? HookResult.Handled : HookResult.Continue;
        }

        return HookResult.Continue;
    }

    [ConsoleCommand("css_hshot", "Give a healthshot (3 per round)")]
    public void OnHshotCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid)
            return;

        TryGiveHealthshot(player);
    }

    private void TryGiveHealthshot(CCSPlayerController player)
    {
        if (!player.PawnIsAlive)
            return;

        int tick = Server.TickCount;
        if (_lastTick.TryGetValue(player.Slot, out int prev) && (tick - prev) < 4)
            return;
        _lastTick[player.Slot] = tick;

        if (player.Team != CsTeam.CounterTerrorist)
        {
            player.PrintToChat($" {ChatColors.Red}[ZE] {ChatColors.White}Only Humans can buy a Healthshot.");
            return;
        }

        _usedThisRound.TryGetValue(player.Slot, out int used);
        if (used >= MaxPerRound)
        {
            player.PrintToChat($" {ChatColors.Yellow}[ZE] {ChatColors.White}Healthshot limit reached (3 per round).");
            return;
        }

        used++;
        _usedThisRound[player.Slot] = used;
        player.GiveNamedItem("weapon_healthshot");
        player.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}You received a Healthshot! ({used}/{MaxPerRound} this round)");
    }
}
