using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using simpleShare_backend.Common.Exceptions;
using simpleShare_backend.Contracts.Auth;
using simpleShare_backend.Services;

namespace SimpleShare.IntegrationTests;

public sealed class FakeAppleAuthService : IAppleAuthService
{
    private sealed record Payload(string Email, string Subject, string Nonce, bool EmailVerified);
    public static string Token(string email, string subject, string nonce, bool verified = true) =>
        "test-apple:" + WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new Payload(email, subject, nonce, verified))));

    public Task<(ExternalIdentity Identity, string RefreshToken)> AuthenticateAsync(AppleLoginRequest input, CancellationToken ct)
    {
        if (!input.IdToken.StartsWith("test-apple:", StringComparison.Ordinal))
            throw new ValidationAppException("apple_token_invalid", "Invalid Apple token");
        var payload = JsonSerializer.Deserialize<Payload>(WebEncoders.Base64UrlDecode(input.IdToken[11..]))!;
        if (payload.Nonce != input.Nonce)
            throw new ValidationAppException("apple_token_invalid", "Invalid Apple token");
        if (!payload.EmailVerified)
            throw new ValidationAppException("apple_email_unverified", "Apple email is not verified");
        if (input.AuthorizationCode == "invalid")
            throw new ValidationAppException("apple_code_invalid", "Invalid Apple authorization code");
        return Task.FromResult((new ExternalIdentity("Apple", payload.Subject, payload.Email,
            input.FirstName ?? "Apple", input.LastName ?? "User"), "refresh:" + input.AuthorizationCode));
    }

    public Task<bool> RevokeAsync(string refreshToken, CancellationToken ct) =>
        Task.FromResult(!refreshToken.EndsWith("fail-revoke", StringComparison.Ordinal));
}
