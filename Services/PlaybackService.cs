using CodaPulse.Models;
using Microsoft.UI.Dispatching;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace CodaPulse.Services;

public sealed class PlaybackService : IDisposable
{
    private readonly SubsonicClient _subsonic;
    private readonly AppSettingsService _settings;
    private readonly DispatcherQueue _dispatcher;
    private readonly MediaPlayer _player;
    private readonly SystemMediaTransportControls _smtc;
    private readonly DispatcherQueueTimer _positionTimer;
    private readonly Random _rng = new();

    private List<Track> _queue = new();
    private List<int> _shuffleOrder = new();
    private int _currentIndex = -1;
    private double _pendingSeekSeconds;
    private bool _pendingAutoPlay = true;
    private bool _isDisposed;

    public event Action? StateChanged;
    public event Action<Track?>? TrackChanged;
    public event Action<TimeSpan, TimeSpan>? PositionChanged;
    public event Action? QueueChanged;

    public IReadOnlyList<Track> Queue => _queue;
    public int CurrentIndex => _currentIndex;
    public Track? CurrentTrack => (_currentIndex >= 0 && _currentIndex < _queue.Count) ? _queue[_currentIndex] : null;
    public bool IsPlaying => _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
    public TimeSpan Position => _player.PlaybackSession.Position;
    public TimeSpan Duration
    {
        get
        {
            var natural = _player.PlaybackSession.NaturalDuration;
            if (natural > TimeSpan.Zero) return natural;
            return CurrentTrack is { Duration: > 0 } t ? TimeSpan.FromSeconds(t.Duration) : TimeSpan.Zero;
        }
    }

