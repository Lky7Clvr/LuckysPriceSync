using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace LuckysPriceSync
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            using var singleInstance = new Mutex(true, "LuckysPriceSync_SingleInstance_Mutex", out bool createdNew);
            if (!createdNew)
            {
                MessageBox.Show(
                    "Lucky's Price Sync is already running. Check the tray icon near your clock.",
                    "Lucky's Price Sync",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information
                );
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetHighDpiMode(HighDpiMode.SystemAware);

            bool startMinimized = args != null && args.Any(a =>
                string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "-minimized", StringComparison.OrdinalIgnoreCase));

            Application.Run(new MainForm(startMinimized));
        }
    }
}
