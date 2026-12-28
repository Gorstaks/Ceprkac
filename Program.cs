using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Ceprkac
{
    internal static class Program
    {
        private const string MutexBaseName = @"Local\Ceprkac_SingleInstance";
        private const string PipeBaseName = "Ceprkac_OpenUrl";
        private static string MutexName = MutexBaseName;
        private static string PipeName = PipeBaseName;

        /// <summary>True when started with --private: throwaway profile, nothing persisted.</summary>
        internal static bool IsPrivate { get; private set; }
        /// <summary>Named profile from --profile=NAME, or null for the default profile.</summary>
        internal static string? ProfileName { get; private set; }
        /// <summary>Temp folder used by a private session; deleted on exit.</summary>
        internal static string? PrivateRoot { get; private set; }

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int dwProcessId);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        private const int SW_RESTORE = 9;

        private static MainForm? mainForm;
        private static Mutex? instanceMutex;

        //  Per-Monitor V2 DPI awareness (belt-and-suspenders alongside app.manifest) 
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [STAThread]
        private static void Main(string[] args)
        {
            // Block AppInit-style and search-order injection before anything loads.
            SelfMitigations.Apply();

            // Ensure PerMonitorV2 even if manifest isn't applied (e.g. debugger attach)
            try { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); } catch { }

            var parsed = ParseArgs(args);
            if (parsed.RegisterBrowser)
            {
                try { BrowserRegistration.RegisterAndRequestDefault(); } catch { }
                return;
            }
            InjectedModuleCleaner.StartGlobal();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) =>
            {
                try
                {
                    LogException(e.Exception, "ThreadException");
                    MessageBox.Show(FormatCrash(e.Exception), "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                try
                {
                    var ex = e.ExceptionObject as Exception;
                    LogException(ex, "UnhandledException");
                    MessageBox.Show(FormatCrash(ex), "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
            };

            static string FormatCrash(Exception? ex)
            {
                if (ex == null) return "Unhandled error";
                var msg = ex.Message;
                if (string.IsNullOrWhiteSpace(msg)) msg = ex.GetType().Name;
                return $"{ex.GetType().Name}: {msg}\r\n\r\n(Ditails saved to Ceprkac-crash.log in your temp folder)";
            }

            static void LogException(Exception? ex, string source) => LogCrash(ex, source);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            IsPrivate = parsed.Private;
            ProfileName = parsed.Profile;
            if (ProfileName != null)
            {
                MutexName = MutexBaseName + "_" + ProfileName;
                PipeName = PipeBaseName + "_" + ProfileName;
            }

            // Private windows never share an instance: each is its own throwaway session and
            // links from other apps keep going to the normal window.
            if (!IsPrivate)
            {
                instanceMutex = new Mutex(true, MutexName, out bool createdNew);
                if (!createdNew)
                {
                    ForwardToRunningInstance(parsed.Urls);
                    return;
                }

                if (ProfileName == null) { try { BrowserRegistration.Register(); } catch { } }

                var pipeThread = new Thread(PipeServerLoop) { IsBackground = true, Name = "Ceprkac-UrlPipe" };
                pipeThread.Start();
            }

            try
            {
                mainForm = new MainForm(parsed.Urls);
                Application.Run(mainForm);
            }
            finally
            {
                if (instanceMutex != null)
                {
                    try { instanceMutex.ReleaseMutex(); } catch { }
                    instanceMutex.Dispose();
                }
            }
        }

        /// <summary>
        /// Maps the default data folder to this session's profile folder: the default folder,
        /// %AppData%\Ceprkac\Profiles\NAME, or a fresh temp folder for --private
        /// (removed by <see cref="DeletePrivateRoot"/> on exit).
        /// </summary>
        internal static string ProfileRoot(string defaultRoot)
        {
            if (IsPrivate)
            {
                var parent = Path.Combine(Path.GetTempPath(), "Ceprkac-Private");
                PurgeStalePrivateFolders(parent);
                PrivateRoot = Path.Combine(parent, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(PrivateRoot);
                return PrivateRoot;
            }
            if (ProfileName != null)
            {
                var dir = Path.Combine(defaultRoot, "Profiles", ProfileName);
                Directory.CreateDirectory(dir);
                return dir;
            }
            return defaultRoot;
        }

        internal static void DeletePrivateRoot()
        {
            if (PrivateRoot == null) return;
            // The WebView2 browser process can hold files briefly after the window closes.
            for (int i = 0; i < 10; i++)
            {
                try { if (Directory.Exists(PrivateRoot)) Directory.Delete(PrivateRoot, true); return; }
                catch { Thread.Sleep(300); }
            }
        }

        // Leftovers from private sessions that crashed or could not be deleted in time.
        private static void PurgeStalePrivateFolders(string parent)
        {
            try
            {
                if (!Directory.Exists(parent)) return;
                foreach (var d in Directory.GetDirectories(parent))
                {
                    try
                    {
                        if ((DateTime.Now - Directory.GetLastWriteTime(d)).TotalHours > 1)
                            Directory.Delete(d, true);
                    }
                    catch { /* still in use by another private window */ }
                }
            }
            catch { }
        }

        internal static void LaunchPrivateWindow()
        {
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--private") { UseShellExecute = false }); }
            catch { }
        }

        // Keeps profile names usable as folder and kernel-object names.
        private static string? SanitizeProfileName(string raw)
        {
            var sb = new StringBuilder();
            foreach (char c in raw.Trim())
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
            var s = sb.ToString();
            if (s.Length > 40) s = s.Substring(0, 40);
            return s.Length == 0 || s.Equals("default", StringComparison.OrdinalIgnoreCase) ? null : s;
        }

        /// <summary>
        /// Appends an exception to %TEMP%\Ceprkac-crash.log. Written even when diagnostic
        /// logging is off, because it holds only the error, never browsing data.
        /// </summary>
        internal static void LogCrash(Exception? ex, string source)
        {
            try { if (ex != null) Logger.Error("CRASH", source, ex); } catch { }
            try
            {
                var path = Path.Combine(Path.GetTempPath(), "Ceprkac-crash.log");
                var sb = new StringBuilder();
                sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source} (Ceprkac {Application.ProductVersion})");
                if (ex != null) sb.AppendLine($"HRESULT 0x{ex.HResult:X8}");
                sb.AppendLine(ex?.ToString() ?? "null");
                sb.AppendLine(new string('-', 80));
                File.AppendAllText(path, sb.ToString());
            }
            catch { }
        }

        private sealed class ParsedArgs
        {
            public bool RegisterBrowser;
            public bool Private;
            public string? Profile;
            public readonly List<string> Urls = new();
        }

        private static ParsedArgs ParseArgs(string[] args)
        {
            var p = new ParsedArgs();
            foreach (var raw in args)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var a = raw.Trim().Trim('"');
                if (a.Equals("--register-browser", StringComparison.OrdinalIgnoreCase)
                    || a.Equals("/register", StringComparison.OrdinalIgnoreCase))
                {
                    p.RegisterBrowser = true;
                    continue;
                }
                if (a.Equals("--after-webview2", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (a.Equals("--private", StringComparison.OrdinalIgnoreCase) || a.Equals("--inprivate", StringComparison.OrdinalIgnoreCase))
                {
                    p.Private = true;
                    continue;
                }
                if (a.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
                {
                    p.Profile = SanitizeProfileName(a.Substring("--profile=".Length));
                    continue;
                }
                if (a.StartsWith("-", StringComparison.Ordinal) || a.StartsWith("/", StringComparison.Ordinal))
                    continue;
                p.Urls.Add(a);
            }
            return p;
        }

        private static void ForwardToRunningInstance(List<string> urls)
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName("Ceprkac"))
                {
                    if (proc.Id == Process.GetCurrentProcess().Id) continue;
                    try { AllowSetForegroundWindow(proc.Id); } catch { }
                    try
                    {
                        if (proc.MainWindowHandle != IntPtr.Zero)
                        {
                            ShowWindow(proc.MainWindowHandle, SW_RESTORE);
                            SetForegroundWindow(proc.MainWindowHandle);
                        }
                    }
                    catch { }
                }
            }
            catch { }

            var payload = urls.Count == 0 ? "\n" : string.Join("\n", urls);
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                    client.Connect(250);
                    var bytes = Encoding.UTF8.GetBytes(payload);
                    client.Write(bytes, 0, bytes.Length);
                    client.Flush();
                    return;
                }
                catch
                {
                    Thread.Sleep(100);
                }
            }
        }

        private static void PipeServerLoop()
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    server.WaitForConnection();
                    string text;
                    using (var reader = new StreamReader(server, Encoding.UTF8))
                        text = reader.ReadToEnd();
                    DispatchIncoming(text);
                }
                catch
                {
                    Thread.Sleep(200);
                }
            }
        }

        private static void DispatchIncoming(string text)
        {
            var form = mainForm;
            if (form == null || form.IsDisposed) return;
            var urls = new List<string>();
            foreach (var line in (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var u = line.Trim();
                if (u.Length > 0) urls.Add(u);
            }
            try
            {
                form.BeginInvoke(new Action(() =>
                {
                    if (urls.Count == 0) form.RestoreAndFocus();
                    else foreach (var u in urls) form.OpenExternalUrl(u);
                }));
            }
            catch { }
        }
    }
}
