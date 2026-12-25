using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeskPip
{
    // Windows' per-app sound: which apps are playing, how loud, and a recording of one app alone.
    public static class AppSound
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Enumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int states, out ICollection list); }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICollection { [PreserveSig] int GetCount(out int n); [PreserveSig] int Item(int i, out IDevice dev); }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice { [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IManager { void S0(); void S1(); [PreserveSig] int GetSessionEnumerator(out ISessions s); }
        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISessions { [PreserveSig] int GetCount(out int n); [PreserveSig] int GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object s); }
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IControl
        {
            [PreserveSig] int GetState(out int state);
            void S1(); void S2(); void S3(); void S4(); void S5(); void S6(); void S7(); void S8(); void S9(); void S10();
            [PreserveSig] int GetProcessId(out uint pid);
            [PreserveSig] int IsSystemSounds();
        }
        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IVolume { [PreserveSig] int Set(float v, ref Guid why); [PreserveSig] int Get(out float v); [PreserveSig] int SetMute(int on, ref Guid why); [PreserveSig] int GetMute(out int on); }

        public sealed class Session
        {
            internal object Com;
            public uint Pid;
            public bool Playing;
            public float Volume
            {
                get { float v; return ((IVolume)Com).Get(out v) == 0 ? v : 1f; }
                set { var g = Guid.Empty; ((IVolume)Com).Set(value, ref g); }
            }
            public bool Mute { set { var g = Guid.Empty; ((IVolume)Com).SetMute(value ? 1 : 0, ref g); } }
        }

        // Every app with a sound session, on every output.
        public static List<Session> All()
        {
            var r = new List<Session>();
            try
            {
                ICollection devs; int n;
                if (((IEnumerator)new Enumerator()).EnumAudioEndpoints(0, 1, out devs) != 0 || devs.GetCount(out n) != 0) return r;
                for (int i = 0; i < n; i++)
                {
                    IDevice d; object o; ISessions list; int c;
                    var iid = typeof(IManager).GUID;
                    if (devs.Item(i, out d) != 0 || d.Activate(ref iid, 23, IntPtr.Zero, out o) != 0 || ((IManager)o).GetSessionEnumerator(out list) != 0 || list.GetCount(out c) != 0) continue;
                    for (int j = 0; j < c; j++)
                    {
                        object s; int state; uint pid;
                        if (list.GetSession(j, out s) != 0) continue;
                        var k = (IControl)s;
                        if (k.IsSystemSounds() == 0 || k.GetState(out state) != 0 || state == 2) continue;
                        k.GetProcessId(out pid);
                        if (pid != 0) r.Add(new Session { Com = s, Pid = pid, Playing = state == 1 });
                    }
                }
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            return r;
        }

        // ------------------------------------------------------------- recording one app (Windows 10 2004 and later)
        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IClient
        {
            [PreserveSig] int Initialize(int share, uint flags, long buffer, long period, ref Format f, IntPtr session);
            void S1(); void S2(); void S3(); void S4(); void S5(); void S6();
            [PreserveSig] int Start(); [PreserveSig] int Stop(); void S9();
            [PreserveSig] int SetEventHandle(IntPtr h);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }
        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICapture { [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, IntPtr a, IntPtr b); [PreserveSig] int ReleaseBuffer(int frames); [PreserveSig] int GetNextPacketSize(out int frames); }
        [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IOperation { [PreserveSig] int GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
        [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDone { void ActivateCompleted(IOperation op); }
        [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAgile { }
        sealed class Done : IDone, IAgile
        {
            public readonly ManualResetEvent Ready = new ManualResetEvent(false);
            public void ActivateCompleted(IOperation op) { Ready.Set(); }
        }
        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct Format { public short Tag, Channels; public int Rate, BytesPerSec; public short Align, Bits, Size; }
        [StructLayout(LayoutKind.Sequential)] struct Blob { public short Type, A, B, C; public int Size; public IntPtr Data; }
        [DllImport("mmdevapi.dll", CharSet = CharSet.Unicode)] static extern int ActivateAudioInterfaceAsync(string path, ref Guid iid, ref Blob p, IDone done, out IOperation op);

        // Calls back with 48 kHz stereo float sound until stop is set. Blocks. False when Windows refuses.
        public static bool Record(uint pid, WaitHandle stop, Action<float[]> heard)
        {
            IntPtr p = Marshal.AllocHGlobal(12);
            try
            {
                Marshal.WriteInt32(p, 0, 1); Marshal.WriteInt32(p, 4, (int)pid); Marshal.WriteInt32(p, 8, 0);      // this process and its children
                var blob = new Blob { Type = 65, Size = 12, Data = p };
                var iid = typeof(IClient).GUID; var done = new Done(); IOperation op; int hr; object o;
                if (ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, ref blob, done, out op) != 0 || !done.Ready.WaitOne(3000)) return false;
                if (op.GetActivateResult(out hr, out o) != 0 || hr != 0) return false;
                var c = (IClient)o;
                var f = new Format { Tag = 3, Channels = 2, Rate = 48000, BytesPerSec = 384000, Align = 8, Bits = 32 };
                if (c.Initialize(0, 0x88060000, 200000, 0, ref f, IntPtr.Zero) != 0) return false;
                using (var tick = new AutoResetEvent(false))
                {
                    object s; var want = typeof(ICapture).GUID;
                    if (c.SetEventHandle(tick.SafeWaitHandle.DangerousGetHandle()) != 0 || c.GetService(ref want, out s) != 0 || c.Start() != 0) return false;
                    var cap = (ICapture)s;
                    var any = new WaitHandle[] { stop, tick };
                    while (WaitHandle.WaitAny(any, 500) != 0)
                    {
                        int n, flags; IntPtr d;
                        while (cap.GetNextPacketSize(out n) == 0 && n > 0 && cap.GetBuffer(out d, out n, out flags, IntPtr.Zero, IntPtr.Zero) == 0)
                        {
                            var x = new float[n * 2];
                            if ((flags & 2) == 0) Marshal.Copy(d, x, 0, x.Length);
                            cap.ReleaseBuffer(n);
                            heard(x);
                        }
                    }
                    c.Stop();
                }
                return true;
            }
            catch (COMException) { return false; }
            catch (InvalidCastException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            finally { Marshal.FreeHGlobal(p); }
        }
    }
}
