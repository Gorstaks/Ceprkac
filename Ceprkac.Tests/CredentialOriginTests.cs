using System;
using Ceprkac;
using Xunit;

public class CredentialOriginTests
{
    private static bool M(string saved, string page) => CredentialOrigin.Matches(saved, new Uri(page));

    [Fact] public void SameHttpsOrigin_Matches() => Assert.True(M("https://example.com/login", "https://example.com/other"));
    [Fact] public void HostCaseIgnored() => Assert.True(M("https://Example.COM", "https://example.com/"));
    [Fact] public void HttpPage_Rejected() => Assert.False(M("https://example.com", "http://example.com"));
    [Fact] public void DifferentSubdomain_Rejected() => Assert.False(M("https://example.com", "https://evil.example.com"));
    [Fact] public void LookalikeSuffix_Rejected() => Assert.False(M("https://example.com", "https://example.com.evil.net"));
    [Fact] public void DifferentPort_Rejected() => Assert.False(M("https://example.com", "https://example.com:8443"));
    [Fact] public void UserInfoInPage_Rejected() => Assert.False(M("https://example.com", "https://example.com@evil.net/") );
    [Fact] public void UserInfoSameHost_Rejected() => Assert.False(M("https://example.com", "https://user:pw@example.com/"));
    [Fact] public void InvalidSavedUrl_Rejected() => Assert.False(CredentialOrigin.Matches("not a url", new Uri("https://example.com")));
    [Fact] public void GoogleLegacyEntry_MatchesAccounts() => Assert.True(M("https://www.google.com", "https://accounts.google.com/signin"));
    [Fact] public void GoogleLegacyEntry_NotOtherSubdomain() => Assert.False(M("https://google.com", "https://mail.google.com"));
}
