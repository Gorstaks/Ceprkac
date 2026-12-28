using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Ceprkac
{
    public partial class MainForm
    {
        // 
        // Wallet = combined address + payment profiles. One record holds both an address and
        // (optionally) a card, so the user manages a single "Home"/"Work" entry instead of two
        // separate lists. Stored DPAPI-encrypted at rest (wallet.dat) and migrated once from the
        // legacy cards.dat / addresses.dat so nobody loses their existing data.
        // 

        private void LoadWallet()
        {
            try
            {
                if (File.Exists(walletFile))
                {
                    var decrypted = ProtectedData.Unprotect(File.ReadAllBytes(walletFile), null, DataProtectionScope.CurrentUser);
                    var json = Encoding.UTF8.GetString(decrypted);
                    StripLegacyCodes(walletFile, json);
                    savedProfiles.Clear();
                    foreach (var p in WalletCodec.ParseWallet(json)) savedProfiles.Add(p);
                    Logger.Log("WALLET", $"Loaded {savedProfiles.Count} wallet profile(s).");
                    return;
                }

                // First run with the new format: migrate legacy cards + addresses into profiles.
                MigrateLegacyWallet();
            }
            catch (Exception ex) { Logger.Error("WALLET", "LoadWallet", ex); }
        }

        // Pair up legacy addresses and cards by index into combined profiles. Anything left over
        // (more cards than addresses or vice-versa) becomes its own profile. Runs once; the
        // resulting wallet.dat is authoritative afterwards.
        private void MigrateLegacyWallet()
        {
            if (savedAddresses.Count == 0 && savedCards.Count == 0)
            {
                Logger.Log("WALLET", "Nothing to migrate (no legacy cards/addresses).");
                return;
            }

            int max = Math.Max(savedAddresses.Count, savedCards.Count);
            for (int i = 0; i < max; i++)
            {
                var profile = new WalletProfile();
                if (i < savedAddresses.Count) profile.Address = savedAddresses[i];
                if (i < savedCards.Count) profile.Card = savedCards[i];
                profile.Label = !string.IsNullOrWhiteSpace(profile.Address.Label) ? profile.Address.Label
                              : (!string.IsNullOrWhiteSpace(profile.Card.Label) ? profile.Card.Label : "");
                savedProfiles.Add(profile);
            }
            Logger.Log("WALLET", $"Migrated {savedAddresses.Count} address(es) + {savedCards.Count} card(s) into {savedProfiles.Count} profile(s).");
            SaveWallet();
        }

        private void SaveWallet()
        {
            try
            {
                var json = WalletCodec.SerializeWallet(savedProfiles);
                var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(json), null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(walletFile, encrypted);
                Logger.Log("WALLET", $"Saved {savedProfiles.Count} wallet profile(s) to disk.");
            }
            catch (Exception ex) { Logger.Error("WALLET", "SaveWallet", ex); }
        }

        // 
        // Combined manager UI
        // 

        private async void ManageWallet()
        {
            if (!await VerifyOwner()) return;
            using var dlg = new ListManagerDialog<WalletProfile>(
                "Wallet - Addresses & Payment",
                savedProfiles,
                p => p.Display,
                () => EditWalletDialog(new WalletProfile()),
                existing => EditWalletDialog(existing));
            dlg.Font = _bookmarkFont ?? Font;
            dlg.ShowDialog(this);
            SaveWallet();
            statusLabel.Text = $"{savedProfiles.Count} wallet profile(s) saved.";
        }

        // One form that edits BOTH the address and the (optional) card of a profile.
        private WalletProfile? EditWalletDialog(WalletProfile profile)
        {
            using var form = new FieldEditorForm("Wallet Profile (address + payment)");
            var label = form.AddField("Nickname (e.g. Home)", profile.Label);
            // Address
            var name = form.AddField("Full name", profile.Address.FullName);
            var email = form.AddField("Email", profile.Address.Email);
            var phone = form.AddField("Phone", profile.Address.Phone);
            var l1 = form.AddField("Address line 1", profile.Address.Line1);
            var l2 = form.AddField("Address line 2", profile.Address.Line2);
            var city = form.AddField("City", profile.Address.City);
            var state = form.AddField("State / Region", profile.Address.State);
            var zip = form.AddField("Postal code", profile.Address.PostalCode);
            var country = form.AddField("Country", profile.Address.Country);
            // Payment (optional)
            var ccName = form.AddField("Cardholder name (optional)", profile.Card.CardholderName);
            var ccNum = form.AddField("Card number (optional)", profile.Card.Number);
            var ccMonth = form.AddField("Expiry month (MM)", profile.Card.ExpMonth);
            var ccYear = form.AddField("Expiry year (YYYY)", profile.Card.ExpYear);
            form.Build();
            if (form.ShowDialog(this) != DialogResult.OK) return null;

            profile.Label = label.Text.Trim();
            profile.Address.Label = profile.Label;
            profile.Address.FullName = name.Text.Trim();
            profile.Address.Email = email.Text.Trim();
            profile.Address.Phone = phone.Text.Trim();
            profile.Address.Line1 = l1.Text.Trim();
            profile.Address.Line2 = l2.Text.Trim();
            profile.Address.City = city.Text.Trim();
            profile.Address.State = state.Text.Trim();
            profile.Address.PostalCode = zip.Text.Trim();
            profile.Address.Country = country.Text.Trim();

            profile.Card.Label = profile.Label;
            profile.Card.CardholderName = ccName.Text.Trim();
            profile.Card.Number = new string(ccNum.Text.Where(char.IsDigit).ToArray());
            profile.Card.ExpMonth = ccMonth.Text.Trim();
            profile.Card.ExpYear = ccYear.Text.Trim();

            if (!profile.HasAddress && !profile.HasCard)
            {
                MessageBox.Show(this, "Enter at least an address or a card.", "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            return profile;
        }

        // 
        // Profile-based checkout autofill (replaces the separate card/address paths)
        // 

        // Portable, passphrase-encrypted export / import. DPAPI files can't move between
        // machines, so the exported bundle uses PBKDF2 (SHA-256) + AES-256-CBC with HMAC-SHA256 (see WalletCodec) keyed on a
        // passphrase the user chooses. Restores on any Windows install after a reinstall.
        // The bundle includes wallet profiles AND saved passwords so a single file restores
        // everything the user has to re-enter otherwise.
        // 


        private async void ExportAutofillData()
        {
            if (!await VerifyOwner()) return;
            if (savedProfiles.Count == 0 && savedPasswords.Count == 0)
            {
                MessageBox.Show(this, "Nothing to export yet.", "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using var dlg = new SaveFileDialog
            {
                Title = "Export Passwords & Wallet (encrypted)",
                Filter = "Ceprkac Backup (*.ceprkac)|*.ceprkac|All Files|*.*",
                FileName = "ceprkac-backup.ceprkac",
                RestoreDirectory = true,
            };
            if (ShowShellDialog(dlg) != DialogResult.OK) return;

            var pass = PromptPassphrase("Set a passphrase to encrypt the backup", confirm: true);
            if (pass == null) return;

            try
            {
                string plain = WalletCodec.BuildBackupJson(savedPasswords, savedProfiles);
                byte[] blob = WalletCodec.Encrypt(plain, pass);
                File.WriteAllBytes(dlg.FileName, blob);
                Logger.Log("WALLET", $"Exported backup: {savedProfiles.Count} profile(s), {savedPasswords.Count} password(s) -> {dlg.FileName}");
                statusLabel.Text = $"Exported {savedProfiles.Count} profile(s) and {savedPasswords.Count} password(s).";
                MessageBox.Show(this,
                    "Backup exported.\r\n\r\nKeep the file AND the passphrase safe - without the passphrase the backup cannot be restored.",
                    "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                Logger.Error("WALLET", "ExportAutofillData", ex);
                MessageBox.Show(this, $"Export failed:\r\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ImportAutofillData()
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Import Passwords & Wallet (encrypted)",
                Filter = "Ceprkac Backup (*.ceprkac)|*.ceprkac|All Files|*.*",
                RestoreDirectory = true,
            };
            if (ShowShellDialog(dlg) != DialogResult.OK) return;

            var pass = PromptPassphrase("Enter the passphrase for this backup", confirm: false);
            if (pass == null) return;

            try
            {
                byte[] blob = File.ReadAllBytes(dlg.FileName);
                string plain = WalletCodec.Decrypt(blob, pass);
                var (profiles, creds) = WalletCodec.ParseBackupJson(plain);

                int addedProfiles = MergeProfiles(profiles);
                int addedPasswords = MergePasswords(creds);

                SaveWallet();
                SavePasswords();
                Logger.Log("WALLET", $"Imported backup: +{addedProfiles} profile(s), +{addedPasswords} password(s) from {dlg.FileName}");
                statusLabel.Text = $"Imported {addedProfiles} profile(s) and {addedPasswords} password(s).";
                MessageBox.Show(this, $"Import complete.\r\n\r\nAdded {addedProfiles} wallet profile(s) and {addedPasswords} password(s).",
                    "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (CryptographicException)
            {
                Logger.Log("WALLET", "Import failed: wrong passphrase or corrupt file.");
                MessageBox.Show(this, "Could not decrypt - wrong passphrase or the file is corrupt.",
                    "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                Logger.Error("WALLET", "ImportAutofillData", ex);
                MessageBox.Show(this, $"Import failed:\r\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private int MergeProfiles(List<WalletProfile> incoming)
        {
            int added = 0;
            foreach (var p in incoming)
            {
                bool dup = savedProfiles.Any(e =>
                    string.Equals(e.Label, p.Label, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(e.Address.Line1, p.Address.Line1, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(e.Card.Number, p.Card.Number, StringComparison.Ordinal));
                if (dup) continue;
                savedProfiles.Add(p);
                added++;
            }
            return added;
        }

        private int MergePasswords(List<SavedCredential> incoming)
        {
            int added = 0;
            foreach (var c in incoming)
            {
                bool dup = savedPasswords.Any(e =>
                    string.Equals(e.Url, c.Url, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(e.Username, c.Username, StringComparison.OrdinalIgnoreCase));
                if (dup) continue;
                savedPasswords.Add(c);
                added++;
            }
            return added;
        }

        // Simple modal passphrase prompt. When confirm=true, requires the entry twice.
        private string? PromptPassphrase(string title, bool confirm)
        {
            using var form = new FieldEditorForm(title);
            var p1 = form.AddField("Passphrase", "", isPassword: true);
            TextBox? p2 = confirm ? form.AddField("Confirm passphrase", "", isPassword: true) : null;
            form.Build();
            while (true)
            {
                if (form.ShowDialog(this) != DialogResult.OK) return null;
                string a = p1.Text;
                if (string.IsNullOrEmpty(a))
                {
                    MessageBox.Show(this, "Passphrase cannot be empty.", "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    continue;
                }
                if (confirm && p2 != null && a != p2.Text)
                {
                    MessageBox.Show(this, "The passphrases do not match.", "Ceprkac", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    continue;
                }
                return a;
            }
        }
    }
}
