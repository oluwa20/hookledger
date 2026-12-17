using HookLedger.Domain.Signatures;
using static HookLedger.UnitTests.TestPayloads;

namespace HookLedger.UnitTests;

public class StripeSignatureVerifierTests
{
    private static readonly byte[] Body = Utf8(StripeChargeSucceeded);

    private static SignatureResult Verify(byte[] body, string? header) =>
        StripeSignatureVerifier.Verify(body, header, Secret, Now, StripeSignatureVerifier.DefaultTolerance);

    [Fact]
    public void Valid_signature_passes()
    {
        Assert.Equal(SignatureResult.Valid, Verify(Body, StripeHeader(Body, Now)));
    }

    [Fact]
    public void Changed_body_is_rejected()
    {
        var header = StripeHeader(Body, Now);
        var forged = Utf8(StripeChargeSucceeded.Replace("2500", "1", StringComparison.Ordinal));

        Assert.Equal(SignatureResult.Mismatch, Verify(forged, header));
    }

    [Fact]
    public void Wrong_secret_is_rejected()
    {
        Assert.Equal(SignatureResult.Mismatch, Verify(Body, StripeHeader(Body, Now, "someone-elses-secret")));
    }

    [Fact]
    public void Old_signature_is_rejected_as_a_replay()
    {
        var header = StripeHeader(Body, Now.AddMinutes(-6));

        Assert.Equal(SignatureResult.Expired, Verify(Body, header));
    }

    [Fact]
    public void Signature_within_tolerance_passes()
    {
        Assert.Equal(SignatureResult.Valid, Verify(Body, StripeHeader(Body, Now.AddMinutes(-4))));
    }

    [Theory]
    [InlineData(null, SignatureResult.MissingHeader)]
    [InlineData("", SignatureResult.MissingHeader)]
    [InlineData("v1=abcd", SignatureResult.MalformedHeader)]
    [InlineData("t=1797481800", SignatureResult.MalformedHeader)]
    [InlineData("t=1797481800,v1=not-hex", SignatureResult.MalformedHeader)]
    public void Missing_or_malformed_header_is_rejected(string? header, SignatureResult expected)
    {
        Assert.Equal(expected, Verify(Body, header));
    }

    [Fact]
    public void Any_matching_v1_passes_while_a_secret_is_being_rolled()
    {
        var real = StripeHeader(Body, Now);
        var withOldSecret = StripeHeader(Body, Now, "old-secret").Split(',')[1];

        Assert.Equal(SignatureResult.Valid, Verify(Body, $"{real.Split(',')[0]},{withOldSecret},{real.Split(',')[1]}"));
    }
}
