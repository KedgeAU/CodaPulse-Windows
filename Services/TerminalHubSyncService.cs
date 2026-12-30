using System.Net.Http.Json;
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
    private long _lastLocalClaimTs;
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
    }

    public void SetWindowActive(bool isActive)
    {
        _isWindowActive = isActive;
        UpdateTimerLifecycle();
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

        if (session is null || string.IsNullOrWhiteSpace(session.DeviceId))
        {
            UpdateRemoteSession(null);
            return;
        }

        // Another device owns the session
        if (!string.Equals(session.DeviceId, _settings.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            // If another device claimed playback more recently than our last claim while we are playing, yield cleanly
            if (_playback.IsPlaying && session.IsPlaying && session.UpdatedAt > _lastLocalClaimTs)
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
            if (!string.IsNullOrWhiteSpace(cmd.Id) && !_processedCommandIds.Add(cmd.Id))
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
                if (cmd.Position.HasValue)
                {
                    var target = TimeSpan.FromSeconds(cmd.Position.Value);
                    _dispatcher.TryEnqueue(() => _playback.Seek(target));
                }
                break;
            case "volume":
                if (cmd.Volume.HasValue)
                {
                    var vol = cmd.Volume.Value;
                    _dispatcher.TryEnqueue(() => _playback.Volume = vol);
                }
                break;
            case "load_queue":
                await LoadRemoteQueueAsync(cmd.Queue, cmd.TrackId, cmd.QueueIndex ?? 0, cmd.Position ?? 0);
                break;
        }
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
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (claim) _lastLocalClaimTs = now;

            var payload = new HubSessionState
            {
                DeviceId = _settings.DeviceId,
                DeviceName = _settings.DeviceName,
                IsPlaying = _playback.IsPlaying,
                TrackId = track?.Id ?? string.Empty,
                Title = track?.Title ?? string.Empty,
                Artist = track?.Artist ?? string.Empty,
                Album = track?.Album ?? string.Empty,
                CoverArt = track?.CoverArt ?? string.Empty,
                Position = Math.Round(_playback.Position.TotalSeconds, 2),
                Duration = Math.Round(_playback.Duration.TotalSeconds, 2),
                Volume = Math.Round(_playback.Volume, 3),
                Queue = _playback.Queue.Select(t => t.Id).Take(100).ToList(),
                QueueIndex = Math.Max(0, _playback.CurrentIndex),
                Claim = claim ? true : null,
                UpdatedAt = now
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

    public async Task SendRemoteCommandAsync(string command, double? position = null, double? volume = null)
    {
        if (!_settings.HasHubConfigured || RemoteSession is null) return;

        try
        {
            var payload = new HubCommandPayload
            {
                TargetDeviceId = RemoteSession.DeviceId,
                SourceDeviceId = _settings.DeviceId,
                Command = command,
                Position = position,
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

        var startPos = remote.Position;
        if (remote.IsPlaying && remote.UpdatedAt > 0)
        {
            var elapsed = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - remote.UpdatedAt;
            if (elapsed is > 0 and < 30)
            {
                startPos += elapsed;
            }
        }

        await LoadRemoteQueueAsync(remote.Queue, remote.TrackId, remote.QueueIndex, startPos);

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
