// Отдельный запуск WaterLook: окно с панелью экрана, иконка в трее, автозапуск, язык, локальный API.
// Внутри хаба этого файла нет в работе: там окно, трей, автозапуск и API — хаба (см. HubModule.cs). C# 5.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace WaterLook
{
    public class MainForm : Form
    {
        readonly AppSettings settings;
        readonly CoolerController ctl;
        readonly CoolerPanel panel;
        readonly SystemWatch watch;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        readonly Icon iconOn = AppIcon.Create(true), iconOff = AppIcon.Create(false);
        readonly ApiServer api;
        readonly bool startHidden;

        CheckBox chkTray, chkAutostart, chkApi;
        ComboBox cmbLang;
        NumericUpDown numPort;
        Label lblApi;
        bool updatingUi, exiting;
        bool apiInactive;
        DateTime apiRetryAt = DateTime.MinValue;
        readonly List<Control> shellControls = new List<Control>();

        public MainForm(AppSettings s, bool startInTray)
        {
            settings = s;
            startHidden = startInTray;
            ctl = new CoolerController(s);
            panel = new CoolerPanel(s, ctl) { Left = 0, Top = 0 };
            panel.Refreshed += delegate { OnPanelRefreshed(); };
            Controls.Add(panel);
            watch = new SystemWatch(ctl);
            api = new ApiServer(new ApiHandler(ctl, delegate { try { BeginInvoke((MethodInvoker)panel.SettingsToUi); } catch { } }).Handle);

            Icon = iconOn;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            BuildShellUi();
            BuildTray();
        }

        // ---------------- построение ----------------
        /// <summary>Настройки программы под панелью экрана: трей, автозапуск, язык, API.</summary>
        void BuildShellUi()
        {
            Text = L.T("WaterLook — экран водянки ASUS Prime LC", "WaterLook — ASUS Prime LC cooler screen");
            foreach (Control c in shellControls) { Controls.Remove(c); c.Dispose(); }
            shellControls.Clear();

            int y = panel.Bottom;
            GroupBox gApp = Group(L.T("Программа", "Program"), ref y, 100);
            chkTray = CoolerPanel.Check(gApp, L.T("Иконка в трее (крестик сворачивает в трей)", "Tray icon (the close button minimizes to the tray)"), 22);
            chkAutostart = CoolerPanel.Check(gApp, L.T("Запускать вместе с Windows (с правами администратора)", "Start with Windows (with administrator rights)"), 44);
            gApp.Controls.Add(new Label { Text = L.T("Язык:", "Language:"), Left = 12, Top = 72, Width = 70 });
            cmbLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 84, Top = 68, Width = 160 };
            foreach (string l in L.Settings) cmbLang.Items.Add(L.SettingName(l));
            cmbLang.SelectedIndexChanged += delegate { if (!updatingUi) OnLanguageUi(); };
            gApp.Controls.Add(cmbLang);

            GroupBox gApi = Group("API", ref y, 78);
            chkApi = CoolerPanel.Check(gApi, L.T("Локальный API: http://127.0.0.1:", "Local API: http://127.0.0.1:"), 22);
            chkApi.Width = 200;
            numPort = new NumericUpDown { Left = 214, Top = 22, Width = 70, Minimum = 1024, Maximum = 65535 };
            gApi.Controls.Add(numPort);
            Button btnKeys = new Button { Text = L.T("Ключи…", "Keys…"), Left = 312, Top = 21, Width = 100 };
            btnKeys.Click += delegate { using (KeysForm f = new KeysForm(settings, delegate { UpdateApi(); })) f.ShowDialog(this); };
            gApi.Controls.Add(btnKeys);
            lblApi = new Label { Left = 12, Top = 52, Width = 400, ForeColor = SystemColors.GrayText };
            gApi.Controls.Add(lblApi);

            ClientSize = new Size(440, y + 2);

            updatingUi = true;
            try
            {
                chkTray.Checked = settings.TrayEnabled;
                chkAutostart.Checked = settings.StartWithWindows;
                chkApi.Checked = settings.ApiEnabled;
                numPort.Value = settings.ApiPort;
                cmbLang.SelectedIndex = Math.Max(0, Array.IndexOf(L.Settings, settings.Language));
            }
            finally { updatingUi = false; }

            EventHandler onSet = delegate { OnSettingsUi(); };
            foreach (CheckBox c in new[] { chkTray, chkAutostart, chkApi }) c.CheckedChanged += onSet;
            numPort.ValueChanged += onSet;
        }

        GroupBox Group(string title, ref int y, int h)
        {
            GroupBox g = new GroupBox { Text = title, Left = 10, Top = y, Width = 420, Height = h };
            Controls.Add(g);
            shellControls.Add(g);
            y += h + 8;
            return g;
        }

        /// <summary>Пересобрать окно на текущем языке: все элементы создаются заново, настройки не меняются.</summary>
        void RebuildUi()
        {
            SuspendLayout();
            try
            {
                panel.RebuildUi();
                BuildShellUi();
                RebuildTrayMenu();
                UpdateApi();
            }
            finally { ResumeLayout(); }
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

        // ---------------- трей ----------------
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
            trayMenu.Items.AddRange(panel.TrayItems());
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

        void OnPanelRefreshed()
        {
            // API слушает только копия того, кто за компьютером: порт один на всех пользователей
            if (ctl.Inactive != apiInactive || (!ctl.Inactive && settings.ApiEnabled && !api.Running && DateTime.UtcNow >= apiRetryAt))
            {
                apiInactive = ctl.Inactive;
                apiRetryAt = DateTime.UtcNow.AddSeconds(5);
                UpdateApi();
            }
            tray.Icon = panel.IsLit ? iconOn : iconOff;
            tray.Text = panel.TrayText;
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
            watch.Dispose();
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

        /// <summary>Закрыть программу совсем (пункт «Выход» или просьба хаба отдать экран).</summary>
        public void ExitApp()
        {
            exiting = true;
            Close();
        }

        // ---------------- настройки программы ----------------
        void OnSettingsUi()
        {
            if (updatingUi) return;
            bool autostartChanged = settings.StartWithWindows != chkAutostart.Checked;
            settings.TrayEnabled = chkTray.Checked;
            settings.StartWithWindows = chkAutostart.Checked;
            settings.ApiEnabled = chkApi.Checked;
            settings.ApiPort = (int)numPort.Value;
            tray.Visible = settings.TrayEnabled;
            if (autostartChanged && !Autostart.Apply(settings.StartWithWindows, this))
            {
                settings.StartWithWindows = !settings.StartWithWindows;   // UAC отменили или ошибка: галочка обратно
                updatingUi = true;
                try { chkAutostart.Checked = settings.StartWithWindows; } finally { updatingUi = false; }
            }
            ThreadPool.QueueUserWorkItem(delegate { ctl.SettingsChanged(); });   // сохраняет settings.json
            UpdateApi();
        }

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
}
