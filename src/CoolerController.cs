// Логика программы без окна: раз в секунду читает датчики и шлёт их на экран, гасит экран
// при блокировке и сне, переключает темы. Методы можно звать из любого потока. C# 5.
using System;
using System.Diagnostics;
using System.Threading;

namespace WaterLook
{
    public enum SourceMode { Cpu, Gpu, Alternate, Manual }

    public class CoolerController : IDisposable
    {
        readonly AppSettings settings;
        readonly object sync = new object();
        readonly Timer timer;
        PrimeLcDevice dev;
        CpuCounters cpu;
        NvidiaGpu gpu;
        AsusWmiTemp cpuTemp;
        PawnIoTemp pawn;           // источник по умолчанию: пустой CpuTempSource
        string cpuTempSpec, cpuTempParseError;

        bool locked, suspended, autoOff, disposed;
        // сеанс не на консоли (компьютером пользуется другой пользователь): устройство не трогаем
        bool inactive;
        // блокировка: решаем через LockDelayMs — при смене пользователя за ней идёт отключение консоли,
        // и тогда экран гасить не надо, он переходит другому пользователю
        const int LockDelayMs = 1500;
        DateTime lockDecideAt = DateTime.MaxValue;
        int tick;
        DateTime nextConnect = DateTime.MinValue;
        // защита от мигания: не больше ThemeBurst команд экрана/темы за ThemeWindowMs
        const int ThemeBurst = 5, ThemeWindowMs = 2000;
        readonly DateTime[] themeTimes = new DateTime[ThemeBurst];
        int themeTimesPos;

        public event EventHandler Changed;
        // Состояние хранится кодом и переводится при чтении: смена языка видна сразу.
        enum St { Starting, Inactive, FindError, NotFound, Connected, NoAck, Failed, Error, AutoOff }
        St st = St.Starting;
        string stWhat = "", stDetail = "";
        void SetStatus(St s, string what, string detail) { st = s; stWhat = what ?? ""; stDetail = detail ?? ""; }
        void SetStatus(St s) { SetStatus(s, "", ""); }

        // что за команда не прошла — для строки состояния
        const string WhatData = "data", WhatScreen = "screen", WhatTheme = "theme";
        static string WhatName(string w)
        {
            return w == WhatData ? L.T("Данные", "Data") : w == WhatScreen ? L.T("Экран", "Screen") : w == WhatTheme ? L.T("Тема", "Theme") : w;
        }

        public string Status
        {
            get
            {
                switch (st)
                {
                    case St.Starting: return L.T("Запуск…", "Starting…");
                    case St.Inactive: return L.T("Компьютером пользуется другой пользователь: экран не трогаю", "Another user is using the PC: leaving the screen alone");
                    case St.FindError: return L.T("Ошибка поиска экрана: ", "Error looking for the screen: ") + stDetail;
                    case St.NotFound: return L.T("Экран водянки не найден, ищу…", "Cooler screen not found, searching…");
                    case St.Connected: return L.T("Подключено: ", "Connected: ") + stDetail;
                    case St.NoAck: return WhatName(stWhat) + L.T(": устройство не подтвердило команду", ": the device did not confirm the command");
                    case St.Failed: return WhatName(stWhat) + ": " + stDetail;
                    case St.AutoOff: return stWhat == "sleep" ? L.T("Экран погашен автоматически (сон)", "Screen turned off automatically (sleep)")
                                                              : L.T("Экран погашен автоматически (блокировка)", "Screen turned off automatically (lock)");
                    default: return L.T("Ошибка: ", "Error: ") + stDetail;
                }
            }
        }
        public Reading LastCpu = new Reading(), LastGpu = new Reading();
        public ScreenSource LastSent = ScreenSource.Cpu;
        public DateTime LastSentAt = DateTime.MinValue;
        public bool PrimeLcRunning;

        public CoolerController(AppSettings s)
        {
            settings = s;
            timer = new Timer(delegate { OnTick(); }, null, Timeout.Infinite, Timeout.Infinite);
        }

