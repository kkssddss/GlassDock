using GlassDock.Core;
using Microsoft.Win32;

namespace GlassDock.SystemInfo;

/// <summary>
/// Windows Night light, which GlassDock uses for the Mac's True Tone (a gentle, fixed
/// warm white, since a desktop has no ambient light sensor) and Night Shift. It works
/// with HDR on, unlike the monitor's and the GPU's color controls.
///
/// Windows has no API for it. It keeps two small "CloudStore" blobs in the registry,
/// one for on/off and one for the settings. The layout was worked out by the sem-reg
/// project (github.com/enyium/sem-reg-rs):
///   prologue:      43 42 01 00 0A 02 01 00 2A 06 [epoch seconds, VLQ] 2A 2B 0E [body length, VLQ] 43 42 01 [body]
///   state body:    00 [10 00 = on] [D0 0A 02 = switched by hand] C6 14 [FILETIME, VLQ] 00 00 00 00
///   settings body: 00 … CA 1E [end time] 00 [CF 28 Kelvin as zigzag VLQ] CA 32 … 00 [C2 46 01 = preview] 00 00 00 00
/// Windows ignores a write whose epoch isn't newer than the stored one. A new color
/// temperature only takes effect after the preview has been on once in the session,
/// so each change ends with a short preview at that same temperature (it looks exactly
/// like the result, so nothing flickers). Blobs in any other shape are left alone.
/// </summary>
public static class NightLight
{
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\";
    const string StateKey = Root + @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";
    const string SettingsKey = Root + @"default$windows.data.bluelightreduction.settings\windows.data.bluelightreduction.settings";

    public const int MinKelvin = 1200, MaxKelvin = 6500;

    static readonly byte[] Head = [0x43, 0x42, 0x01, 0x00, 0x0A, 0x02, 0x01, 0x00, 0x2A, 0x06];

    // ---------- reading ----------

    /// <summary>Night light on/off, or null when Windows stores it in a shape we don't recognise.</summary>
    public static bool? IsOn() => Read(StateKey) is { } data && Parse(data) is { } blob && StateOn(blob.Body) is bool on ? on : null;

    /// <summary>The color temperature Windows uses when Night light is on (Kelvin), null when unknown.</summary>
    public static int? Kelvin()
    {
        if (Read(SettingsKey) is not { } data || Parse(data) is not { } blob) return null;
        return KelvinOf(blob.Body);
    }

    /// <summary>The temperature in a settings body; without the field Windows uses its default, 4000K.</summary>
    public static int KelvinOf(List<byte> settingsBody) => TemperatureField(settingsBody) is { } f ? f.kelvin : 4000;

    // ---------- applying ----------

    static readonly object gate = new();
    static readonly AutoResetEvent signal = new(false);
    static (bool on, int kelvin)? pending;
    static Thread? worker;
    static volatile bool working;

    /// <summary>True while a change is queued or being written.</summary>
    public static bool Busy { get { lock (gate) return pending is not null || working; } }

    /// <summary>The Mac display options as Night light: True Tone and Night Shift share it, Night Shift's warmth wins.</summary>
    public static void Apply(DisplayLook look) =>
        Apply(look.TrueTone || look.NightShift, look.NightShift ? look.NightShiftKelvin : look.TrueToneKelvin);

    /// <summary>Queues a change; a worker applies only the latest one.</summary>
    public static void Apply(bool on, int kelvin)
    {
        lock (gate)
        {
            pending = (on, Math.Clamp(kelvin, MinKelvin, MaxKelvin));
            worker ??= Start();
        }
        signal.Set();
    }

    static Thread Start()
    {
        var t = new Thread(() =>
        {
            while (signal.WaitOne())
            {
                (bool on, int kelvin)? next;
                lock (gate) { next = pending; pending = null; working = next is not null; }
                if (next is not { } n) continue;
                try { ApplyNow(n.on, n.kelvin); }
                catch (Exception e) { Log.Write("night light: " + e.Message); }
                finally { working = false; }
            }
        }) { IsBackground = true, Name = "night light" };
        t.Start();
        return t;
    }

