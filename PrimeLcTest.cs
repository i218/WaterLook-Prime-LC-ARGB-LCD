// Тест протокола экрана Prime LC (0B05:1BBE): запись выходных отчётов WriteFile, как HidSharp, и чтение ответов.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public sealed class PrimeLc : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid g; public int Flags; public IntPtr Reserved; }
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_FlushQueue(SafeFileHandle h);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, string e, IntPtr w, int f);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int req, IntPtr info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, byte[] b, int n, IntPtr w, ref NativeOverlapped o);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, IntPtr b, int n, IntPtr r, ref NativeOverlapped o);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(SafeFileHandle h, ref NativeOverlapped o, out int n, bool wait);
    [DllImport("kernel32.dll")] static extern bool CancelIo(SafeFileHandle h);

    readonly SafeFileHandle h;
    public readonly string Path;

    public static string FindPath()
    {
        Guid g; HidD_GetHidGuid(out g);
        IntPtr set = SetupDiGetClassDevs(ref g, null, IntPtr.Zero, 0x12);
        try
        {
            var d = new SP_DEVICE_INTERFACE_DATA(); d.cbSize = Marshal.SizeOf(d);
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d); i++)
            {
                int req; SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                IntPtr buf = Marshal.AllocHGlobal(req);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref d, buf, req, out req, IntPtr.Zero)) continue;
                    string p = Marshal.PtrToStringUni(buf + 4);
                    if (p.IndexOf("vid_0b05&pid_1bbe", StringComparison.OrdinalIgnoreCase) >= 0) return p;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return null;
    }

    public PrimeLc()
    {
        Path = FindPath();
        if (Path == null) throw new Exception("PRIME LC LCD (0B05:1BBE) не найдена");
        h = CreateFile(Path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (h.IsInvalid) throw new Win32Exception();
    }

    public static byte[] Packet(byte cmd, params byte[] data)
    {
        var p = new byte[5 + data.Length];
        p[0] = 0x2C; p[1] = cmd; p[2] = 0x01; p[3] = (byte)data.Length;
        Array.Copy(data, 0, p, 4, data.Length);
        int sum = 0; for (int i = 0; i < p.Length - 1; i++) sum += p[i];
        p[p.Length - 1] = (byte)sum;
        return p;
    }

    public static byte[] Metrics(int source, double temp, double load, int mhz)
    {
        int t = (int)temp, l = (int)load;
        return Packet(0x20, (byte)source, (byte)t, (byte)((temp - t) * 10 + 0.5), (byte)l, (byte)((load - l) * 10 + 0.5), (byte)(mhz >> 8), (byte)mhz);
    }

    public void Flush() { HidD_FlushQueue(h); }

    public void Write(byte[] packet)
    {
        var r = new byte[65];
        Array.Copy(packet, 0, r, 1, packet.Length);
        var o = new NativeOverlapped();
        using (var ev = new ManualResetEvent(false))
        {
            o.EventHandle = ev.SafeWaitHandle.DangerousGetHandle();
            int n;
            if (!WriteFile(h, r, r.Length, IntPtr.Zero, ref o) && Marshal.GetLastWin32Error() != 997) throw new Win32Exception();
            if (!ev.WaitOne(1000)) { CancelIo(h); GetOverlappedResult(h, ref o, out n, true); throw new TimeoutException("запись не завершилась за 1 с"); }
            if (!GetOverlappedResult(h, ref o, out n, false)) throw new Win32Exception();
        }
    }

    public byte[] Read(int timeoutMs)
    {
        IntPtr buf = Marshal.AllocHGlobal(65);
        try
        {
            var o = new NativeOverlapped();
            using (var ev = new ManualResetEvent(false))
            {
                o.EventHandle = ev.SafeWaitHandle.DangerousGetHandle();
                int n;
                if (!ReadFile(h, buf, 65, IntPtr.Zero, ref o) && Marshal.GetLastWin32Error() != 997) throw new Win32Exception();
                if (!ev.WaitOne(timeoutMs)) { CancelIo(h); GetOverlappedResult(h, ref o, out n, true); return null; }
                if (!GetOverlappedResult(h, ref o, out n, false)) throw new Win32Exception();
                var r = new byte[n]; Marshal.Copy(buf, r, 0, n); return r;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public static string Hex(byte[] b, int max)
    {
        if (b == null) return "(нет ответа)";
        int last = b.Length - 1; while (last > 0 && b[last] == 0) last--;
        var sb = new StringBuilder();
        for (int i = 0; i <= Math.Min(last, max - 1); i++) sb.Append(b[i].ToString("X2")).Append(' ');
        return sb.ToString().TrimEnd() + (last + 1 < b.Length ? " (далее нули)" : "");
    }

    public void Dispose() { h.Dispose(); }
}
