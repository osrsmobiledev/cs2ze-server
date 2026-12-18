using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace AmmoFix;

[MinimumApiVersion(381)]
public sealed class AmmoFixPlugin : BasePlugin
{
    public override string ModuleName => "ZE Universal AmmoFix (Clip1)";
    public override string ModuleVersion => "4.1.0";
    public override string ModuleAuthor => "osrsmobiledev";
    public override string ModuleDescription => "Universal unlimited Clip1 magazine refill for CS2 ZE Ammo items with EntWatch event pairing and 15s live entity trace (css_ammodebug).";

    private const float DefaultAuraDurationSeconds = 12.0f;
    private const float DefaultAuraRadiusUnits = 400.0f;
    private const float TriggerPulseGraceSeconds = 1.25f;
    private const float ZoneMaxSafetySeconds = 15.0f;
    private const float SyncTickIntervalSeconds = 0.10f;
    private const float DebugTraceDurationSeconds = 15.0f;
    private const float DebugTraceMaxDurationSeconds = 30.0f;

    private static readonly JsonDocumentOptions JsoncOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly Regex AmmoWordRegex = new(@"\bammo\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> StandardHookedOutputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "OnStartTouch", "OnEndTouch", "OnEndTouchAll", "OnTrigger", "OnPass",
        "OnPressed", "OnIn", "OnTimer", "OnUser1", "OnUser2"
    };

    private sealed class TriggerHandlerSpec
    {
        public string HammerId { get; init; } = string.Empty;
        public string EventName { get; init; } = string.Empty;
    }

    private sealed class AmmoItemConfig
    {
        public string Name { get; init; } = "Ammo";
        public string WeaponHammerId { get; init; } = string.Empty;
        public HashSet<string> ButtonHandlerIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<TriggerHandlerSpec> TriggerHandlers { get; } = new();
        public HashSet<string> TriggerHandlerIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> AllHandlerIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> CustomEventNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public float CooldownSeconds { get; set; } = 15.0f;
        public float LastActivatedTime { get; set; } = -9999.0f;

