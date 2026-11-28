using GlassDock.Core;
using GlassDock.Graphics;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace GlassDock.SystemInfo;

public sealed record NowPlaying(string Title, string Artist, bool Playing, TimeSpan Position, TimeSpan Duration, string AppId, Pixels? Art);

/// <summary>
/// What is playing right now (Spotify, a browser tab, a music app...) through the
/// same Windows media controls as the volume flyout, plus play / pause / skip.
/// Polled once a second on a background thread.
/// </summary>
public sealed class MediaSession : IDisposable
{
    GlobalSystemMediaTransportControlsSessionManager? manager;
    readonly CancellationTokenSource stop = new();
    string? artKey;
    Pixels? art;

    public NowPlaying? Current { get; private set; }
    public int Version { get; private set; }
    public DateTime PolledAt { get; private set; }

    public void Start() => _ = Task.Run(async () =>
    {
        while (!stop.IsCancellationRequested)
        {
            try { await Poll(); }
            catch (Exception e) { Log.Write("media: " + e.Message); }
            try { await Task.Delay(1000, stop.Token); } catch (OperationCanceledException) { }
        }
    });

    async Task Poll()
    {
        manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var session = manager.GetCurrentSession();
        if (session is null)
        {
            if (Current is not null) { Current = null; Version++; }
            return;
        }
        var props = await session.TryGetMediaPropertiesAsync();
        var playback = session.GetPlaybackInfo();
        var timeline = session.GetTimelineProperties();
        string key = props.Title + "\n" + props.Artist;
        if (key != artKey)
        {
            artKey = key;
            art = props.Thumbnail is null ? null : await ReadArt(props.Thumbnail);
        }
        var position = timeline.Position;
        if (playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            position += DateTimeOffset.Now - timeline.LastUpdatedTime;   // apps update the timeline only now and then
        var next = new NowPlaying(props.Title ?? "", props.Artist ?? "",
            playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            position < TimeSpan.Zero ? TimeSpan.Zero : position, timeline.EndTime - timeline.StartTime, session.SourceAppUserModelId ?? "", art);
        if (next != Current) { Current = next; Version++; }
        PolledAt = DateTime.Now;
    }

    static async Task<Pixels?> ReadArt(IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            uint size = (uint)Math.Min(stream.Size, 8 * 1024 * 1024);
            await reader.LoadAsync(size);
            var bytes = new byte[size];
            reader.ReadBytes(bytes);
            return ImageFile.LoadFromBytes(bytes);
        }
        catch (Exception e)
        {
            Log.Write("media art: " + e.Message);
            return null;
        }
    }

    void Session(Func<GlobalSystemMediaTransportControlsSession, Task> action) => _ = Task.Run(async () =>
    {
        try
        {
            var s = manager?.GetCurrentSession();
            if (s is not null) await action(s);
            await Poll();
        }
        catch (Exception e) { Log.Write("media control: " + e.Message); }
    });

    public void PlayPause() => Session(async s => await s.TryTogglePlayPauseAsync());
    public void Next() => Session(async s => await s.TrySkipNextAsync());
    public void Previous() => Session(async s => await s.TrySkipPreviousAsync());

    public void Dispose() => stop.Cancel();
}
