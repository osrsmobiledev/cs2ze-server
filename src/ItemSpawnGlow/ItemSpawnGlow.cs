#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;

namespace ItemSpawnGlow;

public class ItemSpawnGlowPlugin : BasePlugin
{
    public override string ModuleName => "ItemSpawnGlow";
    public override string ModuleVersion => "2.3.0";

    private static readonly HashSet<string> ItemPistolClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "weapon_elite", "weapon_deagle", "weapon_p250", "weapon_fiveseven",
        "weapon_tec9", "weapon_glock", "weapon_usp_silencer", "weapon_hkp2000",
        "weapon_cz75a", "weapon_revolver"
    };

    private readonly Dictionary<string, Color> _hammerIdColors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, uint> _weaponToProxy = new();
    private bool _hasEntWatchConfig;

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnMapStart>(mapName =>
        {
            _weaponToProxy.Clear();
            LoadEntWatchMapConfig(mapName);
        });

        RegisterListener<Listeners.OnEntitySpawned>(entity =>
        {
            if (!_hasEntWatchConfig || entity == null || !entity.IsValid)
                return;

            if (!entity.DesignerName.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase))
                return;

            Server.NextFrame(() =>
            {
                if (entity.IsValid)
                    TryApplySpawnGlow(entity);
            });
        });

        RegisterEventHandler<EventRoundStart>((ev, info) =>
        {
            ClearAllProxies();
            if (_hasEntWatchConfig)
                AddTimer(0.75f, ScanUnpickedItems, TimerFlags.STOP_ON_MAPCHANGE);
            return HookResult.Continue;
        });

        RegisterEventHandler<EventItemPickup>((ev, info) =>
        {
            var toRemove = new List<uint>();
            foreach (var kvp in _weaponToProxy)
            {
                var wep = Utilities.GetEntityFromIndex<CBasePlayerWeapon>((int)kvp.Key);
                if (wep == null || !wep.IsValid || wep.OwnerEntity.IsValid)
                {
                    RemoveProxy(kvp.Value);
                    toRemove.Add(kvp.Key);
                }
            }
            foreach (var k in toRemove)
                _weaponToProxy.Remove(k);

            return HookResult.Continue;
        });

        if (hotReload && !string.IsNullOrEmpty(Server.MapName))
        {
            LoadEntWatchMapConfig(Server.MapName);
            ScanUnpickedItems();
        }
    }

    private void LoadEntWatchMapConfig(string mapName)
    {
        _hammerIdColors.Clear();
        _hasEntWatchConfig = false;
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

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("hammerid", out var hidProp))
                    continue;

                string hid = hidProp.ValueKind == JsonValueKind.Number
                    ? hidProp.GetRawText()
                    : (hidProp.GetString() ?? string.Empty).Trim();

                if (string.IsNullOrEmpty(hid))
                    continue;

                string colorName = item.TryGetProperty("color", out var colProp)
                    ? (colProp.GetString() ?? "white")
                    : "white";

                _hammerIdColors[hid] = ParseEntWatchColor(colorName);
            }

            _hasEntWatchConfig = _hammerIdColors.Count > 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ItemSpawnGlow] Failed to parse {cfgPath}: {ex.Message}");
        }
    }

    private void ScanUnpickedItems()
    {
        if (!_hasEntWatchConfig)
            return;

        foreach (var ent in Utilities.FindAllEntitiesByDesignerName<CBasePlayerWeapon>("weapon_"))
        {
            if (ent.IsValid)
                TryApplySpawnGlow(ent);
        }
    }

    private void TryApplySpawnGlow(CEntityInstance instance)
    {
        var weapon = instance as CBasePlayerWeapon;
        if (weapon == null || !weapon.IsValid)
            return;

        if (weapon.OwnerEntity.IsValid)
        {
            if (_weaponToProxy.TryGetValue(weapon.Index, out uint existingProxy))
            {
                RemoveProxy(existingProxy);
                _weaponToProxy.Remove(weapon.Index);
            }
            return;
        }

        if (_weaponToProxy.ContainsKey(weapon.Index))
            return;

        Color glowColor;
        string hid = weapon.UniqueHammerID ?? string.Empty;
        if (!string.IsNullOrEmpty(hid) && _hammerIdColors.TryGetValue(hid, out var matchedColor))
        {
            glowColor = matchedColor;
        }
        else if (!string.IsNullOrWhiteSpace(weapon.Entity?.Name) || ItemPistolClasses.Contains(weapon.DesignerName))
        {
            glowColor = Color.FromArgb(255, 0, 220, 255);
        }
        else
        {
            return;
        }

        string modelName = weapon.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState?.ModelName ?? string.Empty;
        if (string.IsNullOrWhiteSpace(modelName))
            modelName = "models/weapons/w_pist_elite.vmdl";

        var proxy = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic");
        if (proxy == null)
            return;

        proxy.Teleport(weapon.AbsOrigin, weapon.AbsRotation, null);
        proxy.SetModel(modelName);
        proxy.DispatchSpawn();
        proxy.AcceptInput("SetParent", weapon, proxy, "!activator");
        proxy.Glow.GlowType = 3;
        proxy.Glow.GlowRange = 9999;
        proxy.Glow.GlowColorOverride = glowColor;
        proxy.Glow.Glowing = true;
        Utilities.SetStateChanged(proxy, "CBaseModelEntity", "m_Glow");

        _weaponToProxy[weapon.Index] = proxy.Index;
    }

    private void ClearAllProxies()
    {
        foreach (var proxyIdx in _weaponToProxy.Values)
            RemoveProxy(proxyIdx);
        _weaponToProxy.Clear();
    }

    private static void RemoveProxy(uint proxyIdx)
    {
        var proxy = Utilities.GetEntityFromIndex<CDynamicProp>((int)proxyIdx);
        if (proxy != null && proxy.IsValid)
            proxy.Remove();
    }

    private static Color ParseEntWatchColor(string colorName)
    {
        return colorName.Trim().ToLowerInvariant() switch
        {
            "red" => Color.FromArgb(255, 255, 50, 50),
            "lightred" => Color.FromArgb(255, 255, 110, 110),
            "darkred" => Color.FromArgb(255, 180, 0, 0),
            "blue" => Color.FromArgb(255, 60, 140, 255),
            "darkblue" => Color.FromArgb(255, 30, 80, 255),
            "lightblue" or "cyan" => Color.FromArgb(255, 0, 220, 255),
            "green" => Color.FromArgb(255, 40, 230, 80),
            "olive" => Color.FromArgb(255, 160, 200, 40),
            "lightgreen" or "lime" => Color.FromArgb(255, 130, 255, 100),
            "yellow" => Color.FromArgb(255, 255, 235, 50),
            "orange" or "gold" => Color.FromArgb(255, 255, 155, 30),
            "purple" => Color.FromArgb(255, 180, 70, 255),
            "pink" or "magenta" => Color.FromArgb(255, 255, 90, 200),
            "grey" or "gray" => Color.FromArgb(255, 180, 180, 180),
            _ => Color.FromArgb(255, 255, 255, 255)
        };
    }
}
