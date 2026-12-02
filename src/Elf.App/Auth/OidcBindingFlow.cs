#nullable enable
using Microsoft.Extensions.Caching.Memory;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;

namespace Elf.App.Auth;

public sealed record OidcBindingIdentity(string Issuer, string Subject, string Label);

internal sealed record OidcBindingAttempt(
    Guid Id, Guid SessionId, Guid AccountId, Guid ProviderRevision, string AccountStamp,
    DateTimeOffset Expires, OidcBindingIdentity? Identity = null);

public sealed class OidcBindingFlow(IMemoryCache cache, TimeProvider clock)
{
    internal const string CallbackPath = "/signin-oidc";
    internal const string ManagementPath = "/Account/Oidc";
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();

    internal static bool HasSession(ClaimsPrincipal user, LocalAccountSettings account) =>
        ReadSession(user, account).HasValue;

    internal OidcBindingAttempt? Begin(ClaimsPrincipal user, LocalAccountSettings account, Guid revision)
    {
        var session = ReadSession(user, account);
        if (session is not { } sessionId) return null;

        var attempt = new OidcBindingAttempt(Guid.NewGuid(), sessionId, account.Id, revision,
            GetAccountStamp(account), clock.GetUtcNow().Add(Lifetime));
        lock (_gate) Write(attempt);
        return attempt;
    }

    internal OidcBindingAttempt? Read(ClaimsPrincipal user, LocalAccountSettings account)
    {
        var session = ReadSession(user, account);
        if (session is not { } sessionId) return null;

        lock (_gate)
        {
            var attempt = Read(sessionId);
            return attempt?.AccountStamp == GetAccountStamp(account) ? attempt : null;
        }
    }

    internal bool StageIdentity(OidcBindingAttempt attempt, OidcBindingIdentity identity)
    {
        lock (_gate)
        {
            if (Read(attempt.SessionId) != attempt || attempt.Identity is not null) return false;
            Write(attempt with { Identity = identity });
            return true;
        }
    }

    internal bool IsCurrent(OidcBindingAttempt attempt)
    {
        lock (_gate) return Read(attempt.SessionId) == attempt;
    }

    internal bool Clear(OidcBindingAttempt attempt)
    {
        lock (_gate)
        {
            if (Read(attempt.SessionId) != attempt) return false;
            cache.Remove(new AttemptKey(attempt.SessionId));
            return true;
        }
    }

    internal void Cancel(ClaimsPrincipal user)
    {
        if (ReadSession(user) is not { } sessionId) return;
        lock (_gate) cache.Remove(new AttemptKey(sessionId));
    }

    private OidcBindingAttempt? Read(Guid sessionId) =>
        cache.TryGetValue(new AttemptKey(sessionId), out OidcBindingAttempt? attempt) &&
        attempt is not null && attempt.Expires > clock.GetUtcNow() ? attempt : null;

    private void Write(OidcBindingAttempt attempt) =>
        cache.Set(new AttemptKey(attempt.SessionId), attempt, attempt.Expires);

    private static Guid? ReadSession(ClaimsPrincipal user, LocalAccountSettings account) =>
        account.Id != Guid.Empty &&
        user.FindFirstValue(ClaimTypes.NameIdentifier) == account.Id.ToString()
            ? ReadSession(user)
            : null;

    private static Guid? ReadSession(ClaimsPrincipal user) =>
        user.Identity?.AuthenticationType == ElfAuthSchemes.Local &&
        Guid.TryParse(user.FindFirstValue(LocalAccountPrincipalFactory.SessionClaim), out var session)
            ? session
            : null;

    private static string GetAccountStamp(LocalAccountSettings account) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(account)));

    private readonly record struct AttemptKey(Guid SessionId);
}
