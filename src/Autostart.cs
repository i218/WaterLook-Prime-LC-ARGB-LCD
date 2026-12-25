// Автозапуск отдельного WaterLook: задача планировщика на пользователя с наивысшими правами. C# 5.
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
}
