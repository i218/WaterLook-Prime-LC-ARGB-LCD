// Системные события для автоматики экрана: блокировка, смена сеанса, сон. CoolerController
// работает в своих потоках, поэтому события передаются ему прямо из ThreadPool, без окна.
// Одинаково работает в отдельном WaterLook и внутри хаба. C# 5.
using System;
using System.Threading;
using Microsoft.Win32;

namespace WaterLook
{
    public sealed class SystemWatch : IDisposable
    {
        readonly CoolerController ctl;
        volatile bool disposed;

        public SystemWatch(CoolerController ctl)
        {
            this.ctl = ctl;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        void Queue(Action a)
        {
            ThreadPool.QueueUserWorkItem(delegate { if (!disposed) a(); });
        }

        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock) Queue(ctl.OnSessionLock);
            else if (e.Reason == SessionSwitchReason.SessionUnlock) Queue(ctl.OnSessionUnlock);
            else Queue(ctl.OnConsoleChanged);   // смена пользователя, удалённый вход
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            // Suspend — синхронно: после возврата из обработчика система может уснуть
            if (e.Mode == PowerModes.Suspend) { if (!disposed) ctl.OnSuspend(); }
            else if (e.Mode == PowerModes.Resume) Queue(ctl.OnResume);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }
    }
}
