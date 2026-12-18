using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace ItemSpawnGlow;

[MinimumApiVersion(381)]
public sealed class ItemSpawnGlowPlugin : BasePlugin
{
    public override string ModuleName => "ZE Unpicked Item Spawn Glow";
    public override string ModuleVersion => "4.2.0";
    public override string ModuleAuthor => "osrsmobiledev";
    public override string ModuleDescription => "Renders EntWatch color glow on unpicked map weapons safely (EntityHandle.Raw tracking, DispatchSpawn before SetModel, settled scan, zero obsolete ConVar.Find).";

    private const float ScanIntervalSeconds = 0.5f;
    private const float RoundStartSettleSeconds = 1.5f;
    private const float TransmitSettleDelaySeconds = 1.0f;

    private static readonly JsonDocumentOptions JsoncOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly Dictionary<string, string> FallbackWeaponModels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["weapon_elite"]        = "weapons/models/elite/weapon_pist_elite.vmdl",
        ["weapon_glock"]        = "weapons/models/glock18/weapon_pist_glock18.vmdl",
        ["weapon_deagle"]       = "weapons/models/deagle/weapon_pist_deagle.vmdl",
        ["weapon_p250"]         = "weapons/models/p250/weapon_pist_p250.vmdl",
        ["weapon_fiveseven"]    = "weapons/models/fiveseven/weapon_pist_fiveseven.vmdl",
        ["weapon_hkp2000"]      = "weapons/models/hkp2000/weapon_pist_hkp2000.vmdl",
        ["weapon_usp_silencer"] = "weapons/models/usp_silencer/weapon_pist_usp_silencer.vmdl",
        ["weapon_tec9"]         = "weapons/models/tec9/weapon_pist_tec9.vmdl",
        ["weapon_cz75a"]        = "weapons/models/cz75a/weapon_pist_cz75a.vmdl",
        ["weapon_revolver"]     = "weapons/models/revolver/weapon_pist_revolver.vmdl"
    };

    private enum GlowAttachMode
    {
        RelayFollow,  // weapon -> prop_dynamic(kRenderNone) -> prop_dynamic(kRenderNormal, alpha=255)
        DirectFollow  // weapon -> prop_dynamic(kRenderNormal, alpha=255)
    }

    private sealed class TrackedItemMeta
    {
        public string Name { get; init; } = string.Empty;
        public string RawColor { get; init; } = "white";
        public Color GlowColor { get; init; } = Color.FromArgb(255, 0, 255, 128);
    }

    private sealed class GlowProxyEntry
    {
        public uint WeaponIndex { get; init; }
        public uint WeaponRawHandle { get; init; }
        public string HammerId { get; init; } = string.Empty;
        public string ItemName { get; init; } = string.Empty;
        public string ModelUsed { get; init; } = string.Empty;
        public GlowAttachMode ModeUsed { get; init; }
        public float TransmitReadyAt { get; init; }
        public uint RelayIndex { get; init; }
        public uint RelayRawHandle { get; init; }
        public uint GlowIndex { get; init; }
        public uint GlowRawHandle { get; init; }
    }

    private readonly Dictionary<string, TrackedItemMeta> _configuredWeapons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, GlowProxyEntry> _activeGlows = new();
    private readonly HashSet<uint> _everPickedWeaponRawHandles = new();

    private Timer? _scanTimer;
    private GlowAttachMode _attachMode = GlowAttachMode.RelayFollow;
    private bool _forceTransmit; // Off by default to guarantee zero WriteEnterPVS crashes
    private float _scanAllowedAt;
    private string _loadedMapName = string.Empty;
    private string _resolvedEntWatchPath = string.Empty;
    private bool _debugLogging;

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        RegisterListener<Listeners.CheckTransmit>(OnCheckTransmit);

        RegisterEventHandler<EventRoundStart>(OnRoundStart, HookMode.Post);
        RegisterEventHandler<EventRoundEnd>(OnRoundEnd, HookMode.Post);
        RegisterEventHandler<EventItemPickup>(OnItemPickup, HookMode.Post);

        HookEntityOutput("*", "OnPlayerPickup", OnWeaponOutputPickup);

        if (hotReload && !string.IsNullOrWhiteSpace(Server.MapName))
        {
            LoadEntWatchMapColors(Server.MapName);
            _scanAllowedAt = Server.CurrentTime + 0.5f;
            EnsureScanTimer();
        }
    }

    public override void Unload(bool hotReload)
    {
        StopScanTimer();
        RemoveAllGlows();
        _everPickedWeaponRawHandles.Clear();
        _configuredWeapons.Clear();
    }

    [ConsoleCommand("css_glowdebug", "Inspect unpicked EntWatch weapon glows (args: all | rescan | mode relay | mode direct | transmit on | transmit off | verbose)")]
    [RequiresPermissions("@css/root")]
    public void OnGlowDebugCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player != null && (!player.IsValid || !AdminManager.PlayerHasPermissions(player, "@css/root")))
        {
            command.ReplyToCommand("[GlowDebug] @css/root permission required.");
            return;
        }

        string arg1 = command.ArgCount >= 2 ? command.GetArg(1).Trim().ToLowerInvariant() : string.Empty;
        string arg2 = command.ArgCount >= 3 ? command.GetArg(2).Trim().ToLowerInvariant() : string.Empty;

        if (arg1 == "verbose")
        {
            _debugLogging = !_debugLogging;
            ReplyBoth(player, command, $"[GlowDebug] Verbose logging={_debugLogging}");
            return;
        }

        if (arg1 == "transmit" && arg2 is "on" or "off")
        {
            _forceTransmit = arg2 == "on";
            ReplyBoth(player, command, $"[GlowDebug] Force CheckTransmit set to {_forceTransmit}.");
            return;
        }

        if (arg1 == "mode" && arg2 is "relay" or "direct")
        {
            _attachMode = arg2 == "direct" ? GlowAttachMode.DirectFollow : GlowAttachMode.RelayFollow;
            RemoveAllGlows();
            ScanAndAttachUnpickedWeapons();
            ReplyBoth(player, command, $"[GlowDebug] Switched attach mode to {_attachMode} and re-attached {_activeGlows.Count} active spawn glow(s).");
            return;
        }

        if (arg1 == "rescan")
        {
            string mapNow = NormalizeMapName(Server.MapName);
            LoadEntWatchMapColors(mapNow);
            RemoveAllGlows();
            _scanAllowedAt = 0f;
            ScanAndAttachUnpickedWeapons();
            ReplyBoth(player, command, $"[GlowDebug] Reloaded config and re-attached {_activeGlows.Count} active spawn glow(s).");
            return;
        }

        string currentMap = NormalizeMapName(Server.MapName);
        if (!string.Equals(_loadedMapName, currentMap, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(currentMap))
            LoadEntWatchMapColors(currentMap);

        int glowRange = GetGlowRange();
        bool teamOnly = IsGlowTeamOnly();

        ReplyBoth(player, command, "================ [ItemSpawnGlow v4.2.0 Debug] ================");
        ReplyBoth(player, command, $"Map='{currentMap}' | GameDir='{Server.GameDirectory}'");
        ReplyBoth(player, command, $"ResolvedEntWatchFile='{(_resolvedEntWatchPath.Length > 0 ? _resolvedEntWatchPath : "<NOT FOUND>")}'");
        ReplyBoth(player, command, $"Mode={_attachMode} | ForceTransmit={_forceTransmit} | ConfigWeapons={_configuredWeapons.Count} | ActiveGlows={_activeGlows.Count} | PickedHandoffs={_everPickedWeaponRawHandles.Count} | entwatch_glow={glowRange} | entwatch_glow_team={teamOnly}");

        if (_configuredWeapons.Count > 0)
        {
            ReplyBoth(player, command, "-- Configured EntWatch Weapons --");
            foreach (var (hid, meta) in _configuredWeapons)
            {
                ReplyBoth(player, command, $"  hid='{hid}' name='{meta.Name}' color='{meta.RawColor}' rgb=({meta.GlowColor.R},{meta.GlowColor.G},{meta.GlowColor.B})");
            }
        }

        ReplyBoth(player, command, "-- Active Spawn Glow Proxies --");
        if (_activeGlows.Count == 0)
        {
            ReplyBoth(player, command, "  (none currently active)");
        }
        else
        {
            foreach (var entry in _activeGlows.Values)
            {
                var wep = ResolveEntityByRawHandle<CBaseEntity>(entry.WeaponIndex, entry.WeaponRawHandle);
                string posStr = wep != null && wep.AbsOrigin is { } o
                    ? $"({o.X:F0},{o.Y:F0},{o.Z:F0})"
                    : "(invalid)";
                var relay = entry.RelayRawHandle != 0
                    ? ResolveEntityByRawHandle<CDynamicProp>(entry.RelayIndex, entry.RelayRawHandle)
                    : null;
                string relayStr = relay != null
                    ? $"relayIdx={relay.Index}(rm={relay.RenderMode})"
                    : "relay=NONE";
                var g = ResolveEntityByRawHandle<CDynamicProp>(entry.GlowIndex, entry.GlowRawHandle);
                string glowStr = g != null
                    ? $"glowIdx={g.Index} rm={g.RenderMode} rgba=({g.Render.A},{g.Render.R},{g.Render.G},{g.Render.B}) type={g.Glow.GlowType} team={g.Glow.GlowTeam} range={g.Glow.GlowRange} min={g.Glow.GlowRangeMin} glowing={g.Glow.Glowing} ovr=({g.Glow.GlowColorOverride.A},{g.Glow.GlowColorOverride.R},{g.Glow.GlowColorOverride.G},{g.Glow.GlowColorOverride.B})"
                    : "glow=INVALID";

                ReplyBoth(player, command, $"  Item='{entry.ItemName}' hid='{entry.HammerId}' wepIdx={entry.WeaponIndex} pos={posStr} mode={entry.ModeUsed} model='{entry.ModelUsed}'");
                ReplyBoth(player, command, $"    {relayStr} | {glowStr}");
            }
        }

        bool showAll = arg1 == "all";
        ReplyBoth(player, command, showAll ? "-- ALL Live weapon_* Entities on Map --" : "-- Matched Live weapon_* Entities on Map (use 'css_glowdebug all' for all) --");
        int shown = 0;
        foreach (var ent in Utilities.GetAllEntities())
        {
            if (ent == null || !ent.IsValid || !ent.DesignerName.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase))
                continue;

            var wep = ent.As<CBaseEntity>();
            if (wep == null || !wep.IsValid)
                continue;

            string hid = NormalizeHammerId(wep.UniqueHammerID);
            bool matched = !string.IsNullOrEmpty(hid) && _configuredWeapons.ContainsKey(hid);
            bool owned = wep.OwnerEntity.IsValid && wep.OwnerEntity.Value != null;

            if (!showAll && !matched)
                continue;

            string skelModel = wep.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState?.ModelName ?? "<empty>";
            string ownerText = owned ? $"OWNED(idx={wep.OwnerEntity.Value!.Index})" : "UNPICKED";
            bool hasProxy = _activeGlows.ContainsKey(wep.Index);
            bool handedOff = _everPickedWeaponRawHandles.Contains(wep.EntityHandle.Raw);
            ReplyBoth(player, command, $"  wepIdx={wep.Index} raw={wep.EntityHandle.Raw} class={wep.DesignerName} hid='{hid}' matched={matched} {ownerText} proxy={hasProxy} handedOff={handedOff} skelModel='{skelModel}'");
            shown++;
            if (showAll && shown >= 35)
                break;
        }
    }

    private void OnMapStart(string mapName)
    {
        // Entities from the previous map have already been destroyed by the engine;
        // never dereference or Remove() stale handles across map transitions.
        StopScanTimer();
        _activeGlows.Clear();
        _everPickedWeaponRawHandles.Clear();
        LoadEntWatchMapColors(mapName);
        _scanAllowedAt = Server.CurrentTime + RoundStartSettleSeconds;
        EnsureScanTimer();
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        RemoveAllGlows();
        _everPickedWeaponRawHandles.Clear();

        string currentMap = NormalizeMapName(Server.MapName);
        if (!string.Equals(_loadedMapName, currentMap, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(currentMap))
            LoadEntWatchMapColors(currentMap);

        _scanAllowedAt = Server.CurrentTime + RoundStartSettleSeconds;
        if (_scanTimer == null)
            EnsureScanTimer();

        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        RemoveAllGlows();
        return HookResult.Continue;
    }

    private HookResult OnWeaponOutputPickup(CEntityIOOutput output, string name, CEntityInstance activator, CEntityInstance caller, CVariant value, float delay)
    {
        if (caller != null && caller.IsValid && _activeGlows.ContainsKey(caller.Index))
        {
            LogDebug($"OnPlayerPickup handoff for weapon idx={caller.Index} -> removing spawn glow so CS2Fixes entwatch_glow takes over.");
            HandoffWeaponToCs2Fixes(caller.Index, caller.EntityHandle.Raw);
        }
        return HookResult.Continue;
    }

    private HookResult OnItemPickup(EventItemPickup @event, GameEventInfo info)
    {
        if (_activeGlows.Count > 0)
            Server.NextFrame(CleanupPickedOrInvalidGlows);
        return HookResult.Continue;
    }

    private void OnCheckTransmit(CCheckTransmitInfoList infoList)
    {
        if (!_forceTransmit || _activeGlows.Count == 0)
            return;

        float now = Server.CurrentTime;
        foreach ((CCheckTransmitInfo info, CCSPlayerController? player) in infoList)
        {
            if (player == null || !player.IsValid || player.IsBot || player.IsHLTV)
                continue;

            foreach (var entry in _activeGlows.Values)
            {
                if (now < entry.TransmitReadyAt)
                    continue;

                var wep = ResolveEntityByRawHandle<CBaseEntity>(entry.WeaponIndex, entry.WeaponRawHandle);
                if (wep == null || (wep.OwnerEntity.IsValid && wep.OwnerEntity.Value != null))
                    continue;

                var glow = ResolveEntityByRawHandle<CDynamicProp>(entry.GlowIndex, entry.GlowRawHandle);
                if (glow == null)
                    continue;

                CDynamicProp? relay = null;
                if (entry.RelayRawHandle != 0)
                {
                    relay = ResolveEntityByRawHandle<CDynamicProp>(entry.RelayIndex, entry.RelayRawHandle);
                    if (relay == null)
                        continue;
                }

                info.TransmitEntities.Add(wep);
                if (relay != null)
                    info.TransmitEntities.Add(relay);
                info.TransmitEntities.Add(glow);
            }
        }
    }

    private void EnsureScanTimer()
    {
        StopScanTimer();
        _scanTimer = AddTimer(ScanIntervalSeconds, OnPeriodicScan, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
    }

    private void StopScanTimer()
    {
        if (_scanTimer != null)
        {
            try { _scanTimer.Kill(); } catch { }
            Timers.Remove(_scanTimer);
            _scanTimer = null;
        }
    }

    private void OnPeriodicScan()
    {
        if (_configuredWeapons.Count == 0)
            return;

        CleanupPickedOrInvalidGlows();

        if (Server.CurrentTime >= _scanAllowedAt)
            ScanAndAttachUnpickedWeapons();
    }

    private void ScanAndAttachUnpickedWeapons()
    {
        if (_configuredWeapons.Count == 0 || GetGlowRange() <= 0)
            return;

        foreach (var ent in Utilities.GetAllEntities())
        {
            if (ent == null || !ent.IsValid || !ent.DesignerName.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase))
                continue;

            if (_activeGlows.ContainsKey(ent.Index) || _everPickedWeaponRawHandles.Contains(ent.EntityHandle.Raw))
                continue;

            var wep = ent.As<CBaseEntity>();
            if (wep != null && wep.IsValid)
                TryAttachGlowToWeapon(wep);
        }
    }

    private void TryAttachGlowToWeapon(CBaseEntity weapon)
    {
        if (!weapon.IsValid)
            return;

        uint weaponRaw = weapon.EntityHandle.Raw;
        if (weaponRaw == 0 || weaponRaw == Utilities.InvalidEHandleIndex)
            return;

        if (_activeGlows.ContainsKey(weapon.Index) || _everPickedWeaponRawHandles.Contains(weaponRaw))
            return;

        if (weapon.OwnerEntity.IsValid && weapon.OwnerEntity.Value != null)
        {
            _everPickedWeaponRawHandles.Add(weaponRaw);
            return;
        }

        string hammerId = NormalizeHammerId(weapon.UniqueHammerID);
        if (string.IsNullOrEmpty(hammerId) || !_configuredWeapons.TryGetValue(hammerId, out var meta))
            return;

        int glowRange = GetGlowRange();
        if (glowRange <= 0)
            return;

        string? modelName = ResolveWeaponModelPath(weapon);
        if (string.IsNullOrWhiteSpace(modelName))
        {
            LogDebug($"Weapon '{meta.Name}' (hid={hammerId}, idx={weapon.Index}) has no model yet; deferring to next scan.");
            return;
        }

        CDynamicProp? modelRelay = null;
        CDynamicProp? modelGlow = null;

        try
        {
            var wepOrigin = weapon.AbsOrigin;
            var wepRotation = weapon.AbsRotation;

            if (_attachMode == GlowAttachMode.RelayFollow)
            {
                modelRelay = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic");
                if (modelRelay == null || !modelRelay.IsValid)
                    return;

                // CRITICAL: DispatchSpawn() MUST run BEFORE SetModel() so entity exits EF_IN_STAGING_LIST first
                modelRelay.Spawnflags = 256u;
                modelRelay.RenderMode = RenderMode_t.kRenderNone;
                modelRelay.Collision.CollisionGroup = (byte)CollisionGroup.COLLISION_GROUP_NEVER;
                modelRelay.DispatchSpawn();
                if (wepOrigin != null)
                    modelRelay.Teleport(wepOrigin, wepRotation, Vector.Zero);
                modelRelay.SetModel(modelName);
                modelRelay.AcceptInput("DisableShadow");
                Utilities.SetStateChanged(modelRelay, "CBaseModelEntity", "m_nRenderMode");
            }

            modelGlow = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic");
            if (modelGlow == null || !modelGlow.IsValid)
            {
                if (modelRelay != null && modelRelay.IsValid) modelRelay.Remove();
                return;
            }

            // CRITICAL: DispatchSpawn() BEFORE SetModel(), opaque kRenderNormal (alpha=255) for CS2 outline shader
            modelGlow.Spawnflags = 256u;
            modelGlow.RenderMode = RenderMode_t.kRenderNormal;
            modelGlow.Render = Color.FromArgb(255, 255, 255, 255);
            modelGlow.Collision.CollisionGroup = (byte)CollisionGroup.COLLISION_GROUP_NEVER;
            modelGlow.DispatchSpawn();
            if (wepOrigin != null)
                modelGlow.Teleport(wepOrigin, wepRotation, Vector.Zero);
            modelGlow.SetModel(modelName);
            modelGlow.AcceptInput("DisableShadow");

            modelGlow.Glow.GlowColorOverride = Color.FromArgb(255, meta.GlowColor.R, meta.GlowColor.G, meta.GlowColor.B);
            modelGlow.Glow.GlowRange = glowRange;
            modelGlow.Glow.GlowRangeMin = 0;
            modelGlow.Glow.GlowTeam = -1;
            modelGlow.Glow.GlowType = 3;
            modelGlow.Glow.Glowing = true;

            Utilities.SetStateChanged(modelGlow, "CBaseModelEntity", "m_nRenderMode");
            Utilities.SetStateChanged(modelGlow, "CBaseModelEntity", "m_clrRender");
            try
            {
                Utilities.SetStateChanged(modelGlow, "CBaseModelEntity", "m_Glow");
            }
            catch
            {
                // Individual CGlowProperty setters already flag networked changes
            }

            if (modelRelay != null)
            {
                modelRelay.AcceptInput("FollowEntity", weapon, modelRelay, "!activator");
                modelGlow.AcceptInput("FollowEntity", modelRelay, modelGlow, "!activator");
            }
            else
            {
                modelGlow.AcceptInput("FollowEntity", weapon, modelGlow, "!activator");
            }

            _activeGlows[weapon.Index] = new GlowProxyEntry
            {
                WeaponIndex = weapon.Index,
                WeaponRawHandle = weaponRaw,
                HammerId = hammerId,
                ItemName = meta.Name,
                ModelUsed = modelName,
                ModeUsed = _attachMode,
                TransmitReadyAt = Server.CurrentTime + TransmitSettleDelaySeconds,
                RelayIndex = modelRelay != null ? modelRelay.Index : 0u,
                RelayRawHandle = modelRelay != null ? modelRelay.EntityHandle.Raw : 0u,
                GlowIndex = modelGlow.Index,
                GlowRawHandle = modelGlow.EntityHandle.Raw
            };

            LogDebug($"Attached {_attachMode} spawn glow to '{meta.Name}' (hid={hammerId}, wepIdx={weapon.Index}, glowIdx={modelGlow.Index}, rgb=({meta.GlowColor.R},{meta.GlowColor.G},{meta.GlowColor.B}), model='{modelName}').");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ItemSpawnGlow] Failed attaching glow to hid={hammerId}: {ex.Message}");
            if (modelGlow != null && modelGlow.IsValid) modelGlow.Remove();
            if (modelRelay != null && modelRelay.IsValid) modelRelay.Remove();
        }
    }

    private void CleanupPickedOrInvalidGlows()
    {
        if (_activeGlows.Count == 0)
            return;

        var toRemove = new List<uint>();
        foreach (var (weaponIdx, entry) in _activeGlows)
        {
            var wep = ResolveEntityByRawHandle<CBaseEntity>(weaponIdx, entry.WeaponRawHandle);
            var glow = ResolveEntityByRawHandle<CDynamicProp>(entry.GlowIndex, entry.GlowRawHandle);
            bool relayMissing = entry.RelayRawHandle != 0 &&
                                ResolveEntityByRawHandle<CDynamicProp>(entry.RelayIndex, entry.RelayRawHandle) == null;

            if (wep == null || glow == null || relayMissing)
            {
                toRemove.Add(weaponIdx);
                continue;
            }

            if (wep.OwnerEntity.IsValid && wep.OwnerEntity.Value != null)
            {
                _everPickedWeaponRawHandles.Add(entry.WeaponRawHandle);
                toRemove.Add(weaponIdx);
            }
        }

        foreach (uint idx in toRemove)
            RemoveGlowEntry(idx);
    }

    private void HandoffWeaponToCs2Fixes(uint weaponIndex, uint weaponRawHandle)
    {
        if (weaponRawHandle != 0 && weaponRawHandle != Utilities.InvalidEHandleIndex)
            _everPickedWeaponRawHandles.Add(weaponRawHandle);
        RemoveGlowEntry(weaponIndex);
    }

    private void RemoveGlowEntry(uint weaponIndex)
    {
        if (!_activeGlows.TryGetValue(weaponIndex, out var entry))
            return;

        _activeGlows.Remove(weaponIndex);
        RemoveEntryEntities(entry);
    }

    private void RemoveAllGlows()
    {
        var entries = new List<GlowProxyEntry>(_activeGlows.Values);
        _activeGlows.Clear();

        foreach (var entry in entries)
            RemoveEntryEntities(entry);
    }

    private static void RemoveEntryEntities(GlowProxyEntry entry)
    {
        var glow = ResolveEntityByRawHandle<CDynamicProp>(entry.GlowIndex, entry.GlowRawHandle);
        if (glow != null)
            glow.Remove();

        if (entry.RelayRawHandle != 0)
        {
            var relay = ResolveEntityByRawHandle<CDynamicProp>(entry.RelayIndex, entry.RelayRawHandle);
            if (relay != null)
                relay.Remove();
        }
    }

    private static T? ResolveEntityByRawHandle<T>(uint index, uint expectedRawHandle) where T : CEntityInstance
    {
        if (index == 0 || expectedRawHandle == 0 || expectedRawHandle == Utilities.InvalidEHandleIndex)
            return null;

        var ent = Utilities.GetEntityFromIndex<T>((int)index);
        if (ent == null || !ent.IsValid || ent.EntityHandle.Raw != expectedRawHandle)
            return null;

        return ent;
    }

    private void LoadEntWatchMapColors(string rawMapName)
    {
        _configuredWeapons.Clear();
        _resolvedEntWatchPath = string.Empty;

        string mapName = NormalizeMapName(rawMapName);
        _loadedMapName = mapName;

        if (string.IsNullOrWhiteSpace(mapName))
            return;

        string? path = FindEntWatchMapConfigPath(mapName);
        if (string.IsNullOrEmpty(path))
        {
            Console.WriteLine($"[ItemSpawnGlow] No EntWatch config found for map '{mapName}' under '{ResolveEntWatchDir()}'.");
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
                string hammerId = NormalizeHammerId(GetStringProp(entry, "hammerid"));
                if (string.IsNullOrEmpty(hammerId) || hammerId == "-1" || hammerId == "0")
                    continue;

                string name = GetStringProp(entry, "name");
                if (string.IsNullOrWhiteSpace(name))
                    name = GetStringProp(entry, "shortname");

                string colorRaw = GetStringProp(entry, "color");
                Color parsedColor = ParseEntWatchColor(colorRaw);

                _configuredWeapons[hammerId] = new TrackedItemMeta
                {
                    Name = name,
                    RawColor = string.IsNullOrWhiteSpace(colorRaw) ? "white" : colorRaw,
                    GlowColor = parsedColor
                };
            }

            Console.WriteLine($"[ItemSpawnGlow] Loaded '{path}' -> {_configuredWeapons.Count} tracked EntWatch weapon(s).");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ItemSpawnGlow] Error reading '{path}': {ex.Message}");
        }
    }

    private static string? ResolveWeaponModelPath(CBaseEntity weapon)
    {
        string? modelName = weapon.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState?.ModelName;
        if (!string.IsNullOrWhiteSpace(modelName))
        {
            modelName = modelName.Trim();
            if (modelName.EndsWith("_c", StringComparison.OrdinalIgnoreCase))
                modelName = modelName[..^2];
            return modelName;
        }

        if (FallbackWeaponModels.TryGetValue(weapon.DesignerName, out string? fallback))
            return fallback;

        return null;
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

    private static int GetGlowRange()
    {
        try
        {
            var floatCvar = ConVar<float>.Find("entwatch_glow");
            if (floatCvar != null)
                return (int)MathF.Round(floatCvar.Value);
        }
        catch { }

        try
        {
            var intCvar = ConVar<int>.Find("entwatch_glow");
            if (intCvar != null)
                return intCvar.Value;
        }
        catch { }

        return 9999;
    }

    private static bool IsGlowTeamOnly()
    {
        try
        {
            var boolCvar = ConVar<bool>.Find("entwatch_glow_team");
            if (boolCvar != null)
                return boolCvar.Value;
        }
        catch { }

        try
        {
            var intCvar = ConVar<int>.Find("entwatch_glow_team");
            if (intCvar != null)
                return intCvar.Value != 0;
        }
        catch { }

        return false;
    }

    private static Color ParseEntWatchColor(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Color.FromArgb(255, 255, 255, 255);

        string key = raw.Trim().ToLowerInvariant();
        if (key.StartsWith('#') && key.Length == 7 &&
            byte.TryParse(key.Substring(1, 2), NumberStyles.HexNumber, null, out byte hr) &&
            byte.TryParse(key.Substring(3, 2), NumberStyles.HexNumber, null, out byte hg) &&
            byte.TryParse(key.Substring(5, 2), NumberStyles.HexNumber, null, out byte hb))
        {
            return Color.FromArgb(255, hr, hg, hb);
        }

        string[] parts = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 &&
            byte.TryParse(parts[0], out byte pr) &&
            byte.TryParse(parts[1], out byte pg) &&
            byte.TryParse(parts[2], out byte pb))
        {
            return Color.FromArgb(255, pr, pg, pb);
        }

        return key switch
        {
            "darkred" => Color.FromArgb(255, 190, 20, 20),
            "red" or "red2" or "fullred" => Color.FromArgb(255, 255, 55, 55),
            "green" => Color.FromArgb(255, 40, 255, 60),
            "lightgreen" or "lime" => Color.FromArgb(255, 144, 238, 144),
            "olive" => Color.FromArgb(255, 165, 215, 55),
            "blue" => Color.FromArgb(255, 65, 145, 255),
            "lightblue" => Color.FromArgb(255, 135, 206, 250),
            "darkblue" => Color.FromArgb(255, 35, 70, 255),
            "team" => Color.FromArgb(255, 110, 195, 255),
            "yellow" => Color.FromArgb(255, 255, 235, 45),
            "orange" or "gold" => Color.FromArgb(255, 255, 155, 20),
            "purple" or "pink" => Color.FromArgb(255, 210, 75, 255),
            "gray" or "grey" => Color.FromArgb(255, 175, 175, 175),
            "silver" => Color.FromArgb(255, 210, 215, 225),
            _ => Color.FromArgb(255, 255, 255, 255)
        };
    }

    private static void ReplyBoth(CCSPlayerController? player, CommandInfo command, string line)
    {
        command.ReplyToCommand(line);
        if (player != null && player.IsValid)
            Console.WriteLine(line);
    }

    private static string NormalizeMapName(string? mapName) =>
        string.IsNullOrWhiteSpace(mapName) ? string.Empty : Path.GetFileNameWithoutExtension(mapName.Trim());

    private static string NormalizeHammerId(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : raw.Trim().TrimStart('#');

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

    private void LogDebug(string message)
    {
        if (_debugLogging)
            Console.WriteLine($"[ItemSpawnGlow] {message}");
    }
}
