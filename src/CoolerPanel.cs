// Панель экрана водянки: экран и тема, данные на экране, температура процессора, автоматика, статус.
// Одна и та же панель стоит в отдельном окне WaterLook (Shell.cs) и во вкладке хаба (HubModule.cs).
// Трей, автозапуск, язык и API к панели не относятся: ими владеет тот, кто её показывает.
// CoolerController работает в своих потоках, панель только читает его и передаёт команды. C# 5.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;

namespace WaterLook
{
    public class CoolerPanel : UserControl
    {
        readonly AppSettings settings;
        readonly CoolerController ctl;

        CheckBox chkScreen, chkSend, chkOffLock, chkOffSleep;
        ComboBox cmbTheme, cmbSource, cmbManLabel;
        NumericUpDown numAlt, numManLoad, numManMhz;
        TextBox txtTemp, txtManTemp;
        Label lblCpu, lblGpu, lblTemp, lblStatus, lblWarn;
        bool updatingUi;
        readonly List<ToolTip> tips = new List<ToolTip>();   // подсказки: пересоздаются вместе с панелью при смене языка
        readonly ToolTip errTip = new ToolTip();

        /// <summary>Панель обновилась по контроллеру: пора обновить иконку и подсказку трея.</summary>
        public event EventHandler Refreshed;

        /// <summary>Экран горит: подключён, включён и не погашен автоматикой.</summary>
        public bool IsLit { get; private set; }
        /// <summary>Подсказка для иконки в трее, не длиннее 63 символов.</summary>
        public string TrayText { get; private set; }

        static readonly SourceMode[] SourceOrder = { SourceMode.Cpu, SourceMode.Gpu, SourceMode.Alternate, SourceMode.Manual };
        static string[] SourceNames
        {
            get { return new[] { L.T("Процессор", "CPU"), L.T("Видеокарта", "GPU"), L.T("По очереди", "Alternate"), L.T("Вручную", "Manual") }; }
        }

