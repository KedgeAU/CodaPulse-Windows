using System.Text;
using System.Text.Json;
using CodaPulse.Models;
using Microsoft.UI.Dispatching;

namespace CodaPulse.Services;

public sealed class TerminalHubSyncService : IDisposable
{
    private readonly AppSettingsService _settings;
    private readonly SubsonicClient _subsonic;
    private readonly PlaybackService _playback;
    private readonly DispatcherQueue _dispatcher;
    private readonly HttpClient _http;
    private readonly DispatcherQueueTimer _commandPollTimer;
    private readonly DispatcherQueueTimer _statePushTimer;

    private bool _isWindowActive = true;
    private bool _isPollingCommands;
    private bool _isPushingState;
    private bool _isDisposed;
    private DateTimeOffset _lastLocalClaimUtc = DateTimeOffset.MinValue;
    private readonly HashSet<string> _processedCommandIds = new();

    public HubSessionState? RemoteSession { get; private set; }
    public bool IsConnectedToHub { get; private set; }

    public event Action<HubSessionState?>? RemoteSessionChanged;
    public event Action<bool>? HubStatusChanged;

    public TerminalHubSyncService(
        AppSettingsService settings,
        SubsonicClient subsonic,
        PlaybackService playback,
        DispatcherQueue dispatcher)
    {
        _settings = settings;
        _subsonic = subsonic;
        _playback = playback;
        _dispatcher = dispatcher;

        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(6)
        };

        // ~2s command + session poll while playing or active
        _commandPollTimer = _dispatcher.CreateTimer();
        _commandPollTimer.Interval = TimeSpan.FromSeconds(2);
        _commandPollTimer.Tick += async (_, _) => await PollTickAsync();

        // ~5s state push while playing
        _statePushTimer = _dispatcher.CreateTimer();
        _statePushTimer.Interval = TimeSpan.FromSeconds(5);
        _statePushTimer.Tick += async (_, _) =>
        {
            if (_playback.IsPlaying)
            {
                await PushSessionStateAsync(claim: false);
            }
        };

        _playback.TrackChanged += _track =>
        {
            if (_playback.IsPlaying) _ = PushSessionStateAsync(claim: false);
        };
        _playback.StateChanged += () =>
        {
            UpdateTimerLifecycle();
            if (_playback.CurrentTrack is not null)
            {
                _ = PushSessionStateAsync(claim: false);
            }
        };

