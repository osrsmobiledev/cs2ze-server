#nullable enable
using System;
using System.Collections.Generic;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;

namespace HealthshotCmd;

[MinimumApiVersion(381)]
public class HealthshotCmdPlugin : BasePlugin
{
    public override string ModuleName => "HealthshotCmd";
    public override string ModuleVersion => "1.6.0";

    private readonly Dictionary<int, int> _lastTick = new();
    private readonly Dictionary<int, int> _usedThisRound = new();
    private const int MaxPerRound = 3;

    public override void Load(bool hotReload)
    {
        AddCommandListener("say", OnSayCommand);
        AddCommandListener("say_team", OnSayCommand);

        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            _lastTick.Clear();
            _usedThisRound.Clear();
        });

        RegisterListener<Listeners.OnClientDisconnect>(slot =>
        {
            _lastTick.Remove(slot);
            _usedThisRound.Remove(slot);
        });

        RegisterEventHandler<EventRoundStart>((ev, info) =>
        {
            _usedThisRound.Clear();
            return HookResult.Continue;
        });

        RegisterEventHandler<EventItemRemove>((ev, info) =>
        {
            if (ev.Userid is { IsValid: true, IsBot: false, IsHLTV: false, PawnIsAlive: true, Team: CsTeam.CounterTerrorist } &&
                ev.Defindex == 57)
            {
                ev.Userid.EmitSound("Healthshot.Success");
            }
            return HookResult.Continue;
        });
    }

    public override void Unload(bool hotReload)
    {
        _lastTick.Clear();
        _usedThisRound.Clear();
    }

    private HookResult OnSayCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid || player.IsBot || player.IsHLTV)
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
        if (player == null || !player.IsValid || player.IsBot || player.IsHLTV)
            return;

        TryGiveHealthshot(player);
    }

    private void TryGiveHealthshot(CCSPlayerController player)
    {
        if (!player.PawnIsAlive)
            return;

        int tick = Server.TickCount;
        if (_lastTick.TryGetValue(player.Slot, out int prev) && tick >= prev && (tick - prev) < 4)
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
            player.PrintToChat($" {ChatColors.Yellow}[ZE] {ChatColors.White}Healthshot limit reached ({MaxPerRound} per round).");
            return;
        }

        used++;
        _usedThisRound[player.Slot] = used;
        player.GiveNamedItem("weapon_healthshot");
        player.PrintToChat($" {ChatColors.Green}[ZE] {ChatColors.White}You received a Healthshot! ({used}/{MaxPerRound} this round)");
    }
}
