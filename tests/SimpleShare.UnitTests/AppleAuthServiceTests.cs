using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using simpleShare_backend.Common.Exceptions;
using simpleShare_backend.Common.Security;
using simpleShare_backend.Contracts.Auth;
using simpleShare_backend.Services;
using Xunit;

namespace SimpleShare.UnitTests;

public sealed class AppleAuthServiceTests
{
    [Fact]
    public async Task ValidatesSignedTokenExchangesCodeAndRevokesRefreshToken()
    {
        using var signing = RSA.Create(2048);
        using var clientSigning = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var nonce = "server-issued-nonce";
        var idToken = IdentityToken(signing, nonce, verified: true);
        var jwks = JsonSerializer.Serialize(new
        {
            keys = new[] { new { kty = "RSA", kid = "test-key", use = "sig", alg = "RS256",
                n = Base64UrlEncoder.Encode(signing.ExportParameters(false).Modulus),
                e = Base64UrlEncoder.Encode(signing.ExportParameters(false).Exponent) } }
        });
        var handler = new StubAppleHandler(jwks, idToken);
        var service = new AppleAuthService(new HttpClient(handler) { BaseAddress = new Uri("https://appleid.apple.com/") },
            Options.Create(new AppleAuthOptions
            {
                ClientId = "app.shareorb", TeamId = "TEAM123", KeyId = "KEY123",
                PrivateKey = clientSigning.ExportECPrivateKeyPem()
            }), new MemoryCache(new MemoryCacheOptions()));
        var input = new AppleLoginRequest
        {
            IdToken = idToken, AuthorizationCode = "one-time-code", Nonce = nonce,
            FirstName = "Ada", LastName = "Lovelace"
        };
        var result = await service.AuthenticateAsync(input, TestContext.Current.CancellationToken);
        Assert.Equal("apple-subject", result.Identity.ProviderKey);
        Assert.Equal("ada@example.com", result.Identity.Email);
        Assert.Equal("refresh-token", result.RefreshToken);
        Assert.True(await service.RevokeAsync(result.RefreshToken, TestContext.Current.CancellationToken));
        Assert.Contains("code=one-time-code", handler.TokenForm);
        Assert.Contains("token=refresh-token", handler.RevokeForm);
    }

    [Fact]
    public async Task RejectsNonceMismatchAndUnverifiedEmailBeforeCodeExchange()
    {
        using var signing = RSA.Create(2048);
        using var clientSigning = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var jwks = JsonSerializer.Serialize(new
        {
            keys = new[] { new { kty = "RSA", kid = "test-key", use = "sig", alg = "RS256",
                n = Base64UrlEncoder.Encode(signing.ExportParameters(false).Modulus),
                e = Base64UrlEncoder.Encode(signing.ExportParameters(false).Exponent) } }
        });
        var handler = new StubAppleHandler(jwks, "");
        var service = new AppleAuthService(new HttpClient(handler) { BaseAddress = new Uri("https://appleid.apple.com/") },
            Options.Create(new AppleAuthOptions { ClientId = "app.shareorb", TeamId = "TEAM123",
                KeyId = "KEY123", PrivateKey = clientSigning.ExportECPrivateKeyPem() }),
            new MemoryCache(new MemoryCacheOptions()));
        var mismatched = new AppleLoginRequest { IdToken = IdentityToken(signing, "different", true),
            AuthorizationCode = "code", Nonce = "expected" };
        var nonceError = await Assert.ThrowsAsync<ValidationAppException>(() =>
            service.AuthenticateAsync(mismatched, TestContext.Current.CancellationToken));
        Assert.Equal("apple_token_invalid", nonceError.Code);
        var unverified = new AppleLoginRequest { IdToken = IdentityToken(signing, "expected", false),
            AuthorizationCode = "code", Nonce = "expected" };
        var emailError = await Assert.ThrowsAsync<ValidationAppException>(() =>
            service.AuthenticateAsync(unverified, TestContext.Current.CancellationToken));
        Assert.Equal("apple_email_unverified", emailError.Code);
        Assert.Null(handler.TokenForm);
    }

    private static string IdentityToken(RSA rsa, string nonce, bool verified)
    {
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        var token = new JwtSecurityToken("https://appleid.apple.com", "app.shareorb",
            [new Claim(JwtRegisteredClaimNames.Sub, "apple-subject"),
             new Claim("email", "ada@example.com"),
             new Claim("email_verified", verified ? "true" : "false"),
             new Claim("nonce", nonce)],
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(key, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class StubAppleHandler(string jwks, string returnedToken) : HttpMessageHandler
    {
        public string? TokenForm { get; private set; }
        public string? RevokeForm { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath == "/auth/keys")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(jwks) };
            if (request.RequestUri.AbsolutePath == "/auth/token")
            {
                TokenForm = await request.Content!.ReadAsStringAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(new { id_token = returnedToken, refresh_token = "refresh-token" })) };
            }
            RevokeForm = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