    static void ApplyNow(bool on, int kelvin)
    {
        if (!on) { WriteState(false); return; }
        if (!WriteState(true)) return;
        // Settings, then a short preview at the same temperature so Windows takes it up.
        if (!WriteSettings(kelvin, preview: true)) return;
        Thread.Sleep(400);
        WriteSettings(kelvin, preview: false);
    }

    static bool WriteState(bool on)
    {
        if (Read(StateKey) is not { } data || Parse(data) is not { } blob) { Log.Write("night light: unknown state shape"); return false; }
        if (WithState(blob, on, DateTime.UtcNow) is not { } updated) { Log.Write("night light: unknown state shape"); return false; }
        return Write(StateKey, updated);
    }

    static bool WriteSettings(int kelvin, bool preview)
    {
        if (Read(SettingsKey) is not { } data || Parse(data) is not { } blob) { Log.Write("night light: unknown settings shape"); return false; }
        if (WithSettings(blob, kelvin, preview, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is not { } updated) { Log.Write("night light: unknown settings shape"); return false; }
        return Write(SettingsKey, updated);
    }

    static byte[]? Read(string key)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            return k?.GetValue("Data") as byte[];
        }
        catch (Exception) { return null; }
    }

    static bool Write(string key, byte[] data)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key, writable: true);
            k?.SetValue("Data", data, RegistryValueKind.Binary);
            return k is not null;
        }
        catch (Exception e) { Log.Write("night light: " + e.Message); return false; }
    }

    // ---------- the blob format (pure, see --nightlight-test) ----------

    public sealed record Blob(ulong Epoch, List<byte> Body);

    public static Blob? Parse(byte[] data)
    {
        if (data.Length < Head.Length + 10 || !data.AsSpan(0, Head.Length).SequenceEqual(Head)) return null;
        int i = Head.Length;
        if (!ReadVlq(data, ref i, out ulong epoch)) return null;
        if (i + 3 > data.Length || data[i] != 0x2A || data[i + 1] != 0x2B || data[i + 2] != 0x0E) return null;
        i += 3;
        if (!ReadVlq(data, ref i, out ulong length)) return null;
        if (i + 3 > data.Length || data[i] != 0x43 || data[i + 1] != 0x42 || data[i + 2] != 0x01) return null;
        i += 3;
        if ((ulong)(data.Length - i) != length) return null;
        var body = data[i..].ToList();
        if (body.Count < 5 || body[0] != 0 || body.Skip(body.Count - 4).Any(b => b != 0)) return null;
        return new Blob(epoch, body);
    }

    public static byte[] Serialize(ulong epoch, List<byte> body)
    {
        var o = new List<byte>(Head);
        WriteVlq(o, epoch);
        o.AddRange([0x2A, 0x2B, 0x0E]);
        WriteVlq(o, (ulong)body.Count);
        o.AddRange([0x43, 0x42, 0x01]);
        o.AddRange(body);
        return o.ToArray();
    }

    /// <summary>On/off from a state body of the exact expected shape, else null.</summary>
    public static bool? StateOn(List<byte> body) => StateShape(body) is { } s ? s.on : null;

    static (bool on, int end)? StateShape(List<byte> b)
    {
        int i = 1;
        bool on = false;
        if (Match(b, i, 0x10, 0x00)) { on = true; i += 2; }
        if (Match(b, i, 0xD0, 0x0A, 0x02)) i += 3;
        if (!Match(b, i, 0xC6, 0x14)) return null;
        i += 2;
        var arr = b.ToArray();
        if (!ReadVlq(arr, ref i, out _)) return null;
        return i + 4 == b.Count ? (on, i) : null;
    }

    /// <summary>The state blob switched on or off by hand at the given time, or null for an unknown shape.</summary>
    public static byte[]? WithState(Blob blob, bool on, DateTime utc)
    {
        if (StateShape(blob.Body) is null) return null;
        var body = new List<byte> { 0x00 };
        if (on) body.AddRange([0x10, 0x00]);
        body.AddRange([0xD0, 0x0A, 0x02, 0xC6, 0x14]);
        WriteVlq(body, (ulong)utc.ToFileTimeUtc());
        body.AddRange([0, 0, 0, 0]);
        return Serialize(NextEpoch(blob.Epoch, new DateTimeOffset(utc).ToUnixTimeSeconds()), body);
    }

    /// <summary>The color temperature field: where it starts and ends in the body, and its value.</summary>
    static (int start, int end, int kelvin)? TemperatureField(List<byte> b)
    {
        for (int i = 1; i + 2 < b.Count; i++)
        {
            if (b[i] != 0xCF || b[i + 1] != 0x28) continue;
            int j = i + 2;
            var arr = b.ToArray();
            if (!ReadVlq(arr, ref j, out ulong zz)) return null;
            long v = (long)(zz >> 1) ^ -(long)(zz & 1);
            return (i, j, (int)v);
        }
        return null;
    }

    /// <summary>
    /// The settings blob with a new color temperature and preview flag, or null for an
    /// unknown shape. Everything else (schedule, times) is kept byte for byte.
    /// </summary>
    public static byte[]? WithSettings(Blob blob, int kelvin, bool preview, long nowUnix)
    {
        var b = new List<byte>(blob.Body);
        // The temperature sits right before the sunset time (CA 32), after a zero.
        if (TemperatureField(b) is { } f)
        {
            if (f.end + 1 >= b.Count || b[f.end] != 0xCA || b[f.end + 1] != 0x32 || b[f.start - 1] != 0x00) return null;
            b.RemoveRange(f.start, f.end - f.start);
        }
        int sunset = -1;
        for (int i = 1; i + 1 < b.Count; i++)
            if (b[i] == 0xCA && b[i + 1] == 0x32 && b[i - 1] == 0x00) { sunset = i; break; }
        if (sunset < 0) return null;
        var field = new List<byte> { 0xCF, 0x28 };
        WriteVlq(field, (ulong)kelvin << 1);   // zigzag of a positive number
        b.InsertRange(sunset, field);

        // The preview flag sits right before the four closing zeros.
        bool hasPreview = b.Count >= 7 && b[^7] == 0xC2 && b[^6] == 0x46 && b[^5] == 0x01;
        if (preview && !hasPreview) b.InsertRange(b.Count - 4, [0xC2, 0x46, 0x01]);
        if (!preview && hasPreview) b.RemoveRange(b.Count - 7, 3);
        return Serialize(NextEpoch(blob.Epoch, nowUnix), b);
    }

    // Windows only takes a value whose epoch is newer than the stored one.
    static ulong NextEpoch(ulong stored, long nowUnix) => Math.Max((ulong)Math.Max(0, nowUnix), stored + 2);

    static bool Match(List<byte> b, int i, params byte[] bytes)
    {
        if (i + bytes.Length > b.Count) return false;
        for (int k = 0; k < bytes.Length; k++) if (b[i + k] != bytes[k]) return false;
        return true;
    }

    static bool ReadVlq(byte[] d, ref int i, out ulong value)
    {
        value = 0;
        for (int shift = 0; i < d.Length && shift < 64; shift += 7)
        {
            byte x = d[i++];
            value |= (ulong)(x & 0x7F) << shift;
            if ((x & 0x80) == 0) return true;
        }
        return false;
    }

    static void WriteVlq(List<byte> o, ulong v)
    {
        do
        {
            byte x = (byte)(v & 0x7F);
            v >>= 7;
            o.Add(v != 0 ? (byte)(x | 0x80) : x);
        } while (v != 0);
    }
}
