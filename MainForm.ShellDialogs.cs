using System.Windows.Forms;

namespace Ceprkac
{
    public partial class MainForm
    {
        /// <summary>
        /// Shows a Windows common dialog (open/save file, folder picker) with the injected-module cleaner
        /// paused. The picker loads shell extensions into this process; unloading one while the dialog is
        /// open crashed Ceprkac inside shell32.dll. Use this for every CommonDialog instead of ShowDialog.
        /// </summary>
        private DialogResult ShowShellDialog(CommonDialog dialog)
        {
            var cleaner = InjectedModuleCleaner.Instance;
            if (cleaner == null) return dialog.ShowDialog(this);
            using (cleaner.PauseForShellDialog())
                return dialog.ShowDialog(this);
        }
    }
}
