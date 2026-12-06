using System;
using System.Runtime.InteropServices;

namespace LiquidDock.Services;

public sealed class AudioVolumeService
{
    private const int eRender = 0;
    private const int eMultimedia = 1;
    private const int CLSCTX_ALL = 23;

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int NotImpl1();
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    private IAudioEndpointVolume? GetVolumeEndpoint()
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out IMMDevice device) != 0 || device == null)
                return null;

            Guid iid = typeof(IAudioEndpointVolume).GUID;
            if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object epObj) != 0)
                return null;

            return epObj as IAudioEndpointVolume;
        }
        catch
        {
            return null;
        }
    }

    public (float Volume, bool Muted) GetMasterState()
    {
        var ep = GetVolumeEndpoint();
        if (ep == null) return (0.5f, false);
        try
        {
            ep.GetMasterVolumeLevelScalar(out float vol);
            ep.GetMute(out bool muted);
            return (Math.Clamp(vol, 0f, 1f), muted);
        }
        catch
        {
            return (0.5f, false);
        }
    }

    public void SetMasterVolume(float volume01)
    {
        var ep = GetVolumeEndpoint();
        if (ep == null) return;
        try
        {
            Guid ctx = Guid.Empty;
            ep.SetMasterVolumeLevelScalar(Math.Clamp(volume01, 0f, 1f), ref ctx);
        }
        catch { }
    }

    public void SetMute(bool muted)
    {
        var ep = GetVolumeEndpoint();
        if (ep == null) return;
        try
        {
            Guid ctx = Guid.Empty;
            ep.SetMute(muted, ref ctx);
        }
        catch { }
    }
}
