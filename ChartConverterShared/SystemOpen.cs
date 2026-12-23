using System;
using System.Diagnostics;
using UILayout;

namespace ChartConverter
{
    public static class SystemOpen
    {
        /// <summary>
        /// Opens a folder in the system's file manager, or an address in its browser (with xdg-open on Linux).
        /// </summary>
        public static void Open(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex)
            {
                Layout.Current.ShowContinuePopup("Couldn't open " + target + ":\n" + ex.Message);
            }
        }
    }
}
