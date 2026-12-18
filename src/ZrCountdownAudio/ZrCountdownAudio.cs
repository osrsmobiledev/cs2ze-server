using System;
using System.Linq;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace ZrCountdownAudio;

[MinimumApiVersion(381)]
public sealed class ZrCountdownAudioPlugin : BasePlugin
{
    public override string ModuleName => "ZR 10-to-1 Countdown Audio";
    public override string ModuleVersion => "2.1.0";
    public override string ModuleAuthor => "osrsmobiledev";
    public override string ModuleDescription => "Plays 10-to-1 infection countdown audio during real ZE rounds (single-timer zero-leak design, type-safe ConVar<T>, skips warmup and low-pop).";

    private const string SoundEventFile = "soundevents/soundevents_cola_countdown.vsndevts";
    private const float PollIntervalSeconds = 0.10f;
    private const float RoundStartSettleSeconds = 0.25f;

    private Timer? _pollTimer;
    private bool _pendingSettle;
    private bool _countdownActive;
    private float _roundStartedAt;
    private float _settleAt;
    private float _infectAt;
    private int _nextSecondToPlay;

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
        {
            manifest.AddResource(SoundEventFile);
        });

        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            CancelCountdown();
            StopPollTimer();
        });

        RegisterEventHandler<EventRoundStart>(OnRoundStart, HookMode.Post);
        RegisterEventHandler<EventRoundEnd>(OnRoundEnd, HookMode.Post);
        RegisterEventHandler<EventWarmupEnd>(OnWarmupEnd, HookMode.Post);
    }

    public override void Unload(bool hotReload)
    {
        CancelCountdown();
        StopPollTimer();
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        CancelCountdown();

        float now = Server.CurrentTime;
        _roundStartedAt = now;
        _settleAt = now + RoundStartSettleSeconds;
        _pendingSettle = true;

        EnsurePollTimer();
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

    private void EnsurePollTimer()
    {
        if (_pollTimer != null)
            return;

        _pollTimer = AddTimer(PollIntervalSeconds, OnPollTick, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
    }

    private void StopPollTimer()
    {
        if (_pollTimer != null)
        {
            try { _pollTimer.Kill(); } catch { }
            Timers.Remove(_pollTimer);
            _pollTimer = null;
        }
    }

    private void OnPollTick()
    {
        if (!_pendingSettle && !_countdownActive)
            return;

        float now = Server.CurrentTime;

        if (_pendingSettle)
        {
            if (now < _settleAt)
                return;

            _pendingSettle = false;
            TryBeginCountdown(now);
            return;
        }

        if (!_countdownActive)
            return;

        var gameRules = Utilities.GetGameRules();
        if (gameRules == null || gameRules.WarmupPeriod)
        {
            CancelCountdown();
            return;
        }

        while (_nextSecondToPlay >= 1 && now >= (_infectAt - _nextSecondToPlay))
        {
            int sec = _nextSecondToPlay;
            _nextSecondToPlay--;

            // Guard against catching up on stale seconds after a server hitch
            if ((now - (_infectAt - sec)) <= 0.75f)
                PlayCountdownSound(sec);
        }

        if (_nextSecondToPlay < 1)
            _countdownActive = false;
    }

    private void TryBeginCountdown(float now)
    {
        if (!ReadBoolOrIntConVar("zr_enable", true))
            return;

        var gameRules = Utilities.GetGameRules();
        if (gameRules == null || gameRules.WarmupPeriod)
            return;

        int minPlayers = ReadIntConVar("zr_infect_min_count_req", 2);
        int activePlayers = Utilities.GetPlayers().Count(p =>
            p.IsValid &&
            !p.IsHLTV &&
            p.Connected == PlayerConnectedState.Connected &&
            (p.Team == CsTeam.CounterTerrorist || p.Team == CsTeam.Terrorist));

        if (activePlayers < minPlayers)
            return;

        float infectTime = ReadNumericConVar("zr_infect_spawn_time_min", 15.0f);
        if (infectTime <= 1.0f)
            return;

        _infectAt = _roundStartedAt + infectTime;
        float remaining = _infectAt - now;
        int startSecond = Math.Min(10, (int)Math.Floor(remaining));
        if (startSecond < 1)
            return;

        _nextSecondToPlay = startSecond;
        _countdownActive = true;
    }

    private static void PlayCountdownSound(int second)
    {
        string soundName = $"Sound.{second}";
        foreach (var player in Utilities.GetPlayers())
        {
            if (player == null || !player.IsValid || player.IsBot || player.IsHLTV)
                continue;

            player.EmitSound(soundName);
        }
    }

    private void CancelCountdown()
    {
        _pendingSettle = false;
        _countdownActive = false;
        _nextSecondToPlay = 0;
    }

    private static bool ReadBoolOrIntConVar(string name, bool fallback)
    {
        try
        {
            var boolCvar = ConVar<bool>.Find(name);
            if (boolCvar != null)
                return boolCvar.Value;
        }
        catch { }

        try
        {
            var intCvar = ConVar<int>.Find(name);
            if (intCvar != null)
                return intCvar.Value != 0;
        }
        catch { }

        return fallback;
    }

    private static int ReadIntConVar(string name, int fallback)
    {
        try
        {
            var intCvar = ConVar<int>.Find(name);
            if (intCvar != null)
                return intCvar.Value;
        }
        catch { }

        try
        {
            var floatCvar = ConVar<float>.Find(name);
            if (floatCvar != null)
                return (int)MathF.Round(floatCvar.Value);
        }
        catch { }

        return fallback;
    }

    private static float ReadNumericConVar(string name, float fallback)
    {
        try
        {
            var intCvar = ConVar<int>.Find(name);
            if (intCvar != null)
                return intCvar.Value;
        }
        catch { }

        try
        {
            var floatCvar = ConVar<float>.Find(name);
            if (floatCvar != null)
                return floatCvar.Value;
        }
        catch { }

        return fallback;
    }
}
