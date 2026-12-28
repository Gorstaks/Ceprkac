using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Ceprkac;
using Xunit;

public class WalletCodecTests
{
    private static WalletProfile Profile(string label = "Home", string line1 = "1 Main St", string card = "4111111111111111")
        => new WalletProfile
        {
            Label = label,
            Address = new SavedAddress { FullName = "Ann Lee", Email = "a@b.c", Phone = "123", Line1 = line1, Line2 = "Apt 2", City = "Zagreb", State = "ZG", PostalCode = "10000", Country = "HR" },
            Card = new SavedCard { CardholderName = "ANN LEE", Number = card, ExpMonth = "09", ExpYear = "2030" },
        };

    [Fact]
    public void Wallet_RoundTrips()
    {
        var back = WalletCodec.ParseWallet(WalletCodec.SerializeWallet(new[] { Profile(), Profile("Work", "9 Side Rd", "5500000000000004") }));
        Assert.Equal(2, back.Count);
        Assert.Equal("Work", back[1].Label);
        Assert.Equal("9 Side Rd", back[1].Address.Line1);
        Assert.Equal("5500000000000004", back[1].Card.Number);
        Assert.Equal("2030", back[0].Card.ExpYear);
    }

    [Fact]
    public void Wallet_RoundTripsSpecialCharacters()
    {
        var p = Profile(line1: "Unit {5} \"Rear\" \\ back\nline2\ttab \u0001 \u010d\u0161");
        var back = WalletCodec.ParseWallet(WalletCodec.SerializeWallet(new[] { p }));
        Assert.Single(back);
        Assert.Equal(p.Address.Line1, back[0].Address.Line1);
    }

    [Fact]
    public void Wallet_IgnoresUnknownLegacyFields()
    {
        var back = WalletCodec.ParseWallet("[{\"label\":\"Old\",\"l1\":\"1 St\",\"cccode\":\"123\"}]");
        Assert.Single(back);
        Assert.Equal("1 St", back[0].Address.Line1);
    }

    [Fact]
    public void Wallet_SkipsEmptyProfiles()
        => Assert.Empty(WalletCodec.ParseWallet("[{\"label\":\"x\"}]"));

    [Fact]
    public void Backup_RoundTripsPasswordsAndProfiles()
    {
        var creds = new List<SavedCredential> { new SavedCredential { Url = "https://a.com", Username = "u\"1", Password = "p\\w\n{}" } };
        var json = WalletCodec.BuildBackupJson(creds, new[] { Profile() });
        var (profiles, back) = WalletCodec.ParseBackupJson(json);
        Assert.Single(profiles);
        Assert.Equal("p\\w\n{}", back[0].Password);
        Assert.Equal("u\"1", back[0].Username);
    }

    [Fact]
    public void Encrypt_Decrypt_RoundTrips()
    {
        var blob = WalletCodec.Encrypt("secret data", "correct horse");
        Assert.Equal("secret data", WalletCodec.Decrypt(blob, "correct horse"));
    }

    [Fact]
    public void Encrypt_UsesFreshSaltAndIv()
        => Assert.NotEqual(WalletCodec.Encrypt("x", "p"), WalletCodec.Encrypt("x", "p"));

    [Fact]
    public void Decrypt_WrongPassphrase_ThrowsCryptographicException()
    {
        var blob = WalletCodec.Encrypt("secret", "right");
        Assert.Throws<CryptographicException>(() => WalletCodec.Decrypt(blob, "wrong"));
    }

    [Fact]
    public void Decrypt_TamperedCiphertext_Throws()
    {
        var blob = WalletCodec.Encrypt("secret data to tamper with", "pw");
        blob[blob.Length - 40] ^= 0x01;
        Assert.Throws<CryptographicException>(() => WalletCodec.Decrypt(blob, "pw"));
    }

    [Fact]
    public void Decrypt_TamperedMac_Throws()
    {
        var blob = WalletCodec.Encrypt("secret", "pw");
        blob[blob.Length - 1] ^= 0x01;
        Assert.Throws<CryptographicException>(() => WalletCodec.Decrypt(blob, "pw"));
    }

    [Fact]
    public void Decrypt_Truncated_Throws()
    {
        var blob = WalletCodec.Encrypt("secret", "pw");
        var cut = new byte[blob.Length - 5];
        Array.Copy(blob, cut, cut.Length);
        Assert.ThrowsAny<Exception>(() => WalletCodec.Decrypt(cut, "pw"));
    }

    [Fact]
    public void Decrypt_NotABackup_ThrowsInvalidData()
        => Assert.Throws<InvalidDataException>(() => WalletCodec.Decrypt(new byte[200], "pw"));

    [Fact]
    public void Decrypt_LegacyV1_StillImports()
    {
        var blob = WalletCodec.EncryptV1ForTests("legacy payload", "pw");
        Assert.Equal("legacy payload", WalletCodec.Decrypt(blob, "pw"));
    }

    [Fact]
    public void Encrypt_DoesNotContainPlaintext()
    {
        var blob = WalletCodec.Encrypt("4111111111111111", "pw");
        Assert.DoesNotContain("4111111111111111", System.Text.Encoding.UTF8.GetString(blob));
    }
}
