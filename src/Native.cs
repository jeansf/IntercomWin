using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace IntercomWin
{
    internal static class Native
    {
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        const int DWMWCP_ROUND = 2;
        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [StructLayout(LayoutKind.Sequential)]
        struct FLASHWINFO
        {
            public uint cbSize;
            public IntPtr hwnd;
            public uint dwFlags;
            public uint uCount;
            public uint dwTimeout;
        }

        [DllImport("user32.dll")]
        static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

        /// <summary>Cantos arredondados e moldura escura do Windows 11 (no 10 não faz nada).</summary>
        public static void StyleWindow(IntPtr hwnd)
        {
            try
            {
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                int dark = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            }
            catch { /* Windows antigo */ }
        }

        /// <summary>
        /// Janela que não rouba o foco ao aparecer nem ao ser clicada (o aviso de chamada não atrapalha quem
        /// está digitando) e fica fora do Alt+Tab.
        /// </summary>
        public static void MakeNoActivateToolWindow(IntPtr hwnd)
        {
            try
            {
                long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
            }
            catch (Exception e) { Log.Error(e); }
        }

        /// <summary>Pisca o botão na barra de tarefas até a janela ganhar foco (ou para, com stop).</summary>
        public static void Flash(IntPtr hwnd, bool stop = false)
        {
            try
            {
                var info = new FLASHWINFO
                {
                    cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                    hwnd = hwnd,
                    dwFlags = stop ? 0u : 3u | 12u, // FLASHW_ALL | FLASHW_TIMERNOFG
                    uCount = uint.MaxValue,
                    dwTimeout = 0
                };
                FlashWindowEx(ref info);
            }
            catch { /* ignore */ }
        }

        public static void OpenUri(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error(ex); }
        }
    }

    /// <summary>Iniciar com o Windows (HKCU\...\Run). Não se chama "Startup": colide com o evento Application.Startup.</summary>
    internal static class AutoStart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "IntercomWin";

        public static bool IsEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
                return key?.GetValue(RunName) != null;
            }
            catch { return false; }
        }

        public static void Set(bool enable)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
                if (enable && Environment.ProcessPath != null)
                    key.SetValue(RunName, "\"" + Environment.ProcessPath + "\" --bandeja"); // inicia só na bandeja
                else
                    key.DeleteValue(RunName, false);
            }
            catch (Exception ex) { Log.Error(ex); }
        }
    }
}
