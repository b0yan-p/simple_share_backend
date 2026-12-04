using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using simpleShare_backend.Common.Exceptions;
using simpleShare_backend.Common.Security;
using simpleShare_backend.Contracts.Auth;

namespace simpleShare_backend.Services;

public sealed class AppleAuthService(
    HttpClient http,
    IOptions<AppleAuthOptions> options,
    IMemoryCache cache
) : IAppleAuthService
{
    private const string Provider = "Apple";
    private const string Issuer = "https://appleid.apple.com";
    private readonly AppleAuthOptions _options = options.Value;

    public async Task<(ExternalIdentity Identity, string RefreshToken)> AuthenticateAsync(
        AppleLoginRequest input,
        CancellationToken ct
    )
    {
        var claims = await ValidateAsync(input.IdToken, ct);
        if (claims.FindFirstValue("nonce") != input.Nonce)
        {
            throw InvalidToken();
        }

        var email = claims.FindFirstValue("email")?.Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new ValidationAppException("apple_email_missing", "Apple account has no email");
        }
        if (
            !string.Equals(
                claims.FindFirstValue("email_verified"),
                "true",
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            throw new ValidationAppException(
                "apple_email_unverified",
                "Apple email is not verified"
            );
        }

        using var response = await PostAsync(
            "auth/token",
            new Dictionary<string, string>
            {
                ["client_id"] = ClientId,
                ["client_secret"] = CreateClientSecret(),
                ["grant_type"] = "authorization_code",
                ["code"] = input.AuthorizationCode,
            },
            ct
        );

        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode < 500)
                throw new ValidationAppException(
                    "apple_code_invalid",
                    "Invalid Apple authorization code"
                );
            {
                throw new AppleProviderUnavailableException();
            }
        }

        using var body = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct),
            cancellationToken: ct
        );

        var root = body.RootElement;
        var refresh = GetString(root, "refresh_token");
        var returnedToken = GetString(root, "id_token");

        if (string.IsNullOrWhiteSpace(refresh) || string.IsNullOrWhiteSpace(returnedToken))
        {
            throw new AppleProviderUnavailableException();
        }
        var exchanged = await ValidateAsync(returnedToken, ct);

        if (
            exchanged.FindFirstValue(JwtRegisteredClaimNames.Sub)
                != claims.FindFirstValue(JwtRegisteredClaimNames.Sub)
            || !string.Equals(
                exchanged.FindFirstValue("email")?.Trim(),
                email,
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            throw InvalidToken();
        }

        var first = CleanName(input.FirstName);
        var last = CleanName(input.LastName);
        if (string.IsNullOrWhiteSpace(first))
        {
            first = CleanName(email.Split('@')[0]);
        }
        if ($"{first} {last}".Trim().Length < 2)
        {
            first = "Apple User";
        }

        return (
            new ExternalIdentity(
                Provider,
                claims.FindFirstValue(JwtRegisteredClaimNames.Sub)!,
                email,
                first,
                last
            ),
            refresh
        );
    }

    public async Task<bool> RevokeAsync(string refreshToken, CancellationToken ct)
    {
        try
        {
            using var response = await PostAsync(
                "auth/revoke",
                new Dictionary<string, string>
                {
                    ["client_id"] = ClientId,
                    ["client_secret"] = CreateClientSecret(),
                    ["token"] = refreshToken,
                    ["token_type_hint"] = "refresh_token",
                },
                ct
            );
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private async Task<ClaimsPrincipal> ValidateAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || !new JwtSecurityTokenHandler().CanReadToken(token))
        {
            throw InvalidToken();
        }
        try
        {
            var kid = new JwtSecurityTokenHandler().ReadJwtToken(token).Header.Kid;
            var keys = await KeysAsync(kid, ct);
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };

            return handler.ValidateToken(
                token,
                new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = Issuer,
                    ValidateAudience = true,
                    ValidAudience = ClientId,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.FromMinutes(2),
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKeys = keys.Keys,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                },
                out _
            );
        }
        catch (SecurityTokenException)
        {
            throw InvalidToken();
        }
        catch (ArgumentException)
        {
            throw InvalidToken();
        }
    }

    private async Task<JsonWebKeySet> KeysAsync(string? kid, CancellationToken ct)
    {
        if (cache.TryGetValue<JsonWebKeySet>("apple-jwks", out var cached) && cached is not null)
        {
            if (cached.Keys.Any(k => k.Kid == kid))
                return cached;

            cache.Remove("apple-jwks");
        }
        try
        {
            var json = await http.GetStringAsync("auth/keys", ct);
            var keys = new JsonWebKeySet(json);

            cache.Set("apple-jwks", keys, TimeSpan.FromHours(1));

            return keys;
        }
        catch (HttpRequestException)
        {
            throw new AppleProviderUnavailableException();
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AppleProviderUnavailableException();
        }
    }

    private async Task<HttpResponseMessage> PostAsync(
        string path,
        Dictionary<string, string> values,
        CancellationToken ct
    )
    {
        try
        {
            return await http.PostAsync(path, new FormUrlEncodedContent(values), ct);
        }
        catch (HttpRequestException)
        {
            throw new AppleProviderUnavailableException();
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AppleProviderUnavailableException();
        }
    }

    private string CreateClientSecret()
    {
        if (
            string.IsNullOrWhiteSpace(_options.TeamId)
            || string.IsNullOrWhiteSpace(_options.KeyId)
            || string.IsNullOrWhiteSpace(_options.PrivateKey)
        )
        {
            throw new InvalidOperationException("Apple signing credentials are not configured");
        }

        using var key = ECDsa.Create();
        key.ImportFromPem(_options.PrivateKey);

        var signingKey = new ECDsaSecurityKey(key)
        {
            KeyId = _options.KeyId,
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false },
        };

        var jwt = new JwtSecurityToken(
            issuer: _options.TeamId,
            audience: Issuer,
            claims: [new Claim(JwtRegisteredClaimNames.Sub, ClientId)],
            notBefore: DateTime.UtcNow,
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(signingKey, SecurityAlgorithms.EcdsaSha256)
        );

        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private string ClientId =>
        string.IsNullOrWhiteSpace(_options.ClientId)
            ? throw new InvalidOperationException("Apple:ClientId is not configured")
            : _options.ClientId;

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string CleanName(string? value) =>
        new string(
            (value ?? string.Empty)
                .Trim()
                .Where(c => !char.IsControl(c) && c is not '<' and not '>' and not '&')
                .Take(40)
                .ToArray()
        );

    private static ValidationAppException InvalidToken() =>
        new("apple_token_invalid", "Invalid Apple token");
}
