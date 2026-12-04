using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;

namespace simpleShare_backend.Services;

public sealed class AppleNonceService
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _challenges = new();

    public string Issue()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in _challenges.Where(x => x.Value < now))
        {
            _challenges.TryRemove(entry.Key, out _);
        }

        var nonce = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        _challenges[nonce] = now.AddMinutes(5);

        return nonce;
    }

    public bool Consume(string nonce) =>
        !string.IsNullOrWhiteSpace(nonce)
        && _challenges.TryRemove(nonce, out var expires)
        && expires >= DateTimeOffset.UtcNow;
}
