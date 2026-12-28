using System;
using Ceprkac;
using Xunit;

public class PrivacyTests
{
    [Theory]
    [InlineData("https://example.com/login?code=SECRET#tok=X", "https://example.com/login?[redacted]#[redacted]")]
    [InlineData("https://user:pw@example.com/a", "https://example.com/a")]
    [InlineData("http://example.com:8080/p", "http://example.com:8080/p")]
    [InlineData("https://example.com/", "https://example.com/")]
    public void RedactUrl_RemovesSecrets(string input, string expected)
        => Assert.Equal(expected, Logger.RedactUrl(input));

    [Fact]
    public void Redact_HandlesUrlsInsideMessages()
    {
        var msg = Logger.Redact("Navigating: https://accounts.example.com/o/oauth2?code=abc123&state=xyz done");
        Assert.DoesNotContain("abc123", msg);
        Assert.Contains("https://accounts.example.com/o/oauth2?[redacted]", msg);
        Assert.EndsWith(" done", msg);
    }

    [Fact]
    public void Redact_CustomSchemesKeepOnlyScheme()
    {
        var msg = Logger.Redact("uri='tg://resolve?domain=secret'");
        Assert.DoesNotContain("secret", msg);
        Assert.Contains("tg:[redacted]", msg);
    }

    [Fact]
    public void Redact_LeavesPlainTextAlone()
        => Assert.Equal("Loaded 3 wallet profile(s).", Logger.Redact("Loaded 3 wallet profile(s)."));

    [Theory]
    [InlineData("https://Example.com/path?q=1", "https://example.com")]
    [InlineData("https://example.com:8443/", "https://example.com:8443")]
    [InlineData("https://b\u00fccher.example/", "https://xn--bcher-kva.example")]
    public void WebOrigin_MatchesLocationOrigin(string url, string expected)
        => Assert.Equal(expected, CredentialOrigin.WebOrigin(new Uri(url)));

    [Fact]
    public void StripLegacyCodes_RemovesWalletCode()
    {
        var json = "[{\"label\":\"Home\",\"ccnum\":\"4111\",\"ccey\":\"2030\",\"cccvc\":\"123\"}]";
        var cleaned = WalletCodec.StripLegacyCodeFields(json);
        Assert.DoesNotContain("123\"", cleaned.Replace("4111", ""));
        var back = WalletCodec.ParseWallet(cleaned);
        Assert.Equal("4111", back[0].Card.Number);
    }

    [Fact]
    public void StripLegacyCodes_RemovesCardsDatCodeInAnyPosition()
    {
        Assert.Equal("[{\"num\":\"4111\"}]", WalletCodec.StripLegacyCodeFields("[{\"cvc\":\"9\\\"9\",\"num\":\"4111\"}]"));
        Assert.Equal("[{\"num\":\"4111\"}]", WalletCodec.StripLegacyCodeFields("[{\"num\":\"4111\",\"cvc\":\"999\"}]"));
    }

    [Fact]
    public void StripLegacyCodes_NoCodes_ReturnsSameInstance()
    {
        var json = "[{\"num\":\"4111\"}]";
        Assert.Same(json, WalletCodec.StripLegacyCodeFields(json));
    }
}
