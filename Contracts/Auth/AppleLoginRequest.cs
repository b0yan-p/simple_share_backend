using System.ComponentModel.DataAnnotations;

namespace simpleShare_backend.Contracts.Auth;

public sealed class AppleLoginRequest
{
    [Required] public required string IdToken { get; init; }
    [Required] public required string AuthorizationCode { get; init; }
    [Required] public required string Nonce { get; init; }
    public string? FirstName { get; init; }
    public string? LastName { get; init; }
}
