// Команды HTTP API экрана водянки. Контроллер потокобезопасен, поэтому команды выполняются
// прямо в потоке сервера. Команды экрана и темы ограничены по частоте (не больше 5 за 2 с),
// чтобы никакой скрипт не устроил мигание. C# 5.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace WaterLook
{
    class ApiBadRequest : Exception
    {
        public ApiBadRequest(string message) : base(message) { }
    }

    public class ApiHandler
    {
        readonly CoolerController ctl;
        readonly Action settingsChangedUi;

        static readonly string[] Endpoints = {
            "GET  /api/health                         no key needed",
            "GET  /api/status",
            "POST /api/screen   {on: true|false}",
            "POST /api/theme    {theme: 0..2} | {step: 'next'|'prev'} | {sync: 0..2}",
            "POST /api/source   {source: 'cpu'|'gpu'|'alternate'|'manual', alternateSeconds}",
            "POST /api/manual   {temp: '45.128', load: 0..100, mhz, label: 'cpu'|'gpu'}   switches to manual mode",
            "POST /api/sending  {enabled: true|false}",
        };

        public ApiHandler(CoolerController ctl, Action settingsChangedUi)
        {
            this.ctl = ctl;
            this.settingsChangedUi = settingsChangedUi;
        }

        public ApiResult Handle(string method, string path, Dictionary<string, object> body)
        {
            try
            {
                switch (path)
                {
                    case "/":
                    case "/api":
                        if (method != "GET") return MethodNotAllowed();
                        Dictionary<string, object> idx = new Dictionary<string, object>();
                        idx["endpoints"] = Endpoints;
                        return ApiResult.Ok(idx);

                    case "/api/status":
                        if (method != "GET") return MethodNotAllowed();
                        return StatusResult();

                    case "/api/screen":
                    {
                        if (method != "POST") return MethodNotAllowed();
                        bool on;
                        if (!TryBool(body, "on", out on)) throw new ApiBadRequest("on is required");
                        return Done(ctl.SetScreen(on));
                    }

                    case "/api/theme":
                    {
                        if (method != "POST") return MethodNotAllowed();
                        int t;
                        string step = GetString(body, "step");
                        if (TryInt(body, "sync", 0, PrimeLcDevice.ThemeCount - 1, out t)) { ctl.SyncTheme(t); return StatusResult(); }
                        if (TryInt(body, "theme", 0, PrimeLcDevice.ThemeCount - 1, out t)) return Done(ctl.SelectTheme(t));
                        if (step != null)
                        {
                            switch (step.Trim().ToLowerInvariant())
                            {
                                case "next": return Done(ctl.StepTheme(true));
                                case "prev": case "previous": return Done(ctl.StepTheme(false));
                                default: throw new ApiBadRequest("step must be 'next' or 'prev'");
                            }
                        }
                        throw new ApiBadRequest("give theme, step or sync");
                    }

                    case "/api/source":
                    {
                        if (method != "POST") return MethodNotAllowed();
                        string s = GetString(body, "source");
                        int sec;
                        bool hasSec = TryInt(body, "alternateSeconds", 1, 600, out sec);
                        if (s == null && !hasSec) throw new ApiBadRequest("give source and/or alternateSeconds");
                        if (s != null) ctl.Settings.Source = ParseSource(s).ToString();
                        if (hasSec) ctl.Settings.AlternateSeconds = sec;
                        ctl.SettingsChanged();
                        settingsChangedUi();
                        return StatusResult();
                    }

                    case "/api/manual":
                    {
                        if (method != "POST") return MethodNotAllowed();
                        AppSettings st = ctl.Settings;
                        ScreenNumber? temp = TryScreen(body, "temp", 255, 255);
                        int mhz, loadPct;
                        // загрузку экран печатает только целым числом
                        bool hasLoad = TryInt(body, "load", 0, 100, out loadPct);
                        bool any = temp.HasValue || hasLoad;
                        bool hasMhz = TryInt(body, "mhz", 0, 65535, out mhz);
                        string label = GetString(body, "label");
                        if (label != null)
                        {
                            label = label.Trim().ToLowerInvariant();
                            if (label != "cpu" && label != "gpu") throw new ApiBadRequest("label must be 'cpu' or 'gpu'");
                        }
                        if (!any && !hasMhz && label == null) throw new ApiBadRequest("give temp, load, mhz and/or label");
                        if (temp.HasValue) st.ManualTempScreen = temp.Value.ToString();
                        if (hasLoad) st.ManualLoadPercent = loadPct;
                        if (hasMhz) st.ManualMhz = mhz;
                        if (label != null) st.ManualLabel = label == "gpu" ? "Gpu" : "Cpu";
                        st.Source = SourceMode.Manual.ToString();
                        ctl.SettingsChanged();
                        settingsChangedUi();
                        return StatusResult();
                    }

                    case "/api/sending":
                    {
                        if (method != "POST") return MethodNotAllowed();
                        bool en;
                        if (!TryBool(body, "enabled", out en)) throw new ApiBadRequest("enabled is required");
                        ctl.Settings.SendData = en;
                        ctl.SettingsChanged();
                        settingsChangedUi();
                        return StatusResult();
                    }

                    default:
                        return ApiResult.Error(404, "unknown endpoint, see GET /api");
                }
            }
            catch (ApiBadRequest ex) { return ApiResult.Error(400, ex.Message); }
        }

        ApiResult Done(bool? r)
        {
            if (r == null) return ApiResult.Error(503, "screen unavailable: " + ctl.Status);
            if (r == false) return ApiResult.Error(429, "too many screen/theme commands: at most 5 per 2 seconds");
            return StatusResult();
        }

        ApiResult StatusResult()
        {
            AppSettings s = ctl.Settings;
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["connected"] = ctl.Connected;
            d["status"] = ctl.Status;
            d["screenOn"] = s.ScreenOn && !ctl.IsAutoOff;
            d["autoOff"] = ctl.IsAutoOff;
            d["theme"] = s.Theme;
            d["themeName"] = PrimeLcDevice.ThemeNames()[s.Theme];
            d["sending"] = s.SendData;
            d["source"] = s.GetSource().ToString().ToLowerInvariant();
            d["alternateSeconds"] = s.AlternateSeconds;
            d["shown"] = ctl.LastSent == ScreenSource.Cpu ? "cpu" : "gpu";
            Dictionary<string, object> man = new Dictionary<string, object>();
            man["label"] = s.ManualLabel.ToLowerInvariant();
            man["temp"] = s.GetManualTemp().ToString();   // текстом, как на экране: «5.128»
            man["load"] = s.ManualLoadPercent;
            man["mhz"] = s.ManualMhz;
            d["manual"] = man;
            d["cpu"] = ReadingJson(ctl.LastCpu);
            d["gpu"] = ReadingJson(ctl.LastGpu);
            d["primeLcRunning"] = ctl.PrimeLcRunning;
            return ApiResult.Ok(d);
        }

        static Dictionary<string, object> ReadingJson(Reading r)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["temp"] = r.Temp.HasValue ? (object)Math.Round(r.Temp.Value, 1) : null;
            d["load"] = r.Load.HasValue ? (object)Math.Round(r.Load.Value, 1) : null;
            d["mhz"] = r.Mhz.HasValue ? (object)r.Mhz.Value : null;
            return d;
        }

        static ApiResult MethodNotAllowed() { return ApiResult.Error(405, "method not allowed"); }

        static SourceMode ParseSource(string s)
        {
            switch (s.Trim().ToLowerInvariant())
            {
                case "cpu": return SourceMode.Cpu;
                case "gpu": return SourceMode.Gpu;
                case "alternate": case "both": return SourceMode.Alternate;
                case "manual": return SourceMode.Manual;
                default: throw new ApiBadRequest("source must be one of: cpu, gpu, alternate, manual");
            }
        }

        static string GetString(Dictionary<string, object> body, string name)
        {
            object o;
            if (!body.TryGetValue(name, out o) || o == null) return null;
            string s = o as string;
            if (s == null) throw new ApiBadRequest(name + " must be a string");
            return s;
        }

        static bool TryBool(Dictionary<string, object> body, string name, out bool value)
        {
            value = false;
            object o;
            if (!body.TryGetValue(name, out o) || o == null) return false;
            if (o is bool) { value = (bool)o; return true; }
            throw new ApiBadRequest(name + " must be true or false");
        }

        /// <summary>Число для экрана: строка «5.128» или число 5.128; после точки — число 0..255, как его напечатает экран.</summary>
        static ScreenNumber? TryScreen(Dictionary<string, object> body, string name, int maxWhole, int maxFrac)
        {
            object o;
            if (!body.TryGetValue(name, out o) || o == null) return null;
            string text = o as string;
            if (text == null)
            {
                if (o is bool || o is Dictionary<string, object> || o is object[]) throw new ApiBadRequest(name + " must be a number or a string like \"45.128\"");
                text = Convert.ToString(o, CultureInfo.InvariantCulture);   // JSON 5.10 приходит decimal и даёт «5.10»
            }
            string err;
            ScreenNumber? n = ScreenNumber.Parse(text, maxWhole, maxFrac, out err);
            if (n == null) throw new ApiBadRequest(name + ": " + err);
            return n;
        }

        static bool TryInt(Dictionary<string, object> body, string name, int min, int max, out int value)
        {
            value = 0;
            object o;
            if (!body.TryGetValue(name, out o) || o == null) return false;
            double d;
            try
            {
                if (o is string) d = double.Parse((string)o, CultureInfo.InvariantCulture);
                else d = Convert.ToDouble(o, CultureInfo.InvariantCulture);
            }
            catch { throw new ApiBadRequest(name + " must be a number"); }
            if (double.IsNaN(d) || d < min || d > max || d != Math.Floor(d)) throw new ApiBadRequest(string.Format("{0} must be an integer in {1}..{2}", name, min, max));
            value = (int)d;
            return true;
        }
    }
}
