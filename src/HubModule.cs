// WaterLook внутри хаба. Хаб загружает WaterLook.exe как сборку (Assembly.LoadFrom), находит этот класс
// и общается с ним только типами .NET Framework: словари, делегаты, WinForms. Общей библиотеки
// с хабом нет, WaterLook от хаба не зависит и без него работает как обычно.
//
// Контракт, версия 1:
//   Describe() → { id, name, version, contract, needsAdmin, description }
//   Start(host)  host: { settingsPath: string, language: string, notify: Action, show: Action }
//     → { panel: Func<Control>, tray: Func<ToolStripItem[]>, api: Func<string, string, IDictionary<string, object>, IDictionary<string, object>>,
//         status: Func<string>, icon: Func<Icon>, setLanguage: Action<string>, stop: Action }
//   api(method, path, body) получает путь без префикса хаба (/api/status) и возвращает { code: int, body: object }.
//   Все вызовы — в потоке окна хаба, кроме api: его можно звать из любого потока. C# 5.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace WaterLook
{
    public static class HubModule
    {
        public const int Contract = 1;

        public static IDictionary<string, object> Describe()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["id"] = "waterlook";
            d["name"] = "WaterLook";
            d["version"] = Version;
            d["contract"] = Contract;
            d["needsAdmin"] = true;   // температура процессора через драйвер PawnIO; без прав экран работает, температура — 0
            d["description"] = "ASUS Prime LC ARGB LCD (USB 0B05:1BBE)";
            return d;
        }

        static string Version
        {
            get
            {
                object[] a = typeof(HubModule).Assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                return a.Length > 0 ? ((AssemblyInformationalVersionAttribute)a[0]).InformationalVersion : typeof(HubModule).Assembly.GetName().Version.ToString();
            }
        }

        public static IDictionary<string, object> Start(IDictionary<string, object> host)
        {
            return new HubInstance(host).Exports();
        }
    }

    /// <summary>
    /// Один запущенный в хабе WaterLook. Пока экран ведёт отдельный WaterLook, вкладка показывает это и кнопку
    /// «Забрать в хаб», а экран не трогается вовсе: контроллер и автоматика создаются, только когда хаб
    /// занял экран (DeviceOwner). Если отдельный WaterLook закроют, хаб займёт экран сам.
    /// </summary>
    sealed class HubInstance
    {
        readonly string settingsPath;
        string language;
        readonly Action notify, show;
        readonly Panel host = new Panel { Width = 440, Height = 120 };
        readonly DeviceOwner owner;
        readonly System.Windows.Forms.Timer takeTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly Icon iconOn = AppIcon.Create(true), iconOff = AppIcon.Create(false);

        AppSettings settings;
        CoolerController ctl;
        CoolerPanel panel;
        SystemWatch watch;
        ApiHandler api;
        volatile bool stopped;   // api зовут из потоков сервера хаба

        public HubInstance(IDictionary<string, object> h)
        {
            settingsPath = Get<string>(h, "settingsPath") ?? AppSettings.DefaultPath;
            notify = Get<Action>(h, "notify");
            show = Get<Action>(h, "show");
            language = Get<string>(h, "language");
            if (language != null) L.Set(language);
            IntPtr force = host.Handle;   // панели нужен дескриптор до первого показа вкладки: BeginInvoke из потоков контроллера

            owner = new DeviceOwner();
            owner.ShowRequested += delegate { if (show != null) show(); };
            owner.ReleaseRequested += delegate { };   // хаб экран по просьбе не отдаёт: отдельный WaterLook вместо этого показывает хаб
            takeTimer.Tick += delegate { TryTake(); };
            if (!TryTake())
            {
                BuildWaiting();
                takeTimer.Start();
            }
        }

        static T Get<T>(IDictionary<string, object> d, string key) where T : class
        {
            object o;
            return d != null && d.TryGetValue(key, out o) ? o as T : null;
        }

        public IDictionary<string, object> Exports()
        {
            Dictionary<string, object> e = new Dictionary<string, object>();
            e["panel"] = (Func<Control>)delegate { return host; };
            e["tray"] = (Func<ToolStripItem[]>)TrayItems;
            e["api"] = (Func<string, string, IDictionary<string, object>, IDictionary<string, object>>)Api;
            e["status"] = (Func<string>)delegate { return ctl != null ? ctl.Status : WaitingText; };
            e["icon"] = (Func<Icon>)delegate { return panel != null && panel.IsLit ? iconOn : iconOff; };
            e["setLanguage"] = (Action<string>)SetLanguage;
            e["stop"] = (Action)Stop;
            return e;
        }

        static string WaitingText { get { return L.T("Экраном управляет отдельно запущенный WaterLook", "The screen is driven by WaterLook running on its own"); } }

        void Notify() { if (notify != null && !stopped) notify(); }

        // ---------------- кто ведёт экран ----------------
        bool TryTake()
        {
            if (stopped || !owner.TryTake()) return false;
            takeTimer.Stop();
            string warning;
            settings = AppSettings.Load(settingsPath, out warning);
            if (language != null) L.Set(language);   // Load ставит язык из settings.json, а в хабе язык задаёт хаб
            if (warning != null) MessageBox.Show(warning, "WaterLook", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            ctl = new CoolerController(settings);
            panel = new CoolerPanel(settings, ctl) { Left = 0, Top = 0 };
            panel.Refreshed += delegate { Notify(); };
            watch = new SystemWatch(ctl);
            CoolerPanel p = panel;
            api = new ApiHandler(ctl, delegate { try { p.BeginInvoke((MethodInvoker)p.SettingsToUi); } catch { } });
            host.Controls.Clear();
            host.Controls.Add(panel);
            host.Size = panel.Size;
            IntPtr force = panel.Handle;
            ctl.Start();
            Notify();
            return true;
        }

        void BuildWaiting()
        {
            host.Controls.Clear();
            Label lbl = new Label { Left = 10, Top = 12, Width = 420, Height = 40, Text = WaitingText };
            Button btn = new Button { Left = 10, Top = 56, Width = 200, Height = 30, Text = L.T("Забрать в хаб", "Move into the hub") };
            btn.Click += delegate { DeviceOwner.AskRelease(); };   // отдельный WaterLook закроется, таймер займёт экран
            host.Controls.Add(lbl);
            host.Controls.Add(btn);
        }

        // ---------------- экспорт ----------------
        ToolStripItem[] TrayItems()
        {
            if (panel != null) return panel.TrayItems();
            return new ToolStripItem[]
            {
                new ToolStripMenuItem(WaitingText) { Enabled = false },
                new ToolStripMenuItem(L.T("Забрать в хаб", "Move into the hub"), null, delegate { DeviceOwner.AskRelease(); }),
            };
        }

        IDictionary<string, object> Api(string method, string path, IDictionary<string, object> body)
        {
            Dictionary<string, object> res = new Dictionary<string, object>();
            ApiResult r;
            ApiHandler a = api;
            if (stopped) r = ApiResult.Error(503, "WaterLook is stopped in the hub");
            else if (a == null)
            {
                r = ApiResult.Error(503, "screen unavailable: WaterLook is running on its own");
            }
            else
            {
                Dictionary<string, object> b = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                if (body != null) foreach (KeyValuePair<string, object> kv in body) b[kv.Key] = kv.Value;
                r = a.Handle(method, path, b);
            }
            res["code"] = r.Code;
            res["body"] = r.Body;
            return res;
        }

        void SetLanguage(string lang)
        {
            language = lang;
            L.Set(lang);
            if (panel != null)
            {
                panel.RebuildUi();
                CoolerController c = ctl;
                ThreadPool.QueueUserWorkItem(delegate { c.LanguageChanged(); });
            }
            else BuildWaiting();
            Notify();
        }

        void Stop()
        {
            if (stopped) return;
            stopped = true;
            takeTimer.Stop();
            if (watch != null) watch.Dispose();
            if (ctl != null) ctl.Dispose();
            owner.Dispose();
        }
    }
}
