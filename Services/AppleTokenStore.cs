using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using simpleShare_backend.Data;
using simpleShare_backend.Models.Identity;

namespace simpleShare_backend.Services;

public sealed class AppleTokenStore(ApplicationDbContext db, IDataProtectionProvider protection)
{
    private const string Provider = "Apple";
    private readonly IDataProtector _protector = protection.CreateProtector(
        "SimpleShare.Apple.RefreshToken.v1"
    );

    public async Task SaveAsync(User user, string token)
    {
        db.UserTokens.Add(
            new IdentityUserToken<Guid>
            {
                UserId = user.Id,
                LoginProvider = Provider,
                Name = $"RefreshToken:{Guid.NewGuid():N}",
                Value = _protector.Protect(token),
            }
        );
        await db.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<string>> ReadAllAsync(Guid userId, CancellationToken ct)
    {
        var encrypted = await db
            .UserTokens.AsNoTracking()
            .Where(t =>
                t.UserId == userId
                && t.LoginProvider == Provider
                && t.Name.StartsWith("RefreshToken")
            )
            .Select(t => t.Value)
            .ToListAsync(ct);

        if (encrypted.Any(value => value is null))
        {
            throw new System.Security.Cryptography.CryptographicException("Apple token is missing");
        }

        return encrypted.Select(value => _protector.Unprotect(value!)).ToArray();
    }
}
