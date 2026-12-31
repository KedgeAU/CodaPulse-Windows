using CodaPulse.Models;
using CodaPulse.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;
using Windows.UI;

namespace CodaPulse;

public sealed partial class MainPage : Page
{
    private readonly AppSettingsService _settings;
    private readonly SubsonicClient _subsonic;
    private readonly PlaybackService _playback;
    private readonly TerminalHubSyncService _hubSync;

    private MainWindow? _hostWindow;
    private string _activeNav = "NowPlaying";
    private string _previousNav = "Albums";
    private string _albumSort = "newest";
    private bool _suppressVolumeChange;
    private bool _suppressThemeChange;

    private List<Track> _detailTracks = new();
    private List<Track> _likedTracks = new();
    private List<Track> _searchTracks = new();

    private static SolidColorBrush NavActiveBg => ThemeService.GetBrush("BgBaseBrush", Color.FromArgb(255, 0x24, 0x28, 0x3B));
    private static SolidColorBrush NavActiveFg => ThemeService.GetBrush("TextPrimaryBrush", Color.FromArgb(255, 0xC0, 0xCA, 0xF5));
    private static SolidColorBrush NavInactiveFg => ThemeService.GetBrush("TextBodyBrush", Color.FromArgb(255, 0xA9, 0xB1, 0xD6));
    private static SolidColorBrush AccentBlue => ThemeService.GetBrush("AccentBlueBrush", Color.FromArgb(255, 0x7A, 0xA2, 0xF7));
    private static SolidColorBrush AccentRed => ThemeService.GetBrush("AccentRedBrush", Color.FromArgb(255, 0xF7, 0x76, 0x8E));
    private static SolidColorBrush AccentGreen => ThemeService.GetBrush("AccentGreenBrush", Color.FromArgb(255, 0x9E, 0xCE, 0x6A));
    private static SolidColorBrush AccentAmber => ThemeService.GetBrush("AccentAmberBrush", Color.FromArgb(255, 0xFF, 0x9E, 0x64));
    private static SolidColorBrush TextMuted => ThemeService.GetBrush("TextMutedBrush", Color.FromArgb(255, 0x56, 0x5F, 0x89));