        public CoolerPanel(AppSettings s, CoolerController ctl)
        {
            settings = s;
            this.ctl = ctl;
            TrayText = "WaterLook";
            Font = new Font("Segoe UI", 9f);
            Width = 440;
            // Changed приходит из потоков контроллера
            ctl.Changed += delegate { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)RefreshUi); } catch { } };
            BuildUi();
            SettingsToUi();
        }

        public CoolerController Controller { get { return ctl; } }

        // ---------------- построение ----------------
        ToolTip Tip()
        {
            ToolTip t = new ToolTip();
            tips.Add(t);
            return t;
        }

        /// <summary>Пересобрать панель на текущем языке: все элементы создаются заново, настройки не меняются.</summary>
        public void RebuildUi()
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
                RefreshUi();
            }
            finally { ResumeLayout(); }
        }

        void BuildUi()
        {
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
            apply.Click += delegate { settings.CpuTempSource = txtTemp.Text.Trim(); ThreadPool.QueueUserWorkItem(delegate { ctl.SettingsChanged(); }); };
            gTemp.Controls.Add(apply);
            lblTemp = new Label { Left = 12, Top = 52, Width = 400, ForeColor = SystemColors.GrayText };
            gTemp.Controls.Add(lblTemp);
            Tip().SetToolTip(txtTemp, L.T("Пусто — драйвер PawnIO (AMD Ryzen). off — не читать. ec:0xNN или hwm:B:0xNN — регистр ASUS WMI. Нужны права администратора.",
                "Empty — PawnIO driver (AMD Ryzen). off — do not read. ec:0xNN or hwm:B:0xNN — an ASUS WMI register. Requires administrator rights."));

            GroupBox gAuto = Group(L.T("Автоматика", "Automation"), ref y, 72);
            chkOffLock = Check(gAuto, L.T("Гасить экран при блокировке ПК", "Turn the screen off when the PC is locked"), 22);
            chkOffSleep = Check(gAuto, L.T("Гасить экран при сне ПК", "Turn the screen off when the PC sleeps"), 44);

            lblStatus = new Label { Left = 10, Top = y + 2, Width = 420, Height = 36, ForeColor = SystemColors.GrayText };
            Controls.Add(lblStatus);
            Height = y + 42;

            EventHandler onSet = delegate { OnSettingsUi(); };
            foreach (CheckBox c in new[] { chkSend, chkOffLock, chkOffSleep }) c.CheckedChanged += onSet;
            cmbSource.SelectedIndexChanged += onSet;
            numAlt.ValueChanged += onSet;
            cmbManLabel.SelectedIndexChanged += onSet;
            // числа применяются по мере ввода, без Enter
            txtManTemp.TextChanged += onSet;
            numManLoad.ValueChanged += onSet;
            numManLoad.KeyUp += delegate { OnSettingsUi(); };
            numManMhz.ValueChanged += onSet;
            numManMhz.KeyUp += delegate { OnSettingsUi(); };
        }

        GroupBox Group(string title, ref int y, int h)
        {
            GroupBox g = new GroupBox { Text = title, Left = 10, Top = y, Width = 420, Height = h };
            Controls.Add(g);
            y += h + 8;
            return g;
        }
        internal static CheckBox Check(Control parent, string text, int top)
        {
            CheckBox c = new CheckBox { Text = text, Left = 12, Top = top, Width = 396 };
            parent.Controls.Add(c);
            return c;
        }

        // ---------------- пункты меню трея ----------------
        /// <summary>Пункты водянки для меню трея: экран, тема, что показывать, галочки автоматики.
        /// Строятся заново при каждом открытии меню. Без «Открыть», «Язык» и «Выход» — их добавляет владелец трея.</summary>
        public ToolStripItem[] TrayItems()
        {
            List<ToolStripItem> items = new List<ToolStripItem>();
            items.Add(new ToolStripMenuItem(settings.ScreenOn ? L.T("Погасить экран", "Turn screen off") : L.T("Включить экран", "Turn screen on"), null,
                delegate { ScreenCommand(ctl.SetScreen(!settings.ScreenOn)); }) { Enabled = ctl.Connected });
            ToolStripMenuItem themes = new ToolStripMenuItem(L.T("Тема", "Theme")) { Enabled = ctl.Connected };
            string[] themeNames = PrimeLcDevice.ThemeNames();
            for (int i = 0; i < PrimeLcDevice.ThemeCount; i++)
            {
                int ii = i;
                themes.DropDownItems.Add(new ToolStripMenuItem(themeNames[i], null, delegate { ScreenCommand(ctl.SelectTheme(ii)); }) { Checked = settings.Theme == i });
            }
            items.Add(themes);
            ToolStripMenuItem src = new ToolStripMenuItem(L.T("Показывать", "Show"));
            string[] sourceNames = SourceNames;
            for (int i = 0; i < SourceOrder.Length; i++)
            {
                int ii = i;
                src.DropDownItems.Add(new ToolStripMenuItem(sourceNames[i], null, delegate { cmbSource.SelectedIndex = ii; }) { Checked = settings.GetSource() == SourceOrder[i] });
            }
            items.Add(src);
            items.Add(new ToolStripSeparator());
            items.Add(new ToolStripMenuItem(L.T("Гасить при блокировке", "Turn off when locked"), null, delegate { chkOffLock.Checked = !chkOffLock.Checked; }) { Checked = settings.OffOnLock });
            items.Add(new ToolStripMenuItem(L.T("Гасить при сне", "Turn off during sleep"), null, delegate { chkOffSleep.Checked = !chkOffSleep.Checked; }) { Checked = settings.OffOnSleep });
            return items.ToArray();
        }

        // ---------------- синхронизация ----------------
        /// <summary>Показать настройки (их могли поменять через API).</summary>
        public void SettingsToUi()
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
                chkOffLock.Checked = settings.OffOnLock;
                chkOffSleep.Checked = settings.OffOnSleep;
            }
            finally { updatingUi = false; }
        }

        /// <summary>Показать, что сейчас у контроллера: датчики, источник температуры, статус.</summary>
        public void RefreshUi()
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
            IsLit = ctl.Connected && settings.ScreenOn && !ctl.IsAutoOff;
            string t = ctl.Inactive ? L.T("WaterLook — за компьютером другой пользователь", "WaterLook — another user is at the PC")
                : !ctl.Connected ? L.T("WaterLook — экран не найден", "WaterLook — screen not found")
                : ctl.IsAutoOff ? L.T("WaterLook — погашен (блокировка/сон)", "WaterLook — off (lock/sleep)")
                : !settings.ScreenOn ? L.T("WaterLook — экран выключен", "WaterLook — screen off")
                : "WaterLook — CPU " + Short(ctl.LastCpu) + (ctl.GpuName != "" ? ", GPU " + Short(ctl.LastGpu) : "");
            TrayText = t.Length > 63 ? t.Substring(0, 63) : t;
            if (Refreshed != null) Refreshed(this, EventArgs.Empty);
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
            settings.OffOnLock = chkOffLock.Checked;
            settings.OffOnSleep = chkOffSleep.Checked;
            ThreadPool.QueueUserWorkItem(delegate { ctl.SettingsChanged(); });   // сохраняет settings.json
        }

        void EnableManual()
        {
            bool m = settings.GetSource() == SourceMode.Manual;
            foreach (Control c in new Control[] { cmbManLabel, txtManTemp, numManLoad, numManMhz }) c.Enabled = m;
        }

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
            if (!decimal.TryParse(t, NumberStyles.Number, new CultureInfo("ru-RU"), out v)) return n.Value;
            return Math.Max(n.Minimum, Math.Min(n.Maximum, Math.Round(v, n.DecimalPlaces)));
        }
    }
}