        public bool MatchesTriggerHandler(string hammerId, string outputName)
        {
            for (int i = 0; i < TriggerHandlers.Count; i++)
            {
                var spec = TriggerHandlers[i];
                if (!spec.HammerId.Equals(hammerId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrEmpty(spec.EventName))
                {
                    if (!outputName.Equals("OnPressed", StringComparison.OrdinalIgnoreCase) &&
                        !outputName.Equals("OnIn", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                else if (spec.EventName.Equals(outputName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }

    private sealed class ActiveAura
    {
        public string ItemName { get; init; } = "Ammo";
        public uint AnchorEntityIndex { get; init; }
        public uint AnchorEntityRawHandle { get; init; }
        public float FallbackX { get; set; }
        public float FallbackY { get; set; }
        public float FallbackZ { get; set; }
        public float ExpiresAt { get; set; }
        public float RadiusSquared { get; init; }
    }

    private sealed class ActiveZoneState
    {
        public uint TriggerIndex { get; init; }
        public uint TriggerRawHandle { get; init; }
        public Dictionary<int, float> PlayerSlotExpirations { get; } = new();
    }

    private readonly List<AmmoItemConfig> _ammoItems = new();
    private readonly HashSet<string> _ammoWeaponHammerIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AmmoItemConfig> _handlerToItem = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ActiveAura> _activeAuras = new();
    private readonly Dictionary<uint, ActiveZoneState> _activeZones = new();
    private readonly Dictionary<int, float> _playerPulseBuffUntil = new();
    private readonly Dictionary<string, EntityIO.EntityOutputHandler> _dynamicOutputHooks = new(StringComparer.OrdinalIgnoreCase);

    private Timer? _syncTimer;
    private string _loadedMapName = string.Empty;
    private string _resolvedEntWatchPath = string.Empty;

    private EntityIO.EntityOutputHandler? _debugWildcardHandler;
    private bool _debugTraceActive;
    private float _debugTraceStartedAt;
    private float _debugTraceExpiresAt;
    private float _debugTraceHardDeadline;
    private int _debugTraceAdminSlot = -1;
    private int _debugTraceEventCount;

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        RegisterListener<Listeners.OnClientDisconnect>(OnClientDisconnect);

        RegisterEventHandler<EventRoundStart>(OnRoundStart, HookMode.Post);
        RegisterEventHandler<EventRoundEnd>(OnRoundEnd, HookMode.Post);
        RegisterEventHandler<EventWeaponFire>(OnWeaponFire, HookMode.Post);

        // Layer 1: Universal trigger_multiple / trigger_once touch tracking
        HookEntityOutput("trigger_multiple", "OnStartTouch", OnTriggerStartTouch);
        HookEntityOutput("trigger_once", "OnStartTouch", OnTriggerStartTouch);
        HookEntityOutput("trigger_multiple", "OnEndTouch", OnTriggerEndTouch);
        HookEntityOutput("trigger_multiple", "OnEndTouchAll", OnTriggerEndTouchAll);

        // Layer 2: Universal EntWatch Ammo outputs (relays, triggers, filters, buttons, timers, user outputs)
        HookEntityOutput("*", "OnTrigger", OnAmmoOutputTriggered);
        HookEntityOutput("*", "OnPass", OnAmmoOutputTriggered);
        HookEntityOutput("*", "OnUser1", OnAmmoOutputTriggered);
        HookEntityOutput("*", "OnUser2", OnAmmoOutputTriggered);
        HookEntityOutput("func_button", "OnPressed", OnAmmoOutputTriggered);
        HookEntityOutput("func_button", "OnIn", OnAmmoOutputTriggered);
        HookEntityOutput("logic_timer", "OnTimer", OnAmmoOutputTriggered);

        if (hotReload && !string.IsNullOrWhiteSpace(Server.MapName))
        {
            LoadEntWatchAmmoConfigs(Server.MapName);
            EnsureSyncTimer();
        }
    }

    public override void Unload(bool hotReload)
    {
        StopDebugTrace("Plugin unloading");
        UnhookDynamicOutputs();
        StopSyncTimer();
        ResetRuntimeState();
        _ammoItems.Clear();
        _ammoWeaponHammerIds.Clear();
        _handlerToItem.Clear();
    }

    [ConsoleCommand("css_ammodebug", "Inspect AmmoFix config/entities and trace all trigger/button/equip/servercommand outputs for 15s (optional arg: test | stop)")]
    [RequiresPermissions("@css/root")]
    public void OnAmmoDebugCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player != null && (!player.IsValid || !AdminManager.PlayerHasPermissions(player, "@css/root")))
        {
            command.ReplyToCommand("[AmmoDebug] @css/root permission required.");
            return;
        }

        string arg = command.ArgCount >= 2 ? command.GetArg(1).Trim().ToLowerInvariant() : string.Empty;

        if (arg == "stop")
        {
            StopDebugTrace("Stopped manually via css_ammodebug stop");
            command.ReplyToCommand("[AmmoDebug] Live trace stopped.");
            return;
        }

        if (arg == "test")
        {
            if (player == null || !player.IsValid)
            {
                command.ReplyToCommand("[AmmoDebug] 'css_ammodebug test' must be run by an in-game player.");
                return;
            }

            _playerPulseBuffUntil[player.Slot] = Server.CurrentTime + 5.0f;
            EnsureSyncTimer();
            int refilled = RefillPlayerWeapons(player, logChanges: true, targetAdminSlot: player.Slot);
            command.ReplyToCommand($"[AmmoDebug] Activated 5.0s direct Clip1 test buff on '{player.PlayerName}'. Immediate weapons refilled={refilled}. Hold Mouse1 now to verify Clip1 stays full!");
            return;
        }

        string currentMap = NormalizeMapName(Server.MapName);
        if (!string.Equals(_loadedMapName, currentMap, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(currentMap))
            LoadEntWatchAmmoConfigs(currentMap);

        ReplyBoth(player, command, "================ [AmmoFix v4.1.0 Debug] ================");
        ReplyBoth(player, command, $"Map='{currentMap}' | GameDir='{Server.GameDirectory}'");
        ReplyBoth(player, command, $"ResolvedEntWatchFile='{(_resolvedEntWatchPath.Length > 0 ? _resolvedEntWatchPath : "<NOT FOUND>")}'");
        ReplyBoth(player, command, $"ConfiguredAmmoItems={_ammoItems.Count} | ActiveAuras={_activeAuras.Count} | ActiveZones={_activeZones.Count} | PulseBuffs={_playerPulseBuffUntil.Count} | DynHooks={_dynamicOutputHooks.Count}");

        foreach (var item in _ammoItems)
        {
            var wep = FindWeaponByHammerId(item.WeaponHammerId);
            string wepState = wep != null && wep.IsValid
                ? $"FOUND idx={wep.Index} raw={wep.EntityHandle.Raw} class={wep.DesignerName} owner={(wep.OwnerEntity.IsValid && wep.OwnerEntity.Value != null ? wep.OwnerEntity.Value.Index.ToString() : "NONE")}"
                : "NOT SPAWNED YET";
            string trigDesc = string.Join(",", item.TriggerHandlers.Select(t => $"{t.HammerId}:{(string.IsNullOrEmpty(t.EventName) ? "*" : t.EventName)}"));
            ReplyBoth(player, command, $"  Item='{item.Name}' wepHid='{item.WeaponHammerId}' ({wepState}) buttons=[{string.Join(",", item.ButtonHandlerIds)}] triggers=[{trigDesc}] cd={item.CooldownSeconds}s");
        }

        int gpeCount = 0;
        int pscCount = 0;
        int ammoNamedCount = 0;
        foreach (var ent in Utilities.GetAllEntities())
        {
            if (ent == null || !ent.IsValid)
                continue;

            string cls = ent.DesignerName ?? string.Empty;
            string entName = ent.Entity?.Name ?? string.Empty;
            string hid = ent.As<CBaseEntity>()?.UniqueHammerID?.Trim() ?? string.Empty;

            if (cls == "game_player_equip")
            {
                gpeCount++;
                ReplyBoth(player, command, $"  [MapEnt] game_player_equip idx={ent.Index} hid='{hid}' name='{entName}'");
            }
            else if (cls == "point_servercommand")
            {
                pscCount++;
                if (pscCount <= 5)
                    ReplyBoth(player, command, $"  [MapEnt] point_servercommand idx={ent.Index} hid='{hid}' name='{entName}'");
            }
            else if (entName.Contains("ammo", StringComparison.OrdinalIgnoreCase) && ammoNamedCount < 15)
            {
                ammoNamedCount++;
                ReplyBoth(player, command, $"  [MapEnt] *ammo* class={cls} idx={ent.Index} hid='{hid}' name='{entName}'");
            }
        }
        ReplyBoth(player, command, $"Map Entity Totals: game_player_equip={gpeCount}, point_servercommand={pscCount}, *ammo*-named={ammoNamedCount}");

        if (player != null && player.IsValid && player.PlayerPawn.IsValid && player.PlayerPawn.Value is { IsValid: true } pawn)
        {
            var activeWep = pawn.WeaponServices?.ActiveWeapon.Value;
            if (activeWep != null && activeWep.IsValid)
            {
                var vdata = activeWep.As<CCSWeaponBase>()?.VData;
                ReplyBoth(player, command, $"Your ActiveWeapon: class={activeWep.DesignerName} Clip1={activeWep.Clip1} MaxClip1={(vdata?.MaxClip1 ?? -1)} Reserve0={activeWep.ReserveAmmo[0]} GearSlot={(vdata?.GearSlot.ToString() ?? "null")}");
            }
        }

        StartDebugTrace(player?.Slot ?? -1);
        ReplyBoth(player, command, "[AmmoDebug] LIVE 15-SECOND TRACE STARTED! Press E on the Ammo item now. (Use 'css_ammodebug test' to test direct Clip1 lock, or 'css_ammodebug stop' to cancel.)");
    }

    private void OnMapStart(string mapName)
    {
        StopDebugTrace("Map changed");
        StopSyncTimer();
        ResetRuntimeState();
        LoadEntWatchAmmoConfigs(mapName);
        EnsureSyncTimer();
    }

    private void OnClientDisconnect(int playerSlot)
    {
        _playerPulseBuffUntil.Remove(playerSlot);
        foreach (var zone in _activeZones.Values)
            zone.PlayerSlotExpirations.Remove(playerSlot);

        if (_debugTraceAdminSlot == playerSlot)
            _debugTraceAdminSlot = -1;
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        ResetRuntimeState();

        string currentMap = NormalizeMapName(Server.MapName);
        if (!string.Equals(_loadedMapName, currentMap, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(currentMap))
            LoadEntWatchAmmoConfigs(currentMap);

        foreach (var item in _ammoItems)
            item.LastActivatedTime = -9999.0f;

        if (_syncTimer == null)
            EnsureSyncTimer();

        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        ResetRuntimeState();
        return HookResult.Continue;
    }

    private void EnsureSyncTimer()
    {
        StopSyncTimer();
        _syncTimer = AddTimer(SyncTickIntervalSeconds, OnSyncTick, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
    }

    private void StopSyncTimer()
    {
        if (_syncTimer != null)
        {
            try { _syncTimer.Kill(); } catch { }
            Timers.Remove(_syncTimer);
            _syncTimer = null;
        }
    }

    private void ResetRuntimeState()
    {
        _activeAuras.Clear();
        _activeZones.Clear();
        _playerPulseBuffUntil.Clear();
    }

    private void StartDebugTrace(int adminSlot)
    {
        StopDebugTrace(reason: null);

        _debugTraceAdminSlot = adminSlot;
        _debugTraceStartedAt = Server.CurrentTime;
        _debugTraceExpiresAt = _debugTraceStartedAt + DebugTraceDurationSeconds;
        _debugTraceHardDeadline = _debugTraceStartedAt + DebugTraceMaxDurationSeconds;
        _debugTraceEventCount = 0;

        _debugWildcardHandler = OnDebugWildcardOutput;
        HookEntityOutput("*", "*", _debugWildcardHandler);
        _debugTraceActive = true;

        if (_syncTimer == null)
            EnsureSyncTimer();
    }

    private void StopDebugTrace(string? reason)
    {
        if (_debugTraceActive && _debugWildcardHandler != null)
        {
            try
            {
                UnhookEntityOutput("*", "*", _debugWildcardHandler, HookMode.Pre);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AmmoDebug] Unhook warning: {ex.Message}");
            }
        }

        bool wasActive = _debugTraceActive;
        int count = _debugTraceEventCount;
        int adminSlot = _debugTraceAdminSlot;

        _debugTraceActive = false;
        _debugWildcardHandler = null;
        _debugTraceAdminSlot = -1;

        if (wasActive && !string.IsNullOrEmpty(reason))
            EmitDebugLine($"[AmmoDebug] Trace ended ({reason}). Logged {count} relevant entity outputs.", adminSlot);
    }

    private HookResult OnDebugWildcardOutput(CEntityIOOutput output, string name, CEntityInstance activator, CEntityInstance caller, CVariant value, float delay)
    {
        if (!_debugTraceActive)
            return HookResult.Continue;

        if (caller == null || !caller.IsValid)
            return HookResult.Continue;

        string cls = caller.DesignerName ?? string.Empty;
        string targetName = caller.Entity?.Name ?? string.Empty;
        string hid = caller.As<CBaseEntity>()?.UniqueHammerID?.Trim() ?? string.Empty;

        bool isRelevant =
            cls.StartsWith("trigger_", StringComparison.OrdinalIgnoreCase) ||
            cls == "func_button" ||
            cls == "game_player_equip" ||
            cls == "point_servercommand" ||
            cls == "logic_relay" ||
            cls == "logic_timer" ||
            cls == "logic_case" ||
            cls.StartsWith("filter_", StringComparison.OrdinalIgnoreCase) ||
            targetName.Contains("ammo", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(hid) && (_handlerToItem.ContainsKey(hid) || _ammoWeaponHammerIds.Contains(hid)));

        if (!isRelevant)
            return HookResult.Continue;

        _debugTraceEventCount++;
        float elapsed = Server.CurrentTime - _debugTraceStartedAt;
        string outName = !string.IsNullOrEmpty(name) ? name : "<unknown>";
        string actDesc = activator != null && activator.IsValid
            ? $"{activator.DesignerName}(idx={activator.Index},name='{activator.Entity?.Name ?? ""}')"
            : "null";

        if (!string.IsNullOrEmpty(hid) && _handlerToItem.ContainsKey(hid))
            _debugTraceExpiresAt = MathF.Min(_debugTraceHardDeadline, MathF.Max(_debugTraceExpiresAt, Server.CurrentTime + 5.0f));

        EmitDebugLine($"[AmmoDebug +{elapsed:F2}s] {cls} idx={caller.Index} hid='{hid}' name='{targetName}' OUT='{outName}' act={actDesc} delay={delay:F2}", _debugTraceAdminSlot);
        return HookResult.Continue;
    }

    private void LoadEntWatchAmmoConfigs(string rawMapName)
    {
        UnhookDynamicOutputs();
        _ammoItems.Clear();
        _ammoWeaponHammerIds.Clear();
        _handlerToItem.Clear();
        _resolvedEntWatchPath = string.Empty;

        string mapName = NormalizeMapName(rawMapName);
        _loadedMapName = mapName;

        if (string.IsNullOrWhiteSpace(mapName))
            return;

        string? path = FindEntWatchMapConfigPath(mapName);
        if (string.IsNullOrEmpty(path))
        {
            Console.WriteLine($"[AmmoFix] No EntWatch config found for map '{mapName}' under '{ResolveEntWatchDir()}'. Using universal *ammo* trigger detection.");
            return;
        }

        _resolvedEntWatchPath = path;

        try
        {
            string raw = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(raw, JsoncOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return;

            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                string name = GetStringProp(entry, "name");
                string shortname = GetStringProp(entry, "shortname");

                if (!IsAmmoName(name) && !IsAmmoName(shortname))
                    continue;

                string weaponHammerId = NormalizeHammerId(GetStringProp(entry, "hammerid"));
                if (weaponHammerId == "-1" || weaponHammerId == "0")
                    continue;

                var config = new AmmoItemConfig
                {
                    Name = !string.IsNullOrWhiteSpace(name) ? name : shortname,
                    WeaponHammerId = weaponHammerId
                };

                if (entry.TryGetProperty("handlers", out var handlersEl) && handlersEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var h in handlersEl.EnumerateArray())
                    {
                        string hid = NormalizeHammerId(GetStringProp(h, "hammerid"));
                        if (string.IsNullOrEmpty(hid))
                            hid = NormalizeHammerId(GetStringProp(h, "triggerid"));
                        if (string.IsNullOrEmpty(hid))
                            hid = NormalizeHammerId(GetStringProp(h, "buttonid"));
                        if (string.IsNullOrEmpty(hid))
                            continue;

                        config.AllHandlerIds.Add(hid);
                        _handlerToItem[hid] = config;

                        string type = GetStringProp(h, "type");
                        // CS2Fixes EntWatch configs use "event" (fallback to "eventname" for legacy variants)
                        string eventName = GetStringProp(h, "event");
                        if (string.IsNullOrWhiteSpace(eventName))
                            eventName = GetStringProp(h, "eventname");

                        if (h.TryGetProperty("cooldown", out var cdEl) && cdEl.ValueKind == JsonValueKind.Number && cdEl.TryGetSingle(out float cd) && cd > 0f)
                            config.CooldownSeconds = MathF.Max(config.CooldownSeconds, cd);

                        bool isButtonType = type.Equals("button", StringComparison.OrdinalIgnoreCase) &&
                                            (string.IsNullOrWhiteSpace(eventName) ||
                                             eventName.Equals("OnPressed", StringComparison.OrdinalIgnoreCase) ||
                                             eventName.Equals("OnIn", StringComparison.OrdinalIgnoreCase));

                        if (isButtonType)
                        {
                            config.ButtonHandlerIds.Add(hid);
                        }
                        else
                        {
                            config.TriggerHandlerIds.Add(hid);
                            config.TriggerHandlers.Add(new TriggerHandlerSpec
                            {
                                HammerId = hid,
                                EventName = eventName
                            });
                        }

                        if (!string.IsNullOrWhiteSpace(eventName) && !StandardHookedOutputs.Contains(eventName))
                        {
                            config.CustomEventNames.Add(eventName);
                            EnsureDynamicOutputHook(eventName);
                        }
                    }
                }

                string topButtonId = NormalizeHammerId(GetStringProp(entry, "buttonid"));
                if (!string.IsNullOrEmpty(topButtonId))
                {
                    config.AllHandlerIds.Add(topButtonId);
                    config.ButtonHandlerIds.Add(topButtonId);
                    _handlerToItem[topButtonId] = config;
                }

                if (!string.IsNullOrEmpty(weaponHammerId))
                    _ammoWeaponHammerIds.Add(weaponHammerId);

                _ammoItems.Add(config);
            }

            Console.WriteLine($"[AmmoFix] Loaded '{path}' -> {_ammoItems.Count} Ammo item(s): {string.Join(", ", _ammoItems.Select(a => $"{a.Name}(wep={a.WeaponHammerId},btn=[{string.Join("/", a.ButtonHandlerIds)}],trg=[{string.Join("/", a.TriggerHandlers.Select(t => $"{t.HammerId}:{t.EventName}"))}],cd={a.CooldownSeconds}s)"))}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AmmoFix] Error parsing EntWatch config '{path}': {ex.Message}");
        }
    }

    private void EnsureDynamicOutputHook(string eventName)
    {
        if (_dynamicOutputHooks.ContainsKey(eventName))
            return;

        EntityIO.EntityOutputHandler handler = OnAmmoOutputTriggered;
        HookEntityOutput("*", eventName, handler);
        _dynamicOutputHooks[eventName] = handler;
    }

    private void UnhookDynamicOutputs()
    {
        foreach (var (eventName, handler) in _dynamicOutputHooks)
        {
            try
            {
                UnhookEntityOutput("*", eventName, handler, HookMode.Pre);
            }
            catch { }
        }
        _dynamicOutputHooks.Clear();
    }

    private HookResult OnTriggerStartTouch(CEntityIOOutput output, string name, CEntityInstance activator, CEntityInstance caller, CVariant value, float delay)
    {
        if (caller == null || !caller.IsValid)
            return HookResult.Continue;

        if (!IsAmmoTriggerEntity(caller, out _))
            return HookResult.Continue;

        var player = ResolveCtPlayerFromActivator(activator);
        if (player == null)
            return HookResult.Continue;

        uint rawHandle = caller.EntityHandle.Raw;
        if (!_activeZones.TryGetValue(caller.Index, out var zone) || zone.TriggerRawHandle != rawHandle)
        {
            zone = new ActiveZoneState
            {
                TriggerIndex = caller.Index,
                TriggerRawHandle = rawHandle
            };
            _activeZones[caller.Index] = zone;
        }

        zone.PlayerSlotExpirations[player.Slot] = Server.CurrentTime + ZoneMaxSafetySeconds;
        RefillPlayerWeapons(player, logChanges: _debugTraceActive, targetAdminSlot: _debugTraceAdminSlot);

        if (_debugTraceActive)
            EmitDebugLine($"[AmmoFix] Zone OnStartTouch matched trigger idx={caller.Index} name='{caller.Entity?.Name}' for '{player.PlayerName}'.", _debugTraceAdminSlot);

        return HookResult.Continue;
    }

    private HookResult OnTriggerEndTouch(CEntityIOOutput output, string name, CEntityInstance activator, CEntityInstance caller, CVariant value, float delay)
    {
        if (caller == null || !caller.IsValid)
            return HookResult.Continue;

        if (!_activeZones.TryGetValue(caller.Index, out var zone) || zone.TriggerRawHandle != caller.EntityHandle.Raw)
            return HookResult.Continue;

        var player = ResolveCtPlayerFromActivator(activator);
        if (player != null)
            zone.PlayerSlotExpirations.Remove(player.Slot);

        return HookResult.Continue;
    }

    private HookResult OnTriggerEndTouchAll(CEntityIOOutput output, string name, CEntityInstance activator, CEntityInstance caller, CVariant value, float delay)
    {
        if (caller != null && caller.IsValid &&
            _activeZones.TryGetValue(caller.Index, out var zone) &&
            zone.TriggerRawHandle == caller.EntityHandle.Raw)
        {
            _activeZones.Remove(caller.Index);
        }

        return HookResult.Continue;
    }

    private HookResult OnAmmoOutputTriggered(CEntityIOOutput output, string name, CEntityInstance activator, CEntityInstance caller, CVariant value, float delay)
    {
        if (caller == null || !caller.IsValid)
            return HookResult.Continue;

        var callerBase = caller.As<CBaseEntity>();
        string hammerId = NormalizeHammerId(callerBase?.UniqueHammerID);
        string designer = caller.DesignerName ?? string.Empty;
        string outputName = name ?? string.Empty;

        // Path A: trigger_multiple / trigger_once firing OnTrigger directly for touching players
        if (designer is "trigger_multiple" or "trigger_once")
        {
            if (IsAmmoTriggerEntity(caller, out var matchedItem))
            {
                var touchingPlayer = ResolveCtPlayerFromActivator(activator);
                if (touchingPlayer != null)
                {
                    _playerPulseBuffUntil[touchingPlayer.Slot] = Server.CurrentTime + TriggerPulseGraceSeconds;
                    RefillPlayerWeapons(touchingPlayer, logChanges: _debugTraceActive, targetAdminSlot: _debugTraceAdminSlot);
                }

                if (matchedItem != null && !string.IsNullOrEmpty(hammerId) && matchedItem.MatchesTriggerHandler(hammerId, outputName))
                    TryActivateAura(matchedItem, callerBase, activator, isButtonFallback: false, sourceTag: $"trigger:{hammerId}:{outputName}");
            }
            return HookResult.Continue;
        }

        // Path B: EntWatch configured handler (event-paired post-filter trigger OR owner-verified button fallback)
        if (!string.IsNullOrEmpty(hammerId) && _handlerToItem.TryGetValue(hammerId, out var item))
        {
            if (item.MatchesTriggerHandler(hammerId, outputName))
            {
                TryActivateAura(item, callerBase, activator, isButtonFallback: false, sourceTag: $"handler:{hammerId}:{outputName}");
                return HookResult.Continue;
            }

            // Only allow raw button OnPressed/OnIn fallback when the EntWatch config has no separate post-filter trigger handler
            if (item.TriggerHandlers.Count == 0 &&
                item.ButtonHandlerIds.Contains(hammerId) &&
                (outputName.Equals("OnPressed", StringComparison.OrdinalIgnoreCase) || outputName.Equals("OnIn", StringComparison.OrdinalIgnoreCase)))
            {
                if (IsActivatorOwnerOfAmmoWeapon(activator, item.WeaponHammerId))
                {
                    TryActivateAura(item, callerBase, activator, isButtonFallback: true, sourceTag: $"ownerButton:{hammerId}:{outputName}");
                }
                else if (_debugTraceActive)
                {
                    EmitDebugLine($"[AmmoFix] Ignored button {hammerId} ({outputName}): activator is not current owner of weapon {item.WeaponHammerId}.", _debugTraceAdminSlot);
                }
            }
        }

        return HookResult.Continue;
    }

    private void TryActivateAura(AmmoItemConfig item, CBaseEntity? callerBase, CEntityInstance? activator, bool isButtonFallback, string sourceTag)
    {
        float now = Server.CurrentTime;
        float guardCooldown = isButtonFallback
            ? MathF.Max(DefaultAuraDurationSeconds, item.CooldownSeconds - 1.0f)
            : MathF.Max(DefaultAuraDurationSeconds, item.CooldownSeconds * 0.5f);

        if (now - item.LastActivatedTime < guardCooldown)
            return;

        item.LastActivatedTime = now;

        CBaseEntity? anchor = FindWeaponByHammerId(item.WeaponHammerId);
        if (anchor == null || !anchor.IsValid)
            anchor = activator?.As<CBaseEntity>() ?? callerBase;

        float ax = 0f, ay = 0f, az = 0f;
        if (anchor != null && anchor.IsValid && TryGetEntityPosition(anchor, out float x, out float y, out float z))
        {
            ax = x; ay = y; az = z;
        }

        var aura = new ActiveAura
        {
            ItemName = item.Name,
            AnchorEntityIndex = anchor != null && anchor.IsValid ? anchor.Index : 0u,
            AnchorEntityRawHandle = anchor != null && anchor.IsValid ? anchor.EntityHandle.Raw : Utilities.InvalidEHandleIndex,
            FallbackX = ax,
            FallbackY = ay,
            FallbackZ = az,
            ExpiresAt = now + DefaultAuraDurationSeconds,
            RadiusSquared = DefaultAuraRadiusUnits * DefaultAuraRadiusUnits
        };

        _activeAuras.Add(aura);

        if (_debugTraceActive)
            EmitDebugLine($"[AmmoFix] ACTIVATED {DefaultAuraDurationSeconds:F1}s Clip1 Aura for '{item.Name}' via {sourceTag} (anchorIdx={aura.AnchorEntityIndex}, raw={aura.AnchorEntityRawHandle}, pos=({ax:F0},{ay:F0},{az:F0}), radius={DefaultAuraRadiusUnits:F0}).", _debugTraceAdminSlot);

        ApplyAurasAndZonesToAllPlayers();
    }

    private HookResult OnWeaponFire(EventWeaponFire @event, GameEventInfo info)
    {
        if (_activeAuras.Count == 0 && _activeZones.Count == 0 && _playerPulseBuffUntil.Count == 0)
            return HookResult.Continue;

        var player = @event.Userid;
        if (player == null || !player.IsValid || player.IsHLTV || player.Team != CsTeam.CounterTerrorist)
            return HookResult.Continue;

        if (!IsPlayerBuffedByAmmo(player))
            return HookResult.Continue;

        RefillPlayerWeapons(player, logChanges: false, targetAdminSlot: -1);

        int slot = player.Slot;
        bool traceNow = _debugTraceActive;
        int traceAdmin = _debugTraceAdminSlot;
        Server.NextFrame(() =>
        {
            var deferred = Utilities.GetPlayerFromSlot(slot);
            if (deferred != null && deferred.IsValid && !deferred.IsHLTV && deferred.Team == CsTeam.CounterTerrorist && IsPlayerBuffedByAmmo(deferred))
            {
                RefillPlayerWeapons(deferred, logChanges: traceNow, targetAdminSlot: traceAdmin);
            }
        });

        return HookResult.Continue;
    }

    private void OnSyncTick()
    {
        if (_debugTraceActive && Server.CurrentTime >= _debugTraceExpiresAt)
            StopDebugTrace("Trace window expired");

        if (_activeAuras.Count == 0 && _activeZones.Count == 0 && _playerPulseBuffUntil.Count == 0)
            return;

        PruneExpiredState();
        ApplyAurasAndZonesToAllPlayers();
    }

    private void PruneExpiredState()
    {
        float now = Server.CurrentTime;

        for (int i = _activeAuras.Count - 1; i >= 0; i--)
        {
            if (now >= _activeAuras[i].ExpiresAt)
                _activeAuras.RemoveAt(i);
        }

        if (_playerPulseBuffUntil.Count > 0)
        {
            var expiredPulseSlots = _playerPulseBuffUntil.Where(kv => now >= kv.Value).Select(kv => kv.Key).ToList();
            foreach (int slot in expiredPulseSlots)
                _playerPulseBuffUntil.Remove(slot);
        }

        if (_activeZones.Count > 0)
        {
            var deadZoneKeys = new List<uint>();
            foreach (var (triggerIdx, zone) in _activeZones)
            {
                var baseEnt = Utilities.GetEntityFromIndex<CBaseEntity>((int)triggerIdx);
                if (baseEnt == null || !baseEnt.IsValid ||
                    zone.TriggerRawHandle == 0 || zone.TriggerRawHandle == Utilities.InvalidEHandleIndex ||
                    baseEnt.EntityHandle.Raw != zone.TriggerRawHandle ||
                    baseEnt.DesignerName is not ("trigger_multiple" or "trigger_once"))
                {
                    deadZoneKeys.Add(triggerIdx);
                    continue;
                }

                var trigger = baseEnt.As<CBaseTrigger>();
                if (trigger == null || !trigger.IsValid || trigger.Disabled)
                {
                    deadZoneKeys.Add(triggerIdx);
                    continue;
                }

                var expiredOccupants = zone.PlayerSlotExpirations.Where(kv => now >= kv.Value).Select(kv => kv.Key).ToList();
                foreach (int slot in expiredOccupants)
                    zone.PlayerSlotExpirations.Remove(slot);

                if (zone.PlayerSlotExpirations.Count == 0)
                    deadZoneKeys.Add(triggerIdx);
            }

            foreach (uint key in deadZoneKeys)
                _activeZones.Remove(key);
        }
    }

    private void ApplyAurasAndZonesToAllPlayers()
    {
        if (_activeAuras.Count == 0 && _activeZones.Count == 0 && _playerPulseBuffUntil.Count == 0)
            return;

        foreach (var player in Utilities.GetPlayers())
        {
            if (player == null || !player.IsValid || player.IsHLTV || player.Team != CsTeam.CounterTerrorist)
                continue;

            if (IsPlayerBuffedByAmmo(player))
                RefillPlayerWeapons(player, logChanges: false, targetAdminSlot: -1);
        }
    }

    private bool IsPlayerBuffedByAmmo(CCSPlayerController player)
    {
        float now = Server.CurrentTime;

        if (_playerPulseBuffUntil.TryGetValue(player.Slot, out float until) && now < until)
            return true;

        foreach (var zone in _activeZones.Values)
        {
            if (zone.PlayerSlotExpirations.TryGetValue(player.Slot, out float exp) && now < exp)
                return true;
        }

        if (_activeAuras.Count > 0 && player.PlayerPawn.IsValid && player.PlayerPawn.Value is { IsValid: true } pawn)
        {
            var pOrigin = pawn.AbsOrigin;
            if (pOrigin == null)
                return false;

            float px = pOrigin.X;
            float py = pOrigin.Y;
            float pz = pOrigin.Z;

            for (int i = 0; i < _activeAuras.Count; i++)
            {
                var aura = _activeAuras[i];
                if (now >= aura.ExpiresAt)
                    continue;

                float ax = aura.FallbackX;
                float ay = aura.FallbackY;
                float az = aura.FallbackZ;

                if (aura.AnchorEntityIndex > 0 &&
                    aura.AnchorEntityRawHandle != 0 &&
                    aura.AnchorEntityRawHandle != Utilities.InvalidEHandleIndex)
                {
                    var anchor = Utilities.GetEntityFromIndex<CBaseEntity>((int)aura.AnchorEntityIndex);
                    if (anchor != null && anchor.IsValid &&
                        anchor.EntityHandle.Raw == aura.AnchorEntityRawHandle &&
                        TryGetEntityPosition(anchor, out float cx, out float cy, out float cz))
                    {
                        ax = cx; ay = cy; az = cz;
                        aura.FallbackX = cx; aura.FallbackY = cy; aura.FallbackZ = cz;
                    }
                }

                float dx = px - ax;
                float dy = py - ay;
                float dz = pz - az;
                if ((dx * dx + dy * dy + dz * dz) <= aura.RadiusSquared)
                    return true;
            }
        }

        return false;
    }

    private int RefillPlayerWeapons(CCSPlayerController player, bool logChanges, int targetAdminSlot)
    {
        if (!player.PlayerPawn.IsValid)
            return 0;

        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid || pawn.LifeState != (byte)LifeState_t.LIFE_ALIVE)
            return 0;

        var weaponServices = pawn.WeaponServices;
        if (weaponServices == null)
            return 0;

        int refilledCount = 0;

        var activeWeapon = weaponServices.ActiveWeapon.Value;
        uint activeIdx = 0;
        if (activeWeapon != null && activeWeapon.IsValid)
        {
            activeIdx = activeWeapon.Index;
            if (TryRefillSingleWeapon(activeWeapon, player.PlayerName, logChanges, targetAdminSlot))
                refilledCount++;
        }

        foreach (var handle in weaponServices.MyWeapons)
        {
            if (!handle.IsValid || handle.Value == null || !handle.Value.IsValid)
                continue;

            if (handle.Value.Index == activeIdx)
                continue;

            if (TryRefillSingleWeapon(handle.Value, player.PlayerName, logChanges, targetAdminSlot))
                refilledCount++;
        }

        return refilledCount;
    }

    private bool TryRefillSingleWeapon(CBasePlayerWeapon weapon, string playerName, bool logChanges, int targetAdminSlot)
    {
        var csWeapon = weapon.As<CCSWeaponBase>();
        var vdata = csWeapon?.VData;
        if (vdata == null || vdata.MaxClip1 <= 0)
            return false;

        if (vdata.GearSlot is not (gear_slot_t.GEAR_SLOT_RIFLE or gear_slot_t.GEAR_SLOT_PISTOL))
            return false;

        bool changed = false;
        int beforeClip = weapon.Clip1;

        if (beforeClip < vdata.MaxClip1)
        {
            weapon.Clip1 = vdata.MaxClip1;
            Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_iClip1");
            changed = true;
        }

        if (vdata.PrimaryReserveAmmoMax > 0 && weapon.ReserveAmmo[0] < vdata.PrimaryReserveAmmoMax)
        {
            weapon.ReserveAmmo[0] = vdata.PrimaryReserveAmmoMax;
            Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_pReserveAmmo");
        }

        if (changed && logChanges)
            EmitDebugLine($"[AmmoFix] Refilled '{playerName}' {weapon.DesignerName}: Clip1 {beforeClip} -> {weapon.Clip1}/{vdata.MaxClip1}", targetAdminSlot);

        return changed;
    }

    private bool IsActivatorOwnerOfAmmoWeapon(CEntityInstance? activator, string weaponHammerId)
    {
        if (activator == null || !activator.IsValid || string.IsNullOrEmpty(weaponHammerId))
            return false;

        var weapon = FindWeaponByHammerId(weaponHammerId);
        if (weapon == null || !weapon.IsValid)
            return false;

        if (!weapon.OwnerEntity.IsValid || weapon.OwnerEntity.Value == null)
            return false;

        return weapon.OwnerEntity.Value.Index == activator.Index;
    }

    private bool IsAmmoTriggerEntity(CEntityInstance trigger, out AmmoItemConfig? matchedItem)
    {
        matchedItem = null;
        var baseEnt = trigger.As<CBaseEntity>();
        string hid = NormalizeHammerId(baseEnt?.UniqueHammerID);

        if (!string.IsNullOrEmpty(hid) && _handlerToItem.TryGetValue(hid, out matchedItem))
            return true;

        string targetName = trigger.Entity?.Name ?? string.Empty;
        if (targetName.Contains("ammo", StringComparison.OrdinalIgnoreCase))
            return true;

        CEntityInstance? cursor = trigger;
        for (int depth = 0; depth < 6 && cursor != null && cursor.IsValid; depth++)
        {
            var curBase = cursor.As<CBaseEntity>();
            string curHid = NormalizeHammerId(curBase?.UniqueHammerID);
            if (!string.IsNullOrEmpty(curHid) && _ammoWeaponHammerIds.Contains(curHid))
            {
                matchedItem = _ammoItems.FirstOrDefault(i => i.WeaponHammerId.Equals(curHid, StringComparison.OrdinalIgnoreCase));
                return true;
            }

            string curName = cursor.Entity?.Name ?? string.Empty;
            if (curName.Contains("ammo", StringComparison.OrdinalIgnoreCase))
                return true;

            cursor = curBase?.CBodyComponent?.SceneNode?.PParent?.Owner;
        }

        return false;
    }

    private static string ResolveEntWatchDir()
    {
        string gameDir = Server.GameDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string csgoRoot = gameDir.EndsWith("csgo", StringComparison.OrdinalIgnoreCase)
            ? gameDir
            : Path.Combine(gameDir, "csgo");
        return Path.Combine(csgoRoot, "addons", "cs2fixes", "configs", "entwatch", "maps");
    }

    private static string? FindEntWatchMapConfigPath(string mapName)
    {
        string dir = ResolveEntWatchDir();
        if (!Directory.Exists(dir))
            return null;

        string[] candidates =
        [
            Path.Combine(dir, $"{mapName}.jsonc"),
            Path.Combine(dir, $"{mapName}.json"),
            Path.Combine(dir, $"{mapName.ToLowerInvariant()}.jsonc"),
            Path.Combine(dir, $"{mapName.ToLowerInvariant()}.json")
        ];

        foreach (string c in candidates)
        {
            if (File.Exists(c))
                return c;
        }

        foreach (string file in Directory.EnumerateFiles(dir))
        {
            string ext = Path.GetExtension(file);
            if (!ext.Equals(".jsonc", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
                continue;

            string stem = Path.GetFileNameWithoutExtension(file);
            if (stem.Equals(mapName, StringComparison.OrdinalIgnoreCase))
                return file;
        }

        return null;
    }

    private static bool TryGetEntityPosition(CBaseEntity entity, out float x, out float y, out float z)
    {
        if (entity.DesignerName.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) &&
            entity.OwnerEntity.IsValid &&
            entity.OwnerEntity.Value is { IsValid: true } owner &&
            owner.AbsOrigin is { } ownerOrigin)
        {
            x = ownerOrigin.X;
            y = ownerOrigin.Y;
            z = ownerOrigin.Z;
            return true;
        }

        if (entity.AbsOrigin is { } origin)
        {
            x = origin.X;
            y = origin.Y;
            z = origin.Z;
            return true;
        }

        x = y = z = 0f;
        return false;
    }

    private static CBaseEntity? FindWeaponByHammerId(string weaponHammerId)
    {
        if (string.IsNullOrEmpty(weaponHammerId))
            return null;

        foreach (var ent in Utilities.GetAllEntities())
        {
            if (ent == null || !ent.IsValid || !ent.DesignerName.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase))
                continue;

            var baseEnt = ent.As<CBaseEntity>();
            if (baseEnt != null && string.Equals(NormalizeHammerId(baseEnt.UniqueHammerID), weaponHammerId, StringComparison.OrdinalIgnoreCase))
                return baseEnt;
        }

        return null;
    }

    private static CCSPlayerController? ResolveCtPlayerFromActivator(CEntityInstance? activator)
    {
        if (activator == null || !activator.IsValid || activator.DesignerName != "player")
            return null;

        var pawn = activator.As<CCSPlayerPawn>();
        if (pawn != null && pawn.IsValid)
        {
            if (pawn.OriginalController.IsValid && pawn.OriginalController.Value is { IsValid: true, IsHLTV: false } origCtrl)
                return origCtrl.Team == CsTeam.CounterTerrorist ? origCtrl : null;

            if (pawn.Controller.IsValid && pawn.Controller.Value != null)
            {
                var ctrl = pawn.Controller.Value.As<CCSPlayerController>();
                if (ctrl != null && ctrl.IsValid && !ctrl.IsHLTV)
                    return ctrl.Team == CsTeam.CounterTerrorist ? ctrl : null;
            }
        }

        foreach (var p in Utilities.GetPlayers())
        {
            if (p is { IsValid: true, IsHLTV: false } &&
                p.Team == CsTeam.CounterTerrorist &&
                p.PlayerPawn.IsValid &&
                p.PlayerPawn.Value != null &&
                p.PlayerPawn.Value.Index == activator.Index)
            {
                return p;
            }
        }

        return null;
    }

    private static void ReplyBoth(CCSPlayerController? player, CommandInfo command, string line)
    {
        command.ReplyToCommand(line);
        if (player != null && player.IsValid)
            Console.WriteLine(line);
    }

    private static void EmitDebugLine(string line, int adminSlot)
    {
        Console.WriteLine(line);
        if (adminSlot >= 0)
        {
            var admin = Utilities.GetPlayerFromSlot(adminSlot);
            if (admin != null && admin.IsValid && !admin.IsBot && !admin.IsHLTV)
                admin.PrintToConsole(line);
        }
    }

    private static string NormalizeMapName(string? mapName) =>
        string.IsNullOrWhiteSpace(mapName) ? string.Empty : Path.GetFileNameWithoutExtension(mapName.Trim());

    private static string NormalizeHammerId(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : raw.Trim().TrimStart('#');

    private static bool IsAmmoName(string value) =>
        !string.IsNullOrWhiteSpace(value) && AmmoWordRegex.IsMatch(value);

    private static string GetStringProp(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var el))
            return string.Empty;

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString()?.Trim() ?? string.Empty,
            JsonValueKind.Number => el.GetRawText().Trim(),
            _ => string.Empty
        };
    }
}
