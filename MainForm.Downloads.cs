using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net.Http;
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Ceprkac
{
    public partial class MainForm
    {
        private void Core_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
        {
            // Hide WebView2's download flyout; Ceprkac shows its own Save dialog.
            //
            // Do NOT take a deferral and do NOT assign e.ResultFilePath later. WebView2 keeps
            // receiving the body while the event is deferred; on a fast connection ~100 MB is
            // buffered by the time the user clicks Save, and completing the deferral then fails
            // the download with FileFailed at 0 bytes (reproduced with the 369 MB Kiro
            // installer, with and without a path change). Instead the download starts at once
            // into WebView2's suggested path, the Save dialog runs alongside it, and the
            // finished file is moved to the chosen path. Ceprkac never deletes or overwrites files.
            e.Handled = true;
            var op = e.DownloadOperation;
            var writtenPath = e.ResultFilePath;
            Logger.Log("DOWNLOAD", $"Starting: uri={op.Uri} mime={op.MimeType} total={op.TotalBytesToReceive} writing={writtenPath}");
            var destination = new TaskCompletionSource<string?>();
            WatchWebViewDownload(op, writtenPath, destination.Task);

            void Prompt()
            {
                try
                {
                    if (IsDisposed) { destination.TrySetResult(null); return; }
                    var filename = SuggestDownloadFileName(writtenPath, op.Uri);
                    using var dialog = new SaveFileDialog
                    {
                        FileName = filename,
                        Filter = "All Files|*.*",
                        Title = "Save Download",
                        RestoreDirectory = true,
                        // The download is already being written to the suggested path, so that
                        // file always exists and the prompt would be wrong. Name clashes are
                        // resolved in FinishDownloadAsync by choosing a free name; nothing is overwritten.
                        OverwritePrompt = false,
                    };
                    try
                    {
                        var dir = Path.GetDirectoryName(writtenPath);
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                            dialog.InitialDirectory = dir;
                    }
                    catch { }
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                    {
                        Logger.Log("DOWNLOAD", "Canceled by user in save dialog");
                        destination.TrySetResult(null);
                        return;
                    }
                    Logger.Log("DOWNLOAD", $"Destination chosen: {dialog.FileName}");
                    destination.TrySetResult(dialog.FileName);
                }
                catch (Exception ex)
                {
                    Logger.Error("DOWNLOAD", "prompt failed", ex);
                    destination.TrySetResult(null);
                    try { MessageBox.Show(this, ex.Message, "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
                }
            }
            try
            {
                if (!IsHandleCreated || IsDisposed) { destination.TrySetResult(null); return; }
                BeginInvoke(new Action(Prompt));
            }
            catch (Exception ex)
            {
                Logger.Error("DOWNLOAD", "could not show save dialog", ex);
                destination.TrySetResult(null);
            }
        }
        // "Save image as" (and save link/media as) shows Chromium's file picker
        // *before* DownloadStarting. That first pick is discarded, then we would
        // prompt again with WebView2's dummy "aaaa" name. Replace those items so
        // only our dialog runs and the file is actually written.
        private async Task SaveUrlWithDialogAsync(CoreWebView2 core, string uri)
        {
            if (string.IsNullOrWhiteSpace(uri) || IsDisposed) return;
            var filename = SuggestDownloadFileName("", uri);
            if (string.IsNullOrEmpty(Path.GetExtension(filename)))
            {
                var ext = GuessExtensionFromUri(uri);
                filename += ext.Length > 0 ? ext : ".jpg";
            }
            using var dialog = new SaveFileDialog
            {
                FileName = filename,
                Filter = "All Files|*.*",
                Title = "Save Download",
                RestoreDirectory = true,
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                statusLabel.Text = "Download canceled.";
                return;
            }
            var item = new DownloadItem
            {
                Filename = Path.GetFileName(dialog.FileName),
                Path = dialog.FileName,
                Url = uri,
                Status = "Downloading",
            };
            downloads.Add(item);
            if (downloads.Count > 40) downloads.RemoveRange(0, downloads.Count - 40);
            statusLabel.Text = $"Downloading {item.Filename}...";
            RefreshDownloadsButton();
            try
            {
                await DownloadUriToFileAsync(core, uri, dialog.FileName, item);
                item.Status = "Complete";
                if (item.Total <= 0) item.Total = item.Received;
                statusLabel.Text = $"Download complete: {item.Filename}";
            }
            catch (Exception ex)
            {
                item.Status = "Interrupted";
                Logger.Error("DOWNLOAD", $"SaveUrl interrupted: {item.Filename} uri={uri} received={item.Received}", ex);
                statusLabel.Text = $"Download interrupted: {item.Filename}";
                try { MessageBox.Show(this, $"Could not save file:\r\n{ex.Message}", "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
            }
            SaveDownloads();
            RefreshDownloadsButton();
        }

        private async Task DownloadUriToFileAsync(CoreWebView2 core, string uri, string dest, DownloadItem item)
        {
            if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                WriteDataUriToFile(uri, dest);
                item.Received = item.Total = new FileInfo(dest).Length;
                return;
            }
            if (uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
            {
                await WriteBlobUriToFileAsync(core, uri, dest);
                item.Received = item.Total = new FileInfo(dest).Length;
                return;
            }
            if (uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(new Uri(uri).LocalPath, dest, overwrite: true);
                item.Received = item.Total = new FileInfo(dest).Length;
                return;
            }

            string? ua = null;
            try
            {
                var raw = await core.ExecuteScriptAsync("navigator.userAgent");
                ua = JsonSerializer.Deserialize<string>(raw);
            }
            catch (Exception ex) { Logger.Error("DOWNLOAD", "Reading navigator.userAgent", ex); }

            string? referer = null;
            try
            {
                var src = core.Source;
                if (!string.IsNullOrEmpty(src) && src.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    referer = src;
            }
            catch { }

            // Redirects are followed by hand. With automatic redirects, .NET Framework re-sends
            // a manually set Cookie header to whatever host the redirect points at, leaking
            // one site's cookies to another. Each hop gets only the cookies WebView2 would send
            // to that exact URL.
            using var handler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
            var current = new Uri(uri);
            HttpResponseMessage? resp = null;
            for (int hop = 0; ; hop++)
            {
                if (hop > 10) throw new InvalidOperationException("Too many redirects.");
                if (current.Scheme != Uri.UriSchemeHttp && current.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidOperationException($"Refusing redirect to {current.Scheme}: URL.");
                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                if (!string.IsNullOrEmpty(ua))
                    req.Headers.TryAddWithoutValidation("User-Agent", ua);
                if (referer != null)
                    req.Headers.TryAddWithoutValidation("Referer", referer);
                var cookieParts = new List<string>();
                try
                {
                    foreach (var c in await core.CookieManager.GetCookiesAsync(current.AbsoluteUri))
                        cookieParts.Add(c.Name + "=" + c.Value);
                }
                catch (Exception ex) { Logger.Error("DOWNLOAD", $"Reading cookies for {current.Host}", ex); }
                if (cookieParts.Count > 0)
                    req.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookieParts));
                req.Headers.TryAddWithoutValidation("Accept", "*/*");

                resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                int code = (int)resp.StatusCode;
                if (code >= 300 && code < 400 && resp.Headers.Location != null)
                {
                    var next = resp.Headers.Location.IsAbsoluteUri ? resp.Headers.Location : new Uri(current, resp.Headers.Location);
                    Logger.Log("DOWNLOAD", $"Redirect {code}: {current.Host} -> {next.Host}");
                    resp.Dispose();
                    resp = null;
                    current = next;
                    continue;
                }
                break;
            }
            using var _resp = resp;
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength is long len && len > 0)
                item.Total = len;

            var dir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using var input = await resp.Content.ReadAsStreamAsync();
            using var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            int read;
            while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                await output.WriteAsync(buffer, 0, read);
                item.Received += read;
                var copy = item;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (copy.Status != "Downloading") return;
                        statusLabel.Text = copy.Total > 0
                            ? $"Downloading {copy.Filename}: {copy.Received:N0} / {copy.Total:N0}"
                            : $"Downloading {copy.Filename}: {copy.Received:N0}";
                    }));
                }
                catch { }
            }
        }

        private static void WriteDataUriToFile(string uri, string dest)
        {
            int comma = uri.IndexOf(',');
            if (comma < 0) throw new InvalidOperationException("Invalid data URL.");
            var meta = uri.Substring(0, comma);
            var payload = uri.Substring(comma + 1);
            byte[] bytes = meta.IndexOf("base64", StringComparison.OrdinalIgnoreCase) >= 0
                ? Convert.FromBase64String(payload)
                : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            var dir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(dest, bytes);
        }

        private static async Task WriteBlobUriToFileAsync(CoreWebView2 core, string uri, string dest)
        {
            var escaped = uri.Replace("\\", "\\\\").Replace("'", "\\'");
            var script = "(async()=>{const r=await fetch('" + escaped + "');const b=new Uint8Array(await r.arrayBuffer());let s='';for(let i=0;i<b.length;i++)s+=String.fromCharCode(b[i]);return btoa(s);})()";
            var json = await core.ExecuteScriptAsync(script);
            if (string.IsNullOrWhiteSpace(json) || json == "null")
                throw new InvalidOperationException("Could not read image data from the page.");
            var b64 = JsonSerializer.Deserialize<string>(json);
            if (string.IsNullOrEmpty(b64))
                throw new InvalidOperationException("Could not read image data from the page.");
            var dir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(dest, Convert.FromBase64String(b64));
        }

        private void WatchWebViewDownload(CoreWebView2DownloadOperation op, string writtenPath, Task<string?> destination)
        {
            // Queued state notifications can observe the operation as Completed more than
            // once. Only one callback may finalize/move it or overwrite its history path.
            bool finalizationStarted = false;
            var item = new DownloadItem
            {
                Filename = Path.GetFileName(writtenPath),
                Path = writtenPath,
                Url = op.Uri ?? "",
                Status = "Downloading",
            };
            downloads.Add(item);
            if (downloads.Count > 40) downloads.RemoveRange(0, downloads.Count - 40);
            statusLabel.Text = $"Downloading {item.Filename}...";
            RefreshDownloadsButton();

            // User canceled the Save dialog while the download is still running: stop it.
            _ = destination.ContinueWith(t =>
            {
                if (t.Result != null) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        try { if (op.State == CoreWebView2DownloadState.InProgress) op.Cancel(); } catch { }
                    }));
                }
                catch { }
            }, TaskScheduler.Default);

            op.BytesReceivedChanged += (_, _) => BeginInvoke(() =>
            {
                if (item.Status != "Downloading") return;
                item.Received = op.BytesReceived;
                item.Total = (long)op.TotalBytesToReceive.GetValueOrDefault();
                statusLabel.Text = item.Total > 0
                    ? $"Downloading {item.Filename}: {item.Received:N0} / {item.Total:N0}"
                    : $"Downloading {item.Filename}: {item.Received:N0}";
            });
            op.StateChanged += (_, _) => BeginInvoke(() =>
            {
                if (op.State == CoreWebView2DownloadState.Completed)
                {
                    if (finalizationStarted) return;
                    finalizationStarted = true;
                    if (item.Total <= 0) item.Total = item.Received;
                    string src = writtenPath;
                    try { if (!string.IsNullOrEmpty(op.ResultFilePath)) src = op.ResultFilePath; } catch { }
                    Logger.Log("DOWNLOAD", $"Complete: {src} bytes={item.Received}");
                    _ = FinishDownloadAsync(item, src, destination);
                }
                else if (op.State == CoreWebView2DownloadState.Interrupted)
                {
                    string reason = "";
                    try { reason = op.InterruptReason.ToString(); } catch { }
                    bool userCanceled = destination.IsCompleted && destination.Result == null;
                    item.Status = userCanceled ? "Canceled" : "Interrupted";
                    Logger.Log("DOWNLOAD", $"{item.Status}: {item.Filename} reason={reason} received={op.BytesReceived}/{op.TotalBytesToReceive} uri={op.Uri}");
                    statusLabel.Text = userCanceled ? "Download canceled." : $"Download interrupted: {item.Filename}";
                    SaveDownloads();
                    RefreshDownloadsButton();
                }
            });
        }
        // Waits for the Save dialog answer (the download may finish first), then moves the
        // file from where WebView2 wrote it to the chosen path, or deletes it if the user
        // canceled. The move runs off the UI thread because a move across drives is a copy.
        private async Task FinishDownloadAsync(DownloadItem item, string src, Task<string?> destination)
        {
            if (!destination.IsCompleted) statusLabel.Text = $"Downloaded {item.Filename} - choose where to save it.";
            var dest = await destination;
            if (dest == null)
            {
                // Ceprkac never deletes files: a download that finished before the dialog was
                // canceled stays where WebView2 wrote it.
                Logger.Log("DOWNLOAD", $"Canceled after completion; kept {src}");
                if (IsDisposed) return;
                item.Status = "Canceled";
                statusLabel.Text = "Download canceled.";
                SaveDownloads();
                RefreshDownloadsButton();
                return;
            }
            bool samePath = string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase);
            if (!samePath) dest = GetUnusedPath(dest);
            item.Path = dest;
            item.Filename = Path.GetFileName(dest);
            if (!samePath)
            {
                try
                {
                    // File.Move supports different volumes and never replaces an existing
                    // destination. The directory chosen in SaveFileDialog should exist, but
                    // create it if a removable/network location was temporarily unavailable.
                    await Task.Run(() =>
                    {
                        var dir = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        File.Move(src, dest);
                    });
                    Logger.Log("DOWNLOAD", $"Moved {src} -> {dest}");
                }
                catch (Exception ex)
                {
                    Logger.Error("DOWNLOAD", $"Move {src} -> {dest} failed; keeping original location", ex);
                    bool sourceStillExists = File.Exists(src);
                    item.Path = src;
                    item.Filename = Path.GetFileName(src);
                    item.Status = sourceStillExists ? "Saved at original location" : "Missing";
                    if (!IsDisposed)
                        statusLabel.Text = sourceStillExists
                            ? $"Couldn't save to selected folder. File remains at {src}"
                            : $"Download file disappeared before it could be moved: {src}";
                    SaveDownloads();
                    RefreshDownloadsButton();
                    return;
                }
            }
            else Logger.Log("DOWNLOAD", $"Already at selected destination: {dest}");
            if (IsDisposed) return;
            item.Status = "Complete";
            statusLabel.Text = $"Download complete: {item.Filename}";
            SaveDownloads();
            RefreshDownloadsButton();
        }

        // Returns path if nothing exists there, otherwise "name (1).ext", "name (2).ext", ...
        private static string GetUnusedPath(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            var dir = Path.GetDirectoryName(path) ?? "";
            var stem = Path.GetFileNameWithoutExtension(path);
            var ext = Path.GetExtension(path);
            for (int i = 1; i < 10000; i++)
            {
                var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
            return path;
        }

        private static string SuggestDownloadFileName(string? resultFilePath, string? uri)
        {
            var name = "";
            try { name = Path.GetFileName(resultFilePath ?? ""); } catch { }
            if (!string.IsNullOrWhiteSpace(name) && !IsPlaceholderDownloadName(name))
                return SanitizeFileName(name);

            string fromUri = "";
            if (!string.IsNullOrWhiteSpace(uri))
            {
                try { fromUri = Path.GetFileName(new Uri(uri).LocalPath); } catch { }
            }
            fromUri = SanitizeFileName(fromUri);
            if (!string.IsNullOrWhiteSpace(fromUri) && fromUri.IndexOf('.') >= 0 && !IsPlaceholderDownloadName(fromUri)
                && fromUri.Length > 2
                && !fromUri.Equals("images", StringComparison.OrdinalIgnoreCase)
                && !fromUri.Equals("image", StringComparison.OrdinalIgnoreCase)
                && !fromUri.Equals("img", StringComparison.OrdinalIgnoreCase))
                return fromUri;

            var ext = GuessExtensionFromUri(uri);
            if (!string.IsNullOrWhiteSpace(fromUri) && fromUri.Length > 1 && !IsPlaceholderDownloadName(fromUri))
                return fromUri + ext;
            return (ext.Length > 0 ? "image" + ext : "download");
        }

        private static bool IsPlaceholderDownloadName(string fileName)
        {
            var stem = (Path.GetFileNameWithoutExtension(fileName ?? "") ?? "").Trim();
            if (stem.Length == 0) return true;
            return stem.Equals("aaaa", StringComparison.OrdinalIgnoreCase);
        }

        private static string GuessExtensionFromUri(string? uri)
        {
            if (string.IsNullOrWhiteSpace(uri)) return "";
            var lower = uri!.ToLowerInvariant();
            if (lower.StartsWith("data:image/png", StringComparison.Ordinal)) return ".png";
            if (lower.StartsWith("data:image/jpeg", StringComparison.Ordinal) || lower.StartsWith("data:image/jpg", StringComparison.Ordinal)) return ".jpg";
            if (lower.StartsWith("data:image/gif", StringComparison.Ordinal)) return ".gif";
            if (lower.StartsWith("data:image/webp", StringComparison.Ordinal)) return ".webp";
            if (lower.StartsWith("data:image/svg", StringComparison.Ordinal)) return ".svg";
            if (lower.Contains(".png")) return ".png";
            if (lower.Contains(".webp")) return ".webp";
            if (lower.Contains(".gif")) return ".gif";
            if (lower.Contains(".jpg") || lower.Contains(".jpeg")) return ".jpg";
            if (lower.Contains(".svg")) return ".svg";
            if (lower.Contains(".mp4")) return ".mp4";
            if (lower.Contains(".webm")) return ".webm";
            if (lower.Contains(".pdf")) return ".pdf";
            if (lower.Contains("gstatic.com") || lower.Contains("googleusercontent.com") || lower.Contains("ggpht.com")
                || lower.Contains("/image") || lower.Contains("=image") || lower.Contains("tbn:"))
                return ".jpg";
            return "";
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            name = name.Trim().Trim('.');
            if (name.Length == 0 || name == "." || name == "..") return "";
            if (name.Length > 120) name = name.Substring(0, 120);
            return name;
        }

        private void RefreshDownloadsButton()
        {
            int active = downloads.Count(d => d.Status == "Downloading");
            downloadsBtn.Text = active > 0 ? $"\u2913 {active}" : "\u2913";
            chromeTip.SetToolTip(downloadsBtn, active > 0 ? $"Downloads - {active} in progress" : "Downloads");
        }

        private void RebuildDownloadsMenu()
        {
            downloadsMenu.Items.Clear();
            var recent = downloads.AsEnumerable().Reverse().Take(15).ToList();
            if (recent.Count == 0)
            {
                downloadsMenu.Items.Add(new ToolStripMenuItem("No downloads yet.") { Enabled = false, ForeColor = Theme.ForeDim });
                return;
            }
            foreach (var dl in recent)
            {
                bool missing = dl.Status != "Downloading" && !File.Exists(dl.Path);
                string extra = dl.Status == "Downloading" && dl.Total > 0
                    ? $"{dl.Received * 100 / Math.Max(dl.Total, 1)}%"
                    : missing ? "File missing" : dl.Status;
                var itemDl = dl;
                var mi = new ToolStripMenuItem($"{dl.Filename}  -  {extra}")
                {
                    ForeColor = missing ? Theme.ForeDim : Color.White, BackColor = Theme.ActiveTab,
                };
                mi.Click += (_, _) =>
                {
                    try
                    {
                        if (File.Exists(itemDl.Path)) Process.Start(new ProcessStartInfo(itemDl.Path) { UseShellExecute = true });
                        else MessageBox.Show(this, $"This file is no longer at its recorded location:\r\n{itemDl.Path}\r\n\r\nIt may have been moved or removed. Check your antivirus protection history if you didn't remove it.", "Downloaded file missing", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex) { Logger.Error("DOWNLOAD", $"Opening {itemDl.Path}", ex); }
                };
                downloadsMenu.Items.Add(mi);
            }
            downloadsMenu.Items.Add(new ToolStripSeparator());
            var clear = new ToolStripMenuItem("Clear") { ForeColor = Color.White, BackColor = Theme.ActiveTab };
            clear.Click += (_, _) =>
            {
                downloads.RemoveAll(d => d.Status != "Downloading");
                SaveDownloads();
                RefreshDownloadsButton();
            };
            downloadsMenu.Items.Add(clear);
        }

        private void LoadDownloads()
        {
            try
            {
                if (!File.Exists(downloadsFile)) return;
                var list = JsonSerializer.Deserialize<List<DownloadItem>>(File.ReadAllText(downloadsFile));
                if (list == null) return;
                foreach (var d in list.Skip(Math.Max(0, list.Count - 40)))
                {
                    if (d.Status == "Downloading") d.Status = "Complete";
                    downloads.Add(d);
                }
            }
            catch (Exception ex) { Logger.Error("DOWNLOAD", $"Loading {downloadsFile}", ex); }
        }

        private void SaveDownloads()
        {
            try
            {
                var doneAll = downloads.Where(d => d.Status != "Downloading").ToList();
                var done = doneAll.Skip(Math.Max(0, doneAll.Count - 40)).ToList();
                File.WriteAllText(downloadsFile, JsonSerializer.Serialize(done, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Logger.Error("DOWNLOAD", $"Saving {downloadsFile}", ex); }
        }

    }
}
