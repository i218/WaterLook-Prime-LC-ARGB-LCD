// Настройки WaterLook: settings.json рядом с exe (или файл, который даёт хаб), формат и миграции. C# 5.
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
            get { return Path.Combine(ProgramFolder, "settings.json"); }
        }

        /// <summary>Папка exe этой программы. Не AppDomain.BaseDirectory: в хабе exe процесса — хаб, а эта сборка загружена из своей папки.</summary>
        public static string ProgramFolder
        {
            get
            {
                string loc = typeof(AppSettings).Assembly.Location;   // пусто, если сборку загрузили из байтов
                return string.IsNullOrEmpty(loc) ? AppDomain.CurrentDomain.BaseDirectory : Path.GetDirectoryName(loc);
            }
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
}
