// Иконка экрана водянки для трея и окна: рисуется кодом. C# 5.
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
}
