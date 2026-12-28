using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ceprkac
{
    /// <summary>
    /// Wallet/backup serialization and the passphrase-encrypted backup format.
    /// Pure logic with no UI dependencies so it can be unit tested.
    ///
    /// Backup formats:
    ///   v1 (legacy, import only): MAGIC1 | salt(16) | iv(16) | AES-256-CBC ciphertext
    ///   v2 (current):             MAGIC2 | salt(16) | iv(16) | ciphertext | HMAC-SHA256(32)
    /// v2 derives 64 bytes with PBKDF2-SHA256 (first 32 = AES key, last 32 = HMAC key) and
    /// authenticates MAGIC2|salt|iv|ciphertext (encrypt-then-MAC), so a wrong passphrase or
    /// a modified file is rejected before any decryption happens.
    /// </summary>
    internal static class WalletCodec
    {
        public const string MagicV1 = "CEPRKAC-WALLET-1";
        public const string MagicV2 = "CEPRKAC-WALLET-2";
        public const int IterationsV1 = 200_000;
        public const int IterationsV2 = 600_000;
        private const int MacLength = 32;

        // ---------- JSON ----------

        public static string EscapeJson(string s)
        {
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        public static string SerializeWallet(IReadOnlyList<WalletProfile> profiles)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < profiles.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var p = profiles[i];
                var a = p.Address;
                var c = p.Card;
                sb.Append('{');
                sb.Append($"\"label\":\"{EscapeJson(p.Label)}\",");
                sb.Append($"\"name\":\"{EscapeJson(a.FullName)}\",");
                sb.Append($"\"email\":\"{EscapeJson(a.Email)}\",");
                sb.Append($"\"phone\":\"{EscapeJson(a.Phone)}\",");
                sb.Append($"\"l1\":\"{EscapeJson(a.Line1)}\",");
                sb.Append($"\"l2\":\"{EscapeJson(a.Line2)}\",");
                sb.Append($"\"city\":\"{EscapeJson(a.City)}\",");
                sb.Append($"\"state\":\"{EscapeJson(a.State)}\",");
                sb.Append($"\"zip\":\"{EscapeJson(a.PostalCode)}\",");
                sb.Append($"\"country\":\"{EscapeJson(a.Country)}\",");
                sb.Append($"\"ccname\":\"{EscapeJson(c.CardholderName)}\",");
                sb.Append($"\"ccnum\":\"{EscapeJson(c.Number)}\",");
                sb.Append($"\"ccem\":\"{EscapeJson(c.ExpMonth)}\",");
                sb.Append($"\"ccey\":\"{EscapeJson(c.ExpYear)}\"");
                sb.Append('}');
            }
            sb.Append(']');
            return sb.ToString();
        }

        private static string Str(JsonElement e, string key)
            => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";

        public static List<WalletProfile> ParseWallet(string json)
        {
            var list = new List<WalletProfile>();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var label = Str(e, "label");
                var p = new WalletProfile
                {
                    Label = label,
                    Address = new SavedAddress
                    {
                        Label = label,
                        FullName = Str(e, "name"),
                        Email = Str(e, "email"),
                        Phone = Str(e, "phone"),
                        Line1 = Str(e, "l1"),
                        Line2 = Str(e, "l2"),
                        City = Str(e, "city"),
                        State = Str(e, "state"),
                        PostalCode = Str(e, "zip"),
                        Country = Str(e, "country"),
                    },
                    Card = new SavedCard
                    {
                        Label = label,
                        CardholderName = Str(e, "ccname"),
                        Number = Str(e, "ccnum"),
                        ExpMonth = Str(e, "ccem"),
                        ExpYear = Str(e, "ccey"),
                    },
                };
                if (p.HasAddress || p.HasCard) list.Add(p);
            }
            return list;
        }

        public static string BuildBackupJson(IReadOnlyList<SavedCredential> passwords, IReadOnlyList<WalletProfile> profiles)
        {
            var sb = new StringBuilder();
            sb.Append("{\"passwords\":[");
            for (int i = 0; i < passwords.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var c = passwords[i];
                sb.Append('{')
                  .Append($"\"u\":\"{EscapeJson(c.Url)}\",")
                  .Append($"\"n\":\"{EscapeJson(c.Username)}\",")
                  .Append($"\"p\":\"{EscapeJson(c.Password)}\"")
                  .Append('}');
            }
            sb.Append("],\"profiles\":").Append(SerializeWallet(profiles)).Append('}');
            return sb.ToString();
        }

        public static (List<WalletProfile> Profiles, List<SavedCredential> Credentials) ParseBackupJson(string json)
        {
            var creds = new List<SavedCredential>();
            var profiles = new List<WalletProfile>();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (profiles, creds);
            if (root.TryGetProperty("passwords", out var pwArr) && pwArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in pwArr.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    var c = new SavedCredential { Url = Str(e, "u"), Username = Str(e, "n"), Password = Str(e, "p") };
                    if (!string.IsNullOrEmpty(c.Url)) creds.Add(c);
                }
            }
            if (root.TryGetProperty("profiles", out var prArr) && prArr.ValueKind == JsonValueKind.Array)
                profiles = ParseWallet(prArr.GetRawText());
            return (profiles, creds);
        }

        // Card security codes were stored before 1.1.4 under "cvc" (cards.dat) and
        // "cccvc" (wallet.dat). They are no longer kept anywhere.
        private static readonly Regex LegacyCodeField = new Regex(
            @"(,\s*""(?:cvc|cccvc)""\s*:\s*""(?:[^""\\]|\\.)*"")|(""(?:cvc|cccvc)""\s*:\s*""(?:[^""\\]|\\.)*""\s*,?)",
            RegexOptions.Compiled);

        /// <summary>Returns the JSON without legacy security-code fields, or the same instance if there were none.</summary>
        public static string StripLegacyCodeFields(string json)
            => LegacyCodeField.IsMatch(json) ? LegacyCodeField.Replace(json, "") : json;
        // ---------- Encryption ----------

        public static byte[] Encrypt(string plaintext, string passphrase)
        {
            byte[] salt = RandomBytes(16);
            byte[] iv = RandomBytes(16);
            byte[] keys = DeriveKeys(passphrase, salt, IterationsV2, 64);
            byte[] encKey = Slice(keys, 0, 32);
            byte[] macKey = Slice(keys, 32, 32);

            byte[] cipher;
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Key = encKey;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using var enc = aes.CreateEncryptor();
                byte[] data = Encoding.UTF8.GetBytes(plaintext);
                cipher = enc.TransformFinalBlock(data, 0, data.Length);
            }

            byte[] magic = Encoding.ASCII.GetBytes(MagicV2);
            using var ms = new MemoryStream();
            ms.Write(magic, 0, magic.Length);
            ms.Write(salt, 0, salt.Length);
            ms.Write(iv, 0, iv.Length);
            ms.Write(cipher, 0, cipher.Length);
            byte[] body = ms.ToArray();
            byte[] mac = Mac(macKey, body, body.Length);
            byte[] result = new byte[body.Length + mac.Length];
            Buffer.BlockCopy(body, 0, result, 0, body.Length);
            Buffer.BlockCopy(mac, 0, result, body.Length, mac.Length);
            return result;
        }

        /// <exception cref="InvalidDataException">Not a Ceprkac backup, or truncated.</exception>
        /// <exception cref="CryptographicException">Wrong passphrase or modified file.</exception>
        public static string Decrypt(byte[] blob, string passphrase)
        {
            byte[] m1 = Encoding.ASCII.GetBytes(MagicV1);
            byte[] m2 = Encoding.ASCII.GetBytes(MagicV2);
            if (StartsWith(blob, m2)) return DecryptV2(blob, passphrase, m2.Length);
            if (StartsWith(blob, m1)) return DecryptV1(blob, passphrase, m1.Length);
            if (blob.Length < m2.Length + 32) throw new InvalidDataException("File is too small to be a valid backup.");
            throw new InvalidDataException("Not a Ceprkac backup file.");
        }

        private static string DecryptV2(byte[] blob, string passphrase, int magicLen)
        {
            if (blob.Length < magicLen + 32 + 16 + MacLength)
                throw new InvalidDataException("File is too small to be a valid backup.");
            byte[] salt = Slice(blob, magicLen, 16);
            byte[] iv = Slice(blob, magicLen + 16, 16);
            int cipherStart = magicLen + 32;
            int cipherLen = blob.Length - MacLength - cipherStart;
            if (cipherLen <= 0 || cipherLen % 16 != 0) throw new InvalidDataException("Backup file is corrupt.");

            byte[] keys = DeriveKeys(passphrase, salt, IterationsV2, 64);
            byte[] expected = Mac(Slice(keys, 32, 32), blob, blob.Length - MacLength);
            byte[] actual = Slice(blob, blob.Length - MacLength, MacLength);
            if (!FixedTimeEquals(expected, actual))
                throw new CryptographicException("Wrong passphrase or the backup was modified.");

            return AesDecrypt(Slice(keys, 0, 32), iv, blob, cipherStart, cipherLen);
        }

        private static string DecryptV1(byte[] blob, string passphrase, int magicLen)
        {
            if (blob.Length < magicLen + 32) throw new InvalidDataException("File is too small to be a valid backup.");
            byte[] salt = Slice(blob, magicLen, 16);
            byte[] iv = Slice(blob, magicLen + 16, 16);
            int cipherStart = magicLen + 32;
            byte[] key = DeriveKeys(passphrase, salt, IterationsV1, 32);
            return AesDecrypt(key, iv, blob, cipherStart, blob.Length - cipherStart);
        }

        private static string AesDecrypt(byte[] key, byte[] iv, byte[] blob, int offset, int count)
        {
            using var aes = Aes.Create();
            aes.KeySize = 256;
            aes.Key = key;
            aes.IV = iv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            using var dec = aes.CreateDecryptor();
            byte[] plain = dec.TransformFinalBlock(blob, offset, count);
            return Encoding.UTF8.GetString(plain);
        }

        /// <summary>Test seam for the legacy format; not used by the app.</summary>
        internal static byte[] EncryptV1ForTests(string plaintext, string passphrase)
        {
            byte[] salt = RandomBytes(16);
            byte[] iv = RandomBytes(16);
            byte[] key = DeriveKeys(passphrase, salt, IterationsV1, 32);
            using var aes = Aes.Create();
            aes.KeySize = 256; aes.Key = key; aes.IV = iv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
            using var enc = aes.CreateEncryptor();
            byte[] data = Encoding.UTF8.GetBytes(plaintext);
            byte[] cipher = enc.TransformFinalBlock(data, 0, data.Length);
            byte[] magic = Encoding.ASCII.GetBytes(MagicV1);
            var result = new byte[magic.Length + 32 + cipher.Length];
            Buffer.BlockCopy(magic, 0, result, 0, magic.Length);
            Buffer.BlockCopy(salt, 0, result, magic.Length, 16);
            Buffer.BlockCopy(iv, 0, result, magic.Length + 16, 16);
            Buffer.BlockCopy(cipher, 0, result, magic.Length + 32, cipher.Length);
            return result;
        }

        // ---------- helpers ----------

        private static byte[] DeriveKeys(string passphrase, byte[] salt, int iterations, int length)
        {
            using var kdf = new Rfc2898DeriveBytes(passphrase, salt, iterations, HashAlgorithmName.SHA256);
            return kdf.GetBytes(length);
        }

        private static byte[] Mac(byte[] key, byte[] data, int length)
        {
            using var h = new HMACSHA256(key);
            return h.ComputeHash(data, 0, length);
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static bool StartsWith(byte[] data, byte[] prefix)
        {
            if (data.Length < prefix.Length) return false;
            for (int i = 0; i < prefix.Length; i++) if (data[i] != prefix[i]) return false;
            return true;
        }

        private static byte[] Slice(byte[] src, int offset, int count)
        {
            var r = new byte[count];
            Buffer.BlockCopy(src, offset, r, 0, count);
            return r;
        }

        private static byte[] RandomBytes(int n)
        {
            var b = new byte[n];
            using var rng = RandomNumberGenerator.Create();
            rng.GetBytes(b);
            return b;
        }
    }
}