    public double Volume
    {
        get => _player.Volume;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 1.0);
            _player.Volume = clamped;
            _settings.Volume = clamped;
            NotifyStateChanged();
        }
    }

    public bool IsShuffle
    {
        get => _settings.IsShuffle;
        private set => _settings.IsShuffle = value;
    }

    public RepeatMode RepeatMode
    {
        get => _settings.RepeatMode;
        private set => _settings.RepeatMode = value;
    }

    public PlaybackService(SubsonicClient subsonic, AppSettingsService settings, DispatcherQueue dispatcher)
    {
        _subsonic = subsonic;
        _settings = settings;
        _dispatcher = dispatcher;

        _player = new MediaPlayer
        {
            AutoPlay = false,
            AudioCategory = MediaPlayerAudioCategory.Media,
            Volume = _settings.Volume
        };

        // Take manual control of SMTC so lock screen, hardware media keys, and volume flyout are 100% synced
        _player.CommandManager.IsEnabled = false;
        _smtc = _player.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.IsStopEnabled = true;
        _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;

        _smtc.ButtonPressed += OnSmtcButtonPressed;
        _smtc.PlaybackPositionChangeRequested += OnSmtcSeekRequested;

        _player.MediaOpened += OnMediaOpened;
        _player.MediaEnded += OnMediaEnded;
        _player.MediaFailed += OnMediaFailed;
        _player.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;

        _positionTimer = _dispatcher.CreateTimer();
        _positionTimer.Interval = TimeSpan.FromMilliseconds(250);
        _positionTimer.Tick += (_, _) =>
        {
            if (CurrentTrack is null) return;
            var pos = Position;
            var dur = Duration;
            PositionChanged?.Invoke(pos, dur);
            UpdateSmtcTimeline(pos, dur);
        };
        _positionTimer.Start();
    }

    public void LoadQueueAndPlay(IEnumerable<Track> tracks, int startIndex = 0, double startPositionSeconds = 0, bool autoPlay = true)
    {
        var list = tracks.ToList();
        if (list.Count == 0)
        {
            return;
        }

        _queue = list;
        _currentIndex = Math.Clamp(startIndex, 0, _queue.Count - 1);
        RebuildShuffleOrder();
        QueueChanged?.Invoke();

        PlayCurrentTrack(startPositionSeconds, autoPlay);
    }

    public void EnqueueNext(Track track)
    {
        if (_queue.Count == 0)
        {
            LoadQueueAndPlay(new[] { track }, 0);
            return;
        }

        var insertAt = Math.Clamp(_currentIndex + 1, 0, _queue.Count);
        _queue.Insert(insertAt, track);
        RebuildShuffleOrder();
        QueueChanged?.Invoke();
    }

    public void EnqueueEnd(Track track)
    {
        if (_queue.Count == 0)
        {
            LoadQueueAndPlay(new[] { track }, 0);
            return;
        }

        _queue.Add(track);
        RebuildShuffleOrder();
        QueueChanged?.Invoke();
    }

    public void PlayFromQueueIndex(int index)
    {
        if (index < 0 || index >= _queue.Count) return;
        _currentIndex = index;
        PlayCurrentTrack(0, true);
    }

    public void Play()
    {
        if (CurrentTrack is null && _queue.Count > 0)
        {
            _currentIndex = 0;
            PlayCurrentTrack(0, true);
            return;
        }

        if (CurrentTrack is not null)
        {
            _player.Play();
            NotifyStateChanged();
        }
    }

    public void Pause()
    {
        if (_player.PlaybackSession.CanPause)
        {
            _player.Pause();
            NotifyStateChanged();
        }
    }

    public void TogglePlayPause()
    {
        if (IsPlaying) Pause();
        else Play();
    }

    public void Next()
    {
        if (_queue.Count == 0) return;

        int nextIndex;
        if (IsShuffle && _shuffleOrder.Count == _queue.Count)
        {
            var pos = _shuffleOrder.IndexOf(_currentIndex);
            var nextPos = pos + 1;
            if (nextPos >= _shuffleOrder.Count)
            {
                if (RepeatMode == RepeatMode.All) nextPos = 0;
                else
                {
                    Pause();
                    return;
                }
            }
            nextIndex = _shuffleOrder[nextPos];
        }
        else
        {
            nextIndex = _currentIndex + 1;
            if (nextIndex >= _queue.Count)
            {
                if (RepeatMode == RepeatMode.All) nextIndex = 0;
                else
                {
                    Pause();
                    return;
                }
            }
        }

        _currentIndex = nextIndex;
        PlayCurrentTrack(0, true);
    }

    public void Previous()
    {
        if (_queue.Count == 0) return;

        if (Position.TotalSeconds > 3.0)
        {
            Seek(TimeSpan.Zero);
            return;
        }

        int prevIndex;
        if (IsShuffle && _shuffleOrder.Count == _queue.Count)
        {
            var pos = _shuffleOrder.IndexOf(_currentIndex);
            var prevPos = pos - 1;
            if (prevPos < 0)
            {
                prevPos = RepeatMode == RepeatMode.All ? _shuffleOrder.Count - 1 : 0;
            }
            prevIndex = _shuffleOrder[prevPos];
        }
        else
        {
            prevIndex = _currentIndex - 1;
            if (prevIndex < 0)
            {
                prevIndex = RepeatMode == RepeatMode.All ? _queue.Count - 1 : 0;
            }
        }

        _currentIndex = prevIndex;
        PlayCurrentTrack(0, true);
    }

    public void Seek(TimeSpan position)
    {
        if (CurrentTrack is null) return;
        var dur = Duration;
        var clamped = position < TimeSpan.Zero ? TimeSpan.Zero : (dur > TimeSpan.Zero && position > dur ? dur : position);
        _player.PlaybackSession.Position = clamped;
        PositionChanged?.Invoke(clamped, dur);
        UpdateSmtcTimeline(clamped, dur);
    }

    public void ToggleShuffle()
    {
        IsShuffle = !IsShuffle;
        RebuildShuffleOrder();
        NotifyStateChanged();
    }

    public void CycleRepeatMode()
    {
        RepeatMode = RepeatMode switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        };
        NotifyStateChanged();
    }

    private void PlayCurrentTrack(double startPositionSeconds, bool autoPlay)
    {
        var track = CurrentTrack;
        if (track is null || !_subsonic.IsConfigured) return;

        _pendingSeekSeconds = Math.Max(0, startPositionSeconds);
        _pendingAutoPlay = autoPlay;

        try
        {
            var streamUri = _subsonic.BuildStreamUri(track.Id);
            _player.Source = MediaSource.CreateFromUri(streamUri);
            UpdateSmtcMetadata(track);
            _ = _subsonic.ScrobbleAsync(track.Id, submission: false);
        }
        catch
        {
            // Ignore stream errors
        }

        _dispatcher.TryEnqueue(() =>
        {
            TrackChanged?.Invoke(track);
            StateChanged?.Invoke();
        });
    }

    private void OnMediaOpened(MediaPlayer sender, object args)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_pendingSeekSeconds > 0.25)
            {
                var target = TimeSpan.FromSeconds(_pendingSeekSeconds);
                if (sender.PlaybackSession.NaturalDuration > TimeSpan.Zero && target > sender.PlaybackSession.NaturalDuration)
                {
                    target = TimeSpan.Zero;
                }
                sender.PlaybackSession.Position = target;
            }
            _pendingSeekSeconds = 0;

            if (_pendingAutoPlay)
            {
                sender.Play();
            }

            StateChanged?.Invoke();
        });
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (CurrentTrack is not null)
            {
                _ = _subsonic.ScrobbleAsync(CurrentTrack.Id, submission: true);
            }

            if (RepeatMode == RepeatMode.One)
            {
                Seek(TimeSpan.Zero);
                Play();
            }
            else
            {
                Next();
            }
        });
    }

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        _dispatcher.TryEnqueue(() => StateChanged?.Invoke());
    }

    private void OnPlaybackStateChanged(MediaPlaybackSession sender, object args)
    {
        var state = sender.PlaybackState;
        _smtc.PlaybackStatus = state switch
        {
            MediaPlaybackState.Playing => MediaPlaybackStatus.Playing,
            MediaPlaybackState.Paused => MediaPlaybackStatus.Paused,
            MediaPlaybackState.Buffering or MediaPlaybackState.Opening => MediaPlaybackStatus.Changing,
            _ => MediaPlaybackStatus.Stopped
        };

        NotifyStateChanged();
    }

    private void OnSmtcButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        _dispatcher.TryEnqueue(() =>
        {
            switch (args.Button)
            {
                case SystemMediaTransportControlsButton.Play:
                    Play();
                    break;
                case SystemMediaTransportControlsButton.Pause:
                    Pause();
                    break;
                case SystemMediaTransportControlsButton.Stop:
                    Pause();
                    Seek(TimeSpan.Zero);
                    break;
                case SystemMediaTransportControlsButton.Next:
                    Next();
                    break;
                case SystemMediaTransportControlsButton.Previous:
                    Previous();
                    break;
            }
        });
    }

    private void OnSmtcSeekRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        _dispatcher.TryEnqueue(() => Seek(args.RequestedPlaybackPosition));
    }

    private void UpdateSmtcMetadata(Track track)
    {
        try
        {
            var updater = _smtc.DisplayUpdater;
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = track.Title;
            updater.MusicProperties.Artist = track.Artist;
            updater.MusicProperties.AlbumTitle = track.Album;
            updater.MusicProperties.TrackNumber = (uint)Math.Max(0, track.TrackNumber);

            if (!string.IsNullOrWhiteSpace(track.CoverArtUrl) && Uri.TryCreate(track.CoverArtUrl, UriKind.Absolute, out var artUri))
            {
                updater.Thumbnail = RandomAccessStreamReference.CreateFromUri(artUri);
            }
            else
            {
                updater.Thumbnail = null;
            }

            updater.Update();
        }
        catch
        {
            // Non-fatal SMTC metadata failure
        }
    }

    private void UpdateSmtcTimeline(TimeSpan position, TimeSpan duration)
    {
        try
        {
            if (duration <= TimeSpan.Zero) return;
            var timeline = new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = position,
                MaxSeekTime = duration,
                EndTime = duration
            };
            _smtc.UpdateTimelineProperties(timeline);
        }
        catch
        {
            // Non-fatal
        }
    }

    private void RebuildShuffleOrder()
    {
        _shuffleOrder = Enumerable.Range(0, _queue.Count).ToList();
        if (!IsShuffle || _shuffleOrder.Count <= 1) return;

        // Fisher-Yates shuffle keeping current track at index 0
        for (int i = _shuffleOrder.Count - 1; i > 0; i--)
        {
            int j = _rng.Next(i + 1);
            (_shuffleOrder[i], _shuffleOrder[j]) = (_shuffleOrder[j], _shuffleOrder[i]);
        }

        if (_currentIndex >= 0)
        {
            var idx = _shuffleOrder.IndexOf(_currentIndex);
            if (idx > 0)
            {
                (_shuffleOrder[0], _shuffleOrder[idx]) = (_shuffleOrder[idx], _shuffleOrder[0]);
            }
        }
    }

    private void NotifyStateChanged()
    {
        _dispatcher.TryEnqueue(() => StateChanged?.Invoke());
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _positionTimer.Stop();
        _smtc.ButtonPressed -= OnSmtcButtonPressed;
        _smtc.PlaybackPositionChangeRequested -= OnSmtcSeekRequested;
        _player.Dispose();
    }
}
