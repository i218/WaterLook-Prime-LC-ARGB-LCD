// Протокол экрана водянки ASUS Prime LC ARGB LCD (USB 0B05:1BBE). Описание — protocol.md. C# 5.
//
// Пакет: 2C cmd 01 len data… sum, sum — младший байт суммы всех предыдущих байтов.
// Уходит выходным отчётом 65 байт: 00 (Report ID) + пакет + нули. Устройство отвечает
// входным отчётом того же формата: 2C cmd 01 01 01 sum — «принято».
//   0x20 — данные на экран: источник (00 CPU, 01 GPU), температура (целое; число после точки 0..255, экран печатает его как есть),
//          загрузка (целое ≤ 100; второй байт экран не показывает), частота МГц (старший, младший байт).
//   0x10 — экран и темы: d0 (00 погасить, 01 включить), d1 (01 сменить тему),
//          d2 (00 следующая, 01 предыдущая). Другие значения d2 не шлём: после d2 = 02
//          устройство однажды перезагрузилось.
using System;
using System.Collections.Generic;
using System.Text;

namespace WaterLook
{
    public enum ScreenSource { Cpu = 0, Gpu = 1 }

    /// <summary>
    /// Число в том виде, в каком его печатает экран: целая часть (байт) и число после точки (байт).
    /// Второй байт экран не делит на 10, а печатает как есть: 5 и 128 → «5.128», 200 и 255 → «200.255».
    /// Знака нет: 0xFF — это 255. Ведущих нулей нет: 2 и 5 → «2.5».
    /// Загрузку экран печатает только целым числом: дробный байт принимает, но не показывает.
    /// </summary>
    public struct ScreenNumber
    {
        public readonly byte Whole, Frac;
        public ScreenNumber(int whole, int frac) { Whole = (byte)whole; Frac = (byte)frac; }

        /// <summary>Из показания датчика: одна цифра после точки (45,27 → «45.3»).</summary>
        public static ScreenNumber FromValue(double v, int maxWhole)
        {
            int t10 = (int)Math.Round(Math.Max(0, Math.Min(maxWhole + 0.9, v)) * 10);
            return new ScreenNumber(t10 / 10, t10 % 10);
        }

        /// <summary>
        /// Из текста «5.128», «5,5» или «40»: после точки — число 0..maxFrac без ведущего нуля
        /// (экран нулей не дописывает: байт 5 печатается «.5», так что «.05» не показать).
        /// null и сообщение — если так не показать.
        /// </summary>
        public static ScreenNumber? Parse(string s, int maxWhole, int maxFrac, out string error)
        {
            error = null;
            s = (s ?? "").Trim().Replace(',', '.');
            string[] p = s.Split('.');
            int w, f = 0;
            if (p.Length > 2 || p[0] == "" || !int.TryParse(p[0], System.Globalization.NumberStyles.None, null, out w))
            { error = L.T("ожидается число вида 45 или 45.128", "expected a number like 45 or 45.128"); return null; }
            if (w > maxWhole) { error = L.T("целая часть больше ", "the whole part is over ") + maxWhole; return null; }
            if (p.Length == 2 && p[1] != "")
            {
                if (!int.TryParse(p[1], System.Globalization.NumberStyles.None, null, out f)) { error = L.T("после точки — только цифры", "only digits after the point"); return null; }
                if (f > maxFrac) { error = L.T("после точки — число не больше ", "the number after the point must be at most ") + maxFrac; return null; }
                if (p[1].Length > 1 && p[1][0] == '0') { error = L.T("после точки не может стоять ведущий 0: экран печатает число 0..255", "no leading 0 after the point: the screen prints a number 0..255"); return null; }
            }
            return new ScreenNumber(w, f);
        }

        /// <summary>Загрузка: экран печатает её целым числом, поэтому округляем, а дробный байт — 0.</summary>
        public static ScreenNumber Percent(double v)
        {
            return new ScreenNumber((int)Math.Round(Math.Max(0, Math.Min(100, v))), 0);
        }

        public override string ToString() { return Whole + "." + Frac; }
    }

    public sealed class PrimeLcDevice : IDisposable
    {
        public const ushort Vid = 0x0B05, Pid = 0x1BBE;
        public const int ThemeCount = 3;
        public static string[] ThemeNames()
        {
            return new[] {
                L.T("Тема 0: чёрный фон, синие цифры", "Theme 0: black background, blue digits"),
                L.T("Тема 1: верх белый, низ чёрный", "Theme 1: white top, black bottom"),
                L.T("Тема 2: белый фон, чёрные цифры", "Theme 2: white background, black digits"),
            };
        }