        UpdateTimerLifecycle();
        if (_settings.HasHubConfigured)
        {
            _ = PollTickAsync();
        }
    }

    public void SetWindowActive(bool isActive)
    {
        _isWindowActive = isActive;
        UpdateTimerLifecycle();
        if (isActive && _settings.HasHubConfigured)
        {
            _ = PollTickAsync();
        }
    }

    public void RefreshConfiguration()
    {
        if (!_settings.HasHubConfigured)
        {
            RemoteSession = null;
            IsConnectedToHub = false;
            RemoteSessionChanged?.Invoke(null);
            HubStatusChanged?.Invoke(false);
        }
        UpdateTimerLifecycle();
        if (_settings.HasHubConfigured)
        {
            _ = PollTickAsync();
        }
    }

    private void UpdateTimerLifecycle()
    {
        if (_isDisposed) return;

        var enabled = _settings.HasHubConfigured;
        var shouldPoll = enabled && (_isWindowActive || _playback.IsPlaying);
        var shouldPush = enabled && _playback.IsPlaying;

        if (shouldPoll && !_commandPollTimer.IsRunning) _commandPollTimer.Start();
        else if (!shouldPoll && _commandPollTimer.IsRunning) _commandPollTimer.Stop();

        if (shouldPush && !_statePushTimer.IsRunning) _statePushTimer.Start();
        else if (!shouldPush && _statePushTimer.IsRunning) _statePushTimer.Stop();
    }

    private string? GetBaseUrl()
    {
        var url = _settings.HubUrl.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }
        return url;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, object? body = null)
    {
        var baseUrl = GetBaseUrl() ?? throw new InvalidOperationException("Hub URL not configured.");
        var req = new HttpRequestMessage(method, $"{baseUrl}{relativePath}");

        var token = _settings.GetHubPushToken();
        if (!string.IsNullOrWhiteSpace(token))
        {
            req.Headers.TryAddWithoutValidation("X-Push-Token", token);
        }

        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return req;
    }

    private async Task PollTickAsync()
    {
        if (!_settings.HasHubConfigured || _isPollingCommands) return;
        _isPollingCommands = true;
        try
        {
            await PollCommandsAsync();
            await PollSessionAsync();
            SetHubConnected(true);
        }
        catch
        {
            SetHubConnected(false);
        }
        finally
        {
            _isPollingCommands = false;
        }
    }

    private async Task PollSessionAsync()
    {
        using var req = CreateRequest(HttpMethod.Get, "/api/coda/session");
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return;

        var json = await resp.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(json) || json == "null" || json == "{}")
        {
            UpdateRemoteSession(null);
            return;
        }

        HubSessionState? session = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("session", out var inner) && inner.ValueKind == JsonValueKind.Object)
            {
                session = JsonSerializer.Deserialize<HubSessionState>(inner.GetRawText());
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                session = JsonSerializer.Deserialize<HubSessionState>(json);
            }
        }
        catch
        {
            return;
        }

        if (session is null || !session.IsActive || string.IsNullOrWhiteSpace(session.EffectiveDeviceId))
        {
            UpdateRemoteSession(null);
            return;
        }

        // Another device owns the active session
        if (!string.Equals(session.EffectiveDeviceId, _settings.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            var remoteUpdated = session.UpdatedAtUtc ?? DateTimeOffset.MinValue;
            if (_playback.IsPlaying && session.IsPlaying && remoteUpdated > _lastLocalClaimUtc)
            {
                _dispatcher.TryEnqueue(() => _playback.Pause());
            }

            UpdateRemoteSession(string.IsNullOrWhiteSpace(session.TrackId) ? null : session);
        }
        else
        {
            UpdateRemoteSession(null);
        }
    }

    private async Task PollCommandsAsync()
    {
        var deviceId = Uri.EscapeDataString(_settings.DeviceId);
        using var req = CreateRequest(HttpMethod.Get, $"/api/coda/commands?device_id={deviceId}");
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return;

        var json = await resp.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(json)) return;

        List<HubCommandPayload>? commands = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                commands = JsonSerializer.Deserialize<List<HubCommandPayload>>(json);
            }
            else if (root.TryGetProperty("commands", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                commands = JsonSerializer.Deserialize<List<HubCommandPayload>>(arr.GetRawText());
            }
        }
        catch
        {
            return;
        }

        if (commands is null || commands.Count == 0) return;

        foreach (var cmd in commands)
        {
            var cmdId = cmd.EffectiveId;
            if (!string.IsNullOrWhiteSpace(cmdId) && !_processedCommandIds.Add(cmdId))
            {
                continue;
            }

            await ExecuteIncomingCommandAsync(cmd);
        }

        if (_processedCommandIds.Count > 256)
        {
            _processedCommandIds.Clear();
        }
    }

    private async Task ExecuteIncomingCommandAsync(HubCommandPayload cmd)
    {
        var action = (cmd.Command ?? string.Empty).Trim().ToLowerInvariant();
        switch (action)
        {
            case "play":
                _dispatcher.TryEnqueue(() => _playback.Play());
                break;
            case "pause":
                _dispatcher.TryEnqueue(() => _playback.Pause());
                break;
            case "toggle":
                _dispatcher.TryEnqueue(() => _playback.TogglePlayPause());
                break;
            case "next":
                _dispatcher.TryEnqueue(() => _playback.Next());
                break;
            case "prev":
            case "previous":
                _dispatcher.TryEnqueue(() => _playback.Previous());
                break;
            case "seek":
                var seekSec = ExtractPositionSeconds(cmd);
                if (seekSec.HasValue)
                {
                    var target = TimeSpan.FromSeconds(seekSec.Value);
                    _dispatcher.TryEnqueue(() => _playback.Seek(target));
                }
                break;
            case "volume":
                var vol = ExtractVolume(cmd);
                if (vol.HasValue)
                {
                    var v = vol.Value;
                    _dispatcher.TryEnqueue(() => _playback.Volume = v);
                }
                break;
            case "load_queue":
                var qIds = ExtractQueueIds(cmd);
                var trackId = ExtractString(cmd, "track_id") ?? cmd.TrackId;
                var qIdx = ExtractInt(cmd, "queue_index") ?? cmd.QueueIndex ?? 0;
                if (!string.IsNullOrWhiteSpace(trackId) && qIds.Count > 0)
                {
                    var found = qIds.IndexOf(trackId);
                    if (found >= 0) qIdx = found;
                }
                var startSec = ExtractPositionSeconds(cmd) ?? 0.0;
                await LoadRemoteQueueAsync(qIds, trackId, qIdx, startSec);
                break;
        }
    }

    private static double? ExtractPositionSeconds(HubCommandPayload cmd)
    {
        if (cmd.PositionMs.HasValue) return cmd.PositionMs.Value / 1000.0;
        if (cmd.Position.HasValue) return cmd.Position.Value;

        if (cmd.Payload is { ValueKind: JsonValueKind.Object } p)
        {
            if (p.TryGetProperty("position_ms", out var ms) && ms.TryGetDouble(out var msVal)) return msVal / 1000.0;
            if (p.TryGetProperty("position", out var sec) && sec.TryGetDouble(out var secVal)) return secVal;
        }
        return null;
    }

    private static double? ExtractVolume(HubCommandPayload cmd)
    {
        if (cmd.Volume.HasValue) return cmd.Volume.Value;
        if (cmd.Payload is { ValueKind: JsonValueKind.Object } p &&
            p.TryGetProperty("volume", out var v) && v.TryGetDouble(out var volVal))
        {
            return volVal;
        }
        return null;
    }

    private static List<string> ExtractQueueIds(HubCommandPayload cmd)
    {
        if (cmd.QueueIds is { Count: > 0 }) return cmd.QueueIds;
        if (cmd.QueueFallback is { Count: > 0 }) return cmd.QueueFallback;

        if (cmd.Payload is { ValueKind: JsonValueKind.Object } p)
        {
            if (p.TryGetProperty("queue_ids", out var q1) && q1.ValueKind == JsonValueKind.Array)
            {
                return q1.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => s.Length > 0).ToList();
            }
            if (p.TryGetProperty("queue", out var q2) && q2.ValueKind == JsonValueKind.Array)
            {
                return q2.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => s.Length > 0).ToList();
            }
        }
        return new List<string>();
    }

    private static string? ExtractString(HubCommandPayload cmd, string key)
    {
        if (cmd.Payload is { ValueKind: JsonValueKind.Object } p &&
            p.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String)
        {
            return el.GetString();
        }
        return null;
    }

    private static int? ExtractInt(HubCommandPayload cmd, string key)
    {
        if (cmd.Payload is { ValueKind: JsonValueKind.Object } p &&
            p.TryGetProperty(key, out var el) && el.TryGetInt32(out var val))
        {
            return val;
        }
        return null;
    }

    private async Task LoadRemoteQueueAsync(List<string>? queueIds, string? fallbackTrackId, int queueIndex, double positionSeconds)
    {
        var ids = (queueIds is { Count: > 0 })
            ? queueIds
            : (!string.IsNullOrWhiteSpace(fallbackTrackId) ? new List<string> { fallbackTrackId } : new List<string>());

        if (ids.Count == 0 || !_subsonic.IsConfigured) return;

        var resolved = new List<Track>(ids.Count);
        foreach (var id in ids.Take(100))
        {
            var song = await _subsonic.GetSongAsync(id);
            if (song is not null)
            {
                resolved.Add(song);
            }
        }

        if (resolved.Count == 0) return;

        var clampedIndex = Math.Clamp(queueIndex, 0, resolved.Count - 1);
        _dispatcher.TryEnqueue(() =>
        {
            _playback.LoadQueueAndPlay(resolved, clampedIndex, positionSeconds, autoPlay: true);
        });
    }

    public async Task PushSessionStateAsync(bool claim)
    {
        if (!_settings.HasHubConfigured || _isPushingState) return;
        var track = _playback.CurrentTrack;
        if (track is null && !claim) return;

        _isPushingState = true;
        try
        {
            if (claim) _lastLocalClaimUtc = DateTimeOffset.UtcNow;

            var payload = new HubSessionPushPayload
            {
                DeviceId = _settings.DeviceId,
                DeviceName = _settings.DeviceName,
                ActiveDeviceId = _settings.DeviceId,
                ActiveDeviceName = _settings.DeviceName,
                TrackId = track?.Id ?? string.Empty,
                Title = track?.Title ?? string.Empty,
                Artist = track?.Artist ?? string.Empty,
                Album = track?.Album ?? string.Empty,
                ArtistId = track?.ArtistId ?? string.Empty,
                AlbumId = track?.AlbumId ?? string.Empty,
                QueueIds = _playback.Queue.Select(t => t.Id).Take(100).ToList(),
                PositionMs = Math.Max(0, (long)Math.Round(_playback.Position.TotalMilliseconds)),
                DurationMs = Math.Max(0, (long)Math.Round(_playback.Duration.TotalMilliseconds)),
                IsPlaying = _playback.IsPlaying,
                Volume = Math.Round(_playback.Volume, 3),
                Claim = claim ? true : null
            };

            using var req = CreateRequest(HttpMethod.Post, "/api/coda/session", payload);
            using var resp = await _http.SendAsync(req);
            SetHubConnected(resp.IsSuccessStatusCode);
        }
        catch
        {
            SetHubConnected(false);
        }
        finally
        {
            _isPushingState = false;
        }
    }

    public async Task SendRemoteCommandAsync(string command, double? positionSeconds = null, double? volume = null)
    {
        if (!_settings.HasHubConfigured || RemoteSession is null) return;

        try
        {
            var payload = new HubCommandPayload
            {
                TargetDeviceId = RemoteSession.EffectiveDeviceId,
                FromDeviceId = _settings.DeviceId,
                SourceDeviceId = _settings.DeviceId,
                Command = command,
                PositionMs = positionSeconds.HasValue ? (long)Math.Round(positionSeconds.Value * 1000.0) : null,
                Volume = volume
            };

            using var req = CreateRequest(HttpMethod.Post, "/api/coda/command", payload);
            using var resp = await _http.SendAsync(req);
            SetHubConnected(resp.IsSuccessStatusCode);
        }
        catch
        {
            SetHubConnected(false);
        }
    }

    public async Task ClaimPlaybackHereAsync()
    {
        var remote = RemoteSession;
        if (remote is null || !_subsonic.IsConfigured) return;

        var startPos = remote.PositionSeconds;
        if (remote.IsPlaying && remote.UpdatedAtUtc is { } updatedUtc)
        {
            var elapsed = (DateTimeOffset.UtcNow - updatedUtc).TotalSeconds;
            if (elapsed is > 0 and < 30)
            {
                startPos += elapsed;
            }
        }

        await LoadRemoteQueueAsync(remote.EffectiveQueueIds, remote.TrackId, remote.EffectiveQueueIndex, startPos);

        // Give local playback a moment to bind the queue, then broadcast claim: true
        await Task.Delay(150);
        await PushSessionStateAsync(claim: true);
        UpdateRemoteSession(null);
    }

    private void UpdateRemoteSession(HubSessionState? next)
    {
        RemoteSession = next;
        _dispatcher.TryEnqueue(() => RemoteSessionChanged?.Invoke(next));
    }

    private void SetHubConnected(bool connected)
    {
        if (IsConnectedToHub == connected) return;
        IsConnectedToHub = connected;
        _dispatcher.TryEnqueue(() => HubStatusChanged?.Invoke(connected));
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _commandPollTimer.Stop();
        _statePushTimer.Stop();
        _http.Dispose();
    }
}
