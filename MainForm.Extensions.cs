using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Ceprkac
{
    public partial class MainForm
    {
        private Task? extensionsLoadTask;

        private Task EnsureExtensionsAsync(CoreWebView2 core)
            => extensionsLoadTask ??= LoadExtensionsAsync(core);

        // The shared WebView2 profile owns installed extensions. Only reconcile
        // extensions recorded by Ceprkac, leaving other profile entries alone.
        private static async Task LoadExtensionsAsync(CoreWebView2 core)
        {
            string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ceprkac");
            string userDir = Path.Combine(local, "Extensions");
            string stateFile = Path.Combine(local, "extension-ids.json");
            var tracked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                Directory.CreateDirectory(userDir);
                if (File.Exists(stateFile))
                {
                    var saved = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(stateFile));
                    if (saved != null)
                        foreach (var item in saved) tracked[item.Key] = item.Value;
                }

                var folders = Directory.GetDirectories(userDir)
                    .Where(d => File.Exists(Path.Combine(d, "manifest.json"))).ToList();
                string bundleRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Extensions");
                string bundle = Path.Combine(bundleRoot, "GSecurityAdShield");
                string legacyMarker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Ceprkac", "adshield.version");
                string legacyFolder = Path.Combine(userDir, "GSecurityAdShield");
                bool migrateLegacy = File.Exists(legacyMarker) && File.Exists(Path.Combine(bundle, "manifest.json"));
                if (migrateLegacy) folders.RemoveAll(d => string.Equals(d, legacyFolder, StringComparison.OrdinalIgnoreCase));
                if (Directory.Exists(bundleRoot))
                {
                    foreach (string source in Directory.GetDirectories(bundleRoot))
                    {
                        try
                        {
                            string? copy = PrepareBundledExtension(local, source);
                            if (copy != null) folders.Add(copy);
                        }
                        catch (Exception ex) { Logger.Error("EXTENSIONS", "Preparing bundled " + source, ex); }
                    }
                }

                var profile = core.Profile;
                var installed = (await profile.GetBrowserExtensionsAsync()).ToDictionary(e => e.Id);
                // Older Ceprkac versions recorded the bundled extension version but
                // did not record its ID. Replace that legacy copy once.
                if (migrateLegacy && !tracked.Keys.Any(p => p.IndexOf("BundledExtensions", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    foreach (var legacy in installed.Values.Where(e => string.Equals(e.Name, "GSecurity Ad Shield", StringComparison.OrdinalIgnoreCase)).ToArray())
                    {
                        try { await legacy.RemoveAsync(); installed.Remove(legacy.Id); }
                        catch (Exception ex) { Logger.Error("EXTENSIONS", "Migrating legacy extension", ex); }
                    }
                }
                var wanted = new HashSet<string>(folders, StringComparer.OrdinalIgnoreCase);
                foreach (var entry in tracked.ToArray())
                {
                    if (wanted.Contains(entry.Key)) continue;
                    if (installed.TryGetValue(entry.Value, out var old))
                    {
                        try { await old.RemoveAsync(); }
                        catch (Exception ex) { Logger.Error("EXTENSIONS", "Removing " + entry.Key, ex); continue; }
                    }
                    tracked.Remove(entry.Key);
                }

                foreach (string folder in folders)
                {
                    try
                    {
                        if (tracked.TryGetValue(folder, out var id) && installed.ContainsKey(id)) continue;
                        var extension = await profile.AddBrowserExtensionAsync(folder);
                        tracked[folder] = extension.Id;
                        Logger.Log("EXTENSIONS", "Loaded " + extension.Name + " from " + folder);
                    }
                    catch (Exception ex) { Logger.Error("EXTENSIONS", "Loading " + folder, ex); }
                }
                File.WriteAllText(stateFile, JsonSerializer.Serialize(tracked));
            }
            catch (Exception ex) { Logger.Error("EXTENSIONS", "Loading extensions", ex); }
        }

        // Copies a shipped extension to a per-version folder under LocalAppData so
        // WebView2 gets a writable, stable path. Returns null if the folder is not an extension.
        private static string? PrepareBundledExtension(string local, string source)
        {
            string manifestPath = Path.Combine(source, "manifest.json");
            if (!File.Exists(manifestPath)) return null;
            using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
            string version = manifest.RootElement.GetProperty("version").GetString() ?? "";
            // Version is supplied by the shipped manifest, but must still be a safe path component.
            if (version.Length == 0 || version.Split('.').Any(part => part.Length == 0) ||
                version.Any(c => !char.IsDigit(c) && c != '.'))
                throw new InvalidDataException("Invalid bundled extension version");
            string copy = Path.Combine(local, "BundledExtensions", Path.GetFileName(source), version);
            if (!File.Exists(Path.Combine(copy, "manifest.json")))
                CopyExtensionDirectory(source, copy);
            return copy;
        }

        private static void CopyExtensionDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(destination, directory.Substring(source.Length).TrimStart('\\')));
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(destination, file.Substring(source.Length).TrimStart('\\')), true);
        }
    }
}
