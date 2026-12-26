using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Ceprkac
{
    /// <summary>
    /// Host-side gate for launching an external app from a page. Any page can post a message to the host
    /// (chrome.webview.postMessage), so the URL that reaches Process.Start must be checked here, not only by the
    /// injected page script. Local files and paths, and the Windows schemes that run tools, open documents from a
    /// remote location or install packages, are never launched, whatever the user answers.
    /// </summary>
    internal static class ExternalLaunchPolicy
    {
        private const int MaxLength = 2048;

        private static readonly Regex SchemePattern =
            new Regex(@"^([a-zA-Z][a-zA-Z0-9+.\-]*):", RegexOptions.CultureInvariant);

        private static readonly HashSet<string> Blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Local files, shell namespaces and script/help handlers.
            "file", "shell", "vbscript", "javascript", "jscript", "hcp", "its", "mk", "ms-its", "res", "jar", "ms-help",
            // Windows tools and search (troubleshooter, search-ms with crumb=location:\\server\share, ...).
            "ms-msdt", "msdt", "search-ms", "search", "ms-search", "ms-quick-assist", "ms-remoteassistance",
            "ms-cxh", "ms-cxh-full", "ms-appinstaller", "ms-officecmd",
            // Office documents opened from a URL.
            "ms-word", "ms-excel", "ms-powerpoint", "ms-visio", "ms-access", "ms-project", "ms-publisher",
            "ms-spd", "ms-infopath",
            // Remote sessions and directory protocols.
            "rdp", "ms-rd", "telnet", "ldap", "ldaps",
            // Another browser or this one: navigation belongs in the tab.
            "microsoft-edge", "microsoft-edge-holographic", "http", "https", "ftp", "ws", "wss", "about",
            "data", "blob",
        };

        /// <summary>
        /// True when <paramref name="uri"/> may be handed to the OS shell. <paramref name="scheme"/> is the
        /// lower-case scheme, or "" when there is none; <paramref name="reason"/> explains a refusal.
        /// </summary>
        public static bool IsAllowed(string? uri, out string scheme, out string reason)
        {
            scheme = "";
            reason = "";
            if (string.IsNullOrWhiteSpace(uri)) { reason = "empty"; return false; }
            var text = uri!.Trim();
            if (text.Length > MaxLength) { reason = "too long"; return false; }
            foreach (char c in text)
            {
                if (c < 0x20 || c == 0x7F) { reason = "control character"; return false; }
            }

            var m = SchemePattern.Match(text);
            if (!m.Success) { reason = "not a URL (a file path)"; return false; }
            scheme = m.Groups[1].Value.ToLowerInvariant();
            if (scheme.Length == 1) { reason = "a drive path"; return false; }
            if (Blocked.Contains(scheme)) { reason = "scheme '" + scheme + "' is never launched"; return false; }
            return true;
        }

        /// <summary>The launch target shortened for display in the prompt.</summary>
        public static string ForDisplay(string? uri)
        {
            var text = (uri ?? "").Trim();
            return text.Length <= 160 ? text : text.Substring(0, 157) + "...";
        }
    }
}
