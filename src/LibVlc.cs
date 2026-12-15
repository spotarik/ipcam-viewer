// libvlc 3.x: прямі виклики без обгорток. У Windows — libvlc.dll, у macOS — libvlc.dylib (шлях задає програма).
using System;
using System.Runtime.InteropServices;
using System.Text;

static class LibVlc
{
#if XPLAT
    const string Dll = "libvlc"; // .NET сам додає .dll / .dylib; шлях — через NativeLibrary (див. Vlc.Init)
#else
    const string Dll = "libvlc.dll";
#endif
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool SetDllDirectory(string path);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr libvlc_new(int argc, string[] argv);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_release(IntPtr inst);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr libvlc_media_new_location(IntPtr inst, byte[] mrl);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_media_add_option(IntPtr media, byte[] opt);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_media_release(IntPtr media);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int libvlc_media_get_stats(IntPtr media, out MediaStats stats);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr libvlc_media_player_new_from_media(IntPtr media);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_media_player_release(IntPtr mp);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_media_player_set_hwnd(IntPtr mp, IntPtr hwnd);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int libvlc_media_player_play(IntPtr mp);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_media_player_stop(IntPtr mp);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int libvlc_media_player_get_state(IntPtr mp);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_video_set_mouse_input(IntPtr mp, uint on);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_video_set_key_input(IntPtr mp, uint on);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_audio_set_mute(IntPtr mp, int status);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int libvlc_audio_get_track(IntPtr mp);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int libvlc_media_player_set_rate(IntPtr mp, float rate);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern float libvlc_media_player_get_rate(IntPtr mp);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int libvlc_audio_set_track(IntPtr mp, int track);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int libvlc_video_get_size(IntPtr mp, uint num, out uint w, out uint h);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int libvlc_video_take_snapshot(IntPtr mp, uint num, byte[] path, uint w, uint h);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_video_set_crop_geometry(IntPtr mp, byte[] geometry);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_video_set_aspect_ratio(IntPtr mp, byte[] aspect);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_media_player_set_nsobject(IntPtr mp, IntPtr view);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_media_player_set_pause(IntPtr mp, int pause);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern long libvlc_media_player_get_time(IntPtr mp);

    // Кадри у власну пам'ять (для інтерфейсу, що сам малює відео — версія для macOS).
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr LockCb(IntPtr opaque, IntPtr planes);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void UnlockCb(IntPtr opaque, IntPtr picture, IntPtr planes);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DisplayCb(IntPtr opaque, IntPtr picture);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate uint FormatCb(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, IntPtr pitches, IntPtr lines);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void CleanupCb(IntPtr opaque);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_video_set_callbacks(IntPtr mp, LockCb lockCb, UnlockCb unlockCb, DisplayCb displayCb, IntPtr opaque);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void libvlc_video_set_format_callbacks(IntPtr mp, FormatCb setup, CleanupCb cleanup);

    // Відео з власного джерела (записи з карти пам'яті).
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int OpenCb(IntPtr opaque, out IntPtr datap, out ulong sizep);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr ReadCb(IntPtr opaque, IntPtr buf, UIntPtr len);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int SeekCb(IntPtr opaque, ulong offset);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void CloseCb(IntPtr opaque);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr libvlc_media_new_callbacks(IntPtr inst, OpenCb open, ReadCb read, SeekCb seek, CloseCb close, IntPtr opaque);

    [StructLayout(LayoutKind.Sequential)]
    public struct MediaStats
    {
        public int read_bytes; public float input_bitrate; public int demux_read_bytes; public float demux_bitrate;
        public int demux_corrupted, demux_discontinuity, decoded_video, decoded_audio, displayed_pictures, lost_pictures;
        public int played_abuffers, lost_abuffers, sent_packets, sent_bytes; public float send_bitrate;
    }

    public static byte[] Utf8(string s) { return Encoding.UTF8.GetBytes(s + "\0"); }

    // Стани libvlc 3.x
    public const int Opening = 1, Buffering = 2, Playing = 3, Ended = 6, Error = 7;
}

