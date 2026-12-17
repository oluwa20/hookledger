using HookLedger.Domain.Signatures;
using static HookLedger.UnitTests.TestPayloads;

namespace HookLedger.UnitTests;

public class LemonSqueezySignatureVerifierTests
{
    private static readonly byte[] Body = Utf8(LemonSqueezyOrderCreated);

    [Fact]
    public void Valid_signature_passes()
    {
        Assert.Equal(SignatureResult.Valid, LemonSqueezySignatureVerifier.Verify(Body, LemonSqueezyHeader(Body), Secret));
    }

    [Fact]
    public void Uppercase_hex_passes()
    {
        var header = LemonSqueezyHeader(Body).ToUpperInvariant();

        Assert.Equal(SignatureResult.Valid, LemonSqueezySignatureVerifier.Verify(Body, header, Secret));
    }

    [Fact]
    public void Changed_body_is_rejected()
    {
        var header = LemonSqueezyHeader(Body);
        var forged = Utf8(LemonSqueezyOrderCreated.Replace("\"7\"", "\"8\"", StringComparison.Ordinal).Replace(":7", ":8", StringComparison.Ordinal));

        Assert.Equal(SignatureResult.Mismatch, LemonSqueezySignatureVerifier.Verify(forged, header, Secret));
    }

    [Fact]
    public void Wrong_secret_is_rejected()
    {
        var header = LemonSqueezyHeader(Body, "someone-elses-secret");

        Assert.Equal(SignatureResult.Mismatch, LemonSqueezySignatureVerifier.Verify(Body, header, Secret));
    }

    [Theory]
    [InlineData(null, SignatureResult.MissingHeader)]
    [InlineData(" ", SignatureResult.MissingHeader)]
    [InlineData("xyz", SignatureResult.MalformedHeader)]
    public void Missing_or_malformed_header_is_rejected(string? header, SignatureResult expected)
    {
        Assert.Equal(expected, LemonSqueezySignatureVerifier.Verify(Body, header, Secret));
    }
}
