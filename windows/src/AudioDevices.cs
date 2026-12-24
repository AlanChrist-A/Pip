using System;
using System.Runtime.InteropServices;

namespace DeskPip
{
    // Which sound device Windows uses by default. Changing it is what the Sound control panel does; there is no
    // documented call for it, so a failure is always survivable: callers fall back.
    public static class AudioDevices
    {
        public const int Render = 0, Capture = 1;                       // which way the sound goes
        public const int Console = 0, Multimedia = 1, Communications = 2;

        [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Id; public int Pid; }
        [StructLayout(LayoutKind.Sequential)] struct PropVar { public short Type, A, B, C; public IntPtr P, Q; }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Enumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int states, out ICollection list);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice dev);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICollection { [PreserveSig] int GetCount(out int n); [PreserveSig] int Item(int i, out IDevice dev); }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, out IntPtr o);
            [PreserveSig] int OpenPropertyStore(int access, out IStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IStore { [PreserveSig] int GetCount(out int n); [PreserveSig] int GetAt(int i, out PropKey k); [PreserveSig] int GetValue(ref PropKey k, out PropVar v); }
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVar v);

        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] class PolicyClient { }
        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicy
        {
            void S0(); void S1(); void S2(); void S3(); void S4(); void S5(); void S6(); void S7(); void S8(); void S9();
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        }

        // The device's id, or null when there is none.
        public static string Default(int flow, int role)
        {
            try
            {
                IDevice d; string id;
                return ((IEnumerator)new Enumerator()).GetDefaultAudioEndpoint(flow, role, out d) == 0 && d.GetId(out id) == 0 ? id : null;
            }
            catch (COMException) { return null; }
        }

        public static string Find(int flow, string namePart)
        {
            try
            {
                ICollection all; int n;
                if (((IEnumerator)new Enumerator()).EnumAudioEndpoints(flow, 1, out all) != 0 || all.GetCount(out n) != 0) return null;
                for (int i = 0; i < n; i++)
                {
                    IDevice d; IStore s; string id;
                    if (all.Item(i, out d) != 0 || d.OpenPropertyStore(0, out s) != 0) continue;
                    var key = new PropKey { Id = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Pid = 14 };      // friendly name
                    PropVar v;
                    if (s.GetValue(ref key, out v) != 0) continue;
                    string name = v.Type == 31 ? Marshal.PtrToStringUni(v.P) : "";
                    PropVariantClear(ref v);
                    if (name.IndexOf(namePart, StringComparison.OrdinalIgnoreCase) >= 0 && d.GetId(out id) == 0) return id;
                }
            }
            catch (COMException) { }
            return null;
        }

        public static bool SetDefault(string id, int role)
        {
            try { return id != null && ((IPolicy)new PolicyClient()).SetDefaultEndpoint(id, role) == 0; }
            catch (COMException) { return false; }
            catch (InvalidCastException) { return false; }
        }
    }
}