        const byte Start = 0x2C, CmdTheme = 0x10, CmdMetrics = 0x20;
        const int WriteTimeoutMs = 1000, AckTimeoutMs = 500;

        readonly HidDevice hid;
        public readonly string Product, Serial;

        PrimeLcDevice(HidDevice hid)
        {
            this.hid = hid;
            try { Product = hid.GetProduct(); } catch { Product = ""; }
            try { Serial = hid.GetSerial(); } catch { Serial = ""; }
            if (string.IsNullOrEmpty(Product)) Product = "PRIME LC LCD";
        }

        /// <summary>Найти и открыть экран водянки; null, если его нет.</summary>
        public static PrimeLcDevice Find()
        {
            foreach (string path in HidDevice.FindPaths(Vid, Pid))
            {
                HidDevice h = null;
                try
                {
                    h = HidDevice.Open(path);
                    // у устройства один интерфейс: вендорский FF00/0001, отчёты 65 байт
                    if (h.UsagePage == 0xFF00 && h.OutputLength >= 65) return new PrimeLcDevice(h);
                    h.Dispose();
                }
                catch { if (h != null) h.Dispose(); }
            }
            return null;
        }

        public static byte[] Packet(byte cmd, params byte[] data)
        {
            byte[] p = new byte[5 + data.Length];
            p[0] = Start; p[1] = cmd; p[2] = 0x01; p[3] = (byte)data.Length;
            Array.Copy(data, 0, p, 4, data.Length);
            int sum = 0;
            for (int i = 0; i < p.Length - 1; i++) sum += p[i];
            p[p.Length - 1] = (byte)sum;
            return p;
        }

        public static byte[] MetricsPacket(ScreenSource source, double temp, double load, int mhz)
        {
            return MetricsPacket(source, ScreenNumber.FromValue(temp, 255), ScreenNumber.Percent(load), mhz);
        }

        public static byte[] MetricsPacket(ScreenSource source, ScreenNumber temp, ScreenNumber load, int mhz)
        {
            mhz = Math.Max(0, Math.Min(65535, mhz));
            return Packet(CmdMetrics, (byte)source, temp.Whole, temp.Frac, Math.Min((byte)100, load.Whole), load.Frac,
                          (byte)(mhz >> 8), (byte)mhz);
        }

        public bool SendMetrics(ScreenSource source, ScreenNumber temp, ScreenNumber load, int mhz)
        {
            return Send(MetricsPacket(source, temp, load, mhz));
        }

        /// <summary>Отправить пакет и дождаться подтверждения; false — устройство не подтвердило.</summary>
        public bool Send(byte[] packet)
        {
            lock (hid)
            {
                try { hid.FlushQueue(); } catch { }
                byte[] report = new byte[hid.OutputLength];
                Array.Copy(packet, 0, report, 1, Math.Min(packet.Length, report.Length - 1));
                hid.Write(report, WriteTimeoutMs);

                DateTime until = DateTime.UtcNow.AddMilliseconds(AckTimeoutMs);
                while (true)
                {
                    int left = (int)(until - DateTime.UtcNow).TotalMilliseconds;
                    if (left <= 0) return false;
                    byte[] r = hid.ReadReport(left);
                    if (r == null) return false;
                    // r[0] — Report ID 00; ответ на нашу команду: 2C cmd 01 01 01
                    if (r.Length >= 7 && r[1] == Start && r[2] == packet[1]) return r[5] == 0x01;
                    // ответ на чужой пакет (например, от программы ASUS) — ждём дальше
                }
            }
        }

        public bool SendMetrics(ScreenSource source, double temp, double load, int mhz)
        {
            return Send(MetricsPacket(source, temp, load, mhz));
        }

        /// <summary>Включить или погасить экран, тему не трогать.</summary>
        public bool SetScreen(bool on)
        {
            return Send(Packet(CmdTheme, (byte)(on ? 1 : 0), 0x00, 0x00));
        }

        /// <summary>Следующая или предыдущая тема. Заодно включает экран (так делает и программа ASUS).</summary>
        public bool StepTheme(bool next)
        {
            return Send(Packet(CmdTheme, 0x01, 0x01, (byte)(next ? 0 : 1)));
        }

        public static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder();
            foreach (byte x in b) sb.AppendFormat("{0:X2} ", x);
            return sb.ToString().TrimEnd();
        }

        public void Dispose() { hid.Dispose(); }
    }
}
