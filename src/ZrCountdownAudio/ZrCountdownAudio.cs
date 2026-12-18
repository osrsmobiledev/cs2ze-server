using System;
using System.Collections.Generic;
using System.Linq;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace ZrCountdownAudio;

[MinimumApiVersion(369)]
public sealed class ZrCountdownAudioPlugin : BasePlugin
{
    public override string ModuleName => "ZR 10-to-1 Countdown Audio";
    public override string ModuleVersion => "2.0.0";
    public override string ModuleAuthor => "osrsmobiledev";
    public override string ModuleDescription => "Plays 10-to-1 infection countdown audio during real ZE rounds (skips warmup and low-pop < min players).";

    private const string SoundEventFile = "soundevents/soundevents_cola_countdown.vsndevts";

    private readonly List<Timer> _activeTimers = new();
    private int _roundToken;

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
        {
            manifest.AddResource(SoundEventFile);
        });

        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            CancelCountdown();
        });

        RegisterEventHandler<EventRoundStart>(OnRoundStart, HookMode.Post);
        RegisterEventHandler<EventRoundEnd>(OnRoundEnd, HookMode.Post);
        RegisterEventHandler<EventWarmupEnd>(OnWarmupEnd, HookMode.Post);
    }

    public override void Unload(bool hotReload)
    {
        CancelCountdown();
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        CancelCountdown();
        int token = _roundToken;

        // Wait briefly so cs_gamerules.WarmupPeriod and round-start team counts settle.
        AddTimer(0.25f, () =>
        {
            if (token != _roundToken)
                return;

            StartCountdownIfEligible(token);
        });

        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        CancelCountdown();
        return HookResult.Continue;
    }

    private HookResult OnWarmupEnd(EventWarmupEnd @event, GameEventInfo info)
    {
        CancelCountdown();
        return HookResult.Continue;
    }

    private void StartCountdownIfEligible(int token)
    {
        var gameRules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
            .FirstOrDefault()?.GameRules;

        if (gameRules == null || gameRules.WarmupPeriod)
            return;

        int minPlayers = ReadIntConVar("zr_infect_min_count_req", 2);
        int activePlayers = Utilities.GetPlayers().Count(p =>
            p.IsValid &&
            !p.IsHLTV &&
            (p.Team == CsTeam.CounterTerrorist || p.Team == CsTeam.Terrorist));

        if (activePlayers < minPlayers)
            return;

        float infectTime = ReadFloatConVar("zr_infect_spawn_time_min", 15.0f);
        if (infectTime <= 1.0f)
            return;

        // Account for the 0.25s settle delay above.
        float elapsed = 0.25f;
        int startSecond = Math.Min(10, (int)Math.Floor(infectTime));

        for (int sec = startSecond; sec >= 1; sec--)
        {
            float fireAt = infectTime - sec - elapsed;
            if (fireAt < 0.0f)
                continue;

            int capturedSec = sec;
            var timer = AddTimer(fireAt, () =>
            {
                if (token != _roundToken)
                    return;

                var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                    .FirstOrDefault()?.GameRules;
                if (rules == null || rules.WarmupPeriod)
                    return;

                string soundName = $"Sound.{capturedSec}";
                foreach (var player in Utilities.GetPlayers())
                {
                    if (player == null || !player.IsValid || player.IsBot || player.IsHLTV)
                        continue;

                    player.EmitSound(soundName);
                }
            });

            _activeTimers.Add(timer);
        }
    }

    private void CancelCountdown()
    {
        _roundToken++;
        foreach (var timer in _activeTimers)
        {
            try { timer.Kill(); } catch { }
        }
        _activeTimers.Clear();
    }

    private static int ReadIntConVar(string name, int fallback)
    {
        var cvar = ConVar.Find(name);
        if (cvar == null)
            return fallback;
        return cvar.GetPrimitiveValue<int>();
    }

    private static float ReadFloatConVar(string name, float fallback)
    {
        var cvar = ConVar.Find(name);
        if (cvar == null)
            return fallback;
        return cvar.GetPrimitiveValue<float>();
    }
}