    public MainPage()
    {
        InitializeComponent();

        _settings = new AppSettingsService();
        _subsonic = new SubsonicClient(_settings);
        _playback = new PlaybackService(_subsonic, _settings, DispatcherQueue);
        _hubSync = new TerminalHubSyncService(_settings, _subsonic, _playback, DispatcherQueue);

        WireEvents();
        LoadSettingsIntoForm();
        ApplyPageThemeVisuals();
        UpdateNavHighlight("NowPlaying");

        ThemeService.ThemeChanged += OnThemeChanged;
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is MainWindow win)
        {
            _hostWindow = win;
            _hostWindow.WindowActiveChanged += OnHostWindowActiveChanged;
        }
    }

    private void OnHostWindowActiveChanged(bool isActive)
    {
        _hubSync.SetWindowActive(isActive);
    }

    private void WireEvents()
    {
        WaveformBar.SeekRequested += ratio =>
        {
            var dur = _playback.Duration;
            if (dur > TimeSpan.Zero)
            {
                _playback.Seek(TimeSpan.FromSeconds(dur.TotalSeconds * ratio));
            }
        };

        _playback.TrackChanged += OnTrackChanged;
        _playback.StateChanged += UpdatePlaybackControls;
        _playback.PositionChanged += OnPositionChanged;
        _playback.QueueChanged += RefreshQueueList;

        _hubSync.RemoteSessionChanged += OnRemoteSessionChanged;

        _suppressVolumeChange = true;
        VolumeSlider.Value = Math.Round(_playback.Volume * 100.0);
        _suppressVolumeChange = false;
    }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        UpdatePlaybackControls();
        if (_subsonic.IsConfigured)
        {
            await CheckConnectionAsync();
        }
        else
        {
            SetStatusPill(AccentAmber, "Setup");
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        if (_hostWindow is not null)
        {
            _hostWindow.WindowActiveChanged -= OnHostWindowActiveChanged;
        }
        _hubSync.Dispose();
        _playback.Dispose();
    }

    private void OnThemeChanged(string _) => ApplyPageThemeVisuals();

    private void ApplyPageThemeVisuals()
    {
        var headingFont = ThemeService.HeadingFont;
        var uiFont = ThemeService.UiFont;
        var monoFont = ThemeService.MonoFont;

        FontFamily = uiFont;

        NpTitleText.FontFamily = headingFont;
        AlbumsHeadingText.FontFamily = headingFont;
        ArtistsHeadingText.FontFamily = headingFont;
        PlaylistsHeadingText.FontFamily = headingFont;
        LikedHeadingText.FontFamily = headingFont;
        DetailTitleText.FontFamily = headingFont;
        SettingsHeadingText.FontFamily = headingFont;

        NavNowPlaying.FontFamily = uiFont;
        NavAlbums.FontFamily = uiFont;
        NavArtists.FontFamily = uiFont;
        NavPlaylists.FontFamily = uiFont;
        NavSearch.FontFamily = uiFont;
        NavLiked.FontFamily = uiFont;
        NavSettings.FontFamily = uiFont;
        NpArtistLink.FontFamily = uiFont;
        NpAlbumLink.FontFamily = uiFont;
        SearchInputBox.FontFamily = uiFont;
        ThemeComboBox.FontFamily = uiFont;

        StatusText.FontFamily = monoFont;
        AudioBadgeText.FontFamily = monoFont;
        ElapsedText.FontFamily = monoFont;
        DurationText.FontFamily = monoFont;
        QueueCountText.FontFamily = monoFont;
        DeviceIdText.FontFamily = monoFont;
        ServerUrlBox.FontFamily = monoFont;
        UsernameBox.FontFamily = monoFont;
        PasswordBox.FontFamily = monoFont;
        HubUrlBox.FontFamily = monoFont;
        DeviceNameBox.FontFamily = monoFont;
        HubTokenBox.FontFamily = monoFont;

        UpdateNavHighlight(_activeNav);
        UpdatePlaybackControls();
        if (_playback.CurrentTrack is not null)
        {
            UpdateLikeVisual(_playback.CurrentTrack.IsStarred);
        }
    }

    private void LoadSettingsIntoForm()
    {
        _suppressThemeChange = true;
        var savedTheme = _settings.Theme;
        ThemeComboBox.SelectedIndex = string.Equals(savedTheme, ThemeService.Basalt, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _suppressThemeChange = false;

        ServerUrlBox.Text = _settings.ServerUrl;
        UsernameBox.Text = _settings.Username;
        PasswordBox.Password = _settings.GetSubsonicPassword();

        HubUrlBox.Text = _settings.HubUrl;
        DeviceNameBox.Text = _settings.DeviceName;
        HubTokenBox.Password = _settings.GetHubPushToken();
        DeviceIdText.Text = $"Device ID: {_settings.DeviceId}";
    }

    private async Task CheckConnectionAsync()
    {
        SetStatusPill(AccentAmber, "Connecting...");
        var (ok, msg) = await _subsonic.PingAsync();
        if (ok)
        {
            SetStatusPill(AccentGreen, "Connected");
            SubsonicStatusMsg.Text = $"Connected ({msg})";
            SubsonicStatusMsg.Foreground = AccentGreen;
        }
        else
        {
            SetStatusPill(AccentRed, "Offline");
            SubsonicStatusMsg.Text = msg;
            SubsonicStatusMsg.Foreground = AccentRed;
        }
    }

    private void SetStatusPill(SolidColorBrush dotBrush, string label)
    {
        StatusDot.Fill = dotBrush;
        StatusText.Text = label;
    }

    // ==================== NAVIGATION ====================

    private async void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        await SwitchViewAsync(tag);
    }

    private async void OnStatusPillClick(object sender, RoutedEventArgs e)
    {
        if (!_subsonic.IsConfigured)
        {
            await SwitchViewAsync("Settings");
        }
        else
        {
            await CheckConnectionAsync();
        }
    }

    private async Task SwitchViewAsync(string viewTag)
    {
        if (viewTag != "Detail")
        {
            _previousNav = viewTag;
        }

        _activeNav = viewTag;
        UpdateNavHighlight(viewTag);

        NowPlayingView.Visibility = viewTag == "NowPlaying" ? Visibility.Visible : Visibility.Collapsed;
        AlbumsView.Visibility = viewTag == "Albums" ? Visibility.Visible : Visibility.Collapsed;
        ArtistsView.Visibility = viewTag == "Artists" ? Visibility.Visible : Visibility.Collapsed;
        PlaylistsView.Visibility = viewTag == "Playlists" ? Visibility.Visible : Visibility.Collapsed;
        SearchView.Visibility = viewTag == "Search" ? Visibility.Visible : Visibility.Collapsed;
        LikedView.Visibility = viewTag == "Liked" ? Visibility.Visible : Visibility.Collapsed;
        DetailView.Visibility = viewTag == "Detail" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = viewTag == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        UpdateMiniBarVisibility();

        if (!_subsonic.IsConfigured && viewTag is "Albums" or "Artists" or "Playlists" or "Liked")
        {
            await SwitchViewAsync("Settings");
            SubsonicStatusMsg.Text = "Configure your Subsonic server to browse your library.";
            return;
        }

        try
        {
            switch (viewTag)
            {
                case "Albums":
                    await LoadAlbumsAsync(_albumSort);
                    break;
                case "Artists":
                    ArtistsGridView.ItemsSource = await _subsonic.GetArtistsAsync();
                    break;
                case "Playlists":
                    PlaylistsListView.ItemsSource = await _subsonic.GetPlaylistsAsync();
                    break;
                case "Liked":
                    var (_, _, songs) = await _subsonic.GetStarred2Async();
                    _likedTracks = songs;
                    LikedTracksList.ItemsSource = _likedTracks;
                    break;
            }
        }
        catch (Exception ex)
        {
            SetStatusPill(AccentRed, "Error");
            SubsonicStatusMsg.Text = ex.Message;
        }
    }

    private void UpdateNavHighlight(string activeTag)
    {
        var map = new (Button Btn, string Tag)[]
        {
            (NavNowPlaying, "NowPlaying"),
            (NavAlbums, "Albums"),
            (NavArtists, "Artists"),
            (NavPlaylists, "Playlists"),
            (NavSearch, "Search"),
            (NavLiked, "Liked"),
            (NavSettings, "Settings")
        };

        foreach (var (btn, tag) in map)
        {
            var isActive = string.Equals(tag, activeTag, StringComparison.Ordinal);
            btn.Background = isActive ? NavActiveBg : new SolidColorBrush(Colors.Transparent);
            btn.Foreground = isActive ? NavActiveFg : NavInactiveFg;
        }
    }

    private void UpdateMiniBarVisibility()
    {
        MiniPlayerBar.Visibility = (_activeNav != "NowPlaying" && _playback.CurrentTrack is not null)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    // ==================== LIBRARY LOADING & DETAIL ====================

    private async Task LoadAlbumsAsync(string sortType)
    {
        _albumSort = sortType;
        var albums = await _subsonic.GetAlbumList2Async(sortType, 60);
        AlbumsGridView.ItemsSource = albums;
    }

    private async void OnAlbumSortClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string sort && _subsonic.IsConfigured)
        {
            try
            {
                await LoadAlbumsAsync(sort);
            }
            catch
            {
                // Ignore transient errors
            }
        }
    }

    private async void OnAlbumItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Album album)
        {
            await OpenAlbumDetailAsync(album.Id);
        }
    }

    private async void OnArtistItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Artist artist)
        {
            await OpenArtistDetailAsync(artist.Id);
        }
    }

    private async void OnPlaylistItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Playlist playlist)
        {
            await OpenPlaylistDetailAsync(playlist.Id);
        }
    }

    private async Task OpenAlbumDetailAsync(string albumId)
    {
        if (string.IsNullOrWhiteSpace(albumId) || !_subsonic.IsConfigured) return;
        try
        {
            var (album, tracks) = await _subsonic.GetAlbumAsync(albumId);
            if (album is null) return;

            DetailTitleText.Text = album.Name;
            DetailSubtitleText.Text = album.Subtitle;
            _detailTracks = tracks;
            DetailTracksList.ItemsSource = _detailTracks;
            DetailTracksList.Visibility = Visibility.Visible;
            DetailAlbumsGrid.Visibility = Visibility.Collapsed;
            DetailPlayAllButton.Visibility = Visibility.Visible;

            await SwitchViewAsync("Detail");
        }
        catch
        {
            // Ignore
        }
    }

    private async Task OpenArtistDetailAsync(string artistId)
    {
        if (string.IsNullOrWhiteSpace(artistId) || !_subsonic.IsConfigured) return;
        try
        {
            var (artist, albums) = await _subsonic.GetArtistAsync(artistId);
            if (artist is null) return;

            DetailTitleText.Text = artist.Name;
            DetailSubtitleText.Text = artist.AlbumCountText;
            DetailAlbumsGrid.ItemsSource = albums;
            DetailTracksList.Visibility = Visibility.Collapsed;
            DetailAlbumsGrid.Visibility = Visibility.Visible;
            DetailPlayAllButton.Visibility = Visibility.Collapsed;

            await SwitchViewAsync("Detail");
        }
        catch
        {
            // Ignore
        }
    }

    private async Task OpenPlaylistDetailAsync(string playlistId)
    {
        if (string.IsNullOrWhiteSpace(playlistId) || !_subsonic.IsConfigured) return;
        try
        {
            var (playlist, tracks) = await _subsonic.GetPlaylistAsync(playlistId);
            if (playlist is null) return;

            DetailTitleText.Text = playlist.Name;
            DetailSubtitleText.Text = playlist.MetaLine;
            _detailTracks = tracks;
            DetailTracksList.ItemsSource = _detailTracks;
            DetailTracksList.Visibility = Visibility.Visible;
            DetailAlbumsGrid.Visibility = Visibility.Collapsed;
            DetailPlayAllButton.Visibility = Visibility.Visible;

            await SwitchViewAsync("Detail");
        }
        catch
        {
            // Ignore
        }
    }

    private async void OnDetailBackClick(object sender, RoutedEventArgs e)
    {
        await SwitchViewAsync(string.IsNullOrWhiteSpace(_previousNav) ? "Albums" : _previousNav);
    }

    private async void OnDetailPlayAllClick(object sender, RoutedEventArgs e)
    {
        if (_detailTracks.Count == 0) return;
        _playback.LoadQueueAndPlay(_detailTracks, 0);
        await SwitchViewAsync("NowPlaying");
    }

    private async void OnDetailTrackClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not Track track) return;
        var idx = _detailTracks.IndexOf(track);
        _playback.LoadQueueAndPlay(_detailTracks, Math.Max(0, idx));
        await SwitchViewAsync("NowPlaying");
    }

    // ==================== SEARCH & LIKED ====================

    private async void OnSearchClick(object sender, RoutedEventArgs e) => await ExecuteSearchAsync();

    private async void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            await ExecuteSearchAsync();
        }
    }

    private async Task ExecuteSearchAsync()
    {
        var query = SearchInputBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(query) || !_subsonic.IsConfigured) return;

        SearchStatusText.Text = $"Searching \"{query}\"...";
        try
        {
            var res = await _subsonic.Search3Async(query);
            _searchTracks = res.Songs;

            SearchAlbumsList.ItemsSource = res.Albums;
            SearchAlbumsSection.Visibility = res.Albums.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            SearchTracksList.ItemsSource = _searchTracks;
            SearchTracksSection.Visibility = _searchTracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            SearchStatusText.Text = $"{res.Albums.Count} albums · {res.Songs.Count} tracks";
        }
        catch (Exception ex)
        {
            SearchStatusText.Text = $"Search failed: {ex.Message}";
        }
    }

    private async void OnSearchTrackClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not Track track) return;
        var idx = _searchTracks.IndexOf(track);
        _playback.LoadQueueAndPlay(_searchTracks, Math.Max(0, idx));
        await SwitchViewAsync("NowPlaying");
    }

    private async void OnPlayAllLikedClick(object sender, RoutedEventArgs e)
    {
        if (_likedTracks.Count == 0) return;
        _playback.LoadQueueAndPlay(_likedTracks, 0);
        await SwitchViewAsync("NowPlaying");
    }

    private async void OnLikedTrackClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not Track track) return;
        var idx = _likedTracks.IndexOf(track);
        _playback.LoadQueueAndPlay(_likedTracks, Math.Max(0, idx));
        await SwitchViewAsync("NowPlaying");
    }

    // ==================== NOW PLAYING & PLAYBACK ====================

    private void OnTrackChanged(Track? track)
    {
        if (track is null)
        {
            NpTitleText.Text = "Nothing Playing";
            NpArtistLink.Content = "Select a track from your library";
            NpAlbumLink.Visibility = Visibility.Collapsed;
            AudioBadgeBorder.Visibility = Visibility.Collapsed;
            NpLikeButton.Visibility = Visibility.Collapsed;
            NowPlayingArt.Source = null;
            MiniArt.Source = null;
            _hostWindow?.UpdateTitleBarSubtitle("Subsonic");
            UpdateMiniBarVisibility();
            return;
        }

        NpTitleText.Text = track.Title;
        NpArtistLink.Content = track.Artist;
        NpAlbumLink.Content = track.Album;
        NpAlbumLink.Visibility = string.IsNullOrWhiteSpace(track.Album) ? Visibility.Collapsed : Visibility.Visible;

        AudioBadgeText.Text = track.AudioBadge;
        AudioBadgeBorder.Visibility = Visibility.Visible;

        NpLikeButton.Visibility = Visibility.Visible;
        UpdateLikeVisual(track.IsStarred);

        WaveformBar.SetTrackSeed(track.Id);
        WaveformBar.Progress = 0;
        ElapsedText.Text = "0:00";
        DurationText.Text = track.FormattedDuration;

        MiniTitleText.Text = track.Title;
        MiniArtistText.Text = track.Artist;
        _hostWindow?.UpdateTitleBarSubtitle($"{track.Title} — {track.Artist}");

        if (!string.IsNullOrWhiteSpace(track.CoverArtUrl) && Uri.TryCreate(track.CoverArtUrl, UriKind.Absolute, out var uri))
        {
            var bmp = new BitmapImage(uri);
            NowPlayingArt.Source = bmp;
            MiniArt.Source = bmp;
        }
        else
        {
            NowPlayingArt.Source = null;
            MiniArt.Source = null;
        }

        if (_playback.CurrentIndex >= 0 && _playback.CurrentIndex < QueueListView.Items.Count)
        {
            QueueListView.SelectedIndex = _playback.CurrentIndex;
        }

        UpdateMiniBarVisibility();
    }

    private void OnPositionChanged(TimeSpan pos, TimeSpan dur)
    {
        ElapsedText.Text = Track.FormatTime(pos.TotalSeconds);
        if (dur > TimeSpan.Zero)
        {
            DurationText.Text = Track.FormatTime(dur.TotalSeconds);
            WaveformBar.Progress = pos.TotalSeconds / dur.TotalSeconds;
        }
    }

    private void UpdatePlaybackControls()
    {
        var playGlyph = _playback.IsPlaying ? "\uE769" : "\uE768"; // Pause vs Play
        PlayPauseIcon.Glyph = playGlyph;
        MiniPlayIcon.Glyph = playGlyph;

        ShuffleIcon.Foreground = _playback.IsShuffle ? AccentBlue : TextMuted;
        RepeatIcon.Glyph = _playback.RepeatMode == RepeatMode.One ? "\uE8ED" : "\uE8EE";
        RepeatIcon.Foreground = _playback.RepeatMode == RepeatMode.Off ? TextMuted : AccentBlue;

        _suppressVolumeChange = true;
        VolumeSlider.Value = Math.Round(_playback.Volume * 100.0);
        _suppressVolumeChange = false;
    }

    private void RefreshQueueList()
    {
        QueueListView.ItemsSource = null;
        QueueListView.ItemsSource = _playback.Queue;
        QueueCountText.Text = _playback.Queue.Count == 1 ? "1 track" : $"{_playback.Queue.Count} tracks";
        if (_playback.CurrentIndex >= 0 && _playback.CurrentIndex < _playback.Queue.Count)
        {
            QueueListView.SelectedIndex = _playback.CurrentIndex;
        }
    }

    private void UpdateLikeVisual(bool isStarred)
    {
        NpLikeIcon.Glyph = isStarred ? "\uEB52" : "\uEB51";
        NpLikeIcon.Foreground = isStarred ? AccentRed : TextMuted;
    }

    private async void OnNpArtistClick(object sender, RoutedEventArgs e)
    {
        var artistId = _playback.CurrentTrack?.ArtistId;
        if (!string.IsNullOrWhiteSpace(artistId))
        {
            await OpenArtistDetailAsync(artistId);
        }
    }

    private async void OnNpAlbumClick(object sender, RoutedEventArgs e)
    {
        var albumId = _playback.CurrentTrack?.AlbumId;
        if (!string.IsNullOrWhiteSpace(albumId))
        {
            await OpenAlbumDetailAsync(albumId);
        }
    }

    private async void OnNpLikeClick(object sender, RoutedEventArgs e)
    {
        var track = _playback.CurrentTrack;
        if (track is null || !_subsonic.IsConfigured) return;

        var target = !track.IsStarred;
        track.IsStarred = target;
        UpdateLikeVisual(target);
        try
        {
            await _subsonic.SetStarredAsync(track.Id, target);
        }
        catch
        {
            track.IsStarred = !target;
            UpdateLikeVisual(track.IsStarred);
        }
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => _playback.TogglePlayPause();
    private void OnPrevClick(object sender, RoutedEventArgs e) => _playback.Previous();
    private void OnNextClick(object sender, RoutedEventArgs e) => _playback.Next();
    private void OnShuffleClick(object sender, RoutedEventArgs e) => _playback.ToggleShuffle();
    private void OnRepeatClick(object sender, RoutedEventArgs e) => _playback.CycleRepeatMode();

    private void OnVolumeChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressVolumeChange || _playback is null) return;
        _playback.Volume = e.NewValue / 100.0;
    }

    private void OnQueueItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not Track track) return;
        for (int i = 0; i < _playback.Queue.Count; i++)
        {
            if (ReferenceEquals(_playback.Queue[i], track) || _playback.Queue[i].Id == track.Id)
            {
                _playback.PlayFromQueueIndex(i);
                break;
            }
        }
    }

    private async void OnMiniBarOpenNowPlaying(object sender, RoutedEventArgs e)
    {
        await SwitchViewAsync("NowPlaying");
    }

    // ==================== REMOTE SESSION BAR (TERMINAL HUB) ====================

    private void OnRemoteSessionChanged(HubSessionState? remote)
    {
        if (remote is null || string.IsNullOrWhiteSpace(remote.TrackId))
        {
            RemoteSessionBar.Visibility = Visibility.Collapsed;
            return;
        }

        var deviceLabel = remote.EffectiveDeviceName;
        RemoteDeviceText.Text = $"Playing on {deviceLabel}";
        RemoteTrackText.Text = string.IsNullOrWhiteSpace(remote.Artist)
            ? remote.Title
            : $"{remote.Title} — {remote.Artist}";
        RemotePlayIcon.Glyph = remote.IsPlaying ? "\uE769" : "\uE768";
        RemoteSessionBar.Visibility = Visibility.Visible;
    }

    private async void OnRemotePrevClick(object sender, RoutedEventArgs e) => await _hubSync.SendRemoteCommandAsync("prev");
    private async void OnRemoteToggleClick(object sender, RoutedEventArgs e) => await _hubSync.SendRemoteCommandAsync("toggle");
    private async void OnRemoteNextClick(object sender, RoutedEventArgs e) => await _hubSync.SendRemoteCommandAsync("next");

    private async void OnClaimPlaybackClick(object sender, RoutedEventArgs e)
    {
        await _hubSync.ClaimPlaybackHereAsync();
        await SwitchViewAsync("NowPlaying");
    }

    // ==================== SETTINGS ====================

    private void OnThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressThemeChange || _settings is null) return;
        if (ThemeComboBox.SelectedItem is ComboBoxItem item && item.Tag is string themeName)
        {
            _settings.Theme = themeName;
            ThemeService.ApplyTheme(themeName);
            ThemeStatusMsg.Text = $"Applied {ThemeService.CurrentTheme}";
            ThemeStatusMsg.Foreground = AccentGreen;
        }
    }

    private async void OnSaveSubsonicClick(object sender, RoutedEventArgs e)
    {
        var url = ServerUrlBox.Text?.Trim() ?? string.Empty;
        var user = UsernameBox.Text?.Trim() ?? string.Empty;
        var pass = PasswordBox.Password ?? string.Empty;

        _settings.ServerUrl = url;
        _settings.Username = user;
        _settings.SetSubsonicPassword(user, pass);

        await CheckConnectionAsync();
    }

    private void OnSaveHubClick(object sender, RoutedEventArgs e)
    {
        _settings.HubUrl = HubUrlBox.Text?.Trim() ?? string.Empty;
        _settings.DeviceName = DeviceNameBox.Text?.Trim() ?? "Surface Pro 11";
        _settings.SetHubPushToken(HubTokenBox.Password ?? string.Empty);

        _hubSync.RefreshConfiguration();

        HubStatusMsg.Text = _settings.HasHubConfigured
            ? $"Saved — syncing as \"{_settings.DeviceName}\""
            : "Saved — Terminal Hub sync disabled";
        HubStatusMsg.Foreground = AccentGreen;
    }
}
