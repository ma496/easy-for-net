using Backend.Attributes;
using Backend.Features.Identity.Core.Entities;
using System.Security.Cryptography;
using System.Text;

namespace Backend.Features.Identity.Core;

/// <summary>
/// Manages short-lived, single-use tokens (email verification, password reset, etc.) for <see cref="User"/> accounts.
/// </summary>
public interface ITokenService
{
    /// <summary>
    /// Issues a token of <paramref name="purpose"/> to the account and returns it with its raw value; only its
    /// hash is stored.
    /// </summary>
    /// <param name="userId">The account the token is issued to.</param>
    /// <param name="purpose">What the token may be redeemed for.</param>
    /// <param name="target">
    /// What the token is bound to, stored beside it as <see cref="Token.Target"/> and checked by whoever
    /// redeems it - for <see cref="TokenPurpose.EmailChange"/>, the normalized address the link is mailed to.
    /// </param>
    Task<Token> GenerateTokenAsync(Guid userId, TokenPurpose purpose, string? target = null);
    bool ValidateToken(Token token);
    Task<bool> UseTokenAsync(Token token, CancellationToken cancellationToken = default);
    Task<Token?> GetTokenAsync(string token, TokenPurpose purpose, CancellationToken cancellationToken = default);
    Task DeleteTokenAsync(Token token);

    /// <summary>
    /// Marks every unused token of <paramref name="purpose"/> issued to the account as used, so none of them
    /// can be redeemed any more. Runs as a single statement, inside the caller's transaction when one is open.
    /// </summary>
    /// <returns>How many tokens were invalidated.</returns>
    Task<int> InvalidateTokensAsync(Guid userId, TokenPurpose purpose, CancellationToken cancellationToken = default);
}

/// <summary>
/// EF Core implementation of <see cref="ITokenService"/> that issues, validates, consumes, and deletes single-use tokens.
/// </summary>
[NoDirectUse]
public class TokenService(AppDbContext dbContext) : ITokenService
{
    public async Task<Token> GenerateTokenAsync(Guid userId, TokenPurpose purpose, string? target = null)
    {
        var rawValue = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var token = new Token
        {
            Value = HashToken(rawValue),
            Expiry = DateTime.UtcNow.AddMinutes(15),
            UserId = userId,
            Purpose = purpose,
            Target = target
        };
        dbContext.Tokens.Add(token);
        await dbContext.SaveChangesAsync();
        return new Token
        {
            Id = token.Id,
            Value = rawValue,
            Expiry = token.Expiry,
            UserId = token.UserId,
            Purpose = token.Purpose,
            Target = token.Target
        };
    }

    public bool ValidateToken(Token token)
    {
        return !token.IsUsed && token.Expiry > DateTime.UtcNow;
    }

    public async Task<bool> UseTokenAsync(Token token, CancellationToken cancellationToken = default)
    {
        var updated = await dbContext.Tokens
            .Where(item => item.Id == token.Id && !item.IsUsed && item.Expiry > DateTime.UtcNow)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.IsUsed, true), cancellationToken);
        return updated == 1;
    }

    public async Task<Token?> GetTokenAsync(string token, TokenPurpose purpose, CancellationToken cancellationToken = default)
    {
        // Read-only: a caller checks the token and consumes it through UseTokenAsync, which updates the
        // row by identifier rather than through the change tracker.
        return await dbContext.Tokens
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Value == HashToken(token) && t.Purpose == purpose, cancellationToken);
    }

    public async Task DeleteTokenAsync(Token token)
    {
        dbContext.Tokens.Remove(token);
        await dbContext.SaveChangesAsync();
    }

    public async Task<int> InvalidateTokensAsync(Guid userId, TokenPurpose purpose, CancellationToken cancellationToken = default)
    {
        return await dbContext.Tokens
            .Where(item => item.UserId == userId && item.Purpose == purpose && !item.IsUsed)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.IsUsed, true), cancellationToken);
    }

    private static string HashToken(string token)
    {
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }
}
