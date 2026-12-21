using CardLoyalty.Application.Common.Options;
using CardLoyalty.Domain.Exceptions;
using CardLoyalty.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace CardLoyalty.UnitTests;

public class QrTokenServiceTests
{
    private readonly FixedTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));

    private QrTokenService Create(string secret = "a-very-long-test-secret-for-qr-tokens-123456") =>
        new(Options.Create(new QrOptions { Secret = secret, LifetimeSeconds = 90 }), _time);

    [Fact]
    public void Issued_token_validates_and_returns_user()
    {
        var service = Create();
        var issued = service.Issue(42);
        var payload = service.Validate(issued.Token);

        Assert.Equal(42, payload.UserId);
        Assert.False(string.IsNullOrEmpty(payload.Nonce));
        Assert.True(issued.Token.Length < 80, "Token should stay small enough for a simple QR code");
    }

    [Fact]
    public void Each_token_has_a_unique_nonce()
    {
        var service = Create();
        Assert.NotEqual(service.Validate(service.Issue(1).Token).Nonce, service.Validate(service.Issue(1).Token).Nonce);
    }

    [Fact]
    public void Tampered_user_id_is_rejected()
    {
        var service = Create();
        var parts = service.Issue(42).Token.Split('.');
        parts[1] = "43";
        var ex = Assert.Throws<AppException>(() => service.Validate(string.Join('.', parts)));
        Assert.Equal(Errors.QrInvalid.Code, ex.Code);
    }

    [Fact]
    public void Token_signed_with_another_secret_is_rejected()
    {
        var token = Create("another-secret-another-secret-another-secret").Issue(42).Token;
        Assert.Throws<AppException>(() => Create().Validate(token));
    }

    [Fact]
    public void Expired_token_is_rejected()
    {
        var service = Create();
        var token = service.Issue(42).Token;
        _time.Advance(TimeSpan.FromSeconds(120));
        var ex = Assert.Throws<AppException>(() => service.Validate(token));
        Assert.Equal(Errors.QrExpired.Code, ex.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("CL1.1.2.3")]
    [InlineData("XX1.1.99999999999.abcdefghijkl.sig")]
    public void Malformed_tokens_are_rejected(string token) =>
        Assert.Throws<AppException>(() => Create().Validate(token));
}
