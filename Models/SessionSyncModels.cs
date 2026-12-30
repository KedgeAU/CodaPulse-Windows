using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodaPulse.Models;

/// <summary>
/// Inbound session state returned by GET /api/coda/session.
/// Matches Terminal Hub's live schema (active_device_id, active_device_name,
/// queue_ids, position_ms, duration_ms, ISO-8601 updated_at) with fallbacks.
/// </summary>
public sealed class HubSessionState
{
    [JsonPropertyName("active")]
    public bool? Active { get; set; }

    [JsonPropertyName("active_device_id")]
    public string? ActiveDeviceId { get; set; }

    [JsonPropertyName("device_id")]
    public string? DeviceId { get; set; }

    [JsonPropertyName("active_device_name")]
    public string? ActiveDeviceName { get; set; }

    [JsonPropertyName("device_name")]
    public string? DeviceName { get; set; }

    [JsonPropertyName("is_playing")]
    public bool IsPlaying { get; set; }

    [JsonPropertyName("track_id")]
    public string TrackId { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("artist")]
    public string Artist { get; set; } = string.Empty;

    [JsonPropertyName("album")]
    public string Album { get; set; } = string.Empty;

    [JsonPropertyName("artist_id")]
    public string ArtistId { get; set; } = string.Empty;

    [JsonPropertyName("album_id")]
    public string AlbumId { get; set; } = string.Empty;

    [JsonPropertyName("cover_art")]
    public string CoverArt { get; set; } = string.Empty;

    [JsonPropertyName("position_ms")]
    public double? PositionMs { get; set; }

    [JsonPropertyName("position")]
    public double? PositionSecondsFallback { get; set; }

    [JsonPropertyName("duration_ms")]
    public double? DurationMs { get; set; }

    [JsonPropertyName("duration")]
    public double? DurationSecondsFallback { get; set; }

    [JsonPropertyName("volume")]
    public double Volume { get; set; } = 0.85;

    [JsonPropertyName("queue_ids")]
    public List<string>? QueueIds { get; set; }

    [JsonPropertyName("queue")]
    public List<string>? QueueFallback { get; set; }

    [JsonPropertyName("queue_index")]
    public int? QueueIndex { get; set; }

    [JsonPropertyName("updated_at")]
    public JsonElement? UpdatedAtRaw { get; set; }

    [JsonIgnore]
    public bool IsActive => Active ?? true;

    [JsonIgnore]
    public string EffectiveDeviceId =>
        !string.IsNullOrWhiteSpace(ActiveDeviceId) ? ActiveDeviceId! : (DeviceId ?? string.Empty);

    [JsonIgnore]
    public string EffectiveDeviceName =>
        !string.IsNullOrWhiteSpace(ActiveDeviceName)
            ? ActiveDeviceName!
            : (!string.IsNullOrWhiteSpace(DeviceName) ? DeviceName! : EffectiveDeviceId);

    [JsonIgnore]
    public double PositionSeconds =>
        PositionMs.HasValue ? PositionMs.Value / 1000.0 : (PositionSecondsFallback ?? 0.0);

    [JsonIgnore]
    public double DurationSeconds =>
        DurationMs.HasValue ? DurationMs.Value / 1000.0 : (DurationSecondsFallback ?? 0.0);

    [JsonIgnore]
    public List<string> EffectiveQueueIds =>
        QueueIds is { Count: > 0 } ? QueueIds : (QueueFallback ?? new List<string>());

    [JsonIgnore]
    public int EffectiveQueueIndex
    {
        get
        {
            var ids = EffectiveQueueIds;
            if (!string.IsNullOrWhiteSpace(TrackId) && ids.Count > 0)
            {
                var idx = ids.IndexOf(TrackId);
                if (idx >= 0) return idx;
            }
            return Math.Max(0, QueueIndex ?? 0);
        }
    }

    [JsonIgnore]
    public DateTimeOffset? UpdatedAtUtc
    {
        get
        {
            if (UpdatedAtRaw is not { } el) return null;
            if (el.ValueKind == JsonValueKind.String)
            {
                var s = el.GetString();
                if (!string.IsNullOrWhiteSpace(s) && DateTimeOffset.TryParse(s, out var dto))
                {
                    return dto.ToUniversalTime();
                }
            }
            else if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var num))
            {
                return num > 10_000_000_000L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(num)
                    : DateTimeOffset.FromUnixTimeSeconds(num);
            }
            return null;
        }
    }
}

/// <summary>
/// Outbound payload for POST /api/coda/session.
/// Uses Terminal Hub's millisecond and queue_ids schema.
/// </summary>
public sealed class HubSessionPushPayload
{
    [JsonPropertyName("device_id")]
    public string DeviceId { get; set; } = string.Empty;

    [JsonPropertyName("device_name")]
    public string DeviceName { get; set; } = string.Empty;

    [JsonPropertyName("active_device_id")]
    public string ActiveDeviceId { get; set; } = string.Empty;

    [JsonPropertyName("active_device_name")]
    public string ActiveDeviceName { get; set; } = string.Empty;

    [JsonPropertyName("track_id")]
    public string TrackId { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("artist")]
    public string Artist { get; set; } = string.Empty;

    [JsonPropertyName("album")]
    public string Album { get; set; } = string.Empty;

    [JsonPropertyName("artist_id")]
    public string ArtistId { get; set; } = string.Empty;

    [JsonPropertyName("album_id")]
    public string AlbumId { get; set; } = string.Empty;

    [JsonPropertyName("queue_ids")]
    public List<string> QueueIds { get; set; } = new();

    [JsonPropertyName("position_ms")]
    public long PositionMs { get; set; }

    [JsonPropertyName("duration_ms")]
    public long DurationMs { get; set; }

    [JsonPropertyName("is_playing")]
    public bool IsPlaying { get; set; }

    [JsonPropertyName("volume")]
    public double Volume { get; set; } = 0.85;

    [JsonPropertyName("claim")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Claim { get; set; }
}

/// <summary>
/// Inbound/outbound command envelope for POST /api/coda/command and GET /api/coda/commands.
/// </summary>
public sealed class HubCommandPayload
{
    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? IdRaw { get; set; }

    [JsonPropertyName("target_device_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetDeviceId { get; set; }

    [JsonPropertyName("from_device_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FromDeviceId { get; set; }

    [JsonPropertyName("source_device_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceDeviceId { get; set; }

    [JsonPropertyName("command")]
    public string Command { get; set; } = string.Empty;

    [JsonPropertyName("position_ms")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? PositionMs { get; set; }

    [JsonPropertyName("position")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Position { get; set; }

    [JsonPropertyName("volume")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Volume { get; set; }

    [JsonPropertyName("track_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrackId { get; set; }

    [JsonPropertyName("queue_ids")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? QueueIds { get; set; }

    [JsonPropertyName("queue")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? QueueFallback { get; set; }

    [JsonPropertyName("queue_index")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? QueueIndex { get; set; }

    [JsonPropertyName("payload")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Payload { get; set; }

    [JsonIgnore]
    public string EffectiveId => IdRaw is { } el ? el.ToString() : string.Empty;
}
