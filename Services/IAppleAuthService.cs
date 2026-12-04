using simpleShare_backend.Contracts.Auth;

namespace simpleShare_backend.Services;

public interface IAppleAuthService
{
    Task<(ExternalIdentity Identity, string RefreshToken)> AuthenticateAsync(AppleLoginRequest input, CancellationToken ct);
    Task<bool> RevokeAsync(string refreshToken, CancellationToken ct);
}
