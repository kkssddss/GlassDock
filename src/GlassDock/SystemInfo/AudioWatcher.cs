using GlassDock.Core;

namespace GlassDock.SystemInfo;

public sealed record AudioState(
    float SpeakerVolume, bool SpeakerMuted, string? SpeakerId,
    float MicVolume, bool MicMuted, string? MicId,
    List<AudioDevice> Speakers, List<AudioDevice> Mics);

/// <summary>
/// Reads volume, mute and default devices on its own thread a few times a second,
/// so the UI never waits on the audio service (each read costs several ms).
/// The UI reads <see cref="State"/> and compares <see cref="Version"/>.
/// </summary>
public sealed class AudioWatcher : IDisposable
{
    readonly Thread thread;
    volatile bool stop;
    volatile bool wantDevices = true;

    public AudioState? State { get; private set; }
    public int Version { get; private set; }

    public AudioWatcher()
    {
        thread = new Thread(Loop) { IsBackground = true, Name = "audio watcher" };
        thread.Start();
    }

    /// <summary>Re-read the device lists soon (Control Center opened, a device was switched).</summary>
    public void RefreshDevices() => wantDevices = true;

    volatile string? plainSpeaker, plainMic;

    /// <summary>For pictures shown to other people (the render test's demo mode): every device under one plain name.</summary>
    public void UsePlainNames(string speaker, string mic)
    {
        plainSpeaker = speaker;
        plainMic = mic;
        wantDevices = true;
    }

    static List<AudioDevice> Named(List<AudioDevice> devices, string? name) => name is null ? devices : [.. devices.Select(d => d with { Name = name })];

    void Loop()
    {
        var audio = new Audio();   // its own COM objects, owned by this thread
        List<AudioDevice> speakers = [], mics = [];
        string? lastSpeaker = null;
        while (!stop)
        {
            try
            {
                var s = audio.Get(Audio.Flow.Render);
                var m = audio.Get(Audio.Flow.Capture);
                string? speakerId = audio.DefaultId(Audio.Flow.Render), micId = audio.DefaultId(Audio.Flow.Capture);
                if (speakerId != lastSpeaker) { audio.Invalidate(); wantDevices = true; lastSpeaker = speakerId; }
                if (wantDevices)
                {
                    wantDevices = false;
                    speakers = Named(audio.Devices(Audio.Flow.Render), plainSpeaker);
                    mics = Named(audio.Devices(Audio.Flow.Capture), plainMic);
                }
                var next = new AudioState(s?.volume ?? 0, s?.muted ?? true, speakerId, m?.volume ?? 0, m?.muted ?? true, micId, speakers, mics);
                if (State is null || !SameValues(State, next)) { State = next; Version++; }
            }
            catch (Exception e) { Log.Write("audio watcher: " + e.Message); }
            Thread.Sleep(250);
        }
    }

    static bool SameValues(AudioState a, AudioState b) =>
        a.SpeakerVolume == b.SpeakerVolume && a.SpeakerMuted == b.SpeakerMuted && a.SpeakerId == b.SpeakerId &&
        a.MicVolume == b.MicVolume && a.MicMuted == b.MicMuted && a.MicId == b.MicId &&
        ReferenceEquals(a.Speakers, b.Speakers) && ReferenceEquals(a.Mics, b.Mics);

    public void Dispose() => stop = true;
}
