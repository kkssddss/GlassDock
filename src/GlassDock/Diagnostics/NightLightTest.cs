using System.Text;
using GlassDock.SystemInfo;

namespace GlassDock.Diagnostics;

/// <summary>
/// Checks the Night light blob code against known blobs (this PC's, and the sem-reg
/// project's worked example), and reports the current Night light state. Reads only:
/// nothing is written to the registry.
///
/// Usage: GlassDock.exe --nightlight-test out.txt
/// </summary>
public static class NightLightTest
{
    // Taken from this PC (2026-11-26): settings never changed (no strength field), Night light off.
    const string Settings = "43 42 01 00 0A 02 01 00 2A 06 BA A9 BE B9 06 2A 2B 0E 15 43 42 01 00 CA 14 0E 15 00 CA 1E 0E 07 00 CA 32 00 CA 3C 00 00 00 00 00";
    const string State = "43 42 01 00 0A 02 01 00 2A 06 91 8B F6 C9 06 2A 2B 0E 13 43 42 01 00 D0 0A 02 C6 14 CD C3 A5 F4 CC 88 9B EE 01 00 00 00 00";
    // sem-reg's layout for the same settings at 2000K: the field goes between the zero and CA 32.
    const string Body2000 = "00 CA 14 0E 15 00 CA 1E 0E 07 00 CF 28 A0 1F CA 32 00 CA 3C 00 00 00 00 00";

    public static int Run(string outputPath)
    {
        var log = new StringBuilder();
        int failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            log.AppendLine($"{(ok ? "ok  " : "FAIL")} {name}{(detail.Length > 0 ? ": " + detail : "")}");
            if (!ok) failures++;
        }
        try
        {
            var settings = NightLight.Parse(Bytes(Settings));
            Check("parse settings", settings is { Epoch: 1731171514, Body.Count: 21 }, settings is null ? "null" : $"epoch {settings.Epoch}, body {settings.Body.Count}");
            Check("round trip settings", settings is not null && Hex(NightLight.Serialize(settings.Epoch, settings.Body)) == Settings);
            Check("default temperature", settings is not null && NightLight.KelvinOf(settings.Body) == 4000);

            var at2000 = NightLight.Parse(NightLight.WithSettings(settings!, 2000, preview: false, nowUnix: 0)!);
            Check("2000K matches sem-reg", at2000 is not null && Hex(at2000.Body) == Body2000, at2000 is null ? "null" : Hex(at2000.Body));
            Check("epoch moves forward", at2000 is not null && at2000.Epoch == settings!.Epoch + 2, $"{at2000?.Epoch}");

            var preview = NightLight.Parse(NightLight.WithSettings(at2000!, 5700, preview: true, nowUnix: 1800000000)!);
            Check("5700K with preview", preview is not null && NightLight.KelvinOf(preview.Body) == 5700 && Hex(preview.Body).EndsWith("CA 3C 00 C2 46 01 00 00 00 00"), preview is null ? "null" : Hex(preview.Body));
            Check("epoch takes the clock", preview?.Epoch == 1800000000);
            var done = NightLight.Parse(NightLight.WithSettings(preview!, 5700, preview: false, nowUnix: 0)!);
            Check("preview off, one field", done is not null && Hex(done.Body) == "00 CA 14 0E 15 00 CA 1E 0E 07 00 CF 28 88 59 CA 32 00 CA 3C 00 00 00 00 00", done is null ? "null" : Hex(done.Body));

            var state = NightLight.Parse(Bytes(State));
            Check("parse state", state is not null && NightLight.StateOn(state.Body) == false);
            Check("round trip state", state is not null && Hex(NightLight.Serialize(state.Epoch, state.Body)) == State);
            var when = new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);
            var on = NightLight.Parse(NightLight.WithState(state!, true, when)!);
            Check("state on", on is not null && NightLight.StateOn(on.Body) == true && Hex(on.Body).StartsWith("00 10 00 D0 0A 02 C6 14"), on is null ? "null" : Hex(on.Body));
            var off = NightLight.Parse(NightLight.WithState(on!, false, when)!);
            Check("state off", off is not null && NightLight.StateOn(off.Body) == false && off.Epoch > on!.Epoch, off is null ? "null" : Hex(off.Body));

            Check("unknown shape refused", NightLight.Parse(Bytes("43 42 01 00 0A 02 01 00 2A 06 01 2A 2B 0E 06 43 42 01 00 99 00 00 00 00")) is not { } odd || NightLight.StateOn(odd.Body) is null);

            log.AppendLine($"this PC now: night light {NightLight.IsOn()?.ToString() ?? "unknown"}, {NightLight.Kelvin()?.ToString() ?? "unknown"}K");
            log.AppendLine(failures == 0 ? "all passed" : $"{failures} failed");
            return failures == 0 ? 0 : 1;
        }
        catch (Exception e)
        {
            log.AppendLine(e.ToString());
            return 1;
        }
        finally
        {
            File.WriteAllText(outputPath, log.ToString());
        }
    }

    static byte[] Bytes(string hex) => hex.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => Convert.ToByte(h, 16)).ToArray();
    static string Hex(IEnumerable<byte> bytes) => string.Join(" ", bytes.Select(b => b.ToString("X2")));
}
