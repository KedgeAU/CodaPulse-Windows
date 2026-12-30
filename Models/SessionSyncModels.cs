using System.Text.Json.Serialization;

namespace CodaPulse.Models;

public sealed class HubSessionState
{
    [JsonPropertyName("device_id")]
    public string DeviceId { get; set; } = string.Empty;

    [JsonPropertyName("device_name")]
    public string DeviceName { get; set; } = string.Empty;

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

    [JsonPropertyName("cover_art")]
    public string CoverArt { get; set; } = string.Empty;

    [JsonPropertyName("position")]
    public double Position { get; set; }

    [JsonPropertyName("duration")]
    public double Duration { get; set; }

    [JsonPropertyName("volume")]
    public double Volume { get; set; } = 0.85;

    [JsonPropertyName("queue")]
    public List<string> Queue { get; set; } = new();

    [JsonPropertyName("queue_index")]
    public int QueueIndex { get; set; }

    [JsonPropertyName("claim")]
    public bool? Claim { get; set; }

    [JsonPropertyName("updated_at")]
    public long UpdatedAt { get; set; }
}

public sealed class HubCommandPayload
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("target_device_id")]
    public string? TargetDeviceId { get; set; }

    [JsonPropertyName("source_device_id")]
    public string? SourceDeviceId { get; set; }

    [JsonPropertyName("command")]
    public string Command { get; set; } = string.Empty;

    [JsonPropertyName("position")]
    public double? Position { get; set; }

    [JsonPropertyName("volume")]
    public double? Volume { get; set; }

    [JsonPropertyName("track_id")]
    public string? TrackId { get; set; }

    [JsonPropertyName("queue")]
    public List<string>? Queue { get; set; }

    [JsonPropertyName("queue_index")]
    public int? QueueIndex { get; set; }
}
