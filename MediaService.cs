using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace DynamicIsland;

public sealed record MediaState(bool HasSession, string Title, string Artist, bool IsPlaying, ImageSource? Art)
{
    public static readonly MediaState Empty = new(false, "", "", false, null);

    // Linha do tempo como o app de mídia a reportou em LastUpdated (ele não avisa a cada segundo).
    public TimeSpan Start { get; init; }
    public TimeSpan End { get; init; }
    public TimeSpan Position { get; init; }
    public DateTimeOffset LastUpdated { get; init; }
    public double Rate { get; init; } = 1;
    public bool CanSeek { get; init; }

    public TimeSpan Duration => End - Start;

    /// <summary>Posição estimada agora, extrapolando desde a última atualização enquanto toca.</summary>
    public TimeSpan CurrentPosition()
    {
        TimeSpan position = Position - Start;
        if (IsPlaying && LastUpdated.Year > 2000)
            position += (DateTimeOffset.UtcNow - LastUpdated) * Rate;

        if (position < TimeSpan.Zero) return TimeSpan.Zero;
        return position > Duration ? Duration : position;
    }
}

/// <summary>
/// Acompanha a sessão de mídia ativa do Windows (Spotify, navegadores, etc.)
/// via System Media Transport Controls.
/// </summary>
public sealed class MediaService
{
    private readonly object _gate = new();
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private volatile MediaState _last = MediaState.Empty;

    /// <summary>Disparado (em qualquer thread) quando a mídia atual muda.</summary>
    public event Action<MediaState>? Changed;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => Attach();
            Attach();
        }
        catch
        {
            Publish(MediaState.Empty);
        }
    }

    private void Attach()
    {
        lock (_gate)
        {
            if (_session is not null)
            {
                _session.MediaPropertiesChanged -= OnSessionChanged;
                _session.PlaybackInfoChanged -= OnSessionChanged;
                _session.TimelinePropertiesChanged -= OnTimelineChanged;
            }

            try { _session = _manager?.GetCurrentSession(); }
            catch { _session = null; }

            if (_session is not null)
            {
                _session.MediaPropertiesChanged += OnSessionChanged;
                _session.PlaybackInfoChanged += OnSessionChanged;
                _session.TimelinePropertiesChanged += OnTimelineChanged;
            }
        }

        _ = RefreshAsync();
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args) => _ = RefreshAsync();

    // Mudanças de posição são frequentes: atualiza só a linha do tempo, sem reler título e capa.
    private void OnTimelineChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        if (!ReferenceEquals(sender, _session) || !_last.HasSession) return;
        try
        {
            Publish(WithTimeline(_last, sender));
        }
        catch
        {
        }
    }

    private static MediaState WithTimeline(MediaState state, GlobalSystemMediaTransportControlsSession session)
    {
        var timeline = session.GetTimelineProperties();
        var playback = session.GetPlaybackInfo();
        return state with
        {
            IsPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            Start = timeline.StartTime,
            End = timeline.EndTime,
            Position = timeline.Position,
            LastUpdated = timeline.LastUpdatedTime,
            Rate = playback?.PlaybackRate ?? 1,
            CanSeek = playback?.Controls?.IsPlaybackPositionEnabled ?? false,
        };
    }

    private void Publish(MediaState state)
    {
        _last = state;
        Changed?.Invoke(state);
    }

    /// <summary>Pula para uma posição da faixa (relativa ao início).</summary>
    public async void Seek(TimeSpan position)
    {
        try
        {
            if (_session is { } s) await s.TryChangePlaybackPositionAsync((_last.Start + position).Ticks);
        }
        catch
        {
        }
    }

    private async Task RefreshAsync()
    {
        var session = _session;
        if (session is null)
        {
            Publish(MediaState.Empty);
            return;
        }

        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            bool playing = session.GetPlaybackInfo()?.PlaybackStatus
                           == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            ImageSource? art = null;
            if (props.Thumbnail is not null)
            {
                try
                {
                    using var source = await props.Thumbnail.OpenReadAsync();
                    using var stream = source.AsStreamForRead();
                    var buffer = new MemoryStream();
                    await stream.CopyToAsync(buffer);
                    buffer.Position = 0;

                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 96;
                    bitmap.StreamSource = buffer;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    art = bitmap;
                }
                catch
                {
                    // Capa indisponível: segue sem imagem.
                }
            }

            if (!ReferenceEquals(session, _session)) return; // sessão trocou durante a leitura

            Publish(WithTimeline(new MediaState(true, props.Title ?? "", props.Artist ?? "", playing, art), session));
        }
        catch
        {
            if (ReferenceEquals(session, _session))
                Publish(MediaState.Empty);
        }
    }

    public async void Previous()
    {
        try { if (_session is { } s) await s.TrySkipPreviousAsync(); } catch { }
    }

    public async void TogglePlayPause()
    {
        try { if (_session is { } s) await s.TryTogglePlayPauseAsync(); } catch { }
    }

    public async void Next()
    {
        try { if (_session is { } s) await s.TrySkipNextAsync(); } catch { }
    }
}
