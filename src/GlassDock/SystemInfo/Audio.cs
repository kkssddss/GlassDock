using System.Runtime.InteropServices;
using GlassDock.Core;

namespace GlassDock.SystemInfo;

public sealed record AudioDevice(string Id, string Name);

/// <summary>
/// Volume, mute and default device for speakers (render) and microphones (capture),
/// through the Windows Core Audio API. Switching the default device uses the
/// IPolicyConfig interface that the Sound control panel itself uses.
/// </summary>
public sealed class Audio
{
    public enum Flow { Render = 0, Capture = 1 }

    readonly IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)CreateEnumerator();

    /// <summary>
    /// A Core Audio device enumerator as a plain COM object. Windows hands out one shared
    /// enumerator per process, so a ComImport class per caller would make .NET wrap it
    /// twice and fail ("cannot cast MMDeviceEnumerator to MMDeviceEnumerator"); callers
    /// cast it to their own interface instead.
    /// </summary>
    internal static object CreateEnumerator() =>
        Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;

    public List<AudioDevice> Devices(Flow flow)
    {
        var list = new List<AudioDevice>();
        try
        {
            if (enumerator.EnumAudioEndpoints((int)flow, DEVICE_STATE_ACTIVE, out var collection) != 0) return list;
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var device) != 0) continue;
                device.GetId(out string id);
                list.Add(new AudioDevice(id, FriendlyName(device) ?? id));
                Marshal.ReleaseComObject(device);
            }
            Marshal.ReleaseComObject(collection);
        }
        catch (Exception e) { Log.Write("audio devices: " + e.Message); }
        return list;
    }

    public string? DefaultId(Flow flow)
    {
        try
        {
            if (enumerator.GetDefaultAudioEndpoint((int)flow, ROLE_MULTIMEDIA, out var device) != 0) return null;
            device.GetId(out string id);
            Marshal.ReleaseComObject(device);
            return id;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Makes the device the default for every role (console, multimedia, communications).</summary>
    public bool SetDefault(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            bool ok = true;
            for (int role = 0; role < 3; role++)
                ok &= policy.SetDefaultEndpoint(id, role) == 0;
            Marshal.ReleaseComObject(policy);
            return ok;
        }
        catch (Exception e) { Log.Write("audio set default: " + e.Message); return false; }
        finally { Invalidate(); }
    }

    /// <summary>Volume 0..1 and mute of the default device; null when there is none.</summary>
    public (float volume, bool muted)? Get(Flow flow)
    {
        var v = Endpoint(flow);
        if (v is null) return null;
        try
        {
            v.GetMasterVolumeLevelScalar(out float level);
            v.GetMute(out bool muted);
            return (level, muted);
        }
        catch (Exception) { Invalidate(); return null; }
    }

    public void SetVolume(Flow flow, float level)
    {
        var v = Endpoint(flow);
        if (v is null) return;
        try
        {
            var ctx = Guid.Empty;
            v.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 1), ref ctx);
            if (level > 0) v.SetMute(false, ref ctx);
        }
        catch (Exception e) { Log.Write("audio volume: " + e.Message); Invalidate(); }
    }

    public void SetMute(Flow flow, bool mute)
    {
        var v = Endpoint(flow);
        if (v is null) return;
        try
        {
            var ctx = Guid.Empty;
            v.SetMute(mute, ref ctx);
        }
        catch (Exception e) { Log.Write("audio mute: " + e.Message); Invalidate(); }
    }

    // Activating the endpoint costs a few milliseconds, so it is kept until the default device changes.
    readonly IAudioEndpointVolume?[] endpoints = new IAudioEndpointVolume?[2];

    IAudioEndpointVolume? Endpoint(Flow flow)
    {
        if (endpoints[(int)flow] is { } cached) return cached;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint((int)flow, ROLE_MULTIMEDIA, out var device) != 0) return null;
            var iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, CLSCTX_ALL, 0, out object o);
            Marshal.ReleaseComObject(device);
            return endpoints[(int)flow] = (IAudioEndpointVolume)o;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Forget cached endpoints (call when the default device changed).</summary>
    public void Invalidate()
    {
        for (int i = 0; i < endpoints.Length; i++)
        {
            if (endpoints[i] is { } e) Marshal.ReleaseComObject(e);
            endpoints[i] = null;
        }
    }

    static string? FriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(STGM_READ, out var store) != 0) return null;
        try
        {
            var key = new PropertyKey { Fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
            if (store.GetValue(ref key, out var value) != 0) return null;
            try { return value.Vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Pointer) : null; }
            finally { PropVariantClear(ref value); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    // ---- interop ----

    const uint DEVICE_STATE_ACTIVE = 1, STGM_READ = 0, CLSCTX_ALL = 0x17;
    const int ROLE_MULTIMEDIA = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey { public Guid Fmtid; public uint Pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public nint Pointer;
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant pv);

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigClient { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint notify);
        [PreserveSig] int UnregisterControlChangeNotify(nint notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Undocumented but stable since Windows 7; only the slot order matters here.</summary>
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(nint a, nint b);
        [PreserveSig] int GetDeviceFormat(nint a, int b, nint c);
        [PreserveSig] int ResetDeviceFormat(nint a);
        [PreserveSig] int SetDeviceFormat(nint a, nint b, nint c);
        [PreserveSig] int GetProcessingPeriod(nint a, int b, nint c, nint d);
        [PreserveSig] int SetProcessingPeriod(nint a, nint b);
        [PreserveSig] int GetShareMode(nint a, nint b);
        [PreserveSig] int SetShareMode(nint a, nint b);
        [PreserveSig] int GetPropertyValue(nint a, nint b, nint c);
        [PreserveSig] int SetPropertyValue(nint a, nint b, nint c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int visible);
    }
}
