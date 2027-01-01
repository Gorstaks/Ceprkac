# Ceprkac

Ceprkac is a tabbed browser for 64-bit Windows. It uses Microsoft's WebView2 runtime to display pages and adds its own address bar, bookmarks, downloads and filtering.

If a video fails in another browser, Ceprkac may handle it differently. Playback still depends on the installed runtime, available codecs, the site and any content restrictions. Filtering can also break sign-in or embedded media.

[Requirements](#requirements) · [Extensions](#extensions) · [Stored data](#data)

## Install

Download the latest version from [GitHub Releases](https://github.com/Gorstaks/Ceprkac/releases/latest).

To install with Scoop on Windows, run these commands in PowerShell. Add the Gorstaks bucket once per Windows account, then run the install command.

**Scoop**

```powershell
scoop bucket add gorstaks https://github.com/Gorstaks/scoop-bucket
scoop install gorstaks/ceprkac
```

Update with `scoop update gorstaks/ceprkac`.

## Features

- Chrome-like tabs, dark UI, nested bookmarks, history, zoom
- Omnibox search (Google, Bing, DuckDuckGo, Yahoo, Brave, Startpage) - new tab opens empty and focused, first keystroke kept; live URL while browsing
- Right-click image -> Google Lens / reverse-image search; video/media search; copy/open address
- Downloads via WebView2 native shelf; custom downloads badge + history in toolbar; blob/data URI save-as with cookie forwarding
- Passwords (DPAPI) with a credential picker, save prompt, and a right-click **Fill password**. Saved logins fill only on their own secure site. Viewing or exporting them asks for Windows Hello
- Combined **Wallet** (address + payment in one profile), filled only when you pick a profile from the right-click **Fill address / card** menu on an HTTPS page. Card security codes are never stored. Encrypted, portable **Export/Import Passwords & Wallet** (passphrase, PBKDF2 + AES-256 + HMAC) for moving data between machines
- Optional diagnostic log at `%AppData%\Ceprkac\ceprkac.log` (off by default; URL query strings are redacted and logs expire after 7 days)
- Private windows (Ctrl+Shift+N), named profiles (`--profile=NAME`), Clear Browsing Data, crash recovery of open tabs, and sleeping background tabs
- Bundled **GSecurity Ad Shield 2.0.0** extension: ad/tracker, malware and phishing blocking, third-party script allowlist (other sites' scripts are blocked unless they come from a known library CDN, captcha, payment, sign-in, video or map host), crypto-miner and ClickFix (malicious clipboard command) protection, tracking-parameter stripping
- Ad blocking and other content filtering are provided by browser extensions. The bundled GSecurity Ad Shield supplies the default filters.
- Native WebView2 Ctrl+F find bar, permission dialogs, passkeys, and accelerator keys
- **Open external app?** confirmation before a site launches a desktop app via a custom URI scheme (e.g. `discord://`), with an optional per-site "remember" for the session
- Hover link URL in the status bar; duplicate tab (`Ctrl+Shift+K`)
- Injected-module cleaner (identity unload on LDR load, all module extensions, WebView2 children)
- WebView2 Evergreen Runtime auto-installed if missing
- Optional **default browser**: http/https + HTML files; links open in the existing window

| Shortcut | Action | Shortcut | Action |
|---|---|---|---|
| `Ctrl+T` / `Ctrl+W` | New / close tab | `Ctrl+Shift+T` | Restore tab |
| `Ctrl+Shift+K` | Duplicate tab | `Ctrl+Tab` | Next tab |
| `Ctrl+L` | Focus address bar | `Ctrl+D` | Bookmark |
| `Ctrl+F` | Find in page | `Ctrl+I` | DevTools |
| `Ctrl+Plus` / `Minus` / `0` | Zoom | | |

## Requirements

- Windows 10/11 x64, **.NET Framework 4.8** (already on the OS)
- **WebView2 Evergreen Runtime** (installed automatically if needed)

To **build** the installer: .NET SDK + [Inno Setup 6+](https://jrsoftware.org/isinfo.php)

```bat
dotnet run --project Ceprkac.csproj
build.bat
```

Output: `releases\1.1.0\Ceprkac-1.1.0-Setup.exe`

## Default browser

The installer offers **Set Ceprkac as the default browser**. That registers http, https, and HTML files and opens Windows Settings so you can confirm (Windows 10/11 do not allow a silent switch).

Later: menu -> **Set as Default Browser...**, or:

```bat
Ceprkac.exe --register-browser
```

Opening a link while Ceprkac is already running adds a tab in that window.

## Extensions

Drop each unpacked extension folder into `%LOCALAPPDATA%\Ceprkac\Extensions`.
Each folder must contain its own `manifest.json` at the top level. Restart
Ceprkac to load additions or remove extensions whose folders were deleted.
The bundled GSecurity Ad Shield loads separately when present.

Ceprkac no longer runs its HTTPS filtering proxy or installs a filtering
certificate. YouTube filtering depends on the loaded extensions and may vary.
An older installation may still have the Ceprkac YouTube Filter certificate
installed. Verify its thumbprint and provenance before removing it from Windows.

## Data

Credential suggestions appear after clicking or tabbing into a visible
login field on a matching site. Use Alt+Down to request suggestions for a
focused field. Password-only steps fill the selected password field.
Choosing an account fills the paired visible current-password field when
present. Login dialogs that rerender after username entry are checked again
briefly for the paired field. Open shadow roots and same-origin frames are
also checked when no closer pairing is available.
Detection uses HTML autocomplete attributes and login form structure across
languages, including forms labelled “Korisničko ime” and “Lozinka”. On
username-only pages without autocomplete, a recognizable login context or
field label is still needed. Ambiguous forms are skipped.

All under `%AppData%\Ceprkac`: bookmarks, history, DPAPI passwords, DPAPI payment methods, DPAPI addresses, settings, downloads, window geometry, WebView2 profile.

## Disclaimer

Authorized defensive, administrative, research, or educational use only. Provided **AS IS**, no warranties. Authors are not liable for damage, data loss, or legal exposure. You are responsible for lawful use. Not affiliated with Google, Microsoft, or Discord.

Built by **Gorstak**

## Release and build dependencies

- **Dependencies:** Windows, .NET Framework 4.8 targeting tools, WebView2 SDK packages restored by MSBuild, and Inno Setup 6 (`ISCC.exe`). The WebView2 Evergreen Runtime is installed on users' machines when needed.
- **Build:** run `build.bat` from the repository root. It creates the installer under `releases\<version>`.
- **GitHub Actions:** pushes to main build and test the installer. The workflow publishes a release when the version does not already exist. Existing releases are preserved by default.
- **Replace an existing release:** manually run the Build & Release workflow with `replace_existing` enabled. This replaces the installer and moves the version tag to the built commit.
