// Точка входа отдельного WaterLook: один экземпляр на сеанс, копия с правами через задачу, захват экрана, окно. C# 5.
using System;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace WaterLook
{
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

            // экран уже ведёт хаб: показать его окно вместо второй копии
            if (DeviceOwner.IsTaken()) { DeviceOwner.AskShow(); return; }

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
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

                DeviceOwner owner = new DeviceOwner();
                if (!owner.TryTake()) { owner.Dispose(); DeviceOwner.AskShow(); return; }

                AppSettings settings = AppSettings.Load();
                MainForm form = new MainForm(settings, startInTray);
                owner.ShowRequested += form.ShowMain;
                owner.ReleaseRequested += form.ExitApp;   // хаб забирает экран: закрыться, экран остаётся как есть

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
                owner.Dispose();
            }
        }
    }
}
