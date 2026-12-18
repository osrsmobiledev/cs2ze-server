using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;

namespace UserPrefsLocal;

[MinimumApiVersion(381)]
public sealed class UserPrefsLocalPlugin : BasePlugin
{
    public override string ModuleName => "CS2Fixes Local User Preferences API";
    public override string ModuleVersion => "1.0.4";
    public override string ModuleAuthor => "osrsmobiledev";
    public override string ModuleDescription => "Loopback-only JSON persistence and new-player default seeding for cs2f_user_prefs_api (strict string-only JSON responses for CS2Fixes v2.2.1+).";

    private const int ListenPort = 8787;
    private const int RequestTimeoutMs = 3000;
    private const int MaxRequestBytes = 65536;

    private static readonly Regex SteamId64Regex = new(@"(7656119\d{10})", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions JsonOutOptions = new()
    {
        WriteIndented = true
    };

    private readonly object _storeLock = new();
    private readonly Dictionary<string, Dictionary<string, string>> _store = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _defaults = new(StringComparer.Ordinal);

    private string _storeFilePath = string.Empty;
    private string _defaultsFilePath = string.Empty;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private bool _debugLogging;

    public override void Load(bool hotReload)
    {
        string gameDir = Server.GameDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string csgoRoot = gameDir.EndsWith("csgo", StringComparison.OrdinalIgnoreCase)
            ? gameDir
            : Path.Combine(gameDir, "csgo");
        string dataDir = Path.Combine(csgoRoot, "addons", "cs2fixes", "data");
        Directory.CreateDirectory(dataDir);

        _storeFilePath = Path.Combine(dataDir, "user_prefs_local.json");
        _defaultsFilePath = Path.Combine(dataDir, "user_prefs_defaults.json");

        LoadFromDisk();
        StartHttpLoopbackServer();
    }

    public override void Unload(bool hotReload)
    {
        StopHttpLoopbackServer();
    }

    [ConsoleCommand("css_userprefs_debug", "Toggle HTTP debug logging for cs2f_user_prefs_api inspection")]
    [RequiresPermissions("@css/root")]
    public void OnDebugCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player != null && (!player.IsValid || !AdminManager.PlayerHasPermissions(player, "@css/root")))
        {
            command.ReplyToCommand("[UserPrefsLocal] @css/root permission required.");
            return;
        }

