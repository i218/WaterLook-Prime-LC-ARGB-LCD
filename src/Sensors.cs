// Источники данных для экрана: загрузка и частота CPU — счётчики Windows, видеокарта NVIDIA — NVML
// (nvml.dll ставится с драйвером), температура CPU — методы чтения ASUS WMI (нужны права администратора).
// Сторонних драйверов программа не ставит и не использует. C# 5.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PrimeLC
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
            catch (Exception ex) { Error = "Счётчики CPU недоступны: " + ex.Message; Dispose(); }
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
            catch (Exception ex) { Error = "Счётчики CPU: " + ex.Message; }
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
            error = "Источник температуры: ожидается «ec:0xNN» или «hwm:B:0xNN», а не «" + spec + "»";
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
                    if (asus == null) { Error = "ASUS WMI: класс ASUSManagement не найден"; return null; }
                }
                ManagementBaseObject inp = asus.GetMethodParameters(method);
                if (method == "asio_hw_fun21") inp["Bank"] = (byte)bank;
                inp["Index"] = (byte)index;
                ManagementBaseObject outp = asus.InvokeMethod(method, inp, null);
                int v = Convert.ToInt32(outp["Data"]);
                Error = "";
                if (v <= 0 || v >= 127) { Error = "ASUS WMI: регистр " + Spec + " вернул " + v; return null; }
                return v;
            }
            catch (ManagementException ex)
            {
                asus = null;
                Error = ex.ErrorCode == ManagementStatus.AccessDenied
                    ? "ASUS WMI: нужны права администратора"
                    : "ASUS WMI: " + ex.Message;
                return null;
            }
            catch (UnauthorizedAccessException) { asus = null; Error = "ASUS WMI: нужны права администратора"; return null; }
            catch (Exception ex) { asus = null; Error = "ASUS WMI: " + ex.Message; return null; }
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
                if (st != 0) { Error = "NVML: ошибка инициализации " + st; return; }
                inited = true;
                st = GetHandle(0, out dev);
                if (st != 0) { Error = "NVML: видеокарта не найдена (" + st + ")"; dev = IntPtr.Zero; return; }
                byte[] b = new byte[96];
                if (GetName(dev, b, (uint)b.Length) == 0) Name = System.Text.Encoding.ASCII.GetString(b).TrimEnd('\0');
            }
            catch (DllNotFoundException) { Error = "Драйвер NVIDIA не найден (nvml.dll)"; }
            catch (EntryPointNotFoundException ex) { Error = "NVML: " + ex.Message; }
            catch (BadImageFormatException) { Error = "NVML: разрядность nvml.dll не совпадает с программой"; }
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
