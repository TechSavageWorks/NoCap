using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace NoCap.Recording
{
    /// <summary>
    /// Media Foundation start-up (reference counted, like MFStartup itself) and the one-time check for the H.264 and AAC
    /// encoders. Windows 7 Home Premium and later include both; N/KN editions without the Media Feature Pack and Windows
    /// Server without the Media Foundation feature don't, and then only GIF recording is offered.
    /// </summary>
    internal static class MediaFoundation
    {
        private static int _refs;
        private static readonly object Gate = new object();
        private static Availability _cached;

        internal sealed class Availability
        {
            public bool Platform;     // mfplat/mfreadwrite load and MFStartup works
            public bool H264;         // an H.264 encoder MFT is registered
            public bool Aac;          // an AAC encoder MFT is registered
            public string Reason = "";
            public bool CanRecordVideo => Platform && H264;
        }

        /// <summary>Starts Media Foundation; dispose the result to release this reference.</summary>
        public static IDisposable Startup()
        {
            lock (Gate)
            {
                MF.Check(MF.MFStartup(MF.MF_VERSION, MF.MFSTARTUP_FULL), "Starting Media Foundation");
                _refs++;
            }
            return new Releaser();
        }

        private sealed class Releaser : IDisposable
        {
            private int _done;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) != 0) return;
                lock (Gate) { if (_refs > 0) { _refs--; MF.MFShutdown(); } }
            }
        }

        /// <summary>What this Windows can encode. Cached after the first call; safe from any thread.</summary>
        public static Availability Check(bool refresh = false)
        {
            if (_cached != null && !refresh) return _cached;
            var a = new Availability();
            try
            {
                using (Startup())
                {
                    a.Platform = true;
                    a.H264 = CountEncoders(MF.MFT_CATEGORY_VIDEO_ENCODER, MF.MFMediaType_Video, MF.MFVideoFormat_H264) > 0;
                    a.Aac = CountEncoders(MF.MFT_CATEGORY_AUDIO_ENCODER, MF.MFMediaType_Audio, MF.MFAudioFormat_AAC) > 0;
                }
                if (!a.H264) a.Reason = "Windows doesn't have its H.264 video encoder on this PC.";
                else if (!a.Aac) a.Reason = "Windows doesn't have its AAC audio encoder on this PC, so videos are recorded without sound.";
            }
            catch (DllNotFoundException) { a.Reason = "Windows Media Foundation isn't installed on this PC."; }
            catch (EntryPointNotFoundException) { a.Reason = "This Windows has an incomplete Media Foundation."; }
            catch (Exception ex) { a.Reason = "Windows Media Foundation didn't start (" + ex.Message + ")."; }
            if (!string.IsNullOrEmpty(a.Reason)) Log.Info("Recording: " + a.Reason);
            _cached = a;
            return a;
        }

        private static int CountEncoders(Guid category, Guid major, Guid subtype)
        {
            var output = new MftRegisterTypeInfo { guidMajorType = major, guidSubtype = subtype };
            int flags = MF.MFT_ENUM_FLAG_SYNCMFT | MF.MFT_ENUM_FLAG_ASYNCMFT | MF.MFT_ENUM_FLAG_HARDWARE | MF.MFT_ENUM_FLAG_LOCALMFT | MF.MFT_ENUM_FLAG_SORTANDFILTER;
            int hr = MF.MFTEnumEx(category, flags, IntPtr.Zero, ref output, out IntPtr array, out int count);
            if (hr < 0) return 0;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    IntPtr activate = Marshal.ReadIntPtr(array, i * IntPtr.Size);
                    if (activate != IntPtr.Zero) Marshal.Release(activate);
                }
            }
            finally { if (array != IntPtr.Zero) Marshal.FreeCoTaskMem(array); }
            return count;
        }

        /// <summary>Encoder size limit: the Windows 7 H.264 encoder stops at 1920 x 1088, later ones at 4096 x 2304.</summary>
        public static void MaxVideoSize(out int width, out int height)
        {
            var v = Environment.OSVersion.Version;
            bool win7 = v.Major < 6 || (v.Major == 6 && v.Minor < 2);
            width = win7 ? 1920 : 4096;
            height = win7 ? 1088 : 2304;
        }
    }
}
