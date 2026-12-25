// Источники данных для экрана: загрузка и частота CPU — счётчики Windows, видеокарта NVIDIA — NVML
// (nvml.dll ставится с драйвером), температура CPU — драйвер PawnIO (ставится отдельно, нужны права администратора)
// или регистр ASUS WMI на платах, где он работает. Других драйверов программа не использует. C# 5.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace WaterLook
{
    public class Reading
    {
        public double? Temp, Load;
        public int? Mhz;
    }

    // ===================================================================== CPU: загрузка и частота
    public sealed class CpuCounters : IDisposable
    {
        PerformanceCounter utility, performance;
        readonly int baseMhz;
        public string Error = "";

        public CpuCounters()
        {
            baseMhz = ReadBaseMhz();
            try
            {
                // «% Processor Utility» и «% Processor Performance» — то же, что показывает диспетчер задач
                utility = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true);
                performance = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                utility.NextValue(); performance.NextValue();   // первое значение всегда 0
            }
            catch (Exception ex) { Error = L.T("Счётчики CPU недоступны: ", "CPU counters unavailable: ") + ex.Message; Dispose(); }
        }

        static int ReadBaseMhz()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    object v = k == null ? null : k.GetValue("~MHz");
                    if (v is int && (int)v > 0) return (int)v;
                }
            }
            catch { }
            return 0;
        }

        public void Read(Reading r)
        {
            if (utility == null) return;
            try
            {
                r.Load = Math.Max(0, Math.Min(100, utility.NextValue()));
                if (baseMhz > 0) r.Mhz = (int)Math.Round(baseMhz * performance.NextValue() / 100.0);
            }
            catch (Exception ex) { Error = L.T("Счётчики CPU: ", "CPU counters: ") + ex.Message; }
        }

        public void Dispose()
        {
            if (utility != null) { utility.Dispose(); utility = null; }
            if (performance != null) { performance.Dispose(); performance = null; }
        }
    }

    // ===================================================================== CPU: температура через ASUS WMI
    /// <summary>
    /// Читает один регистр через BIOS-метод ASUS WMI (класс ASUSManagement в root\wmi):
    /// «ec:0xNN» — RDEC (байт встроенного контроллера), «hwm:B:0xNN» — RHWM (байт аппаратного монитора, банк B).
    /// Методы только читают. Без прав администратора Windows запрос отклоняет.
    /// </summary>
    public sealed class AsusWmiTemp
    {
        readonly string method;
        readonly int bank, index;
        ManagementObject asus;
        public readonly string Spec;
        public string Error = "";

        AsusWmiTemp(string spec, string method, int bank, int index) { Spec = spec; this.method = method; this.bank = bank; this.index = index; }

        /// <summary>Разобрать «ec:0x3D» или «hwm:1:0x2C»; null — пусто или ошибка формата.</summary>
        public static AsusWmiTemp Parse(string spec, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(spec)) return null;
            string[] p = spec.Trim().ToLowerInvariant().Split(':');
            int b = 0, i;
            if (p.Length == 2 && p[0] == "ec" && ParseByte(p[1], out i)) return new AsusWmiTemp(spec.Trim(), "asio_hw_fun28", 0, i);
            if (p.Length == 3 && p[0] == "hwm" && ParseByte(p[1], out b) && ParseByte(p[2], out i)) return new AsusWmiTemp(spec.Trim(), "asio_hw_fun21", b, i);
            error = L.T("Источник температуры: ожидается «ec:0xNN» или «hwm:B:0xNN», а не «", "Temperature source: expected \"ec:0xNN\" or \"hwm:B:0xNN\", not \"") + spec + L.T("»", "\"");
            return null;
        }

        static bool ParseByte(string s, out int v)
        {
            bool ok = s.StartsWith("0x")
                ? int.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)
                : int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
            return ok && v >= 0 && v <= 255;
        }

        public double? Read()
        {
            try
            {
                if (asus == null)
                {
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM ASUSManagement"))
                        foreach (ManagementObject o in s.Get()) { asus = o; break; }
                    if (asus == null) { Error = L.T("ASUS WMI: класс ASUSManagement не найден", "ASUS WMI: ASUSManagement class not found"); return null; }
                }
                ManagementBaseObject inp = asus.GetMethodParameters(method);
                if (method == "asio_hw_fun21") inp["Bank"] = (byte)bank;
                inp["Index"] = (byte)index;
                ManagementBaseObject outp = asus.InvokeMethod(method, inp, null);
                int v = Convert.ToInt32(outp["Data"]);
                Error = "";
                if (v <= 0 || v >= 127) { Error = L.T("ASUS WMI: регистр ", "ASUS WMI: register ") + Spec + L.T(" вернул ", " returned ") + v; return null; }
                return v;
            }
            catch (ManagementException ex)
            {
                asus = null;
                Error = ex.ErrorCode == ManagementStatus.AccessDenied
                    ? L.T("ASUS WMI: нужны права администратора", "ASUS WMI: administrator rights required")
                    : "ASUS WMI: " + ex.Message;
                return null;
            }
            catch (UnauthorizedAccessException) { asus = null; Error = L.T("ASUS WMI: нужны права администратора", "ASUS WMI: administrator rights required"); return null; }
            catch (Exception ex) { asus = null; Error = "ASUS WMI: " + ex.Message; return null; }
        }
    }

    // ===================================================================== CPU: температура через PawnIO
    /// <summary>
    /// Температура AMD Ryzen (семейства 17h–1Ah) через драйвер PawnIO (pawnio.eu, подписанный, с открытым кодом)
    /// и его официальный модуль AMDFamily17.bin. Модуль только читает: регистр SMN 0x59800 (THM_TCON_CUR_TMP, Tctl).
    /// Драйвер ставится отдельно (PawnIO_setup.exe); открыть его может только процесс с правами администратора.
    /// </summary>
    public sealed class PawnIoTemp : IDisposable
    {
        delegate int OpenFn(out IntPtr handle);
        delegate int LoadFn(IntPtr handle, byte[] blob, UIntPtr size);
        delegate int ExecuteFn(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string name, ulong[] input, UIntPtr inSize,
                               ulong[] output, UIntPtr outSize, out UIntPtr returnSize);
        delegate int CloseFn(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);

        const uint SmnThmTconCurTmp = 0x00059800;
        const int E_ACCESSDENIED = unchecked((int)0x80070005);

        static IntPtr lib;
        static OpenFn open; static LoadFn load; static ExecuteFn execute; static CloseFn close;
        IntPtr handle;
        public string Error = "";

        /// <summary>Где установщик PawnIO кладёт библиотеку.</summary>
        public static string LibPath
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"PawnIO\PawnIOLib.dll"); }
        }

        public static string ModulePath
        {
            // рядом с WaterLook.exe, а не с exe процесса: в хабе процесс — хаб
            get { return System.IO.Path.Combine(AppSettings.ProgramFolder, "AMDFamily17.bin"); }
        }

        static T Fn<T>(string name) where T : class
        {
            IntPtr p = GetProcAddress(lib, name);
            if (p == IntPtr.Zero) throw new EntryPointNotFoundException(L.T("PawnIOLib: нет функции ", "PawnIOLib: missing function ") + name);
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        bool Ensure()
        {
            if (handle != IntPtr.Zero) return true;
            if (lib == IntPtr.Zero)
            {
                if (!System.IO.File.Exists(LibPath)) { Error = L.T("PawnIO не установлен", "PawnIO is not installed"); return false; }
                lib = LoadLibrary(LibPath);   // полный путь: никакого поиска DLL по чужим папкам
                if (lib == IntPtr.Zero) { Error = L.T("PawnIO: не загружается PawnIOLib.dll (", "PawnIO: PawnIOLib.dll does not load (") + Marshal.GetLastWin32Error() + ")"; return false; }
                open = Fn<OpenFn>("pawnio_open"); load = Fn<LoadFn>("pawnio_load");
                execute = Fn<ExecuteFn>("pawnio_execute"); close = Fn<CloseFn>("pawnio_close");
            }
            if (!System.IO.File.Exists(ModulePath)) { Error = L.T("PawnIO: рядом с программой нет AMDFamily17.bin", "PawnIO: AMDFamily17.bin is missing next to the program"); return false; }
            byte[] blob = System.IO.File.ReadAllBytes(ModulePath);
            IntPtr h;
            int hr = open(out h);
            if (hr < 0) { Error = hr == E_ACCESSDENIED ? L.T("PawnIO: нужны права администратора", "PawnIO: administrator rights required") : string.Format(L.T("PawnIO: не открывается драйвер (0x{0:X8})", "PawnIO: the driver does not open (0x{0:X8})"), hr); return false; }
            hr = load(h, blob, (UIntPtr)blob.Length);
            if (hr < 0) { close(h); Error = string.Format(L.T("PawnIO: модуль AMDFamily17 не загрузился (0x{0:X8}) — процессор не AMD Ryzen?", "PawnIO: the AMDFamily17 module did not load (0x{0:X8}) — not an AMD Ryzen CPU?"), hr); return false; }
            handle = h;
            return true;
        }

        /// <summary>Tctl, °C; null — недоступно (причина в Error).</summary>
        public double? Read()
        {
            try
            {
                if (!Ensure()) return null;
                ulong[] o = new ulong[1];
                UIntPtr got;
                int hr;
                // SMN читается через пару регистров PCI 0x60/0x64 — их же трогают другие программы мониторинга,
                // поэтому, как велит модуль, берём общий мьютекс Access_PCI
                using (Mutex m = new Mutex(false, @"Global\Access_PCI"))
                {
                    bool owned = false;
                    try { owned = m.WaitOne(200); } catch (AbandonedMutexException) { owned = true; }
                    if (!owned) { Error = L.T("PawnIO: шина PCI занята другой программой", "PawnIO: the PCI bus is held by another program"); return null; }
                    try { hr = execute(handle, "ioctl_read_smn", new ulong[] { SmnThmTconCurTmp }, (UIntPtr)1, o, (UIntPtr)1, out got); }
                    finally { m.ReleaseMutex(); }
                }
                if (hr < 0) { Error = string.Format(L.T("PawnIO: чтение SMN не удалось (0x{0:X8})", "PawnIO: SMN read failed (0x{0:X8})"), hr); return null; }
                uint raw = (uint)o[0];
                double t = ((raw >> 21) & 0x7FF) / 8.0;
                if ((raw & (1u << 19)) != 0) t -= 49;   // диапазон −49…206 °C
                Error = "";
                if (t <= 0 || t >= 125) { Error = string.Format(L.T("PawnIO: странное значение {0:0.0} °C (0x{1:X8})", "PawnIO: odd value {0:0.0} °C (0x{1:X8})"), t, raw); return null; }
                return t;
            }
            catch (Exception ex) { Error = "PawnIO: " + ex.Message; Dispose(); return null; }
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) { try { close(handle); } catch { } handle = IntPtr.Zero; }
        }
    }

    // ===================================================================== видеокарта NVIDIA (NVML)
    public sealed class NvidiaGpu : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct NvmlUtilization { public uint Gpu, Memory; }

        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")] static extern int NvmlInit();
        [DllImport("nvml.dll", EntryPoint = "nvmlShutdown")] static extern int NvmlShutdown();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] static extern int GetHandle(uint index, out IntPtr dev);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")] static extern int GetTemperature(IntPtr dev, int sensor, out uint temp);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")] static extern int GetUtilization(IntPtr dev, out NvmlUtilization u);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetClockInfo")] static extern int GetClock(IntPtr dev, int type, out uint mhz);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName", CharSet = CharSet.Ansi)] static extern int GetName(IntPtr dev, byte[] name, uint len);

        const int NVML_TEMPERATURE_GPU = 0, NVML_CLOCK_GRAPHICS = 0;
        IntPtr dev;
        bool inited;
        public string Name = "", Error = "";

        public NvidiaGpu()
        {
            try
            {
                int st = NvmlInit();
                if (st != 0) { Error = L.T("NVML: ошибка инициализации ", "NVML: initialization error ") + st; return; }
                inited = true;
                st = GetHandle(0, out dev);
                if (st != 0) { Error = L.T("NVML: видеокарта не найдена (", "NVML: no graphics card found (") + st + ")"; dev = IntPtr.Zero; return; }
                byte[] b = new byte[96];
                if (GetName(dev, b, (uint)b.Length) == 0) Name = System.Text.Encoding.ASCII.GetString(b).TrimEnd('\0');
            }
            catch (DllNotFoundException) { Error = L.T("Драйвер NVIDIA не найден (nvml.dll)", "NVIDIA driver not found (nvml.dll)"); }
            catch (EntryPointNotFoundException ex) { Error = "NVML: " + ex.Message; }
            catch (BadImageFormatException) { Error = L.T("NVML: разрядность nvml.dll не совпадает с программой", "NVML: nvml.dll bitness does not match the program"); }
        }

        public bool Available { get { return dev != IntPtr.Zero; } }

        public void Read(Reading r)
        {
            if (dev == IntPtr.Zero) return;
            uint t, mhz;
            NvmlUtilization u;
            if (GetTemperature(dev, NVML_TEMPERATURE_GPU, out t) == 0) r.Temp = t;
            if (GetUtilization(dev, out u) == 0) r.Load = Math.Min(100u, u.Gpu);
            if (GetClock(dev, NVML_CLOCK_GRAPHICS, out mhz) == 0) r.Mhz = (int)mhz;
        }

        public void Dispose()
        {
            if (inited) { try { NvmlShutdown(); } catch { } inited = false; }
            dev = IntPtr.Zero;
        }
    }
}
