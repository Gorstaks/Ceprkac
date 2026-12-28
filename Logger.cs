using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Ceprkac
{
    /// <summary>
    /// Central, thread-safe file logger. Writes everything to
    /// %AppData%\Ceprkac\ceprkac.log so that any future problem can be diagnosed
    /// from a single place. Logging must NEVER throw or slow the UI, so every
    /// write is best-effort and swallowed on failure.
    ///
    /// The log is rotated once it grows past a size cap: the current file is moved
    /// to ceprkac.log.1 (overwriting any previous rotation) and a fresh file starts.
    /// This keeps disk usage bounded while still preserving recent history.
    /// </summary>
    internal static class Logger
    {
        private static readonly object _gate = new object();
        private static string? _logPath;
        private static string? _rollPath;
        private const long MaxBytes = 5 * 1024 * 1024; // 5 MB before rotation

        /// <summary>
        /// Point the logger at the app data folder. Safe to call more than once.
        /// Called early in MainForm construction, before anything interesting runs.
        /// </summary>
        /// <summary>
        /// Diagnostic logging is opt-in (Menu -> Diagnostic Logging). Off by default so
        /// nothing about browsing is written to disk unless the user asks for it.
        /// </summary>
        public static bool Enabled { get; set; }
        private const int RetentionDays = 7;
        public static void Init(string appDataFolder)
        {
            try
            {
                Directory.CreateDirectory(appDataFolder);
                lock (_gate)
                {
                    _logPath = Path.Combine(appDataFolder, "ceprkac.log");
                    _rollPath = Path.Combine(appDataFolder, "ceprkac.log.1");
                }
                DeleteExpired();
                WriteLine("LOG", $"===== Ceprkac log opened {DateTime.Now:yyyy-MM-dd HH:mm:ss} (PID {Process.GetCurrentProcess().Id}) =====");
            }
            catch { /* never let logging break startup */ }
        }

        /// <summary>General purpose entry: Logger.Log("AUTOFILL", "message").</summary>
        public static void Log(string category, string message)
            => WriteLine(category, message);

        /// <summary>Log an exception with an optional context note.</summary>
        public static void Error(string category, string context, Exception ex)
            => WriteLine(category, $"ERROR {context}: {ex.GetType().Name}: {ex.Message}");

        private static void WriteLine(string category, string message)
        {
            if (!Enabled) return;
            message = Redact(message);
            string? path;
            string? roll;
            lock (_gate)
            {
                path = _logPath;
                roll = _rollPath;
            }
            if (string.IsNullOrEmpty(path)) return; // Init not called yet

            var line = new StringBuilder()
                .Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ")
                .Append('[').Append("T").Append(Thread.CurrentThread.ManagedThreadId).Append("] ")
                .Append('[').Append(category).Append("] ")
                .Append(message)
                .Append(Environment.NewLine)
                .ToString();

            try
            {
                lock (_gate)
                {
                    RotateIfNeeded(path!, roll);
                    File.AppendAllText(path!, line, Encoding.UTF8);
                }
            }
            catch { /* disk full, locked, etc. - ignore */ }

            // Mirror to the debugger output for live sessions.
            try { Debug.Write(line); } catch { }
        }

        /// <summary>Deletes both log files. Returns false if a file could not be removed.</summary>
        public static bool DeleteLogs()
        {
            bool ok = true;
            lock (_gate)
            {
                foreach (var p in new[] { _logPath, _rollPath })
                {
                    if (string.IsNullOrEmpty(p)) continue;
                    try { if (File.Exists(p)) File.Delete(p); } catch { ok = false; }
                }
            }
            return ok;
        }

        // Logs older than the retention window are removed at startup.
        private static void DeleteExpired()
        {
            lock (_gate)
            {
                foreach (var p in new[] { _logPath, _rollPath })
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(p) && File.Exists(p) &&
                            (DateTime.Now - File.GetLastWriteTime(p)).TotalDays > RetentionDays)
                            File.Delete(p);
                    }
                    catch { }
                }
            }
        }

        private static readonly Regex UrlPattern =
            new Regex(@"\b[a-zA-Z][a-zA-Z0-9+.\-]*:(//)?[^\s'""<>]+", RegexOptions.Compiled);

        /// <summary>
        /// Strips the parts of URLs that commonly carry secrets (query strings, fragments,
        /// user:password@) so OAuth codes, session tokens and search terms never reach the log.
        /// </summary>
        internal static string Redact(string message)
        {
            if (string.IsNullOrEmpty(message)) return message;
            return UrlPattern.Replace(message, m => RedactUrl(m.Value));
        }

        internal static string RedactUrl(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            {
                var s = u.Scheme + "://" + u.Authority + u.AbsolutePath;
                if (!string.IsNullOrEmpty(u.Query)) s += "?[redacted]";
                if (!string.IsNullOrEmpty(u.Fragment)) s += "#[redacted]";
                return s;
            }
            // data:, blob:, custom schemes and anything unparsable: keep only the scheme.
            int colon = url.IndexOf(':');
            return colon > 0 ? url.Substring(0, colon) + ":[redacted]" : "[redacted]";
        }

        private static void RotateIfNeeded(string path, string? roll)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length < MaxBytes) return;
                if (!string.IsNullOrEmpty(roll))
                {
                    try { if (File.Exists(roll)) File.Delete(roll); } catch { }
                    try { File.Move(path, roll); } catch { }
                }
            }
            catch { }
        }
    }
}
