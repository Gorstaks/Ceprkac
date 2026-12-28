using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;
using Windows.Security.Credentials.UI;

namespace Ceprkac
{
    // Owner verification, removal of stored card security codes, explicit wallet filling,
    // and the privacy tools added to the main menu.
    public partial class MainForm
    {
        // 
        // Owner verification (Windows Hello) before revealing or exporting secrets
        // 

        private static readonly TimeSpan OwnerVerificationLifetime = TimeSpan.FromMinutes(5);
        private DateTime ownerVerifiedUntil = DateTime.MinValue;

        [ComImport, Guid("39E050C3-4E74-441A-8DC0-B81104DF949C"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        private interface IUserConsentVerifierInterop
        {
            [return: MarshalAs(UnmanagedType.IInspectable)]
            object RequestVerificationForWindowAsync(IntPtr appWindow, [MarshalAs(UnmanagedType.HString)] string message, [In] ref Guid riid);
        }

        /// <summary>
        /// Asks Windows Hello (PIN, fingerprint or face) to confirm the person at the keyboard
        /// owns this Windows account. A success is remembered for five minutes. When Windows
        /// Hello is not set up the user is warned and may continue, since there is nothing
        /// stronger to check against.
        /// </summary>
        private async Task<bool> VerifyOwner()
        {
            if (DateTime.UtcNow < ownerVerifiedUntil) return true;
            const string prompt = "Ceprkac: confirm it's you to view or export saved passwords and payment details.";

            UserConsentVerifierAvailability availability;
            try { availability = await UserConsentVerifier.CheckAvailabilityAsync().AsTask(); }
            catch (Exception ex)
            {
                Logger.Error("OWNER", "CheckAvailability", ex);
                availability = UserConsentVerifierAvailability.DeviceNotPresent;
            }

            if (availability != UserConsentVerifierAvailability.Available)
            {
                Logger.Log("OWNER", $"Windows Hello unavailable ({availability}).");
                return MessageBox.Show(this,
                    "Windows Hello is not set up on this PC, so Ceprkac cannot confirm it's you.\r\n\r\n" +
                    "Anyone signed in to this Windows account can view saved passwords and payment details. " +
                    "Set up a PIN in Windows Settings > Accounts > Sign-in options to protect them.\r\n\r\nContinue?",
                    "Ceprkac", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
            }

            UserConsentVerificationResult result;
            try
            {
                result = await RequestVerificationForThisWindow(prompt);
            }
            catch (Exception ex)
            {
                // The window-parented API is the right one for desktop apps; the plain call
                // still works but its dialog may open behind the browser window.
                Logger.Error("OWNER", "RequestVerificationForWindow", ex);
                try { result = await UserConsentVerifier.RequestVerificationAsync(prompt).AsTask(); }
                catch (Exception ex2)
                {
                    Logger.Error("OWNER", "RequestVerification", ex2);
                    MessageBox.Show(this, "Windows Hello verification failed to start.", "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
            }

            Logger.Log("OWNER", $"Verification result: {result}.");
            if (result == UserConsentVerificationResult.Verified)
            {
                ownerVerifiedUntil = DateTime.UtcNow + OwnerVerificationLifetime;
                return true;
            }
            statusLabel.Text = "Identity not verified.";
            return false;
        }

        private Task<UserConsentVerificationResult> RequestVerificationForThisWindow(string message)
        {
            var factory = WindowsRuntimeMarshal.GetActivationFactory(typeof(UserConsentVerifier));
            var interop = (IUserConsentVerifierInterop)factory;
            var iid = typeof(IAsyncOperation<UserConsentVerificationResult>).GUID;
            var op = (IAsyncOperation<UserConsentVerificationResult>)interop.RequestVerificationForWindowAsync(Handle, message, ref iid);
            return op.AsTask();
        }

        // 
        // Card security codes are no longer stored. Older cards.dat / wallet.dat files may
        // still contain them, so they are removed from disk the first time the file loads.
        // 

        private static void StripLegacyCodes(string file, string json)
        {
            var cleaned = WalletCodec.StripLegacyCodeFields(json);
            if (ReferenceEquals(cleaned, json)) return;
            try
            {
                var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(cleaned), null, DataProtectionScope.CurrentUser);
                var tmp = file + ".tmp";
                File.WriteAllBytes(tmp, encrypted);
                File.Replace(tmp, file, null);
                Logger.Log("WALLET", $"Removed stored card security codes from {Path.GetFileName(file)}.");
            }
            catch (Exception ex) { Logger.Error("WALLET", "StripLegacyCodes", ex); }
        }

        /// <summary>The page origin as a JavaScript string literal, comparable to location.origin.</summary>
        private static string JsonOrigin(Uri page)
            => System.Text.Json.JsonSerializer.Serialize(CredentialOrigin.WebOrigin(page));

        // 
        // Wallet filling happens only when the user picks a profile from the page's context
        // menu, only on HTTPS, and only if the page has not navigated since the menu opened.
        // 

        private void AddWalletMenuItems(IList<CoreWebView2ContextMenuItem> items, CoreWebView2 core)
        {
            if (savedProfiles.Count == 0) return;
            string pageUrl = SafeSource(core);
            if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) || page.Scheme != Uri.UriSchemeHttps) return;

            CoreWebView2Environment? env = null;
            try { env = core.Environment; } catch { }
            env ??= sharedEnvironment;
            if (env == null) return;

            try
            {
                var submenu = env.CreateContextMenuItem("Fill address / card", null, CoreWebView2ContextMenuItemKind.Submenu);
                foreach (var profile in savedProfiles)
                {
                    var p = profile;
                    var item = env.CreateContextMenuItem(p.Display, null, CoreWebView2ContextMenuItemKind.Command);
                    item.CustomItemSelected += (_, _) =>
                    {
                        try { BeginInvoke(new Action(() => { _ = FillProfile(core, p, pageUrl); })); }
                        catch (Exception ex) { Logger.Error("WALLET", "invoke fill", ex); }
                    };
                    submenu.Children.Add(item);
                }
                items.Add(submenu);
            }
            catch (Exception ex) { Logger.Error("WALLET", "build wallet menu", ex); }
        }

        private async Task FillProfile(CoreWebView2 core, WalletProfile p, string expectedUrl)
        {
            try
            {
                if (!string.Equals(SafeSource(core), expectedUrl, StringComparison.Ordinal))
                {
                    statusLabel.Text = "Page changed - wallet not filled.";
                    return;
                }
                bool addr = p.HasAddress && await FillAddress(core, p.Address, expectedUrl);
                bool card = p.HasCard && await FillCard(core, p.Card, expectedUrl);
                statusLabel.Text = addr || card
                    ? $"Filled {(addr && card ? "address and card" : addr ? "address" : "card")} from {p.Label}."
                    : "No empty matching fields to fill on this page.";
                Logger.Log("WALLET", $"Filled profile (addr={addr}, card={card}).");
            }
            catch (Exception ex) { Logger.Error("WALLET", "FillProfile", ex); }
        }

        // 
        // Menu tools
        // 

        private string LoggingMarkerFile => Path.Combine(appDataFolder, "logging.enabled");

        private void InstallTools()
        {
            Logger.Enabled = !Program.IsPrivate && File.Exists(LoggingMarkerFile);

            var privateItem = new ToolStripMenuItem("New Private Window", null, (_, _) => Program.LaunchPrivateWindow())
            { ShortcutKeyDisplayString = "Ctrl+Shift+N", ForeColor = Color.White, BackColor = Theme.ActiveTab };
            var clearItem = new ToolStripMenuItem("Clear Browsing Data...", null, (_, _) => ShowClearBrowsingData())
            { ShortcutKeyDisplayString = "Ctrl+Shift+Del", ForeColor = Color.White, BackColor = Theme.ActiveTab };
            var logItem = new ToolStripMenuItem("Diagnostic Logging")
            { CheckOnClick = true, Checked = Logger.Enabled, Enabled = !Program.IsPrivate, ForeColor = Color.White, BackColor = Theme.ActiveTab };
            logItem.CheckedChanged += (_, _) => SetDiagnosticLogging(logItem.Checked);
            var deleteLogs = new ToolStripMenuItem("Delete Diagnostic Logs", null, (_, _) =>
                statusLabel.Text = Logger.DeleteLogs() ? "Diagnostic logs deleted." : "Some log files could not be deleted.")
            { ForeColor = Color.White, BackColor = Theme.ActiveTab };

            // Insert above the final "separator + Exit" pair.
            int at = Math.Max(0, menuStrip.Items.Count - 2);
            menuStrip.Items.Insert(at, new ToolStripSeparator());
            menuStrip.Items.Insert(at, deleteLogs);
            menuStrip.Items.Insert(at, logItem);
            menuStrip.Items.Insert(at, clearItem);
            menuStrip.Items.Insert(at, privateItem);
            menuStrip.Items.Insert(at, new ToolStripSeparator());

            KeyDown += (_, e) =>
            {
                if (e.Control && e.Shift && e.KeyCode == Keys.N) { Program.LaunchPrivateWindow(); e.Handled = true; }
                else if (e.Control && e.Shift && e.KeyCode == Keys.Delete) { ShowClearBrowsingData(); e.Handled = true; }
            };

            if (Program.IsPrivate)
            {
                Text = "Ceprkac (Private)";
                statusLabel.Text = "Private window: history, cookies and site data are deleted when it closes.";
            }
        }

        private void SetDiagnosticLogging(bool on)
        {
            try
            {
                if (on) File.WriteAllText(LoggingMarkerFile, "");
                else if (File.Exists(LoggingMarkerFile)) File.Delete(LoggingMarkerFile);
            }
            catch { }
            Logger.Enabled = on;
            if (on) Logger.Log("LOG", "Diagnostic logging enabled (query strings and fragments are redacted; logs expire after 7 days).");
            statusLabel.Text = on ? "Diagnostic logging on." : "Diagnostic logging off.";
        }

        private async void ShowClearBrowsingData()
        {
            var profile = ActiveTab?.WebView.CoreWebView2?.Profile;
            using var form = new Form
            {
                Text = "Clear Browsing Data",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                BackColor = Theme.ActiveTab,
                ForeColor = Color.White,
                Font = _bookmarkFont ?? Font,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(12),
            };
            var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
            var range = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
            range.Items.AddRange(new object[] { "Last hour", "Last 24 hours", "Last 7 days", "All time" });
            range.SelectedIndex = 3;
            CheckBox Box(string text, bool on) => new CheckBox { Text = text, Checked = on, AutoSize = true, ForeColor = Color.White };
            var history = Box("Browsing history", true);
            var cookies = Box("Cookies and site data (signs you out of most sites)", true);
            var cache = Box("Cached images and files", true);
            var downloads = Box("Download history", false);
            var forms = Box("Autofill form data kept by the web engine", false);
            var note = new Label
            {
                Text = "Ceprkac's own history list has no timestamps, so it is cleared only for \"All time\".\r\nSaved passwords and wallet profiles are not affected.",
                AutoSize = true,
                ForeColor = Theme.ForeDim,
                MaximumSize = new System.Drawing.Size(420, 0),
            };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
            var ok = new Button { Text = "Clear", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            layout.Controls.Add(new Label { Text = "Time range", AutoSize = true });
            layout.Controls.Add(range);
            foreach (var c in new Control[] { history, cookies, cache, downloads, forms, note, buttons }) layout.Controls.Add(c);
            form.Controls.Add(layout);
            form.AcceptButton = ok;
            form.CancelButton = cancel;
            if (form.ShowDialog(this) != DialogResult.OK) return;

            CoreWebView2BrowsingDataKinds kinds = 0;
            if (history.Checked) kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
            if (cookies.Checked) kinds |= CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllDomStorage
                                         | CoreWebView2BrowsingDataKinds.ServiceWorkers | CoreWebView2BrowsingDataKinds.CacheStorage;
            if (cache.Checked) kinds |= CoreWebView2BrowsingDataKinds.DiskCache;
            if (downloads.Checked) kinds |= CoreWebView2BrowsingDataKinds.DownloadHistory;
            if (forms.Checked) kinds |= CoreWebView2BrowsingDataKinds.GeneralAutofill | CoreWebView2BrowsingDataKinds.PasswordAutosave;
            if (kinds == 0) return;

            var end = DateTime.Now;
            var start = range.SelectedIndex switch
            {
                0 => end.AddHours(-1),
                1 => end.AddDays(-1),
                2 => end.AddDays(-7),
                _ => DateTime.MinValue,
            };
            bool allTime = range.SelectedIndex == 3;

            try
            {
                if (profile != null)
                {
                    if (allTime) await profile.ClearBrowsingDataAsync(kinds);
                    else await profile.ClearBrowsingDataAsync(kinds, start, end);
                }
                if (history.Checked && allTime) { this.history.Clear(); SaveHistory(); }
                statusLabel.Text = "Browsing data cleared.";
                Logger.Log("PRIVACY", $"Cleared browsing data: {kinds}, allTime={allTime}.");
            }
            catch (Exception ex)
            {
                Logger.Error("PRIVACY", "ClearBrowsingData", ex);
                MessageBox.Show(this, $"Could not clear browsing data:\r\n{ex.Message}", "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