        public AppSettings Settings { get { return settings; } }
        public bool Connected { get { return dev != null; } }
        /// <summary>Сеанс этой копии не на консоли: экраном управляет копия другого пользователя.</summary>
        public bool Inactive { get { return inactive; } }
        public bool IsAutoOff { get { return autoOff; } }
        public string CpuTempError
        {
            get { lock (sync) return cpuTempParseError ?? (pawn != null ? pawn.Error : cpuTemp != null ? cpuTemp.Error : ""); }
        }
        public string GpuName { get { return gpu != null && gpu.Available ? gpu.Name : ""; } }
        public string GpuError { get { return gpu == null ? "" : gpu.Error; } }
        public string CpuError { get { return cpu == null ? "" : cpu.Error; } }

        public void Start()
        {
            lock (sync)
            {
                cpu = new CpuCounters();
                gpu = new NvidiaGpu();
            }
            timer.Change(0, 1000);
        }

        void Raise() { EventHandler h = Changed; if (h != null) h(this, EventArgs.Empty); }

        // ---------------- подключение ----------------
        void Drop()
        {
            if (dev == null) return;
            try { dev.Dispose(); } catch { }
            dev = null;
        }

        bool EnsureDevice()
        {
            if (inactive) { SetStatus(St.Inactive); return false; }
            if (dev != null) return true;
            if (DateTime.UtcNow < nextConnect) return false;
            nextConnect = DateTime.UtcNow.AddSeconds(2);
            try { dev = PrimeLcDevice.Find(); }
            catch (Exception ex) { dev = null; SetStatus(St.FindError, "", ex.Message); return false; }
            if (dev == null) { SetStatus(St.NotFound); return false; }
            SetStatus(St.Connected, "", dev.Product);
            ApplyScreenLocked();   // после переподключения (сон, перезагрузка устройства) вернуть нужное состояние экрана
            return dev != null;
        }

        /// <summary>Выполнить команду; при ошибке закрыть дескриптор, чтобы переподключиться.</summary>
        bool Do(Func<PrimeLcDevice, bool> f, string what)
        {
            if (!EnsureDevice()) return false;
            try
            {
                if (f(dev)) return true;
                SetStatus(St.NoAck, what, "");
                return false;
            }
            catch (Exception ex)
            {
                SetStatus(St.Failed, what, ex.Message);
                Drop();
                return false;
            }
        }

        // ---------------- цикл раз в секунду ----------------
        void OnTick()
        {
            if (!Monitor.TryEnter(sync)) return;   // предыдущий шаг ещё идёт
            try
            {
                if (disposed) return;
                tick++;
                if (tick % 5 == 1) PrimeLcRunning = Process.GetProcessesByName("Prime LC ARGB LCD").Length > 0;

                UpdateCpuTempSource();
                Reading c = new Reading(), g = new Reading();
                cpu.Read(c);
                if (pawn != null) c.Temp = pawn.Read();
                else if (cpuTemp != null) c.Temp = cpuTemp.Read();
                gpu.Read(g);
                LastCpu = c; LastGpu = g;

                if (!CheckSession()) return;
                if (DateTime.UtcNow >= lockDecideAt) { lockDecideAt = DateTime.MaxValue; Evaluate(); }
                if (suspended) return;
                if (!EnsureDevice()) return;
                if (!settings.SendData) return;

                ScreenSource src;
                ScreenNumber temp, load;
                int mhz;
                if (settings.GetSource() == SourceMode.Manual)
                {
                    // числа, введённые вручную, как их напечатает экран, с подписью CPU или GPU
                    src = settings.ManualLabel == "Gpu" ? ScreenSource.Gpu : ScreenSource.Cpu;
                    temp = settings.GetManualTemp();
                    load = settings.GetManualLoad();
                    mhz = settings.ManualMhz;
                }
                else
                {
                    src = PickSource();
                    Reading r = src == ScreenSource.Cpu ? c : g;
                    temp = ScreenNumber.FromValue(r.Temp ?? 0, 255);
                    load = ScreenNumber.Percent(r.Load ?? 0);
                    mhz = r.Mhz ?? 0;
                }
                lastSendUtc = DateTime.UtcNow;
                if (Do(delegate(PrimeLcDevice d) { return d.SendMetrics(src, temp, load, mhz); }, WhatData))
                {
                    LastSent = src;
                    LastSentAt = DateTime.Now;
                    if (st == St.Connected || ((st == St.NoAck || st == St.Failed) && stWhat == WhatData)) SetStatus(St.Connected, "", dev.Product);
                }
            }
            catch (Exception ex) { SetStatus(St.Error, "", ex.Message); }
            finally
            {
                Monitor.Exit(sync);
                Raise();
            }
        }

        DateTime lastSendUtc = DateTime.MinValue;

