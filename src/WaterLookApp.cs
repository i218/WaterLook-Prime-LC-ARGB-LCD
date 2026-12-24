// WaterLook: окно + иконка в трее для экрана водянки ASUS Prime LC ARGB LCD.
// C# 5, WinForms, AnyCPU. Настройки хранятся в settings.json рядом с exe.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace WaterLook
{
    // ===================================================================== настройки
    public class AppSettings
    {
        // Версия формата settings.json. Новое поле с умолчанием версии не требует: при загрузке
        // недостающие поля берут значение из инициализатора и сразу дописываются в файл.
        // Версию поднимают, когда существующие настройки надо преобразовать, и добавляют шаг в Migrate.
        // 2 — ручные числа хранятся текстом так, как их печатает экран («5.128»), а не дробью.
        public const int CurrentVersion = 2;

        public int SettingsVersion = CurrentVersion;
        public string Language = L.Auto;      // auto — как в Windows, ru, en
        public bool TrayEnabled = true;
        public bool StartWithWindows = false;
        public bool SendData = true;          // слать температуру, загрузку и частоту раз в секунду
        public string Source = "Cpu";         // Cpu, Gpu, Alternate, Manual
        public int AlternateSeconds = 5;
        public string ManualLabel = "Cpu";    // Manual: подпись на экране — Cpu или Gpu
        public string ManualTempScreen = "40.0";   // Manual: температура как на экране: 0..255, после точки 0..255
        public int ManualLoadPercent = 0;          // Manual: загрузка 0..100 — экран печатает её только целым числом
        public int ManualMhz = 0;             // Manual: частота, 0..65535
        public bool ScreenOn = true;
        public int Theme = 0;                 // какая тема, по счёту программы, сейчас на экране (0..2)
        public bool OffOnLock = true;
        public bool OffOnSleep = true;
        public string CpuTempSource = "";     // пусто — PawnIO; «off» — не читать; «ec:0xNN» / «hwm:B:0xNN» — регистр ASUS WMI
        public bool ApiEnabled = false;       // локальный HTTP API на 127.0.0.1
        public int ApiPort = 47371;
        public List<ApiKeyData> ApiKeys = new List<ApiKeyData>();

        // не public — в JSON не попадают
        string filePath = DefaultPath;
        bool saveDisabled;
        readonly object saveLock = new object();

        public static string DefaultPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json"); }
        }

        public SourceMode GetSource()
        {
            SourceMode m;
            return Enum.TryParse(Source, true, out m) ? m : SourceMode.Cpu;
        }

        public static AppSettings Load()
        {
            string warning;
            AppSettings s = Load(DefaultPath, out warning);
            if (warning != null) MessageBox.Show(warning, "WaterLook", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return s;
        }

        /// <summary>
        /// Загрузка с проверкой версии и полей. Повреждённый файл не перезаписывается: он
        /// переименовывается в settings.json.broken-*, а программа стартует с умолчаниями.
        /// Перед миграцией делается копия settings.json.v{N}.bak.
        /// </summary>
        public static AppSettings Load(string path, out string warning)
        {
            warning = null;
            AppSettings s = null;
            Dictionary<string, object> raw = null;
            bool needSave = !File.Exists(path), blockSave = false;

            if (!needSave)
            {
                try
                {
                    string text = File.ReadAllText(path, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    raw = ser.DeserializeObject(text) as Dictionary<string, object>;
                    if (raw == null) throw new FormatException(L.T("в файле нет JSON-объекта", "the file has no JSON object"));
                    s = ser.Deserialize<AppSettings>(text);
                    L.Set(s.Language);   // предупреждения ниже — уже на языке из настроек
                }
                catch (Exception ex)
                {
                    s = null; raw = null;
                    string reason = ShortError(ex);
                    string bad = path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    try
                    {
                        File.Move(path, bad);
                        needSave = true;
                        warning = string.Format(L.T("Файл настроек не читается: {0}\n\nОн сохранён как {1}, программа запущена с настройками по умолчанию. " +
                            "Ключи API можно перенести из этой копии.",
                            "The settings file cannot be read: {0}\n\nIt was saved as {1}, and the program started with default settings. " +
                            "API keys can be copied over from that file."), reason, Path.GetFileName(bad));
                    }
                    catch (Exception mv)
                    {
                        blockSave = true;   // не смогли отложить испорченный файл — не трогаем его вовсе
                        warning = string.Format(L.T("Файл настроек не читается: {0}\n\nОтложить его в сторону не удалось ({1}), поэтому изменения настроек " +
                            "в этом запуске сохраняться не будут.",
                            "The settings file cannot be read: {0}\n\nIt could not be moved aside ({1}), so settings changes " +
                            "will not be saved during this run."), reason, mv.Message);
                    }
                }
            }

            if (s == null) s = new AppSettings();
            s.filePath = path;

            if (raw != null)
            {
                int fileVersion = 0;
                object v;
                if (raw.TryGetValue("SettingsVersion", out v)) { try { fileVersion = Convert.ToInt32(v); } catch { } }

                if (fileVersion != CurrentVersion)
                {
                    string bak = path + ".v" + fileVersion + ".bak";
                    try { if (!File.Exists(bak)) File.Copy(path, bak); } catch { }
                    if (fileVersion > CurrentVersion)
                        warning = string.Format(L.T("Файл настроек записан более новой версией WaterLook (формат {0}, эта программа знает {1}). " +
                            "Параметры, которых эта версия не знает, при сохранении пропадут. Копия файла: {2}.",
                            "The settings file was written by a newer WaterLook (format {0}, this version knows {1}). " +
                            "Settings this version does not know will be lost when it saves. Backup copy: {2}."),
                            fileVersion, CurrentVersion, Path.GetFileName(bak));
                    else
                        s.Migrate(fileVersion, raw);
                    needSave = true;
                }

                // новые настройки, которых ещё нет в файле, дописываем со значениями по умолчанию
                foreach (FieldInfo f in typeof(AppSettings).GetFields(BindingFlags.Public | BindingFlags.Instance))
                    if (!raw.ContainsKey(f.Name)) needSave = true;
            }

            s.Normalize();
            L.Set(s.Language);
            s.SettingsVersion = CurrentVersion;
            s.saveDisabled = blockSave;
            if (needSave) s.Save();
            return s;
        }

        static string ShortError(Exception ex)
        {
            string m = ex.Message ?? "";
            System.Text.RegularExpressions.Match pos = System.Text.RegularExpressions.Regex.Match(m, @"^(.*?)\s*\((\d+)\):");
            if (pos.Success) return pos.Groups[1].Value + L.T(" (символ ", " (character ") + pos.Groups[2].Value + ")";
            return m.Length > 200 ? m.Substring(0, 200) + "…" : m;
        }

        /// <summary>Пошаговое обновление настроек из старого формата. raw — файл как есть.</summary>
        void Migrate(int fromVersion, Dictionary<string, object> raw)
        {
            if (fromVersion < 2)
            {
                // 1 → 2: ManualTemp и ManualLoad были дробями с одной цифрой после точки (3.5),
                // теперь это текст ManualTempScreen («3.5», после точки — число 0..255) и целое ManualLoadPercent.
                ManualTempScreen = OldManual(raw, "ManualTemp", 255) ?? ManualTempScreen;
                object ol;
                if (raw.TryGetValue("ManualLoad", out ol) && ol != null)
                {
                    try { ManualLoadPercent = (int)Math.Round(Convert.ToDouble(ol, System.Globalization.CultureInfo.InvariantCulture)); }
                    catch { }
                }
            }
            // if (fromVersion < 3) { ... }
        }

        static string OldManual(Dictionary<string, object> raw, string name, int maxWhole)
        {
            object o;
            if (!raw.TryGetValue(name, out o) || o == null) return null;
            try { return ScreenNumber.FromValue(Convert.ToDouble(o, System.Globalization.CultureInfo.InvariantCulture), maxWhole).ToString(); }
            catch { return null; }
        }

        // методы, а не свойства: JavaScriptSerializer записал бы свойства в settings.json
        public ScreenNumber GetManualTemp() { return ParseOr(ManualTempScreen, 255, 255); }
        public ScreenNumber GetManualLoad() { return new ScreenNumber(Math.Max(0, Math.Min(100, ManualLoadPercent)), 0); }

        static ScreenNumber ParseOr(string s, int maxWhole, int maxFrac)
        {
            string err;
            ScreenNumber? n = ScreenNumber.Parse(s, maxWhole, maxFrac, out err);
            return n ?? new ScreenNumber(0, 0);
        }

        void Normalize()
        {
            if (ApiKeys == null) ApiKeys = new List<ApiKeyData>();
            ApiKeys.RemoveAll(delegate(ApiKeyData k) { return k == null || string.IsNullOrEmpty(k.Hash); });
            if (ApiPort < 1024 || ApiPort > 65535) ApiPort = 47371;
            AlternateSeconds = Math.Max(1, Math.Min(600, AlternateSeconds));
            Theme = ((Theme % PrimeLcDevice.ThemeCount) + PrimeLcDevice.ThemeCount) % PrimeLcDevice.ThemeCount;
            Source = GetSource().ToString();
            ManualLabel = ManualLabel == "Gpu" ? "Gpu" : "Cpu";
            ManualTempScreen = GetManualTemp().ToString();   // неверный текст → 0.0
            ManualLoadPercent = Math.Max(0, Math.Min(100, ManualLoadPercent));
            ManualMhz = Math.Max(0, Math.Min(65535, ManualMhz));
            if (CpuTempSource == null) CpuTempSource = "";
            Language = L.Normalize(Language);
        }

        /// <summary>Запись через временный файл: при сбое посреди записи старый settings.json остаётся целым.</summary>
        public void Save()
        {
            if (saveDisabled) return;
            lock (saveLock)
            {
                string tmp = filePath + ".tmp";
                try
                {
                    File.WriteAllText(tmp, PrettyJson(new JavaScriptSerializer().Serialize(this)), new UTF8Encoding(false));
                    if (!File.Exists(filePath)) File.Move(tmp, filePath);
                    else
                    {
                        try { File.Replace(tmp, filePath, null); }
                        catch (IOException) { File.Copy(tmp, filePath, true); File.Delete(tmp); }
                    }
                }
                catch (Exception ex)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    MessageBox.Show(L.T("Не удалось сохранить настройки: ", "Could not save settings: ") + ex.Message +
                        (ex is UnauthorizedAccessException ? L.T("\n\nНет прав на запись в папку программы. Если программой пользуются несколько пользователей Windows, " +
                            "каждому нужна своя копия в своей папке.",
                            "\n\nNo permission to write to the program folder. If several Windows users run the program, " +
                            "each needs their own copy in their own folder.") : ""), "WaterLook");
                }
            }
        }

        static string PrettyJson(string json)
        {
            StringBuilder sb = new StringBuilder();
            int indent = 0; bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (ch == '"' && (i == 0 || json[i - 1] != '\\')) inStr = !inStr;
                if (inStr) { sb.Append(ch); continue; }
                switch (ch)
                {
                    case '{': case '[': sb.Append(ch).Append("\r\n").Append(new string(' ', ++indent * 2)); break;
                    case '}': case ']': sb.Append("\r\n").Append(new string(' ', --indent * 2)).Append(ch); break;
                    case ',': sb.Append(ch).Append("\r\n").Append(new string(' ', indent * 2)); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString();
        }
    }

    // ===================================================================== автозапуск
    // Автозапуск — задача планировщика «WaterLook (<пользователь>)»: при входе этого пользователя
    // запускает exe с наивысшими правами без запроса UAC (права нужны драйверу PawnIO). Имена задач
    // общие на всю систему, поэтому у каждого пользователя своя задача, и программа трогает только
    // задачу, у которой исполнитель — она сама (SID). Создать и удалить задачу может только
    // администратор: schtasks для этого запускается через UAC. Запускать и читать свою задачу
    // пользователь может сам. Старые способы — значение в ключе Run и общая задача «WaterLook» — убираются.
    static class Autostart
    {
        const string LegacyTaskName = "WaterLook";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = "WaterLook";

        public static string TaskName { get { return "WaterLook (" + Environment.UserName + ")"; } }
        static string MySid { get { return WindowsIdentity.GetCurrent().User.Value; } }

        public static bool IsAdmin
        {
            get { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        /// <summary>Задача name, если она есть и её исполнитель — текущий пользователь: путь exe; иначе null.</summary>
        static string MyTaskExe(string name)
        {
            string xml;
            if (Schtasks("/Query /TN \"" + name + "\" /XML", out xml) != 0) return null;
            Match user = Regex.Match(xml, "<Principal[^>]*>.*?<UserId>(.*?)</UserId>", RegexOptions.Singleline);
            if (!user.Success || !IsMe(WebUtility.HtmlDecode(user.Groups[1].Value).Trim())) return null;
            Match m = Regex.Match(xml, "<Command>(.*?)</Command>", RegexOptions.Singleline);
            return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim().Trim('"') : "";
        }

        // в задаче исполнитель записан SID-ом или именем «ПК\пользователь»
        static bool IsMe(string userId)
        {
            if (string.Equals(userId, MySid, StringComparison.OrdinalIgnoreCase)) return true;
            try { return new NTAccount(userId).Translate(typeof(SecurityIdentifier)).Value == MySid; }
            catch { return false; }
        }

        static bool TaskMatches()
        {
            string p = MyTaskExe(TaskName);
            return p != null && string.Equals(p, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }

        // привести автозапуск в нужное состояние; false — не удалось или отменили UAC
        public static bool Apply(bool enabled, IWin32Window owner)
        {
            RemoveRunValue();
            // старая общая задача «WaterLook» — только если она наша
            string legacy = MyTaskExe(LegacyTaskName) != null ? " & schtasks /Delete /TN \"" + LegacyTaskName + "\" /F" : "";
            string error = null;
            if (enabled)
            {
                if (TaskMatches() && legacy == "") return true;
                string file = Path.Combine(Path.GetTempPath(), "WaterLook-task-" + Guid.NewGuid().ToString("N") + ".xml");
                try
                {
                    File.WriteAllText(file, TaskXml(), Encoding.Unicode);
                    error = Elevated("schtasks /Create /TN \"" + TaskName + "\" /XML \"" + file + "\" /F" + legacy);
                }
                finally { try { File.Delete(file); } catch { } }
                if (!TaskMatches()) error = error ?? L.T("задача не появилась", "the task was not created");
                else error = null;   // задача есть; если не удалилась старая — не страшно, она запускает тот же exe
            }
            else
            {
                if (MyTaskExe(TaskName) == null && legacy == "") return true;
                error = Elevated("schtasks /Delete /TN \"" + TaskName + "\" /F" + legacy);
                if (MyTaskExe(TaskName) != null) error = error ?? L.T("задача осталась", "the task is still there");
                else error = null;
            }
            if (error == null) return true;
            if (error != "") MessageBox.Show(owner, L.T("Не удалось изменить автозапуск: ", "Could not change autostart: ") + error, "WaterLook", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        // запустить свою задачу (копию с правами); true — задача запущена
        public static bool RunTask()
        {
            string output;
            return TaskMatches() && Schtasks("/Run /TN \"" + TaskName + "\"", out output) == 0;
        }
        static void RemoveRunValue()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (k != null && k.GetValue(RunValue) != null) k.DeleteValue(RunValue, false);
            }
            catch { }
        }

        static string TaskXml()
        {
            string sid = WindowsIdentity.GetCurrent().User.Value;
            string exe = SecurityElement.Escape(Application.ExecutablePath);
            string dir = SecurityElement.Escape(Path.GetDirectoryName(Application.ExecutablePath));
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>" + SecurityElement.Escape(L.T(
                    "WaterLook: экран водянки. Запуск при входе с правами администратора (драйвер PawnIO).",
                    "WaterLook: liquid cooler screen. Starts at sign-in with administrator rights (PawnIO driver).")) + "</Description></RegistrationInfo>\r\n" +
                "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + sid + "</UserId></LogonTrigger></Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                "    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +   // без этого задачу убили бы через 72 часа
                "    <Priority>5</Priority>\r\n" +                          // обычный приоритет процесса (по умолчанию 7 — ниже обычного)
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>\"" + exe + "\"</Command><Arguments>/tray</Arguments><WorkingDirectory>" + dir + "</WorkingDirectory></Exec></Actions>\r\n" +
                "</Task>\r\n";
        }

        static int Schtasks(string args, out string output)
        {
            output = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(SchtasksPath, args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)
                };
                using (Process p = Process.Start(psi))
                {
                    p.ErrorDataReceived += delegate { };
                    p.BeginErrorReadLine();
                    output = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return -1; }
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }

        // команды schtasks через UAC одним cmd (один запрос UAC); null — успех,
        // "" — пользователь отказал в UAC, иначе текст ошибки
        static string Elevated(string commands)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c " + commands)
                    { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Environment.SystemDirectory };
                if (!IsAdmin) psi.Verb = "runas";
                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(30000)) return L.T("schtasks не завершился", "schtasks did not finish");
                    return p.ExitCode == 0 ? null : L.T("schtasks вернул код ", "schtasks returned code ") + p.ExitCode;
                }
            }
            catch (Win32Exception ex) { return ex.NativeErrorCode == 1223 ? "" : ex.Message; }   // 1223 — отказ в UAC
        }

        static string SchtasksPath { get { return Path.Combine(Environment.SystemDirectory, "schtasks.exe"); } }
    }

    // ===================================================================== иконка
    static class AppIcon
    {
        // круглый экран водянки: включён — синие цифры на чёрном, выключен — серый
        public static Icon Create(bool on)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush rim = new SolidBrush(Color.FromArgb(255, 70, 70, 76)))
                    g.FillEllipse(rim, 1, 1, 30, 30);
                using (SolidBrush face = new SolidBrush(on ? Color.FromArgb(255, 12, 14, 22) : Color.FromArgb(255, 40, 40, 44)))
                    g.FillEllipse(face, 4, 4, 24, 24);
                if (on)
                {
                    using (Pen p = new Pen(Color.FromArgb(255, 70, 160, 255), 3f))
                        g.DrawArc(p, 7, 7, 18, 18, 135, 200);
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 120, 200, 255)))
                        g.FillRectangle(b, 12, 14, 8, 4);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }

    // ===================================================================== главное окно
    public class MainForm : Form
    {
        readonly AppSettings settings;
        readonly CoolerController ctl;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        readonly Icon iconOn = AppIcon.Create(true), iconOff = AppIcon.Create(false);
        readonly ApiServer api;
        readonly bool startHidden, isAdmin;

        CheckBox chkScreen, chkSend, chkTray, chkAutostart, chkOffLock, chkOffSleep, chkApi;
        ComboBox cmbTheme, cmbSource, cmbManLabel, cmbLang;
        NumericUpDown numAlt, numPort, numManLoad, numManMhz;
        TextBox txtTemp, txtManTemp;
        Label lblCpu, lblGpu, lblTemp, lblApi, lblStatus, lblWarn;
        bool updatingUi, exiting;
        readonly List<ToolTip> tips = new List<ToolTip>();   // подсказки окна: пересоздаются вместе с ним при смене языка

        static readonly SourceMode[] SourceOrder = { SourceMode.Cpu, SourceMode.Gpu, SourceMode.Alternate, SourceMode.Manual };
        static string[] SourceNames
        {
            get { return new[] { L.T("Процессор", "CPU"), L.T("Видеокарта", "GPU"), L.T("По очереди", "Alternate"), L.T("Вручную", "Manual") }; }
        }

        public MainForm(AppSettings s, bool startInTray)
        {
            settings = s;
            ctl = new CoolerController(s);
            ctl.Changed += delegate { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)RefreshUi); } catch { } };
            startHidden = startInTray;
            isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            api = new ApiServer(new ApiHandler(ctl, delegate { try { BeginInvoke((MethodInvoker)SettingsToUi); } catch { } }).Handle);

            Icon = iconOn;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            BuildUi();
            BuildTray();
            SettingsToUi();

            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        // ---------------- построение интерфейса ----------------
        ToolTip Tip()
        {
            ToolTip t = new ToolTip();
            tips.Add(t);
            return t;
        }

        /// <summary>Пересобрать окно на текущем языке: все элементы создаются заново, настройки не меняются.</summary>
        void RebuildUi()
        {
            SuspendLayout();
            try
            {
                foreach (ToolTip t in tips) t.Dispose();
                tips.Clear();
                errTip.RemoveAll();
                Control[] old = new Control[Controls.Count];
                Controls.CopyTo(old, 0);
                Controls.Clear();
                foreach (Control c in old) c.Dispose();
                BuildUi();
                SettingsToUi();
                RebuildTrayMenu();
                RefreshUi();
            }
            finally { ResumeLayout(); }
        }

        void BuildUi()
        {
            Text = L.T("WaterLook — экран водянки ASUS Prime LC", "WaterLook — ASUS Prime LC cooler screen");
            int y = 10;
            GroupBox gScreen = Group(L.T("Экран", "Screen"), ref y, 86);
            chkScreen = Check(gScreen, L.T("Экран включён", "Screen on"), 22);
            chkScreen.Width = 140;
            chkScreen.CheckedChanged += delegate { if (!updatingUi) ScreenCommand(ctl.SetScreen(chkScreen.Checked)); };
            cmbTheme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 12, Top = 50, Width = 236, DropDownWidth = 270 };
            cmbTheme.Items.AddRange(PrimeLcDevice.ThemeNames());
            cmbTheme.SelectedIndexChanged += delegate { if (!updatingUi) ScreenCommand(ctl.SelectTheme(cmbTheme.SelectedIndex)); };
            gScreen.Controls.Add(cmbTheme);
            Button prev = new Button { Text = "◀", Left = 254, Top = 49, Width = 34 };
            prev.Click += delegate { ScreenCommand(ctl.StepTheme(false)); };
            Button next = new Button { Text = "▶", Left = 292, Top = 49, Width = 34 };
            next.Click += delegate { ScreenCommand(ctl.StepTheme(true)); };
            Button fix = new Button { Text = L.T("Поправить…", "Correct…"), Left = 330, Top = 49, Width = 82 };
            fix.Click += delegate { FixTheme(); };
            gScreen.Controls.AddRange(new Control[] { prev, next, fix });
            Tip().SetToolTip(fix, L.T("Устройство не сообщает тему. Если на экране другая тема, чем в списке, укажите, какая.",
                "The device does not report its theme. If the screen shows a different theme than the list, pick the right one."));

            GroupBox gData = Group(L.T("Данные на экране", "Data on the screen"), ref y, 152);
            chkSend = Check(gData, L.T("Отправлять раз в секунду:", "Send every second:"), 22);
            chkSend.Width = 180;
            cmbSource = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 196, Top = 20, Width = 110 };
            cmbSource.Items.AddRange(SourceNames);
            gData.Controls.Add(cmbSource);
            gData.Controls.Add(new Label { Text = L.T("смена, с:", "switch, s:"), Left = 312, Top = 24, Width = 58 });
            numAlt = new NumericUpDown { Left = 370, Top = 21, Width = 42, Minimum = 1, Maximum = 600 };
            gData.Controls.Add(numAlt);
            // ручной ввод: подпись и три числа, которые уйдут на экран в режиме «Вручную»
            gData.Controls.Add(new Label { Text = L.T("Вручную:", "Manual:"), Left = 12, Top = 52, Width = 60 });
            cmbManLabel = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 74, Top = 48, Width = 54 };
            cmbManLabel.Items.AddRange(new object[] { "CPU", "GPU" });
            // текстом, как на экране: «45.128» — после точки число, которое экран напечатает как есть
            txtManTemp = new TextBox { Left = 134, Top = 49, Width = 56 };
            numManLoad = new NumericUpDown { Left = 216, Top = 48, Width = 56, Minimum = 0, Maximum = 100 };
            numManMhz = new NumericUpDown { Left = 292, Top = 48, Width = 64, Minimum = 0, Maximum = 65535, Increment = 100 };
            ToolTip tip = Tip();
            tip.SetToolTip(txtManTemp, L.T("Температура как на экране: 0–255, после точки число 0–255 (45.128). Ведущих нулей после точки экран не печатает.",
                "Temperature as the screen prints it: 0–255, then a number 0–255 after the point (45.128). The screen prints no leading zeros after the point."));
            tip.SetToolTip(numManLoad, L.T("Загрузка 0–100: экран показывает её только целым числом.", "Load 0–100: the screen shows whole numbers only."));
            gData.Controls.AddRange(new Control[] { cmbManLabel, txtManTemp, numManLoad, numManMhz,
                new Label { Text = "°C", Left = 192, Top = 52, Width = 22 },
                new Label { Text = "%", Left = 274, Top = 52, Width = 16 },
                new Label { Text = Mhz, Left = 358, Top = 52, Width = 40 } });
            lblCpu = new Label { Left = 12, Top = 80, Width = 400, Font = new Font("Consolas", 9f) };
            lblGpu = new Label { Left = 12, Top = 100, Width = 400, Font = new Font("Consolas", 9f) };
            lblWarn = new Label { Left = 12, Top = 124, Width = 400, Height = 20, ForeColor = Color.Firebrick };
            gData.Controls.AddRange(new Control[] { lblCpu, lblGpu, lblWarn });

            GroupBox gTemp = Group(L.T("Температура процессора", "CPU temperature"), ref y, 78);
            gTemp.Controls.Add(new Label { Text = L.T("Источник:", "Source:"), Left = 12, Top = 26, Width = 62 });
            txtTemp = new TextBox { Left = 74, Top = 22, Width = 150 };
            gTemp.Controls.Add(txtTemp);
            Button apply = new Button { Text = L.T("Применить", "Apply"), Left = 232, Top = 21, Width = 90 };
            apply.Click += delegate { settings.CpuTempSource = txtTemp.Text.Trim(); ctl.SettingsChanged(); };
            gTemp.Controls.Add(apply);
            lblTemp = new Label { Left = 12, Top = 52, Width = 400, ForeColor = SystemColors.GrayText };
            gTemp.Controls.Add(lblTemp);
            Tip().SetToolTip(txtTemp, L.T("Пусто — драйвер PawnIO (AMD Ryzen). off — не читать. ec:0xNN или hwm:B:0xNN — регистр ASUS WMI. Нужны права администратора.",
                "Empty — PawnIO driver (AMD Ryzen). off — do not read. ec:0xNN or hwm:B:0xNN — an ASUS WMI register. Requires administrator rights."));

            GroupBox gSet = Group(L.T("Настройки", "Settings"), ref y, 144);
            chkTray = Check(gSet, L.T("Иконка в трее (крестик сворачивает в трей)", "Tray icon (the close button minimizes to the tray)"), 22);
            chkAutostart = Check(gSet, L.T("Запускать вместе с Windows (с правами администратора)", "Start with Windows (with administrator rights)"), 44);
            chkOffLock = Check(gSet, L.T("Гасить экран при блокировке ПК", "Turn the screen off when the PC is locked"), 66);
            chkOffSleep = Check(gSet, L.T("Гасить экран при сне ПК", "Turn the screen off when the PC sleeps"), 88);
            gSet.Controls.Add(new Label { Text = L.T("Язык:", "Language:"), Left = 12, Top = 116, Width = 70 });
            cmbLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 84, Top = 112, Width = 160 };
            foreach (string l in L.Settings) cmbLang.Items.Add(L.SettingName(l));
            cmbLang.SelectedIndexChanged += delegate { if (!updatingUi) OnLanguageUi(); };
            gSet.Controls.Add(cmbLang);

            GroupBox gApi = Group("API", ref y, 78);
            chkApi = Check(gApi, L.T("Локальный API: http://127.0.0.1:", "Local API: http://127.0.0.1:"), 22);
            chkApi.Width = 200;
            numPort = new NumericUpDown { Left = 214, Top = 22, Width = 70, Minimum = 1024, Maximum = 65535 };
            gApi.Controls.Add(numPort);
            Button btnKeys = new Button { Text = L.T("Ключи…", "Keys…"), Left = 312, Top = 21, Width = 100 };
            btnKeys.Click += delegate { using (KeysForm f = new KeysForm(settings, delegate { UpdateApi(); })) f.ShowDialog(this); };
            gApi.Controls.Add(btnKeys);
            lblApi = new Label { Left = 12, Top = 52, Width = 400, ForeColor = SystemColors.GrayText };
            gApi.Controls.Add(lblApi);

            lblStatus = new Label { Left = 10, Top = y + 2, Width = 420, Height = 36, ForeColor = SystemColors.GrayText };
            Controls.Add(lblStatus);
            ClientSize = new Size(440, y + 42);

            EventHandler onSet = delegate { OnSettingsUi(); };
            foreach (CheckBox c in new[] { chkSend, chkTray, chkAutostart, chkOffLock, chkOffSleep, chkApi }) c.CheckedChanged += onSet;
            cmbSource.SelectedIndexChanged += onSet;
            numAlt.ValueChanged += onSet;
            cmbManLabel.SelectedIndexChanged += onSet;
            // числа применяются по мере ввода, без Enter
            txtManTemp.TextChanged += onSet;
            numManLoad.ValueChanged += onSet;
            numManLoad.KeyUp += delegate { OnSettingsUi(); };
            numManMhz.ValueChanged += onSet;
            numManMhz.KeyUp += delegate { OnSettingsUi(); };
            numPort.ValueChanged += onSet;
        }

        GroupBox Group(string title, ref int y, int h)
        {
            GroupBox g = new GroupBox { Text = title, Left = 10, Top = y, Width = 420, Height = h };
            Controls.Add(g);
            y += h + 8;
            return g;
        }
        static CheckBox Check(Control parent, string text, int top)
        {
            CheckBox c = new CheckBox { Text = text, Left = 12, Top = top, Width = 396 };
            parent.Controls.Add(c);
            return c;
        }

        void BuildTray()
        {
            tray.Text = "WaterLook";
            tray.Icon = iconOn;
            tray.ContextMenuStrip = trayMenu;
            tray.MouseClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowMain(); };
            trayMenu.Opening += delegate { RebuildTrayMenu(); };
            tray.Visible = settings.TrayEnabled;
            RebuildTrayMenu();
        }

        void RebuildTrayMenu()
        {
            trayMenu.Items.Clear();
            ToolStripMenuItem open = new ToolStripMenuItem(L.T("Открыть", "Open"), null, delegate { ShowMain(); });
            open.Font = new Font(open.Font, FontStyle.Bold);
            trayMenu.Items.Add(open);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem(settings.ScreenOn ? L.T("Погасить экран", "Turn screen off") : L.T("Включить экран", "Turn screen on"), null,
                delegate { ScreenCommand(ctl.SetScreen(!settings.ScreenOn)); }) { Enabled = ctl.Connected });
            ToolStripMenuItem themes = new ToolStripMenuItem(L.T("Тема", "Theme")) { Enabled = ctl.Connected };
            string[] themeNames = PrimeLcDevice.ThemeNames();
            for (int i = 0; i < PrimeLcDevice.ThemeCount; i++)
            {
                int ii = i;
                themes.DropDownItems.Add(new ToolStripMenuItem(themeNames[i], null, delegate { ScreenCommand(ctl.SelectTheme(ii)); }) { Checked = settings.Theme == i });
            }
            trayMenu.Items.Add(themes);
            ToolStripMenuItem src = new ToolStripMenuItem(L.T("Показывать", "Show"));
            string[] sourceNames = SourceNames;
            for (int i = 0; i < SourceOrder.Length; i++)
            {
                int ii = i;
                src.DropDownItems.Add(new ToolStripMenuItem(sourceNames[i], null, delegate { cmbSource.SelectedIndex = ii; }) { Checked = settings.GetSource() == SourceOrder[i] });
            }
            trayMenu.Items.Add(src);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem(L.T("Гасить при блокировке", "Turn off when locked"), null, delegate { chkOffLock.Checked = !chkOffLock.Checked; }) { Checked = settings.OffOnLock });
            trayMenu.Items.Add(new ToolStripMenuItem(L.T("Гасить при сне", "Turn off during sleep"), null, delegate { chkOffSleep.Checked = !chkOffSleep.Checked; }) { Checked = settings.OffOnSleep });
            ToolStripMenuItem lang = new ToolStripMenuItem(L.T("Язык", "Language"));
            for (int i = 0; i < L.Settings.Length; i++)
            {
                int ii = i;
                lang.DropDownItems.Add(new ToolStripMenuItem(L.SettingName(L.Settings[i]), null, delegate { cmbLang.SelectedIndex = ii; }) { Checked = settings.Language == L.Settings[i] });
            }
            trayMenu.Items.Add(lang);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem(L.T("Выход", "Exit"), null, delegate { ExitApp(); }));
        }

        // ---------------- жизненный цикл ----------------
        protected override void SetVisibleCore(bool value)
        {
            if (startHidden && !IsHandleCreated && settings.TrayEnabled)
            {
                CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke((MethodInvoker)delegate
            {
                // перенести старый автозапуск из ключа Run в задачу или обновить путь, если exe переместили
                if (settings.StartWithWindows) Autostart.Apply(true, this);
                ctl.Start();
                UpdateApi();
                if (startHidden && !settings.TrayEnabled) WindowState = FormWindowState.Minimized;
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && settings.TrayEnabled && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            api.Stop();
            ctl.Dispose();
            tray.Visible = false;
            tray.Dispose();
            base.OnFormClosed(e);
        }

        public void ShowMain()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        void ExitApp()
        {
            exiting = true;
            Close();
        }

        // ---------------- системные события ----------------
        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) ThreadPool.QueueUserWorkItem(delegate { ctl.OnSessionLock(); });
            else if (e.Reason == SessionSwitchReason.SessionUnlock) ThreadPool.QueueUserWorkItem(delegate { ctl.OnSessionUnlock(); });
            else ThreadPool.QueueUserWorkItem(delegate { ctl.OnConsoleChanged(); });   // смена пользователя, удалённый вход
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            // Suspend выполняем синхронно: после возврата из обработчика система может уснуть
            if (e.Mode == PowerModes.Suspend) ctl.OnSuspend();
            else if (e.Mode == PowerModes.Resume) ThreadPool.QueueUserWorkItem(delegate { ctl.OnResume(); });
        }

        // ---------------- синхронизация ----------------
        void SettingsToUi()
        {
            updatingUi = true;
            try
            {
                chkScreen.Checked = settings.ScreenOn;
                cmbTheme.SelectedIndex = settings.Theme;
                chkSend.Checked = settings.SendData;
                cmbSource.SelectedIndex = Array.IndexOf(SourceOrder, settings.GetSource());
                numAlt.Value = settings.AlternateSeconds;
                numAlt.Enabled = settings.GetSource() == SourceMode.Alternate;
                cmbManLabel.SelectedIndex = settings.ManualLabel == "Gpu" ? 1 : 0;
                if (!txtManTemp.Focused) txtManTemp.Text = settings.ManualTempScreen;
                if (!numManLoad.Focused) numManLoad.Value = settings.ManualLoadPercent;
                if (!numManMhz.Focused) numManMhz.Value = settings.ManualMhz;
                EnableManual();
                if (!txtTemp.Focused) txtTemp.Text = settings.CpuTempSource;
                chkTray.Checked = settings.TrayEnabled;
                chkAutostart.Checked = settings.StartWithWindows;
                chkOffLock.Checked = settings.OffOnLock;
                chkOffSleep.Checked = settings.OffOnSleep;
                chkApi.Checked = settings.ApiEnabled;
                numPort.Value = settings.ApiPort;
                cmbLang.SelectedIndex = Math.Max(0, Array.IndexOf(L.Settings, settings.Language));
            }
            finally { updatingUi = false; }
        }

        void RefreshUi()
        {
            if (IsDisposed) return;
            if (chkScreen.Checked != settings.ScreenOn || cmbTheme.SelectedIndex != settings.Theme) SettingsToUi();

            // ▶ — что сейчас на экране (в режиме «Вручную» — введённые числа, не датчики)
            bool live = ctl.LastSentAt != DateTime.MinValue && settings.SendData && settings.GetSource() != SourceMode.Manual;
            string shown = live && ctl.LastSent == ScreenSource.Cpu ? "▶ " : "  ";
            lblCpu.Text = shown + "CPU  " + Fmt(ctl.LastCpu) + (ctl.CpuError != "" ? "  " + ctl.CpuError : "");
            string gshown = live && ctl.LastSent == ScreenSource.Gpu ? "▶ " : "  ";
            lblGpu.Text = gshown + "GPU  " + (ctl.GpuName != "" ? Fmt(ctl.LastGpu) : ctl.GpuError);

            lblWarn.Text = ctl.PrimeLcRunning ? L.T("Запущена программа ASUS Prime LC: она тоже шлёт данные на экран.",
                "The ASUS Prime LC program is running: it sends data to the screen too.") : "";

            string terr = ctl.CpuTempError, tsrc = ctl.CpuTempSourceName;
            if (tsrc == null) lblTemp.Text = L.T("Выключено: на экране 0 °C.", "Off: the screen shows 0 °C.");
            else if (!string.IsNullOrEmpty(terr)) lblTemp.Text = terr + L.T(". На экране 0 °C.", ". The screen shows 0 °C.");
            else lblTemp.Text = tsrc + ": " + (ctl.LastCpu.Temp.HasValue ? ctl.LastCpu.Temp.Value.ToString("0.0") + " °C" : "—");

            lblStatus.Text = ctl.Status;
            // API слушает только копия того, кто за компьютером: порт один на всех пользователей
            if (ctl.Inactive != apiInactive || (!ctl.Inactive && settings.ApiEnabled && !api.Running && DateTime.UtcNow >= apiRetryAt))
            {
                apiInactive = ctl.Inactive;
                apiRetryAt = DateTime.UtcNow.AddSeconds(5);
                UpdateApi();
            }
            bool lit = ctl.Connected && settings.ScreenOn && !ctl.IsAutoOff;
            tray.Icon = lit ? iconOn : iconOff;
            string t = ctl.Inactive ? L.T("WaterLook — за компьютером другой пользователь", "WaterLook — another user is at the PC")
                : !ctl.Connected ? L.T("WaterLook — экран не найден", "WaterLook — screen not found")
                : ctl.IsAutoOff ? L.T("WaterLook — погашен (блокировка/сон)", "WaterLook — off (lock/sleep)")
                : !settings.ScreenOn ? L.T("WaterLook — экран выключен", "WaterLook — screen off")
                : "WaterLook — CPU " + Short(ctl.LastCpu) + (ctl.GpuName != "" ? ", GPU " + Short(ctl.LastGpu) : "");
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
        }

        static string Fmt(Reading r)
        {
            return string.Format("{0,7}  {1,7}  {2,9}",
                r.Temp.HasValue ? r.Temp.Value.ToString("0.0") + " °C" : "— °C",
                r.Load.HasValue ? r.Load.Value.ToString("0.0") + " %" : "— %",
                (r.Mhz.HasValue ? r.Mhz.Value.ToString() : "—") + " " + Mhz);
        }

        static string Mhz { get { return L.T("МГц", "MHz"); } }

        static string Short(Reading r)
        {
            return (r.Temp.HasValue ? r.Temp.Value.ToString("0") + "°" : "—") + " " + (r.Load.HasValue ? r.Load.Value.ToString("0") + "%" : "");
        }

        void ScreenCommand(bool? result)
        {
            if (result == false) lblStatus.Text = L.T("Слишком часто: не больше 5 команд экрана за 2 секунды", "Too often: at most 5 screen commands per 2 seconds");
            SettingsToUi();
            RefreshUi();
        }

        void FixTheme()
        {
            using (Form f = new Form { Text = L.T("Какая тема на экране?", "Which theme is on the screen?"), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                                       ClientSize = new Size(320, 120), MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font })
            {
                Label l = new Label { Text = L.T("Выберите тему, которую сейчас видно на экране. Команд устройству не будет.",
                    "Pick the theme the screen shows now. No command is sent to the device."), Left = 10, Top = 8, Width = 300, Height = 34 };
                ComboBox cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 10, Top = 46, Width = 300 };
                cb.Items.AddRange(PrimeLcDevice.ThemeNames());
                cb.SelectedIndex = settings.Theme;
                Button ok = new Button { Text = "OK", Left = 150, Top = 84, Width = 75, DialogResult = DialogResult.OK };
                Button cancel = new Button { Text = L.T("Отмена", "Cancel"), Left = 235, Top = 84, Width = 75, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { l, cb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog(this) == DialogResult.OK) ctl.SyncTheme(cb.SelectedIndex);
            }
        }

        void OnSettingsUi()
        {
            if (updatingUi) return;
            bool autostartChanged = settings.StartWithWindows != chkAutostart.Checked;
            settings.SendData = chkSend.Checked;
            if (cmbSource.SelectedIndex >= 0) settings.Source = SourceOrder[cmbSource.SelectedIndex].ToString();
            settings.AlternateSeconds = (int)numAlt.Value;
            numAlt.Enabled = settings.GetSource() == SourceMode.Alternate;
            settings.ManualLabel = cmbManLabel.SelectedIndex == 1 ? "Gpu" : "Cpu";
            // неверный текст не применяется: поле краснеет, на экране остаётся прежнее число
            string err;
            if (CheckScreenText(txtManTemp, 255, 255, out err)) settings.ManualTempScreen = ScreenNumber.Parse(txtManTemp.Text, 255, 255, out err).Value.ToString();
            settings.ManualLoadPercent = (int)ParseTyped(numManLoad);
            settings.ManualMhz = (int)ParseTyped(numManMhz);
            EnableManual();
            settings.TrayEnabled = chkTray.Checked;
            settings.StartWithWindows = chkAutostart.Checked;
            settings.OffOnLock = chkOffLock.Checked;
            settings.OffOnSleep = chkOffSleep.Checked;
            settings.ApiEnabled = chkApi.Checked;
            settings.ApiPort = (int)numPort.Value;
            tray.Visible = settings.TrayEnabled;
            if (autostartChanged && !Autostart.Apply(settings.StartWithWindows, this))
            {
                settings.StartWithWindows = !settings.StartWithWindows;   // UAC отменили или ошибка: галочка обратно
                updatingUi = true;
                try { chkAutostart.Checked = settings.StartWithWindows; } finally { updatingUi = false; }
            }
            ThreadPool.QueueUserWorkItem(delegate { ctl.SettingsChanged(); });
            UpdateApi();
        }

        void OnLanguageUi()
        {
            if (cmbLang.SelectedIndex < 0) return;
            string lang = L.Settings[cmbLang.SelectedIndex];
            if (lang == settings.Language) return;
            settings.Language = lang;
            settings.Save();
            L.Set(lang);
            // окно пересобирается после выхода из обработчика: список, в котором сейчас выбирают, тоже пересоздаётся
            BeginInvoke((MethodInvoker)delegate { RebuildUi(); ThreadPool.QueueUserWorkItem(delegate { ctl.LanguageChanged(); }); });
        }

        void EnableManual()
        {
            bool m = settings.GetSource() == SourceMode.Manual;
            foreach (Control c in new Control[] { cmbManLabel, txtManTemp, numManLoad, numManMhz }) c.Enabled = m;
        }

        readonly ToolTip errTip = new ToolTip();

        bool CheckScreenText(TextBox tb, int maxWhole, int maxFrac, out string err)
        {
            bool ok = ScreenNumber.Parse(tb.Text, maxWhole, maxFrac, out err) != null;
            tb.BackColor = ok ? SystemColors.Window : Color.MistyRose;
            if (ok) errTip.Hide(tb);
            else if (tb.Focused) errTip.Show(err, tb, 0, tb.Height + 2, 3000);
            return ok;
        }

        /// <summary>Число, набранное в поле, ещё до Enter (Value обновляется только при выходе из поля).</summary>
        static decimal ParseTyped(NumericUpDown n)
        {
            decimal v;
            string t = n.Text.Trim().Replace('.', ',');
            if (!decimal.TryParse(t, System.Globalization.NumberStyles.Number, new System.Globalization.CultureInfo("ru-RU"), out v)) return n.Value;
            return Math.Max(n.Minimum, Math.Min(n.Maximum, Math.Round(v, n.DecimalPlaces)));
        }

        bool apiInactive;
        DateTime apiRetryAt = DateTime.MinValue;

        void UpdateApi()
        {
            api.SetKeys(settings.ApiKeys);
            if (!settings.ApiEnabled)
            {
                api.Stop();
                lblApi.Text = L.T("API выключен", "API is off");
            }
            else if (ctl.Inactive)
            {
                api.Stop();
                lblApi.Text = L.T("API остановлен: за компьютером другой пользователь, порт отдан его копии",
                    "API stopped: another user is at the PC, the port is left to their copy");
            }
            else
            {
                if (!api.Running || api.Port != settings.ApiPort) api.Start(settings.ApiPort);
                if (!api.Running) lblApi.Text = L.T("Не удалось запустить API: ", "Could not start the API: ") + api.LastError;
                else if (settings.ApiKeys.Count == 0) lblApi.Text = L.T("API работает, но ключей нет: все запросы отклоняются", "API is running, but there are no keys: every request is rejected");
                else lblApi.Text = string.Format(L.T("Работает: http://127.0.0.1:{0}/api · ключей: {1}", "Running: http://127.0.0.1:{0}/api · keys: {1}"), api.Port, settings.ApiKeys.Count);
            }
        }
    }

    // ===================================================================== точка входа
    static class Program
    {
        const string MutexName = @"Local\WaterLook.SingleInstance";
        const string ShowEventName = @"Local\WaterLook.Show";

        // Копия с правами администратора (из задачи автозапуска) и без них работают под одним
        // пользователем, но объекты копии с правами по умолчанию закрыты для обычной. Поэтому
        // мьютекс и событие явно открыты текущему пользователю.
        static SecurityIdentifier User { get { return WindowsIdentity.GetCurrent().User; } }

        static Mutex TakeMutex(out bool created)
        {
            MutexSecurity sec = new MutexSecurity();
            sec.AddAccessRule(new MutexAccessRule(User, MutexRights.FullControl, AccessControlType.Allow));
            try { return new Mutex(true, MutexName, out created, sec); }
            catch (UnauthorizedAccessException) { created = false; return null; }   // занят копией без открытого доступа
        }

        static bool SignalShow()
        {
            try { using (EventWaitHandle ev = EventWaitHandle.OpenExisting(ShowEventName)) ev.Set(); return true; }
            catch { return false; }
        }

        static bool ShowEventExists()
        {
            try { using (EventWaitHandle.OpenExisting(ShowEventName)) return true; }
            catch { return false; }
        }

        [STAThread]
        static void Main(string[] args)
        {
            bool startInTray = false, noTask = false;
            foreach (string a in args)
            {
                if (a.Equals("/tray", StringComparison.OrdinalIgnoreCase) || a.Equals("--tray", StringComparison.OrdinalIgnoreCase)) startInTray = true;
                if (a.Equals("/notask", StringComparison.OrdinalIgnoreCase)) noTask = true;
            }

            bool created;
            Mutex mutex = TakeMutex(out created);
            if (!created)
            {
                SignalShow();
                if (mutex != null) mutex.Dispose();
                return;
            }

            // запуск вручную без прав, а задача автозапуска есть: пусть она поднимет копию с правами
            if (!noTask && !Autostart.IsAdmin)
            {
                mutex.ReleaseMutex(); mutex.Dispose(); mutex = null;
                if (Autostart.RunTask())
                {
                    for (int i = 0; i < 50 && !ShowEventExists(); i++) Thread.Sleep(200);
                    if (ShowEventExists()) { if (!startInTray) SignalShow(); return; }
                }
                mutex = TakeMutex(out created);
                if (!created) { SignalShow(); if (mutex != null) mutex.Dispose(); return; }
            }

            using (mutex)
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                AppSettings settings = AppSettings.Load();
                MainForm form = new MainForm(settings, startInTray);

                EventWaitHandleSecurity esec = new EventWaitHandleSecurity();
                esec.AddAccessRule(new EventWaitHandleAccessRule(User, EventWaitHandleRights.FullControl, AccessControlType.Allow));
                bool evCreated;
                using (EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out evCreated, esec))
                {
                    Thread listener = new Thread(delegate()
                    {
                        while (showEvent.WaitOne())
                        {
                            try { form.BeginInvoke((MethodInvoker)form.ShowMain); } catch { return; }
                        }
                    });
                    listener.IsBackground = true;
                    listener.Start();
                    Application.Run(form);
                }
            }
        }
    }
}
