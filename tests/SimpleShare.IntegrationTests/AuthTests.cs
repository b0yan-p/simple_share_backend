using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using simpleShare_backend.Contracts.Auth;
using simpleShare_backend.Data;

namespace SimpleShare.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class AuthTests(ApiFixture fixture)
{
    // Both login failure paths must answer with this same message. Anything that
    // distinguishes "no such account" from "wrong password" is user enumeration.
    private const string LoginFailureMessage = "Invalid email or password";

    private static async Task<string> AppleNonceAsync(HttpClient client, CancellationToken ct)
    {
        var response = await client.PostAsync("/api/Auth/apple/nonce", null, ct);
        response.EnsureSuccessStatusCode();
        using var body = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return body.RootElement.GetProperty("nonce").GetString()!;
    }

    [Fact]
    public async Task AppleLoginCreatesAccountAndConsumesNonceAndStoresEncryptedToken()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();
        var nonce = await AppleNonceAsync(client, ct);
        var email = ApiExtensions.UniqueEmail();
        var subject = Guid.NewGuid().ToString("N");
        var input = new AppleLoginRequest
        {
            IdToken = FakeAppleAuthService.Token(email, subject, nonce),
            AuthorizationCode = "code-1", Nonce = nonce, FirstName = "Ada", LastName = "Lovelace"
        };
        var first = await (await client.PostAsJsonAsync("/api/Auth/apple", input, ct)).ReadOkAsync<LoginUserResponse>(ct);
        first.Email.ShouldBe(email);
        first.DisplayName.ShouldBe("Ada Lovelace");
        first.HasPassword.ShouldBeFalse();
        first.Token.ShouldNotBeNullOrWhiteSpace();
        await (await client.PostAsJsonAsync("/api/Auth/apple", input, ct))
            .ShouldBeProblemAsync(HttpStatusCode.BadRequest, "apple_nonce_invalid", ct);
        var nextNonce = await AppleNonceAsync(client, ct);
        var again = await (await client.PostAsJsonAsync("/api/Auth/apple", new AppleLoginRequest
        {
            IdToken = FakeAppleAuthService.Token(email, subject, nextNonce),
            AuthorizationCode = "code-2", Nonce = nextNonce
        }, ct)).ReadOkAsync<LoginUserResponse>(ct);
        again.Id.ShouldBe(first.Id);
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await db.UserTokens.Where(t => t.UserId == first.Id && t.LoginProvider == "Apple")
            .ToListAsync(ct);
        stored.Count.ShouldBe(2);
        stored.All(t => t.Value != null && !t.Value.Contains("refresh:code-")).ShouldBeTrue();
    }

    [Fact]
    public async Task AppleLoginLinksOnlyVerifiedExistingEmailAndPreservesProfile()
    {
        var ct = TestContext.Current.CancellationToken;
        var user = await fixture.CreateUserAsync(ct, firstName: "Local", lastName: "Name", withPassword: true);
        var client = fixture.CreateClient();
        var subject = Guid.NewGuid().ToString("N");
        var nonce = await AppleNonceAsync(client, ct);
        var input = new AppleLoginRequest
        {
            IdToken = FakeAppleAuthService.Token(user.Email!, subject, nonce),
            AuthorizationCode = "code-2", Nonce = nonce
        };
        var linked = await (await client.PostAsJsonAsync("/api/Auth/apple", input, ct)).ReadOkAsync<LoginUserResponse>(ct);
        linked.Id.ShouldBe(user.Id);
        linked.DisplayName.ShouldBe("Local Name");
        linked.HasPassword.ShouldBeTrue();

        var unconfirmed = await fixture.CreateUserAsync(ct, confirmed: false);
        nonce = await AppleNonceAsync(client, ct);
        input = new AppleLoginRequest
        {
            IdToken = FakeAppleAuthService.Token(unconfirmed.Email!, Guid.NewGuid().ToString("N"), nonce),
            AuthorizationCode = "code-3", Nonce = nonce
        };
        await (await client.PostAsJsonAsync("/api/Auth/apple", input, ct))
            .ShouldBeProblemAsync(HttpStatusCode.Conflict, "apple_link_requires_verified_email", ct);
    }

    // ------------------------------------------------------------------- login

    [Fact] // AUTH-05
    public async Task Login_WithCorrectCredentials_ReturnsToken()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var user = await fixture.CreateUserAsync(ct, withPassword: true, createMember: false);
        var client = fixture.CreateClient();

        // Act
        var response = await client.PostAsJsonAsync("/api/Auth/login", new
        {
            Email = user.Email,
            Password = ApiExtensions.ValidPassword,
        }, ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(ct));

        var body = await response.Content.ReadFromJsonAsync<LoginUserResponse>(ct);
        body.ShouldNotBeNull();
        body.Id.ShouldBe(user.Id);
        body.DisplayName.ShouldBe("Test User");
        body.Token.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact] // AUTH-06
    public async Task Login_WithWrongPassword_ReturnsUnauthorized()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var (_, user) = await fixture.CreateAuthenticatedClientAsync(ct, withPassword: true);
        var client = fixture.CreateClient();

        // Act
        var response = await client.PostAsJsonAsync("/api/Auth/login", new
        {
            Email = user.Email,
            Password = ApiExtensions.ValidPassword + "wrong",
        }, ct);

        // Assert
        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials", ct);
        (await response.Content.ReadAsStringAsync(ct)).ShouldContain(LoginFailureMessage);
    }

    [Fact] // AUTH-07
    public async Task Login_WithUnknownEmail_ReturnsUnauthorizedWithTheSameMessage()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();

        // Act
        var response = await client.PostAsJsonAsync("/api/Auth/login", new
        {
            Email = ApiExtensions.UniqueEmail(),
            Password = ApiExtensions.ValidPassword,
        }, ct);

        // Assert
        // Same status and same message as AUTH-06: an attacker cannot tell an
        // unregistered address from a wrong password.
        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials", ct);
        (await response.Content.ReadAsStringAsync(ct)).ShouldContain(LoginFailureMessage);
    }

    private const string ChangePasswordRoute = "/api/auth/change-password";

    [Fact]
    public async Task ChangePasswordRequiresSessionAndCurrentPasswordAndPreservesSession()
    {
        var ct = TestContext.Current.CancellationToken;
        var (client, user) = await fixture.CreateAuthenticatedClientAsync(ct, withPassword: true);
        var anonymous = fixture.CreateClient();
        var input = new ChangePasswordRequest(ApiExtensions.ValidPassword, "Updated123");
        (await anonymous.PostAsJsonAsync(ChangePasswordRoute, input, ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var wrong = await client.PostAsJsonAsync(ChangePasswordRoute, input with { CurrentPassword = "wrong" }, ct);
        await wrong.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "incorrect_current_password", ct);
        var weak = await client.PostAsJsonAsync(ChangePasswordRoute, input with { NewPassword = "weak" }, ct);
        await weak.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid_new_password", ct);

        (await client.PostAsJsonAsync(ChangePasswordRoute, input, ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var profile = await client.GetFromJsonAsync<simpleShare_backend.Contracts.Profile.ProfileResponse>("/api/profile/me", ct);
        profile.ShouldNotBeNull().HasPassword.ShouldBeTrue();
        var oldLogin = await anonymous.PostAsJsonAsync("/api/auth/login", new { user.Email, Password = input.CurrentPassword }, ct);
        await oldLogin.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials", ct);
        var login = await anonymous.PostAsJsonAsync("/api/auth/login", new { user.Email, Password = input.NewPassword }, ct);
        (await login.ReadOkAsync<LoginUserResponse>(ct)).HasPassword.ShouldBeTrue();
    }

    // ------------------------------------------------------------------ google

    [Fact] // AUTH-12
    public async Task GoogleLogin_WithGarbageToken_ReturnsGoogleTokenInvalid()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();

        // Act
        // Not a fake token, so it goes through the real GoogleJsonWebSignature check.
        var response = await client.GoogleLoginAsync("not-a-google-token", ct);

        // Assert
        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "google_token_invalid", ct);
    }

    [Fact] // AUTH-13
    public async Task GoogleLogin_ForUnknownEmail_RegistersUserAndReturnsToken()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();
        var email = ApiExtensions.UniqueEmail();

        // Act
        var response = await client.GoogleLoginAsync(ApiExtensions.GoogleToken(email), ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(ct));

        var body = await response.Content.ReadFromJsonAsync<LoginUserResponse>(ct);
        body.ShouldNotBeNull();
        body.Id.ShouldNotBe(Guid.Empty);
        body.Email.ShouldBe(email);
        body.FirstName.ShouldBe("Grace");
        body.DisplayName.ShouldBe("Grace Hopper");
        body.LastName.ShouldBe("Hopper");
        body.Token.ShouldNotBeNullOrWhiteSpace();

        var authenticated = fixture.CreateClient();
        authenticated.UseBearer(body.Token);
        body.HasPassword.ShouldBeFalse();
        var change = await authenticated.PostAsJsonAsync(ChangePasswordRoute,
            new ChangePasswordRequest("anything", ApiExtensions.ValidPassword), ct);
        await change.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "no_local_password", ct);
        (await authenticated.GetAsync("/api/UserConnection", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact] // AUTH-14
    public async Task GoogleLogin_SecondTimeWithSameSubject_ReturnsSameUserAndMember()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();
        var token = ApiExtensions.GoogleToken(ApiExtensions.UniqueEmail());
        var first = await (await client.GoogleLoginAsync(token, ct)).ReadOkAsync<LoginUserResponse>(ct);
        var firstClient = fixture.CreateClient();
        firstClient.UseBearer(first.Token);
        var group = await firstClient.CreateGroupAsync("Google", ct);
        var firstMemberId = await firstClient.MyMemberIdAsync(group.Id, ct);

        // Act
        var response = await client.GoogleLoginAsync(token, ct);

        // Assert
        var second = await response.ReadOkAsync<LoginUserResponse>(ct);
        second.Id.ShouldBe(first.Id);

        var secondClient = fixture.CreateClient();
        secondClient.UseBearer(second.Token);
        (await secondClient.MyMemberIdAsync(group.Id, ct)).ShouldBe(firstMemberId);
    }

    [Fact] // AUTH-15
    public async Task GoogleLogin_ForEmailRegisteredWithPassword_LinksToExistingAccount()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var (_, user) = await fixture.CreateAuthenticatedClientAsync(ct, firstName: "Local", lastName: "Account", withPassword: true);
        var client = fixture.CreateClient();

        // Act
        var response = await client.GoogleLoginAsync(ApiExtensions.GoogleToken(user.Email), ct);

        // Assert
        var body = await response.ReadOkAsync<LoginUserResponse>(ct);
        body.Id.ShouldBe(user.Id);
        // Linking must not overwrite the names the user registered with.
        body.FirstName.ShouldBe("Local");
        body.LastName.ShouldBe("Account");
    }

    [Fact] // AUTH-16
    public async Task GoogleLogin_WithUnverifiedEmail_ReturnsGoogleEmailUnverified()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();
        var token = ApiExtensions.GoogleToken(ApiExtensions.UniqueEmail(), emailVerified: false);

        // Act
        var response = await client.GoogleLoginAsync(token, ct);

        // Assert
        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "google_email_unverified", ct);
    }

    [Fact] // AUTH-17
    public async Task GoogleLogin_WithoutEmail_ReturnsGoogleEmailMissing()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();
        var token = ApiExtensions.GoogleToken(email: "");

        // Act
        var response = await client.GoogleLoginAsync(token, ct);

        // Assert
        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "google_email_missing", ct);
    }

    [Fact] // AUTH-18
    public async Task Login_WithPasswordForGoogleAccount_ReturnsUnauthorized()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();
        var email = ApiExtensions.UniqueEmail();
        await (await client.GoogleLoginAsync(ApiExtensions.GoogleToken(email), ct))
            .ReadOkAsync<LoginUserResponse>(ct);

        // Act
        var response = await client.PostAsJsonAsync("/api/Auth/login", new
        {
            Email = email,
            Password = ApiExtensions.ValidPassword,
        }, ct);

        // Assert
        // Google accounts have no password hash; same answer as AUTH-06.
        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid_credentials", ct);
        (await response.Content.ReadAsStringAsync(ct)).ShouldContain(LoginFailureMessage);
    }

    [Theory] // AUTH-19
    [InlineData(null, null, "Ada Lovelace", "Ada", "Lovelace")]
    [InlineData(null, null, "Cher", "Cher", "")]
    [InlineData("  Grace ", null, "Grace Brewster Hopper", "Grace", "Brewster Hopper")]
    public async Task GoogleLogin_WithIncompleteNameClaims_ResolvesNames(
        string? givenName, string? familyName, string? name, string expectedFirst, string expectedLast)
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();
        var token = ApiExtensions.GoogleToken(
            ApiExtensions.UniqueEmail(), givenName: givenName, familyName: familyName, name: name);

        // Act
        var response = await client.GoogleLoginAsync(token, ct);

        // Assert
        var body = await response.ReadOkAsync<LoginUserResponse>(ct);
        body.FirstName.ShouldBe(expectedFirst);
        body.LastName.ShouldBe(expectedLast);
    }

    [Fact] // AUTH-19
    public async Task GoogleLogin_WithNoNameClaims_FallsBackToEmailLocalPart()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();
        var email = ApiExtensions.UniqueEmail();
        var token = ApiExtensions.GoogleToken(email, givenName: null, familyName: null, name: null);

        // Act
        var response = await client.GoogleLoginAsync(token, ct);

        // Assert
        var body = await response.ReadOkAsync<LoginUserResponse>(ct);
        body.FirstName.ShouldBe(email.Split('@')[0]);
        body.LastName.ShouldBe("");
    }

    [Fact] // AUTH-20
    public async Task GoogleLogin_WithoutIdToken_ReturnsValidationError()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var client = fixture.CreateClient();

        // Act
        var response = await client.PostAsJsonAsync("/api/Auth/google", new { }, ct);

        // Assert
        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation_error", ct);
    }

    // ----------------------------------------------------------- token handling

    [Fact] // AUTH-11
    public async Task AuthenticatedRoute_WithTokenFromSession_ReturnsOk()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var (client, _) = await fixture.CreateAuthenticatedClientAsync(ct);

        // Act
        var response = await client.GetAsync("/api/UserConnection", ct);

        // Assert
        // Proves the issuer, audience and signing key the app validates with are
        // the same ones TokenService signs with.
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(ct));
    }

    [Fact] // AUTH-09
    public async Task AuthenticatedRoute_WithTamperedSignature_ReturnsUnauthorized()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var (_, user) = await fixture.CreateAuthenticatedClientAsync(ct);
        var client = fixture.CreateClient();
        client.UseBearer(TamperSignature(user.Token));

        // Act
        var response = await client.GetAsync("/api/UserConnection", ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact] // AUTH-10
    public async Task AuthenticatedRoute_WithExpiredToken_ReturnsUnauthorized()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var (_, user) = await fixture.CreateAuthenticatedClientAsync(ct);
        var client = fixture.CreateClient();
        // Minted rather than obtained, because expiry cannot be reached any other
        // way - TokenService issues 7-day tokens. Backdated well past the 2-minute
        // ClockSkew the app allows.
        client.UseBearer(CreateExpiredToken(user.Id, user.Email));

        // Act
        var response = await client.GetAsync("/api/UserConnection", ct);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ------------------------------------------------------------------ helpers

    private static string TamperSignature(string token)
    {
        var parts = token.Split('.');
        parts.Length.ShouldBe(3, "a JWT should have three segments");

        var signature = parts[2];
        parts[2] = (signature[0] == 'A' ? 'B' : 'A') + signature[1..];

        return string.Join('.', parts);
    }

    private static string CreateExpiredToken(Guid userId, string email)
    {
        var key = new SymmetricSecurityKey(
            System.Text.Encoding.UTF8.GetBytes(ApiFixture.JwtSigningKey));

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, email),
            ]),
            NotBefore = DateTime.UtcNow.AddHours(-2),
            Expires = DateTime.UtcNow.AddHours(-1),
            Issuer = ApiFixture.JwtIssuer,
            Audience = ApiFixture.JwtAudience,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256Signature),
        };

        var handler = new JwtSecurityTokenHandler();
        return handler.WriteToken(handler.CreateToken(descriptor));
    }
}