        /// <summary>Отправить данные сейчас, не дожидаясь следующей секунды (после смены чисел или источника).
        /// Не чаще раза в 250 мс.</summary>
        public void SendSoon()
        {
            int wait = 250 - (int)(DateTime.UtcNow - lastSendUtc).TotalMilliseconds;
            try { timer.Change(Math.Max(0, wait), 1000); } catch (ObjectDisposedException) { }
        }

        ScreenSource PickSource()
        {
            SourceMode m = settings.GetSource();
            if (m == SourceMode.Gpu && gpu.Available) return ScreenSource.Gpu;
            if (m == SourceMode.Alternate && gpu.Available)
            {
                int period = Math.Max(1, settings.AlternateSeconds);
                return (tick / period) % 2 == 0 ? ScreenSource.Cpu : ScreenSource.Gpu;
            }
            return ScreenSource.Cpu;
        }

        void UpdateCpuTempSource()
        {
            string spec = settings.CpuTempSource ?? "";
            if (spec == cpuTempSpec) return;
            cpuTempSpec = spec;
            // пусто — PawnIO; «ec:…»/«hwm:…» — регистр ASUS WMI; «off» — без температуры
            cpuTemp = null;
            cpuTempParseError = null;
            if (pawn != null) { pawn.Dispose(); pawn = null; }
            if (spec.Trim() == "") pawn = new PawnIoTemp();
            else if (!spec.Trim().Equals("off", StringComparison.OrdinalIgnoreCase)) cpuTemp = AsusWmiTemp.Parse(spec, out cpuTempParseError);
        }

        /// <summary>Откуда сейчас берётся температура CPU — для окна; null — температура не читается.</summary>
        public string CpuTempSourceName
        {
            get { lock (sync) return pawn != null ? "PawnIO" : cpuTemp != null ? "ASUS WMI " + cpuTemp.Spec : null; }
        }

        // ---------------- экран ----------------
        bool ScreenShouldBeOn { get { return settings.ScreenOn && !autoOff; } }

        void ApplyScreenLocked()
        {
            bool on = ScreenShouldBeOn;
            if (dev == null) return;
            try { if (!dev.SetScreen(on)) SetStatus(St.NoAck, WhatScreen, ""); }
            catch (Exception ex) { SetStatus(St.Failed, WhatScreen, ex.Message); Drop(); }
        }

        bool ThemeRateOk()
        {
            DateTime now = DateTime.UtcNow, oldest = themeTimes[themeTimesPos];
            if (oldest != DateTime.MinValue && (now - oldest).TotalMilliseconds < ThemeWindowMs) return false;
            themeTimes[themeTimesPos] = now;
            themeTimesPos = (themeTimesPos + 1) % ThemeBurst;
            return true;
        }

        /// <summary>Включить или погасить экран вручную. null — устройство недоступно, false — слишком часто.</summary>
        public bool? SetScreen(bool on)
        {
            bool? res;
            lock (sync)
            {
                if (!ThemeRateOk()) return false;
                settings.ScreenOn = on;
                settings.Save();
                res = autoOff || Do(delegate(PrimeLcDevice d) { return d.SetScreen(on); }, WhatScreen) ? (bool?)true : null;
            }
            Raise();
            return res;
        }

        /// <summary>Шаг темы вперёд или назад. Включает экран.</summary>
        public bool? StepTheme(bool next)
        {
            bool? res;
            lock (sync)
            {
                if (!ThemeRateOk()) return false;
                res = StepThemeLocked(next) ? (bool?)true : null;
            }
            Raise();
            return res;
        }

        bool StepThemeLocked(bool next)
        {
            if (!Do(delegate(PrimeLcDevice d) { return d.StepTheme(next); }, WhatTheme)) return false;
            settings.Theme = (settings.Theme + (next ? 1 : PrimeLcDevice.ThemeCount - 1)) % PrimeLcDevice.ThemeCount;
            settings.ScreenOn = true;   // команда темы зажигает экран
            settings.Save();
            if (autoOff) ApplyScreenLocked();   // заблокировано — сразу погасить обратно
            return true;
        }

