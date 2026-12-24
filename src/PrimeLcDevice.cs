// Протокол экрана водянки ASUS Prime LC ARGB LCD (USB 0B05:1BBE). Описание — protocol.md. C# 5.
//
// Пакет: 2C cmd 01 len data… sum, sum — младший байт суммы всех предыдущих байтов.
// Уходит выходным отчётом 65 байт: 00 (Report ID) + пакет + нули. Устройство отвечает
// входным отчётом того же формата: 2C cmd 01 01 01 sum — «принято».
//   0x20 — данные на экран: источник (00 CPU, 01 GPU), температура (целое, десятые),
//          загрузка (целое ≤ 100, десятые), частота МГц (старший, младший байт).
//   0x10 — экран и темы: d0 (00 погасить, 01 включить), d1 (01 сменить тему),
//          d2 (00 следующая, 01 предыдущая). Другие значения d2 не шлём: после d2 = 02
//          устройство однажды перезагрузилось.
using System;
using System.Collections.Generic;
using System.Text;

namespace PrimeLC
{
    public enum ScreenSource { Cpu = 0, Gpu = 1 }

    public sealed class PrimeLcDevice : IDisposable
    {
        public const ushort Vid = 0x0B05, Pid = 0x1BBE;
        public const int ThemeCount = 3;
        public static readonly string[] ThemeNames = {
            "Тема 0: чёрный фон, синие цифры",
            "Тема 1: верх белый, низ чёрный",
            "Тема 2: белый фон, чёрные цифры",
        };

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
            int t10 = (int)Math.Round(Math.Max(0, Math.Min(255.9, temp)) * 10);
            int l10 = (int)Math.Round(Math.Max(0, Math.Min(100, load)) * 10);
            mhz = Math.Max(0, Math.Min(65535, mhz));
            return Packet(CmdMetrics, (byte)source, (byte)(t10 / 10), (byte)(t10 % 10), (byte)(l10 / 10), (byte)(l10 % 10),
                          (byte)(mhz >> 8), (byte)mhz);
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