        _debugLogging = !_debugLogging;
        lock (_storeLock)
        {
            command.ReplyToCommand($"[UserPrefsLocal] Debug={_debugLogging} | Port=127.0.0.1:{ListenPort} | StoredPlayers={_store.Count} | DefaultKeys={_defaults.Count}");
        }
    }

    [ConsoleCommand("css_userprefs_promote_defaults", "Copy a SteamID64's current saved CS2Fixes prefs into user_prefs_defaults.json for all new players")]
    [RequiresPermissions("@css/root")]
    public void OnPromoteDefaultsCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player != null && (!player.IsValid || !AdminManager.PlayerHasPermissions(player, "@css/root")))
        {
            command.ReplyToCommand("[UserPrefsLocal] @css/root permission required.");
            return;
        }

        string? targetSteamId = command.ArgCount >= 2 ? command.GetArg(1).Trim() : player?.SteamID.ToString();
        if (string.IsNullOrWhiteSpace(targetSteamId))
        {
            command.ReplyToCommand("[UserPrefsLocal] Usage: css_userprefs_promote_defaults <steamid64>");
            return;
        }

        lock (_storeLock)
        {
            if (!_store.TryGetValue(targetSteamId, out var prefs) || prefs.Count == 0)
            {
                command.ReplyToCommand($"[UserPrefsLocal] No stored preferences found yet for {targetSteamId}. Adjust !hud / !hudpos first.");
                return;
            }

            _defaults.Clear();
            foreach (var kv in prefs)
                _defaults[kv.Key] = kv.Value ?? string.Empty;

            SaveDefaultsLocked();
            command.ReplyToCommand($"[UserPrefsLocal] Promoted {_defaults.Count} preference keys from {targetSteamId} to user_prefs_defaults.json for all future joining players.");
        }
    }

    [ConsoleCommand("css_userprefs_reload", "Reload user_prefs_defaults.json and user_prefs_local.json from disk")]
    [RequiresPermissions("@css/root")]
    public void OnReloadCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player != null && (!player.IsValid || !AdminManager.PlayerHasPermissions(player, "@css/root")))
        {
            command.ReplyToCommand("[UserPrefsLocal] @css/root permission required.");
            return;
        }

        LoadFromDisk();
        lock (_storeLock)
        {
            command.ReplyToCommand($"[UserPrefsLocal] Reloaded from disk. StoredPlayers={_store.Count} | DefaultKeys={_defaults.Count}");
        }
    }

    private void StartHttpLoopbackServer()
    {
        StopHttpLoopbackServer();
        _cts = new CancellationTokenSource();

        try
        {
            _listener = new TcpListener(IPAddress.Loopback, ListenPort);
            _listener.Start();
            Console.WriteLine($"[UserPrefsLocal] Listening on http://127.0.0.1:{ListenPort}/prefs/ (loopback only).");
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserPrefsLocal] Failed to bind 127.0.0.1:{ListenPort}: {ex.Message}");
        }
    }

    private void StopHttpLoopbackServer()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            TcpClient? client = null;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                client?.Dispose();
                if (_debugLogging)
                    Console.WriteLine($"[UserPrefsLocal] Accept error: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeoutMs);
            CancellationToken reqToken = reqCts.Token;

            try
            {
                using NetworkStream stream = client.GetStream();
                var (method, target, body, tooLarge) = await ReadHttpRequestAsync(stream, reqToken);
                if (tooLarge)
                {
                    await WriteHttpJsonAsync(stream, 413, "{}", reqToken);
                    return;
                }

                if (string.IsNullOrEmpty(method))
                    return;

                string steamId = ExtractSteamId(target, body);
                if (_debugLogging)
                    Console.WriteLine($"[UserPrefsLocal] {method} {target} | steamId={steamId} | body={body}");

                if (string.IsNullOrEmpty(steamId))
                {
                    await WriteHttpJsonAsync(stream, 200, "{}", reqToken);
                    return;
                }

                if (method.Equals("GET", StringComparison.OrdinalIgnoreCase))
                {
                    string responseJson = GetMergedPreferencesJson(steamId);
                    await WriteHttpJsonAsync(stream, 200, responseJson, reqToken);
                    return;
                }

                if (method.Equals("PUT", StringComparison.OrdinalIgnoreCase) ||
                    method.Equals("POST", StringComparison.OrdinalIgnoreCase) ||
                    method.Equals("PATCH", StringComparison.OrdinalIgnoreCase))
                {
                    // CS2Fixes CUserPreferencesREST::StorePreferences parses the POST response via
                    // JsonToPreferencesMap (requiring every JSON value to be a string, never bool/int/null).
                    string responseJson = ApplyIncomingPreferences(steamId, body);
                    await WriteHttpJsonAsync(stream, 200, responseJson, reqToken);
                    return;
                }

                await WriteHttpJsonAsync(stream, 200, "{}", reqToken);
            }
            catch (OperationCanceledException)
            {
                // Request timed out or plugin shutting down
            }
            catch (IOException)
            {
                // Client disconnected mid-request
            }
            catch (SocketException)
            {
                // Loopback socket reset
            }
            catch (Exception ex)
            {
                if (_debugLogging)
                    Console.WriteLine($"[UserPrefsLocal] Client handler error: {ex.Message}");
            }
        }
    }

    private string GetMergedPreferencesJson(string steamId)
    {
        lock (_storeLock)
        {
            return SerializeMergedLocked(steamId);
        }
    }

    private string SerializeMergedLocked(string steamId)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in _defaults)
        {
            if (!string.IsNullOrEmpty(kv.Key))
                merged[kv.Key] = kv.Value ?? string.Empty;
        }

        if (_store.TryGetValue(steamId, out var saved))
        {
            foreach (var kv in saved)
            {
                if (!string.IsNullOrEmpty(kv.Key))
                    merged[kv.Key] = kv.Value ?? string.Empty;
            }
        }

        return JsonSerializer.Serialize(merged);
    }

    private string ApplyIncomingPreferences(string steamId, string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return GetMergedPreferencesJson(steamId);

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return GetMergedPreferencesJson(steamId);

            lock (_storeLock)
            {
                if (!_store.TryGetValue(steamId, out var playerPrefs))
                {
                    playerPrefs = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var kv in _defaults)
                        playerPrefs[kv.Key] = kv.Value ?? string.Empty;
                    _store[steamId] = playerPrefs;
                }

                if (doc.RootElement.TryGetProperty("key", out var kEl) &&
                    doc.RootElement.TryGetProperty("value", out var vEl) &&
                    kEl.ValueKind == JsonValueKind.String)
                {
                    string key = kEl.GetString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(key))
                        playerPrefs[key] = JsonElementToString(vEl);
                }
                else
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Name.Equals("steamid", StringComparison.OrdinalIgnoreCase) ||
                            prop.Name.Equals("steamid64", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (prop.Value.ValueKind == JsonValueKind.Object &&
                            prop.Name.Equals("preferences", StringComparison.OrdinalIgnoreCase))
                        {
                            foreach (var nested in prop.Value.EnumerateObject())
                                playerPrefs[nested.Name] = JsonElementToString(nested.Value);
                        }
                        else
                        {
                            playerPrefs[prop.Name] = JsonElementToString(prop.Value);
                        }
                    }
                }

                SaveStoreLocked();
                return SerializeMergedLocked(steamId);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserPrefsLocal] JSON parse error for {steamId}: {ex.Message}");
            return GetMergedPreferencesJson(steamId);
        }
    }

    private static string ExtractSteamId(string target, string body)
    {
        var match = SteamId64Regex.Match(target);
        if (match.Success)
            return match.Groups[1].Value;

        if (!string.IsNullOrEmpty(body))
        {
            match = SteamId64Regex.Match(body);
            if (match.Success)
                return match.Groups[1].Value;
        }

        return string.Empty;
    }

    private static string JsonElementToString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? string.Empty,
        JsonValueKind.True => "1",
        JsonValueKind.False => "0",
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => el.GetRawText()
    };

    private static async Task<(string method, string target, string body, bool tooLarge)> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        int headerEnd = -1;
        int contentLength = 0;

        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            if (read <= 0)
                break;

            if (ms.Length + read > MaxRequestBytes)
                return (string.Empty, string.Empty, string.Empty, true);

            ms.Write(buffer, 0, read);
            byte[] data = ms.GetBuffer();
            int totalLen = (int)ms.Length;

            if (headerEnd < 0)
            {
                headerEnd = FindHeaderEnd(data, totalLen);
                if (headerEnd >= 0)
                {
                    string headerText = Encoding.ASCII.GetString(data, 0, headerEnd);
                    foreach (string line in headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                            int.TryParse(line["Content-Length:".Length..].Trim(), out int len))
                        {
                            if (len < 0 || len > MaxRequestBytes)
                                return (string.Empty, string.Empty, string.Empty, true);
                            contentLength = len;
                        }
                    }
                }
            }

            if (headerEnd >= 0 && totalLen >= headerEnd + 4 + contentLength)
                break;
        }

        if (headerEnd <= 0)
            return (string.Empty, string.Empty, string.Empty, false);

        byte[] all = ms.GetBuffer();
        int allLen = (int)ms.Length;
        string headers = Encoding.ASCII.GetString(all, 0, headerEnd);
        string[] lines = headers.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
            return (string.Empty, string.Empty, string.Empty, false);

        string[] parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return (string.Empty, string.Empty, string.Empty, false);

        int bodyStart = headerEnd + 4;
        int bodyLen = Math.Min(contentLength, Math.Max(0, allLen - bodyStart));
        string body = bodyLen > 0 ? Encoding.UTF8.GetString(all, bodyStart, bodyLen) : string.Empty;

        return (parts[0], parts[1], body, false);
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (int i = 0; i <= length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static async Task WriteHttpJsonAsync(NetworkStream stream, int statusCode, string jsonBody, CancellationToken ct)
    {
        string reason = statusCode switch
        {
            200 => "OK",
            413 => "Payload Too Large",
            _ => "OK"
        };
        byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
        string header = $"HTTP/1.1 {statusCode} {reason}\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);

        await stream.WriteAsync(headerBytes, ct);
        await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    private void LoadFromDisk()
    {
        lock (_storeLock)
        {
            _store.Clear();
            _defaults.Clear();

            if (File.Exists(_storeFilePath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(_storeFilePath));
                    if (loaded != null)
                    {
                        foreach (var kv in loaded)
                        {
                            if (kv.Value == null)
                                continue;
                            var clean = new Dictionary<string, string>(StringComparer.Ordinal);
                            foreach (var p in kv.Value)
                                clean[p.Key] = p.Value ?? string.Empty;
                            _store[kv.Key] = clean;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[UserPrefsLocal] Error loading {_storeFilePath}: {ex.Message}");
                }
            }

            if (File.Exists(_defaultsFilePath))
            {
                try
                {
                    var loadedDefs = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_defaultsFilePath));
                    if (loadedDefs != null)
                    {
                        foreach (var kv in loadedDefs)
                            _defaults[kv.Key] = kv.Value ?? string.Empty;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[UserPrefsLocal] Error loading {_defaultsFilePath}: {ex.Message}");
                }
            }
            else
            {
                SaveDefaultsLocked();
            }
        }
    }

    private void SaveStoreLocked()
    {
        try
        {
            string tmp = _storeFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_store, JsonOutOptions));
            File.Move(tmp, _storeFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserPrefsLocal] Error saving {_storeFilePath}: {ex.Message}");
        }
    }

    private void SaveDefaultsLocked()
    {
        try
        {
            string tmp = _defaultsFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_defaults, JsonOutOptions));
            File.Move(tmp, _defaultsFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[UserPrefsLocal] Error saving {_defaultsFilePath}: {ex.Message}");
        }
    }
}
