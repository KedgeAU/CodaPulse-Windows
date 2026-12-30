using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CodaPulse.Models;

public enum RepeatMode
{
    Off,
    All,
    One
}

public sealed class Track
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string ArtistId { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public string AlbumId { get; set; } = string.Empty;
    public int TrackNumber { get; set; }
    public int Duration { get; set; } // seconds
    public int BitRate { get; set; } // kbps
    public int SamplingRate { get; set; } // Hz
    public int BitDepth { get; set; }
    public string Suffix { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public string CoverArt { get; set; } = string.Empty;
    public int Year { get; set; }
    public bool IsStarred { get; set; }
    public string CoverArtUrl { get; set; } = string.Empty;

    public string FormattedDuration => FormatTime(Duration);

    public string AudioBadge
    {
        get
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(Suffix))
            {
                parts.Add(Suffix.ToUpperInvariant());
            }

            if (SamplingRate > 0)
            {
                var khz = SamplingRate / 1000.0;
                parts.Add(khz % 1 == 0 ? $"{khz:0} kHz" : $"{khz:0.#} kHz");
            }

            if (BitRate > 0)
            {
                parts.Add($"{BitRate} kbps");
            }

            return parts.Count > 0 ? string.Join(" · ", parts) : "AUDIO";
        }
    }

    public static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
        {
            return "0:00";
        }

        var total = (int)Math.Floor(seconds);
        var mins = total / 60;
        var secs = total % 60;
        if (mins >= 60)
        {
            var hrs = mins / 60;
            mins %= 60;
            return $"{hrs}:{mins:00}:{secs:00}";
        }

        return $"{mins}:{secs:00}";
    }
}

public sealed class Album
{
    private string _coverArtUrl = string.Empty;
    private ImageSource? _cachedCoverImage;
    private bool _coverImageResolved;

    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string ArtistId { get; set; } = string.Empty;
    public string CoverArt { get; set; } = string.Empty;
    public string CoverArtUrl
    {
        get => _coverArtUrl;
        set
        {
            _coverArtUrl = value ?? string.Empty;
            _cachedCoverImage = null;
            _coverImageResolved = false;
        }
    }
    public int SongCount { get; set; }
    public int Duration { get; set; }
    public int Year { get; set; }
    public string Genre { get; set; } = string.Empty;
    public bool IsStarred { get; set; }

    public string Subtitle => Year > 0 ? $"{Artist} · {Year}" : Artist;
    public string MetaLine => SongCount > 0 ? $"{SongCount} tracks · {Track.FormatTime(Duration)}" : string.Empty;

    public ImageSource? CoverArtImage
    {
        get
        {
            if (!_coverImageResolved)
            {
                _coverImageResolved = true;
                _cachedCoverImage = TryCreateBitmapImage(_coverArtUrl);
            }
            return _cachedCoverImage;
        }
    }

    public Visibility HasCoverArtVisibility =>
        TryCreateValidHttpUri(_coverArtUrl) is not null ? Visibility.Visible : Visibility.Collapsed;

    internal static Uri? TryCreateValidHttpUri(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;
    }

    internal static ImageSource? TryCreateBitmapImage(string? url)
    {
        var uri = TryCreateValidHttpUri(url);
        return uri is not null ? new BitmapImage(uri) : null;
    }
}

public sealed class Artist
{
    private string _coverArtUrl = string.Empty;
    private ImageSource? _cachedCoverImage;
    private bool _coverImageResolved;

    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int AlbumCount { get; set; }
    public string CoverArt { get; set; } = string.Empty;
    public string CoverArtUrl
    {
        get => _coverArtUrl;
        set
        {
            _coverArtUrl = value ?? string.Empty;
            _cachedCoverImage = null;
            _coverImageResolved = false;
        }
    }
    public bool IsStarred { get; set; }

    public string AlbumCountText => AlbumCount == 1 ? "1 album" : $"{AlbumCount} albums";

    public ImageSource? CoverArtImage
    {
        get
        {
            if (!_coverImageResolved)
            {
                _coverImageResolved = true;
                _cachedCoverImage = Album.TryCreateBitmapImage(_coverArtUrl);
            }
            return _cachedCoverImage;
        }
    }

    public Visibility HasCoverArtVisibility =>
        Album.TryCreateValidHttpUri(_coverArtUrl) is not null ? Visibility.Visible : Visibility.Collapsed;

    public string Monogram
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Name)) return "♪";
            var words = Name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length >= 2)
            {
                return $"{char.ToUpperInvariant(words[0][0])}{char.ToUpperInvariant(words[1][0])}";
            }

            var w = words[0];
            return w.Length >= 2
                ? $"{char.ToUpperInvariant(w[0])}{char.ToUpperInvariant(w[1])}"
                : char.ToUpperInvariant(w[0]).ToString();
        }
    }
}

public sealed class Playlist
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int SongCount { get; set; }
    public int Duration { get; set; }
    public string CoverArt { get; set; } = string.Empty;
    public string CoverArtUrl { get; set; } = string.Empty;
    public string Owner { get; set; } = string.Empty;
    public string Comment { get; set; } = string.Empty;

    public string MetaLine => $"{SongCount} tracks · {Track.FormatTime(Duration)}";
}

public sealed class SearchResult
{
    public List<Artist> Artists { get; set; } = new();
    public List<Album> Albums { get; set; } = new();
    public List<Track> Songs { get; set; } = new();
}
