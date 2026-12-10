using System.Collections.Generic;
using System.Linq;
using PixelWizard.Core.Ai;
using Xunit;

namespace PixelWizard.Tests.Ai;

public class AiAuditTextTests
{
    private static Dictionary<string, string> Written(string text)
    {
        var f = new Dictionary<string, string>();
        AiAuditText.Write(text, f);
        return f;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(AiAuditText.PartChars)]
    [InlineData(AiAuditText.PartChars + 1)]
    [InlineData(65536)]
    public void RoundTrips_AndEveryPartFitsTheLimit(int length)
    {
        var text = new string('a', length);
        var f = Written(text);
        Assert.Equal(text, AiAuditText.Read(f));
        Assert.All(f.Where(kv => kv.Key.StartsWith("text.")), kv => Assert.True(kv.Value.Length <= AiAuditText.PartChars));
    }

    [Fact]
    public void NeverSplitsASurrogatePair()
    {
        var text = new string('a', AiAuditText.PartChars - 1) + "\U0001F600" + "tail";
        var f = Written(text);
        Assert.Equal(new string('a', AiAuditText.PartChars - 1), f[AiAuditText.PartKey(1)]);
        Assert.StartsWith("\U0001F600", f[AiAuditText.PartKey(2)]);
        Assert.Equal(text, AiAuditText.Read(f));
    }

    [Fact]
    public void DamagedRecord_ReadsAsNull()
    {
        var text = new string('x', AiAuditText.PartChars * 2 + 5);

        var truncated = Written(text);
        truncated[AiAuditText.PartKey(2)] = truncated[AiAuditText.PartKey(2)][..100];
        Assert.Null(AiAuditText.Read(truncated));

        var missing = Written(text);
        missing.Remove(AiAuditText.PartKey(3));
        Assert.Null(AiAuditText.Read(missing));

        var noHash = Written(text);
        noHash.Remove(AiAuditText.Sha256Key);
        Assert.Null(AiAuditText.Read(noHash));
    }
}
