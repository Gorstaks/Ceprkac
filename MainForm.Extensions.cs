using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Ceprkac
{
    public partial class MainForm
    {
        // GSecurity Ad Shield (Chrome MV3 extension) shipped in Extensions\GSecurityAdShield.
        // WebView2 loads it natively, so its declarativeNetRequest rules, content scripts and
        // main-world YouTube hook run exactly as they do in Chrome/Edge.
        private const string AdShieldFolderName = "GSecurityAdShield";
        private const string AdShieldName = "GSecurity Ad Shield";
        private static Task? adShieldLoadTask;

        // Called after each tab's EnsureCoreWebView2Async. The first call installs the
        // extension into the shared profile; later calls wait on the same task so no tab
        // navigates before the ad rules are active.
        private Task EnsureAdShieldExtensionAsync(CoreWebView2 core)
        {
            return adShieldLoadTask ??= LoadAdShieldAsync(core);
        }

        private static async Task LoadAdShieldAsync(CoreWebView2 core)
        {
            try
            {
                var bundledDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Extensions", AdShieldFolderName);
                var manifestPath = Path.Combine(bundledDir, "manifest.json");
                if (!File.Exists(manifestPath))
                {
                    Logger.Log("ADSHIELD", $"Extension not found at {bundledDir}; skipping.");
                    return;
                }
                string bundledVersion = ReadManifestVersion(manifestPath);

                // WebView2 refuses to load an unpacked extension from a folder it cannot write
                // to (E_ACCESSDENIED from C:\Program Files). Load a per-user copy instead,
                // refreshed whenever the bundled version changes.
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Ceprkac", "Extensions", AdShieldFolderName);
                var copyManifest = Path.Combine(dir, "manifest.json");
                if (!File.Exists(copyManifest) || ReadManifestVersion(copyManifest) != bundledVersion)
                {
                    await Task.Run(() => CopyDirectory(bundledDir, dir));
                    Logger.Log("ADSHIELD", $"Copied extension {bundledVersion} to {dir}");
                }

                var profile = core.Profile;
                var installed = await profile.GetBrowserExtensionsAsync();
                // The profile keeps its own copy of an installed extension. Remove any older
                // copy so an updated bundle (new rules.json / scripts) actually takes effect.
                foreach (var ext in installed.Where(e => string.Equals(e.Name, AdShieldName, StringComparison.OrdinalIgnoreCase)))
                {
                    if (ext.IsEnabled && InstalledVersionMatches(bundledVersion))
                    {
                        Logger.Log("ADSHIELD", $"Already loaded: {ext.Name} {bundledVersion} (id={ext.Id})");
                        return;
                    }
                    Logger.Log("ADSHIELD", $"Removing previous copy id={ext.Id}");
                    await ext.RemoveAsync();
                }

                // AddBrowserExtensionAsync can fail with E_FAIL ("Class not registered") right
                // after the profile is created; a short retry succeeds (seen in testing).
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        var added = await profile.AddBrowserExtensionAsync(dir);
                        RememberInstalledVersion(bundledVersion);
                        Logger.Log("ADSHIELD", $"Loaded {added.Name} {bundledVersion} (id={added.Id}) on attempt {attempt}");
                        break;
                    }
                    catch (Exception ex) when (attempt < 4)
                    {
                        Logger.Log("ADSHIELD", $"Load attempt {attempt} failed (0x{ex.HResult:X8} {ex.Message.Trim()}); retrying");
                        await Task.Delay(1000 * attempt);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error("ADSHIELD", "Failed to load extension", ex);
            }
        }

        private static string ReadManifestVersion(string manifestPath)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            return doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
        }

        // Replaces dest with a fresh copy of src (files and subfolders).
        private static void CopyDirectory(string src, string dest)
        {
            if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
            Directory.CreateDirectory(dest);
            foreach (var d in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(dest, d.Substring(src.Length).TrimStart('\\')));
            foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                File.Copy(f, Path.Combine(dest, f.Substring(src.Length).TrimStart('\\')), overwrite: true);
        }

        // WebView2's extension object exposes no version, so record what we installed.
        private static string AdShieldVersionFile =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ceprkac", "adshield.version");

        private static bool InstalledVersionMatches(string bundledVersion)
        {
            try { return File.Exists(AdShieldVersionFile) && File.ReadAllText(AdShieldVersionFile).Trim() == bundledVersion; }
            catch (Exception ex) { Logger.Error("ADSHIELD", "Reading version marker", ex); return false; }
        }

        private static void RememberInstalledVersion(string bundledVersion)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AdShieldVersionFile)!);
                File.WriteAllText(AdShieldVersionFile, bundledVersion);
            }
            catch (Exception ex) { Logger.Error("ADSHIELD", "Writing version marker", ex); }
        }
    }
}
