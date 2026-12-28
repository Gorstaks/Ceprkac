using System;

namespace Ceprkac
{
    /// <summary>
    /// Decides whether a saved credential may be offered on the current page.
    /// Kept free of WinForms/WebView2 dependencies so it can be unit tested.
    /// </summary>
    internal static class CredentialOrigin
    {
        /// <summary>The origin of an http(s) URL in the same form as JavaScript's location.origin.</summary>
        public static string WebOrigin(Uri page)
        {
            string host = page.HostNameType == UriHostNameType.IPv6 ? page.Host : page.IdnHost;
            return page.Scheme + "://" + host + (page.IsDefaultPort ? "" : ":" + page.Port);
        }

        public static bool Matches(string savedUrl, Uri page)
        {
            if (!Uri.TryCreate(savedUrl, UriKind.Absolute, out var saved)) return false;
            if (page.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(page.UserInfo)) return false;
            if (string.Equals(saved.GetLeftPart(UriPartial.Authority), page.GetLeftPart(UriPartial.Authority),
                StringComparison.OrdinalIgnoreCase)) return true;
            // Google exports sometimes store the primary site instead of the account endpoint.
            return saved.Scheme == Uri.UriSchemeHttps && page.Scheme == Uri.UriSchemeHttps &&
                saved.IsDefaultPort && page.IsDefaultPort && page.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase) &&
                (saved.Host.Equals("google.com", StringComparison.OrdinalIgnoreCase) ||
                 saved.Host.Equals("www.google.com", StringComparison.OrdinalIgnoreCase));
        }
    }
}
