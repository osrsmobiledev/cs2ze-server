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
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace ItemSpawnGlow;

[MinimumApiVersion(369)]
public sealed class ItemSpawnGlowPlugin : BasePlugin
{
    public override string ModuleName => "ZE Unpicked Item Spawn Glow";
    public override string ModuleVersion => "4.1.0";
    public override string ModuleAuthor => "osrsmobiledev";
    public override string ModuleDescription => "Renders EntWatch color glow on unpicked map weapons safely (DispatchSpawn before SetModel, settled scan, crash-safe CheckTransmit).";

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
        public IntPtr WeaponHandle { get; init; }
        public string HammerId { get; init; } = string.Empty;
        public string ItemName { get; init; } = string.Empty;
        public string ModelUsed { get; init; } = string.Empty;
        public GlowAttachMode ModeUsed { get; init; }
        public float TransmitReadyAt { get; init; }
        public CDynamicProp? Relay { get; init; }
        public CDynamicProp Glow { get; init; } = null!;
    }

    private readonly Dictionary<string, TrackedItemMeta> _configuredWeapons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, GlowProxyEntry> _activeGlows = new();
    private readonly HashSet<IntPtr> _everPickedWeaponHandles = new();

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
        _everPickedWeaponHandles.Clear();
        _configuredWeapons.Clear();
    }

    [ConsoleCommand("css_glowdebug", "Inspect unpicked EntWatch weapon glows (args: all | rescan | mode relay | mode direct | transmit on | transmit off | verbose)")]
    [RequiresPermissions("@css/root")]
    public void OnGlowDebugCommand(CCSPlayerController? player, CommandInfo command)
    {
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

        ReplyBoth(player, command, "================ [ItemSpawnGlow v4.1.0 Debug] ================");
        ReplyBoth(player, command, $"Map='{currentMap}' | GameDir='{Server.GameDirectory}'");
        ReplyBoth(player, command, $"ResolvedEntWatchFile='{(_resolvedEntWatchPath.Length > 0 ? _resolvedEntWatchPath : "<NOT FOUND>")}'");
        ReplyBoth(player, command, $"Mode={_attachMode} | ForceTransmit={_forceTransmit} | ConfigWeapons={_configuredWeapons.Count} | ActiveGlows={_activeGlows.Count} | PickedHandoffs={_everPickedWeaponHandles.Count} | entwatch_glow={glowRange} | entwatch_glow_team={teamOnly}");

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
                var wep = Utilities.GetEntityFromIndex<CBaseEntity>((int)entry.WeaponIndex);
                string posStr = wep != null && wep.IsValid && wep.AbsOrigin is { } o
                    ? $"({o.X:F0},{o.Y:F0},{o.Z:F0})"
                    : "(invalid)";
                string relayStr = entry.Relay != null && entry.Relay.IsValid
                    ? $"relayIdx={entry.Relay.Index}(rm={entry.Relay.RenderMode})"
                    : "relay=NONE";
                var g = entry.Glow;
                string glowStr = g.IsValid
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
            bool handedOff = _everPickedWeaponHandles.Contains(wep.Handle);
            ReplyBoth(player, command, $"  wepIdx={wep.Index} class={wep.DesignerName} hid='{hid}' matched={matched} {ownerText} proxy={hasProxy} handedOff={handedOff} skelModel='{skelModel}'");
            shown++;
            if (showAll && shown >= 35)
                break;
        }
    }

    private void OnMapStart(string mapName)
    {
        RemoveAllGlows();
        _everPickedWeaponHandles.Clear();
        LoadEntWatchMapColors(mapName);
        _scanAllowedAt = Server.CurrentTime + RoundStartSettleSeconds;
        EnsureScanTimer();
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        RemoveAllGlows();
        _everPickedWeaponHandles.Clear();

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
            HandoffWeaponToCs2Fixes(caller.Index, caller.Handle);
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

                var wep = Utilities.GetEntityFromIndex<CBaseEntity>((int)entry.WeaponIndex);
                if (wep == null || !wep.IsValid || wep.Handle != entry.WeaponHandle)
                    continue;
                if (wep.OwnerEntity.IsValid && wep.OwnerEntity.Value != null)
                    continue;
                if (!entry.Glow.IsValid)
                    continue;
                if (entry.Relay != null && !entry.Relay.IsValid)
                    continue;

                info.TransmitEntities.Add(wep);
                if (entry.Relay != null)
                    info.TransmitEntities.Add(entry.Relay);
                info.TransmitEntities.Add(entry.Glow);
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
        _scanTimer?.Kill();
        _scanTimer = null;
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

            if (_activeGlows.ContainsKey(ent.Index) || _everPickedWeaponHandles.Contains(ent.Handle))
                continue;

            var wep = ent.As<CBaseEntity>();
            if (wep != null && wep.IsValid)
                TryAttachGlowToWeapon(wep);
        }
    }

    private void TryAttachGlowToWeapon(CBaseEntity weapon)
    {
        if (!weapon.IsValid || _activeGlows.ContainsKey(weapon.Index) || _everPickedWeaponHandles.Contains(weapon.Handle))
            return;

        if (weapon.OwnerEntity.IsValid && weapon.OwnerEntity.Value != null)
        {
            _everPickedWeaponHandles.Add(weapon.Handle);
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
                modelRelay.SetModel(modelName);
                modelRelay.AcceptInput("DisableShadow");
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
                WeaponHandle = weapon.Handle,
                HammerId = hammerId,
                ItemName = meta.Name,
                ModelUsed = modelName,
                ModeUsed = _attachMode,
                TransmitReadyAt = Server.CurrentTime + TransmitSettleDelaySeconds,
                Relay = modelRelay,
                Glow = modelGlow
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
            var wep = Utilities.GetEntityFromIndex<CBaseEntity>((int)weaponIdx);
            if (wep == null || !wep.IsValid || wep.Handle != entry.WeaponHandle || !entry.Glow.IsValid || (entry.Relay != null && !entry.Relay.IsValid))
            {
                toRemove.Add(weaponIdx);
                continue;
            }

            if (wep.OwnerEntity.IsValid && wep.OwnerEntity.Value != null)
            {
                _everPickedWeaponHandles.Add(wep.Handle);
                toRemove.Add(weaponIdx);
            }
        }

        foreach (uint idx in toRemove)
            RemoveGlowEntry(idx);
    }

    private void HandoffWeaponToCs2Fixes(uint weaponIndex, IntPtr weaponHandle)
    {
        if (weaponHandle != IntPtr.Zero)
            _everPickedWeaponHandles.Add(weaponHandle);
        RemoveGlowEntry(weaponIndex);
    }

    private void RemoveGlowEntry(uint weaponIndex)
    {
        if (!_activeGlows.TryGetValue(weaponIndex, out var entry))
            return;

        _activeGlows.Remove(weaponIndex);

        if (entry.Glow.IsValid)
            entry.Glow.Remove();
        if (entry.Relay != null && entry.Relay.IsValid)
            entry.Relay.Remove();
    }

    private void RemoveAllGlows()
    {
        var entries = new List<GlowProxyEntry>(_activeGlows.Values);
        _activeGlows.Clear();

        foreach (var entry in entries)
        {
            if (entry.Glow.IsValid)
                entry.Glow.Remove();
            if (entry.Relay != null && entry.Relay.IsValid)
                entry.Relay.Remove();
        }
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
                if (string.IsNullOrEmpty(hammerId))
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
        string csgoDir = Path.Combine(Server.GameDirectory, "csgo", "addons", "cs2fixes", "configs", "entwatch", "maps");
        if (Directory.Exists(csgoDir))
            return csgoDir;

        string directDir = Path.Combine(Server.GameDirectory, "addons", "cs2fixes", "configs", "entwatch", "maps");
        return Directory.Exists(directDir) ? directDir : csgoDir;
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
            var cvar = ConVar.Find("entwatch_glow");
            if (cvar != null)
                return cvar.GetPrimitiveValue<int>();
        }
        catch { }
        return 9999;
    }

    private static bool IsGlowTeamOnly()
    {
        try
        {
            var cvar = ConVar.Find("entwatch_glow_team");
            if (cvar != null)
            {
                try { return cvar.GetPrimitiveValue<bool>(); }
                catch { return cvar.GetPrimitiveValue<int>() != 0; }
            }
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
            "red" or "red2" => Color.FromArgb(255, 255, 55, 55),
            "green" => Color.FromArgb(255, 40, 255, 60),
            "lightgreen" => Color.FromArgb(255, 144, 238, 144),
            "olive" => Color.FromArgb(255, 165, 215, 55),
            "blue" => Color.FromArgb(255, 65, 145, 255),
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
