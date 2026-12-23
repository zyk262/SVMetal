using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SVMetalManager.Services
{
    public class CoreAudioLiveInfo
    {
        public bool Available { get; set; }
        public string DefaultRenderName { get; set; } = "不可用";
        public string DefaultRenderMixFormat { get; set; } = "不可用";
        public double DefaultRenderVolumePct { get; set; }
        public bool DefaultRenderMuted { get; set; }
        public float DefaultRenderPeak { get; set; }

        public bool QemuRenderSessionFound { get; set; }
        public string QemuRenderState { get; set; } = "无会话";
        public double QemuRenderVolumePct { get; set; }
        public bool QemuRenderMuted { get; set; }
        public float QemuRenderPeak { get; set; }

        public bool QemuCaptureSessionFound { get; set; }
        public string QemuCaptureState { get; set; } = "无会话";
        public string QemuCaptureEndpointName { get; set; } = "";
        public bool QemuCaptureBtHfpRisk { get; set; }

        public string DefaultCaptureName { get; set; } = "未检测到默认录音设备";
        public string DefaultCaptureMixFormat { get; set; } = "不可用";
        public double DefaultCaptureVolumePct { get; set; }
        public bool DefaultCaptureMuted { get; set; }
        public float DefaultCapturePeak { get; set; }
        public bool MicPrivacyAllowed { get; set; } = true;
    }

    public static class CoreAudioProbe
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorCom { }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        }

        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            int GetCount(out uint pcDevices);
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            int GetState(out int pdwState);
        }

        [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            int GetCount(out uint cProps);
            int GetAt(uint iProp, out PROPERTYKEY pkey);
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p1; public IntPtr p2; }

        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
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
            int SetMute(bool bMute, ref Guid pguidEventContext);
            int GetMute(out bool pbMute);
        }

        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
            int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
            int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            int GetCount(out int SessionCount);
            int GetSession(int SessionCount, out IAudioSessionControl Session);
        }

        [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl { int GetState(out int pRetVal); }

        [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            int GetState(out int pRetVal);
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            int GetGroupingParam(out Guid pRetVal);
            int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            int RegisterAudioSessionNotification(IntPtr NewNotifications);
            int UnregisterAudioSessionNotification(IntPtr NewNotifications);
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int GetProcessId(out uint pRetVal);
            int IsSystemSoundsSession();
        }

        [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            int SetMasterVolume(float fLevel, ref Guid EventContext);
            int GetMasterVolume(out float pfLevel);
            int SetMute(bool bMute, ref Guid EventContext);
            int GetMute(out bool pbMute);
        }

        [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation { int GetPeakValue(out float pfPeak); }

        [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            int Initialize(int ShareMode, int StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr AudioSessionGuid);
            int GetBufferSize(out uint pNumBufferFrames);
            int GetStreamLatency(out long phnsLatency);
            int GetCurrentPadding(out uint pNumPaddingFrames);
            int IsFormatSupported(int ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            int GetMixFormat(out IntPtr ppDeviceFormat);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        public static CoreAudioLiveInfo Probe(int qemuPid)
        {
            var info = new CoreAudioLiveInfo();
            try
            {
                var enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
                var pkName = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
                var iidVol = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
                var iidSm = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
                var iidAc = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
                var iidMeter = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");

                // 1. Default Render endpoint
                if (enumerator.GetDefaultAudioEndpoint(0, 0, out IMMDevice defRender) == 0 && defRender != null)
                {
                    info.Available = true;
                    info.DefaultRenderName = ReadFriendlyName(defRender, pkName);
                    if (defRender.Activate(ref iidVol, 23, IntPtr.Zero, out object vo) == 0 && vo != null)
                    {
                        var ev = (IAudioEndpointVolume)vo;
                        ev.GetMasterVolumeLevelScalar(out float v);
                        ev.GetMute(out bool m);
                        info.DefaultRenderVolumePct = Math.Round(v * 100.0, 1);
                        info.DefaultRenderMuted = m;
                    }
                    if (defRender.Activate(ref iidAc, 23, IntPtr.Zero, out object aco) == 0 && aco != null)
                    {
                        if (((IAudioClient)aco).GetMixFormat(out IntPtr pFmt) == 0 && pFmt != IntPtr.Zero)
                        {
                            var wf = (WAVEFORMATEX)Marshal.PtrToStructure(pFmt, typeof(WAVEFORMATEX));
                            info.DefaultRenderMixFormat = $"{wf.nSamplesPerSec} Hz / {wf.nChannels} ch / {wf.wBitsPerSample} bit";
                            Marshal.FreeCoTaskMem(pFmt);
                        }
                    }
                    if (defRender.Activate(ref iidMeter, 23, IntPtr.Zero, out object mo) == 0 && mo != null)
                    {
                        ((IAudioMeterInformation)mo).GetPeakValue(out float pk);
                        info.DefaultRenderPeak = pk;
                    }
                }

                // 1b. Default Capture (Microphone) endpoint & Windows mic privacy consent (read-only)
                info.MicPrivacyAllowed = ReadWindowsMicPrivacyAllowed();
                if (enumerator.GetDefaultAudioEndpoint(1, 0, out IMMDevice defCap) == 0 && defCap != null)
                {
                    info.Available = true;
                    info.DefaultCaptureName = ReadFriendlyName(defCap, pkName);
                    if (defCap.Activate(ref iidVol, 23, IntPtr.Zero, out object cvo) == 0 && cvo != null)
                    {
                        var cev = (IAudioEndpointVolume)cvo;
                        cev.GetMasterVolumeLevelScalar(out float cv);
                        cev.GetMute(out bool cm);
                        info.DefaultCaptureVolumePct = Math.Round(cv * 100.0, 1);
                        info.DefaultCaptureMuted = cm;
                    }
                    if (defCap.Activate(ref iidAc, 23, IntPtr.Zero, out object caco) == 0 && caco != null)
                    {
                        if (((IAudioClient)caco).GetMixFormat(out IntPtr pCFmt) == 0 && pCFmt != IntPtr.Zero)
                        {
                            var cwf = (WAVEFORMATEX)Marshal.PtrToStructure(pCFmt, typeof(WAVEFORMATEX));
                            info.DefaultCaptureMixFormat = $"{cwf.nSamplesPerSec} Hz / {cwf.nChannels} ch / {cwf.wBitsPerSample} bit";
                            Marshal.FreeCoTaskMem(pCFmt);
                        }
                    }
                    if (defCap.Activate(ref iidMeter, 23, IntPtr.Zero, out object cmo) == 0 && cmo != null)
                    {
                        ((IAudioMeterInformation)cmo).GetPeakValue(out float cpk);
                        info.DefaultCapturePeak = cpk;
                    }
                }

                // 2. Scan active Render & Capture sessions for QEMU PID
                if (qemuPid > 0)
                {
                    for (int flow = 0; flow < 2; flow++)
                    {
                        if (enumerator.EnumAudioEndpoints(flow, 1, out IMMDeviceCollection coll) != 0 || coll == null) continue;
                        coll.GetCount(out uint count);
                        for (uint i = 0; i < count; i++)
                        {
                            coll.Item(i, out IMMDevice dev);
                            if (dev == null) continue;
                            string epName = ReadFriendlyName(dev, pkName);
                            int mixSr = 0, mixCh = 0;
                            if (flow == 1 && dev.Activate(ref iidAc, 23, IntPtr.Zero, out object aco) == 0 && aco != null)
                            {
                                if (((IAudioClient)aco).GetMixFormat(out IntPtr pFmt) == 0 && pFmt != IntPtr.Zero)
                                {
                                    var wf = (WAVEFORMATEX)Marshal.PtrToStructure(pFmt, typeof(WAVEFORMATEX));
                                    mixSr = (int)wf.nSamplesPerSec;
                                    mixCh = wf.nChannels;
                                    Marshal.FreeCoTaskMem(pFmt);
                                }
                            }
                            if (dev.Activate(ref iidSm, 23, IntPtr.Zero, out object smo) != 0 || smo == null) continue;
                            if (((IAudioSessionManager2)smo).GetSessionEnumerator(out IAudioSessionEnumerator se) != 0 || se == null) continue;
                            se.GetCount(out int sc);
                            for (int s = 0; s < sc; s++)
                            {
                                se.GetSession(s, out IAudioSessionControl ctrl);
                                var c2 = ctrl as IAudioSessionControl2;
                                if (c2 == null) continue;
                                c2.GetProcessId(out uint pid);
                                if ((int)pid != qemuPid) continue;
                                c2.GetState(out int state);
                                string stStr = state == 1 ? "Active" : (state == 0 ? "Inactive" : "Expired");
                                if (flow == 0)
                                {
                                    info.QemuRenderSessionFound = true;
                                    info.QemuRenderState = stStr;
                                    var sav = ctrl as ISimpleAudioVolume;
                                    if (sav != null)
                                    {
                                        sav.GetMasterVolume(out float sv);
                                        sav.GetMute(out bool sm);
                                        info.QemuRenderVolumePct = Math.Round(sv * 100.0, 1);
                                        info.QemuRenderMuted = sm;
                                    }
                                    var smeter = ctrl as IAudioMeterInformation;
                                    if (smeter != null)
                                    {
                                        smeter.GetPeakValue(out float spk);
                                        info.QemuRenderPeak = spk;
                                    }
                                }
                                else
                                {
                                    info.QemuCaptureSessionFound = true;
                                    info.QemuCaptureState = stStr;
                                    info.QemuCaptureEndpointName = epName;
                                    if (state == 1 && mixSr > 0 && mixSr <= 16000 && mixCh == 1)
                                        info.QemuCaptureBtHfpRisk = true;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return info;
        }

        private static bool ReadWindowsMicPrivacyAllowed()
        {
            try
            {
                using (var k1 = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone"))
                {
                    if (k1 != null && string.Equals(k1.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                using (var k2 = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\NonPackaged"))
                {
                    if (k2 != null && string.Equals(k2.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase))
                        return false;
                }
            }
            catch { }
            return true;
        }

        private static string ReadFriendlyName(IMMDevice dev, PROPERTYKEY pkName)
        {
            try
            {
                if (dev.OpenPropertyStore(0, out IPropertyStore ps) == 0 && ps != null)
                {
                    if (ps.GetValue(ref pkName, out PROPVARIANT pv) == 0 && pv.p1 != IntPtr.Zero)
                        return Marshal.PtrToStringUni(pv.p1) ?? "(unknown)";
                }
            }
            catch { }
            return "(unknown)";
        }
    }
}
