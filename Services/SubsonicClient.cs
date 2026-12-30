using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodaPulse.Models;

namespace CodaPulse.Services;

public sealed class SubsonicClient
{
    private const string ApiVersion = "1.16.1";
    private const string ClientName = "CodaPulse-Windows";

    private readonly HttpClient _http;
    private readonly AppSettingsService _settings;

    public SubsonicClient(AppSettingsService settings)
    {
        _settings = settings;
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"{ClientName}/1.0");
    }

    public bool IsConfigured => _settings.HasSubsonicCredentials;

    private string BuildEndpointUrl(string endpoint, Dictionary<string, string>? query = null)
    {
        var baseUrl = _settings.ServerUrl.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new InvalidOperationException("Subsonic server URL is not configured.");
        }

        if (!baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            baseUrl = "https://" + baseUrl;
        }

        var username = _settings.Username;
        var password = _settings.GetSubsonicPassword();
        var (salt, token) = CreateAuthToken(password);

        var sb = new StringBuilder();
        sb.Append(baseUrl);
        sb.Append("/rest/");
        sb.Append(endpoint);
        sb.Append(".view?u=").Append(Uri.EscapeDataString(username));
        sb.Append("&t=").Append(token);
        sb.Append("&s=").Append(salt);
        sb.Append("&v=").Append(ApiVersion);
        sb.Append("&c=").Append(Uri.EscapeDataString(ClientName));
        sb.Append("&f=json");

        if (query is not null)
        {
            foreach (var kv in query)
            {
                sb.Append('&').Append(Uri.EscapeDataString(kv.Key))
                  .Append('=').Append(Uri.EscapeDataString(kv.Value));
            }
        }

        return sb.ToString();
    }

    private static (string Salt, string Token) CreateAuthToken(string password)
    {
        var saltBytes = RandomNumberGenerator.GetBytes(8);
        var salt = Convert.ToHexString(saltBytes).ToLowerInvariant();
        var inputBytes = Encoding.UTF8.GetBytes((password ?? string.Empty) + salt);
        var hashBytes = MD5.HashData(inputBytes);
        var token = Convert.ToHexString(hashBytes).ToLowerInvariant();
        return (salt, token);
    }

    public Uri BuildStreamUri(string trackId)
    {
        var url = BuildEndpointUrl("stream", new Dictionary<string, string>
        {
            ["id"] = trackId
        });
        return new Uri(url);
    }

    public string BuildCoverArtUrl(string? coverArtId, int size = 360)
    {
        if (string.IsNullOrWhiteSpace(coverArtId) || !IsConfigured)
        {
            return string.Empty;
        }

        return BuildEndpointUrl("getCoverArt", new Dictionary<string, string>
        {
            ["id"] = coverArtId,
            ["size"] = size.ToString()
        });
    }

    private async Task<JsonElement> GetResponseAsync(
        string endpoint,
        Dictionary<string, string>? query = null,
        CancellationToken ct = default)
    {
        var url = BuildEndpointUrl(endpoint, query);
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("subsonic-response", out var root))
        {
            throw new InvalidOperationException("Unexpected response from Subsonic server.");
        }

        var status = root.TryGetProperty("status", out var statusEl) ? statusEl.GetString() : null;
        if (!string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
        {
            var errMsg = "Subsonic API error";
            if (root.TryGetProperty("error", out var errEl) &&
                errEl.TryGetProperty("message", out var msgEl))
            {
                errMsg = msgEl.GetString() ?? errMsg;
            }
            throw new InvalidOperationException(errMsg);
        }

        return root.Clone();
    }

    public async Task<(bool Ok, string Message)> PingAsync(CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return (false, "Not configured");
        }

        try
        {
            var root = await GetResponseAsync("ping", null, ct).ConfigureAwait(false);
            var serverVersion = root.TryGetProperty("serverVersion", out var sv) ? sv.GetString() : null;
            var type = root.TryGetProperty("type", out var tp) ? tp.GetString() : null;
            var detail = !string.IsNullOrWhiteSpace(type) ? $"{type} {serverVersion}".Trim() : "Connected";
            return (true, detail);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<List<Album>> GetAlbumList2Async(
        string type = "newest",
        int size = 60,
        CancellationToken ct = default)
    {
        var root = await GetResponseAsync("getAlbumList2", new Dictionary<string, string>
        {
            ["type"] = type,
            ["size"] = size.ToString()
        }, ct).ConfigureAwait(false);

        var albums = new List<Album>();
        if (root.TryGetProperty("albumList2", out var listEl) &&
            listEl.TryGetProperty("album", out var arrEl) &&
            arrEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arrEl.EnumerateArray())
            {
                albums.Add(ParseAlbum(item));
            }
        }
        return albums;
    }

    public async Task<(Album? Album, List<Track> Tracks)> GetAlbumAsync(string albumId, CancellationToken ct = default)
    {
        var root = await GetResponseAsync("getAlbum", new Dictionary<string, string>
        {
            ["id"] = albumId
        }, ct).ConfigureAwait(false);

        var tracks = new List<Track>();
        Album? album = null;
        if (root.TryGetProperty("album", out var albumEl))
        {
            album = ParseAlbum(albumEl);
            if (albumEl.TryGetProperty("song", out var songsEl) && songsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in songsEl.EnumerateArray())
                {
                    tracks.Add(ParseTrack(s));
                }
            }
        }

        return (album, tracks);
    }

    public async Task<List<Artist>> GetArtistsAsync(CancellationToken ct = default)
    {
        var root = await GetResponseAsync("getArtists", null, ct).ConfigureAwait(false);
        var artists = new List<Artist>();
        if (root.TryGetProperty("artists", out var artistsEl) &&
            artistsEl.TryGetProperty("index", out var indexArr) &&
            indexArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var idx in indexArr.EnumerateArray())
            {
                if (idx.TryGetProperty("artist", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in arr.EnumerateArray())
                    {
                        artists.Add(ParseArtist(a));
                    }
                }
            }
        }
        return artists;
    }

    public async Task<(Artist? Artist, List<Album> Albums)> GetArtistAsync(string artistId, CancellationToken ct = default)
    {
        var root = await GetResponseAsync("getArtist", new Dictionary<string, string>
        {
            ["id"] = artistId
        }, ct).ConfigureAwait(false);

        Artist? artist = null;
        var albums = new List<Album>();
        if (root.TryGetProperty("artist", out var artistEl))
        {
            artist = ParseArtist(artistEl);
            if (artistEl.TryGetProperty("album", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var al in arr.EnumerateArray())
                {
                    albums.Add(ParseAlbum(al));
                }
            }
        }
        return (artist, albums);
    }

    public async Task<List<Playlist>> GetPlaylistsAsync(CancellationToken ct = default)
    {
        var root = await GetResponseAsync("getPlaylists", null, ct).ConfigureAwait(false);
        var playlists = new List<Playlist>();
        if (root.TryGetProperty("playlists", out var plsEl) &&
            plsEl.TryGetProperty("playlist", out var arr) &&
            arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in arr.EnumerateArray())
            {
                playlists.Add(ParsePlaylist(p));
            }
        }
        return playlists;
    }

    public async Task<(Playlist? Playlist, List<Track> Tracks)> GetPlaylistAsync(string playlistId, CancellationToken ct = default)
    {
        var root = await GetResponseAsync("getPlaylist", new Dictionary<string, string>
        {
            ["id"] = playlistId
        }, ct).ConfigureAwait(false);

        Playlist? playlist = null;
        var tracks = new List<Track>();
        if (root.TryGetProperty("playlist", out var plEl))
        {
            playlist = ParsePlaylist(plEl);
            if (plEl.TryGetProperty("entry", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in entries.EnumerateArray())
                {
                    tracks.Add(ParseTrack(e));
                }
            }
        }
        return (playlist, tracks);
    }

    public async Task<SearchResult> Search3Async(string query, CancellationToken ct = default)
    {
        var result = new SearchResult();
        if (string.IsNullOrWhiteSpace(query))
        {
            return result;
        }

        var root = await GetResponseAsync("search3", new Dictionary<string, string>
        {
            ["query"] = query.Trim(),
            ["artistCount"] = "12",
            ["albumCount"] = "18",
            ["songCount"] = "40"
        }, ct).ConfigureAwait(false);

        if (root.TryGetProperty("searchResult3", out var sr))
        {
            if (sr.TryGetProperty("artist", out var artists) && artists.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in artists.EnumerateArray()) result.Artists.Add(ParseArtist(a));
            }
            if (sr.TryGetProperty("album", out var albums) && albums.ValueKind == JsonValueKind.Array)
            {
                foreach (var al in albums.EnumerateArray()) result.Albums.Add(ParseAlbum(al));
            }
            if (sr.TryGetProperty("song", out var songs) && songs.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in songs.EnumerateArray()) result.Songs.Add(ParseTrack(s));
            }
        }

        return result;
    }

    public async Task<(List<Artist> Artists, List<Album> Albums, List<Track> Songs)> GetStarred2Async(CancellationToken ct = default)
    {
        var root = await GetResponseAsync("getStarred2", null, ct).ConfigureAwait(false);
        var artists = new List<Artist>();
        var albums = new List<Album>();
        var songs = new List<Track>();

        if (root.TryGetProperty("starred2", out var st))
        {
            if (st.TryGetProperty("artist", out var aArr) && aArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in aArr.EnumerateArray()) artists.Add(ParseArtist(a));
            }
            if (st.TryGetProperty("album", out var alArr) && alArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var al in alArr.EnumerateArray()) albums.Add(ParseAlbum(al));
            }
            if (st.TryGetProperty("song", out var sArr) && sArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in sArr.EnumerateArray())
                {
                    var track = ParseTrack(s);
                    track.IsStarred = true;
                    songs.Add(track);
                }
            }
        }

        return (artists, albums, songs);
    }

    public async Task<Track?> GetSongAsync(string songId, CancellationToken ct = default)
    {
        try
        {
            var root = await GetResponseAsync("getSong", new Dictionary<string, string>
            {
                ["id"] = songId
            }, ct).ConfigureAwait(false);

            if (root.TryGetProperty("song", out var songEl))
            {
                return ParseTrack(songEl);
            }
        }
        catch
        {
            // Return null if not found
        }
        return null;
    }

    public async Task SetStarredAsync(string id, bool starred, CancellationToken ct = default)
    {
        var endpoint = starred ? "star" : "unstar";
        await GetResponseAsync(endpoint, new Dictionary<string, string>
        {
            ["id"] = id
        }, ct).ConfigureAwait(false);
    }

    public async Task ScrobbleAsync(string songId, bool submission = true, CancellationToken ct = default)
    {
        try
        {
            await GetResponseAsync("scrobble", new Dictionary<string, string>
            {
                ["id"] = songId,
                ["submission"] = submission ? "true" : "false"
            }, ct).ConfigureAwait(false);
        }
        catch
        {
            // Non-fatal
        }
    }

    private Track ParseTrack(JsonElement el)
    {
        var coverArt = GetStr(el, "coverArt");
        return new Track
        {
            Id = GetStr(el, "id"),
            Title = GetStr(el, "title"),
            Artist = GetStr(el, "artist"),
            ArtistId = GetStr(el, "artistId"),
            Album = GetStr(el, "album"),
            AlbumId = GetStr(el, "albumId"),
            TrackNumber = GetInt(el, "track"),
            Duration = GetInt(el, "duration"),
            BitRate = GetInt(el, "bitRate"),
            SamplingRate = GetInt(el, "samplingRate"),
            BitDepth = GetInt(el, "bitDepth"),
            Suffix = GetStr(el, "suffix"),
            ContentType = GetStr(el, "contentType"),
            CoverArt = coverArt,
            CoverArtUrl = BuildCoverArtUrl(coverArt, 320),
            Year = GetInt(el, "year"),
            IsStarred = el.TryGetProperty("starred", out _)
        };
    }

    private Album ParseAlbum(JsonElement el)
    {
        var coverArt = GetStr(el, "coverArt");
        return new Album
        {
            Id = GetStr(el, "id"),
            Name = GetStr(el, "name") is { Length: > 0 } n ? n : GetStr(el, "title"),
            Artist = GetStr(el, "artist"),
            ArtistId = GetStr(el, "artistId"),
            CoverArt = coverArt,
            CoverArtUrl = BuildCoverArtUrl(coverArt, 320),
            SongCount = GetInt(el, "songCount"),
            Duration = GetInt(el, "duration"),
            Year = GetInt(el, "year"),
            Genre = GetStr(el, "genre"),
            IsStarred = el.TryGetProperty("starred", out _)
        };
    }

    private Artist ParseArtist(JsonElement el)
    {
        var coverArt = GetStr(el, "coverArt");
        return new Artist
        {
            Id = GetStr(el, "id"),
            Name = GetStr(el, "name"),
            AlbumCount = GetInt(el, "albumCount"),
            CoverArt = coverArt,
            CoverArtUrl = BuildCoverArtUrl(coverArt, 320),
            IsStarred = el.TryGetProperty("starred", out _)
        };
    }

    private Playlist ParsePlaylist(JsonElement el)
    {
        var coverArt = GetStr(el, "coverArt");
        return new Playlist
        {
            Id = GetStr(el, "id"),
            Name = GetStr(el, "name"),
            SongCount = GetInt(el, "songCount"),
            Duration = GetInt(el, "duration"),
            CoverArt = coverArt,
            CoverArtUrl = BuildCoverArtUrl(coverArt, 240),
            Owner = GetStr(el, "owner"),
            Comment = GetStr(el, "comment")
        };
    }

    private static string GetStr(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var v))
        {
            return v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : v.ToString();
        }
        return string.Empty;
    }

    private static int GetInt(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var v))
        {
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
            if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var p)) return p;
        }
        return 0;
    }
}