        /// <summary>Выбрать тему по номеру: шагами от той, что программа считает текущей.</summary>
        public bool? SelectTheme(int theme)
        {
            bool? res = true;
            lock (sync)
            {
                theme = ((theme % PrimeLcDevice.ThemeCount) + PrimeLcDevice.ThemeCount) % PrimeLcDevice.ThemeCount;
                int diff = (theme - settings.Theme + PrimeLcDevice.ThemeCount) % PrimeLcDevice.ThemeCount;
                if (diff != 0)
                {
                    if (!ThemeRateOk()) return false;
                    // 1 — шаг вперёд, 2 — шаг назад (тем три)
                    res = StepThemeLocked(diff == 1) ? (bool?)true : null;
                }
            }
            Raise();
            return res;
        }

        /// <summary>Поправить счётчик темы без команд устройству: на экране на самом деле тема theme.</summary>
        public void SyncTheme(int theme)
        {
            lock (sync)
            {
                settings.Theme = ((theme % PrimeLcDevice.ThemeCount) + PrimeLcDevice.ThemeCount) % PrimeLcDevice.ThemeCount;
                settings.Save();
            }
            Raise();
        }

        /// <summary>Сменился язык: датчики с ошибкой пересоздаются, чтобы их сообщения были на новом языке.</summary>
        public void LanguageChanged()
        {
            lock (sync)
            {
                if (disposed) return;
                cpuTempSpec = null;   // источник температуры пересоздастся на следующем шаге
                if (cpu != null && !string.IsNullOrEmpty(cpu.Error)) { cpu.Dispose(); cpu = new CpuCounters(); }
                if (gpu != null && !string.IsNullOrEmpty(gpu.Error)) { gpu.Dispose(); gpu = new NvidiaGpu(); }
            }
            Raise();
        }

        public void SettingsChanged()
        {
            lock (sync) { settings.Save(); Evaluate(); }
            SendSoon();
            Raise();
        }

        // ---------------- сеанс, блокировка и сон ----------------
        /// <summary>Под sync. Следит, на консоли ли наш сеанс; false — не на консоли, устройство не трогать.</summary>
        bool CheckSession()
        {
            bool active = SessionInfo.IsActiveConsole;
            if (!active)
            {
                if (!inactive)
                {
                    // экран остаётся как есть: им займётся копия того, кто сейчас за компьютером
                    inactive = true;
                    lockDecideAt = DateTime.MaxValue;
                    Drop();
                    SetStatus(St.Inactive);
                }
                return false;
            }
            if (inactive)
            {
                // вернулись за компьютер: другой пользователь мог поменять экран — вернуть своё
                inactive = false;
                nextConnect = DateTime.MinValue;
                autoOff = (locked && settings.OffOnLock) || (suspended && settings.OffOnSleep);
                EnsureDevice();   // при подключении применяет нужное состояние экрана
            }
            return true;
        }

        /// <summary>Сеанс сменился (смена пользователя, удалённый вход): проверить сразу, не ждать секунды.</summary>
        public void OnConsoleChanged() { lock (sync) CheckSession(); Raise(); }

        public void OnSessionLock()
        {
            lock (sync) { locked = true; lockDecideAt = DateTime.UtcNow.AddMilliseconds(LockDelayMs); }
            Raise();
        }

        public void OnSessionUnlock()
        {
            lock (sync) { locked = false; lockDecideAt = DateTime.MaxValue; Evaluate(); }
            Raise();
        }
        public void OnSuspend() { lock (sync) { suspended = true; Evaluate(); } Raise(); }
        public void OnResume()
        {
            lock (sync)
            {
                suspended = false;
                Drop();   // после сна старый дескриптор недействителен
                nextConnect = DateTime.MinValue;
                Evaluate();
            }
            Raise();
        }

        void Evaluate()
        {
            if (inactive) return;   // не наш компьютер сейчас; при возвращении CheckSession всё пересчитает
            bool off = (locked && settings.OffOnLock) || (suspended && settings.OffOnSleep);
            if (off == autoOff) return;
            autoOff = off;
            if (dev != null || EnsureDevice()) ApplyScreenLocked();
            if (off) SetStatus(St.AutoOff, suspended ? "sleep" : "lock", "");
            else if (dev != null) SetStatus(St.Connected, "", dev.Product);
        }

        public void Dispose()
        {
            timer.Change(Timeout.Infinite, Timeout.Infinite);
            lock (sync)
            {
                disposed = true;
                timer.Dispose();
                Drop();
                if (cpu != null) cpu.Dispose();
                if (gpu != null) gpu.Dispose();
                if (pawn != null) pawn.Dispose();
            }
        }
    }
}
