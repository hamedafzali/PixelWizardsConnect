using PixelWizard.Core.Ai;
using Xunit;

namespace PixelWizard.Tests.Ai;

public class PatternAiContextRedactorTests
{
    private static readonly PatternAiContextRedactor R = new();

    [Theory]
    [InlineData("contact jane.doe+help@example.org now", "contact [email] now", "email")]
    [InlineData("password=hunter2 next", "password=[secret] next", "secret")]
    [InlineData("api_key: \"abc def\"", "api_key: [secret]", "secret")]
    [InlineData("Authorization: Bearer abc.def-ghi", "Authorization: Bearer [secret]", "secret")]
    [InlineData("send Bearer abcdefghij", "send Bearer [secret]", "secret")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.abcdefghij", "[secret]", "secret")]
    [InlineData("key AKIAABCDEFGHIJKLMNOP end", "key [secret] end", "secret")]
    [InlineData("tok ghp_abcdefghijklmnopqrstuvwxyz0123456789", "tok [secret]", "secret")]
    [InlineData("sk-abcdefghijklmnopqrstuvwx", "[secret]", "secret")]
    [InlineData("hash 0123456789abcdef0123456789abcdef", "hash [secret]", "secret")]
    [InlineData("https://admin:s3cret@db.example.org/x", "https://[secret]@db.example.org/x", "secret")]
    [InlineData("card 4111 1111 1111 1111.", "card [card].", "card")]
    [InlineData("iban DE89 3704 0044 0532 0130 00", "iban [iban]", "iban")]
    [InlineData("host 203.0.113.7 down", "host [ip] down", "ip")]
    [InlineData("v6 2001:db8::1 down", "v6 [ip] down", "ip")]
    [InlineData("call +49 151 23456789", "call [phone]", "phone")]
    [InlineData("call (555) 123-4567", "call [phone]", "phone")]
    [InlineData(@"open C:\Users\jane\Documents\a.txt now", "open [path] now", "path")]
    [InlineData("open /Users/jane/Desktop/a.txt now", "open [path] now", "path")]
    [InlineData("open /home/jane/a.txt", "open [path]", "path")]
    public void Redacts(string input, string expected, string category)
    {
        var r = R.Redact(input);
        Assert.Equal(expected, r.Text);
        Assert.True(r.CountsByCategory.GetValueOrDefault(category) >= 1);
        Assert.Equal(r.CountsByCategory.Values.Sum(), r.Total);
    }

    [Fact]
    public void PrivateKeyBlock_IsRemovedWhole()
    {
        var r = R.Redact("x -----BEGIN RSA PRIVATE KEY-----\nMIIabc\n-----END RSA PRIVATE KEY----- y");
        Assert.Equal("x [secret] y", r.Text);
    }

    [Theory]
    [InlineData("Session started at 2026-12-10 12:30:45")]   // dates and times survive
    [InlineData("Connected over WebRTC, 1920x1080, 30 fps")]
    [InlineData("Viewer approved; media path h264")]
    [InlineData("4111 1111 1111 1112")]                      // fails Luhn
    [InlineData("DE00 0000 0000 0000 0000 00")]              // fails mod-97
    [InlineData("id 3f2504e0-4f89-11d3-9a0c-0305e82c3301")]  // hyphenated GUID is not a secret
    [InlineData("the token expired")]                         // no key:value
    [InlineData("version 999.1.2.3")]
    public void LeavesOrdinaryTextAlone(string input)
    {
        var r = R.Redact(input);
        Assert.Equal(input, r.Text);
        Assert.Equal(0, r.Total);
    }

    [Fact]
    public void CountsEveryReplacement_NeverTheValues()
    {
        var r = R.Redact("a@example.org b@example.org 203.0.113.1");
        Assert.Equal(2, r.CountsByCategory["email"]);
        Assert.Equal(1, r.CountsByCategory["ip"]);
        Assert.DoesNotContain("example.org", r.Text);
        Assert.DoesNotContain(r.CountsByCategory.Keys, k => k.Contains('@'));
    }

    [Fact]
    public void EmptyText_IsUnchanged() => Assert.Equal("", R.Redact("").Text);
}
