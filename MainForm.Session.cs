using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Ceprkac
{
    // Session handling: private-mode views, crash recovery of open tabs, and sleeping
    // background tabs to save memory and CPU.
    public partial class MainForm
    {
        private const int SleepAfterMinutes = 15;
        private readonly Dictionary<BrowserTab, DateTime> tabLastActive = new();
        private Timer? sleepTimer;
        private Timer? snapshotTimer;
        private bool sessionFinished;

        private string SessionFile => Path.Combine(appDataFolder, "session.json");

        // 
        // WebView creation
        // 

        /// <summary>
        /// Creates the WebView2 controller. Private windows use InPrivate controllers so the
        /// engine itself keeps cookies, cache and storage in memory only.
        /// </summary>
        private async Task InitializeView(WebView2 view, CoreWebView2Environment env)
        {
            if (Program.IsPrivate)
            {
                var options = env.CreateCoreWebView2ControllerOptions();
                options.IsInPrivateModeEnabled = true;
                await view.EnsureCoreWebView2Async(env, options);
            }
            else
            {
                await view.EnsureCoreWebView2Async(env);
            }
        }

        // 0x8007139F (ERROR_INVALID_STATE): another process, usually a WebView2 browser
        // process left over from an earlier Ceprkac, holds this profile with different settings.
        private const int ProfileInUseHResult = unchecked((int)0x8007139F);

        private static string DescribeWebViewError(Exception ex)
        {
            var text = $"{ex.Message} (0x{ex.HResult:X8})";
            if (ex.HResult == ProfileInUseHResult)
                text += "\r\n\r\nAn older Ceprkac or web engine process is still using this profile. " +
                        "Close all Ceprkac windows (check Task Manager for Ceprkac.exe) and start it again.";
            return text + "\r\n\r\nDetails were saved to Ceprkac-crash.log in your temp folder.";
        }

        // 
        // Crash recovery: the open tabs are written to session.json while the browser runs
        // and the file is deleted on a clean exit. Finding it at startup means the last
        // session ended in a crash or power loss, so the user is offered the tabs back.
        // 

        private void SnapshotTabs()
        {
            if (Program.IsPrivate || sessionFinished) return;
            if (snapshotTimer == null)
            {
                snapshotTimer = new Timer { Interval = 2000 };
                snapshotTimer.Tick += (_, _) => { snapshotTimer!.Stop(); WriteSessionFile(); };
            }
            // Debounce: navigation bursts produce one write.
            snapshotTimer.Stop();
            snapshotTimer.Start();
        }

        private void WriteSessionFile()
        {
            if (Program.IsPrivate || sessionFinished) return;
            try
            {
                var urls = tabStrip.Tabs.Where(t => !t.IsPopup).Select(t => t.Url).Where(IsRestorableUrl).ToList();
                if (urls.Count == 0) { TryDelete(SessionFile); return; }
                var json = JsonSerializer.Serialize(urls);
                var tmp = SessionFile + ".tmp";
                File.WriteAllText(tmp, json, Encoding.UTF8);
                if (File.Exists(SessionFile)) File.Replace(tmp, SessionFile, null);
                else File.Move(tmp, SessionFile);
            }
            catch (Exception ex) { Logger.Error("SESSION", "WriteSessionFile", ex); }
        }

        private static bool IsRestorableUrl(string url)
            => Uri.TryCreate(url, UriKind.Absolute, out var u)
               && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
               && string.IsNullOrEmpty(u.UserInfo);

        private void OfferRecovery()
        {
            if (Program.IsPrivate || !File.Exists(SessionFile)) return;
            List<string> urls;
            try
            {
                urls = (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(SessionFile, Encoding.UTF8)) ?? new List<string>())
                    .Where(IsRestorableUrl).Take(50).ToList();
            }
            catch (Exception ex) { Logger.Error("SESSION", "read session", ex); urls = new List<string>(); }
            // Remove it either way so a declined or broken session is not offered twice.
            TryDelete(SessionFile);
            if (urls.Count == 0) return;

            var answer = MessageBox.Show(this,
                $"Ceprkac did not close properly last time.\r\n\r\nRestore {urls.Count} tab(s) from that session?",
                "Restore session", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            Logger.Log("SESSION", $"Offered recovery of {urls.Count} tab(s): {answer}.");
            if (answer != DialogResult.Yes) return;
            // Queued ahead of any URLs passed on the command line; this also stops the
            // extra home-page tab from being opened.
            pendingExternalUrls.InsertRange(0, urls);
        }

        private void FinishSession()
        {
            sessionFinished = true;
            try { snapshotTimer?.Stop(); } catch { }
            try { sleepTimer?.Stop(); } catch { }
            TryDelete(SessionFile);
            if (Program.IsPrivate)
            {
                // Release the WebView2 browser process before deleting its data folder.
                foreach (var t in tabStrip.Tabs.ToList())
                    try { t.WebView.Dispose(); } catch { }
                Program.DeletePrivateRoot();
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        // 
        // Sleeping tabs: background tabs unused for SleepAfterMinutes are suspended with
        // TrySuspendAsync (scripts and timers stop, memory is trimmed) and resumed when
        // the user switches back. Tabs playing audio or still loading are left alone.
        // 

        private void MonitorTab(BrowserTab tab, CoreWebView2 core)
        {
            if (!tabStrip.Tabs.Contains(tab)) return; // popups are short-lived
            tabLastActive[tab] = DateTime.UtcNow;
            if (sleepTimer != null) return;
            sleepTimer = new Timer { Interval = 60_000 };
            sleepTimer.Tick += (_, _) => SleepIdleTabs();
            sleepTimer.Start();
        }

        private void Wake(BrowserTab tab)
        {
            tabLastActive[tab] = DateTime.UtcNow;
            try
            {
                var core = tab.WebView.CoreWebView2;
                if (core != null && core.IsSuspended) core.Resume();
            }
            catch (Exception ex) { Logger.Error("SLEEP", "Resume", ex); }
        }

        private void ForgetTab(BrowserTab tab) => tabLastActive.Remove(tab);

        private async void SleepIdleTabs()
        {
            var active = ActiveTab;
            if (active != null) tabLastActive[active] = DateTime.UtcNow;
            foreach (var tab in tabStrip.Tabs.ToList())
            {
                if (tab == active || tab.IsLoading || tab.WebView.IsDisposed || tab.WebView.Visible) continue;
                if (!tabLastActive.TryGetValue(tab, out var last) ||
                    (DateTime.UtcNow - last).TotalMinutes < SleepAfterMinutes) continue;
                try
                {
                    var core = tab.WebView.CoreWebView2;
                    if (core == null || core.IsSuspended || core.IsDocumentPlayingAudio) continue;
                    if (await core.TrySuspendAsync())
                        Logger.Log("SLEEP", "Suspended an idle background tab.");
                }
                catch (Exception ex) { Logger.Error("SLEEP", "TrySuspendAsync", ex); }
            }
        }
    }
}
