#nullable enable
using Elf.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;

namespace Elf.App.Auth;

public sealed class OidcProtocol(
    OidcProviderStore store,
    ILocalAccountStore accounts,
    OidcBindingFlow flow,
    OidcPublicEndpoints endpoints,
    IHttpClientFactory clients,
    IDataProtectionProvider protection,
    HtmlEncoder htmlEncoder,
    UrlEncoder urlEncoder,
    TimeProvider clock,
    ILogger<OidcProtocol> logger)
{
    internal const string BackchannelClient = "ElfOidc";
    private const string AttemptKey = "elf:oidc-binding";
    private const string IssuerKey = "elf:oidc-issuer";
    private const string SignInAccountKey = "elf:oidc-sign-in-account";
    private const string SignInRevisionKey = "elf:oidc-sign-in-revision";
    private static readonly AuthenticationScheme Scheme = new("ElfOidc", null, typeof(ProtocolHandler));
    private readonly PropertiesDataFormat _state = new(protection.CreateProtector("Elf.OidcState.v1"));

    internal async Task<bool> StartBindingAsync(HttpContext context, LocalAccountSettings account, Guid revision)
    {
        if (!context.Request.IsHttps || flow.Begin(context.User, account, revision) is not { } attempt)
            return false;

        var ct = context.RequestAborted;
        try
        {
            var credentials = await store.ReadCredentialsAsync(account.Id, revision, ct);
            if (credentials is not null)
            {
                using var backchannel = clients.CreateClient(BackchannelClient);
                var handler = await CreateHandlerAsync(context, credentials, backchannel);
                var properties = new AuthenticationProperties { ExpiresUtc = attempt.Expires };
                properties.Items[AttemptKey] = attempt.Id.ToString();
                await handler.ChallengeAsync(properties);
                return true;
            }
        }
        catch (Exception exception) when (IsProtocolFailure(exception, ct))
        {
            logger.LogWarning("Could not start the OIDC binding ({ErrorType}).", exception.GetType().Name);
        }

        flow.Clear(attempt);
        return false;
    }

    internal async Task<bool> CompleteBindingAsync(HttpContext context)
    {
        if (!context.Request.IsHttps || context.User.Identity?.AuthenticationType != ElfAuthSchemes.Local)
            return false;

        var ct = context.RequestAborted;
        var account = await accounts.GetAsync(ct);
        if (account is null || flow.Read(context.User, account) is not { Identity: null } attempt)
            return false;

        try
        {
            var credentials = await store.ReadCredentialsAsync(attempt.AccountId, attempt.ProviderRevision, ct);
            if (credentials is null) return false;

            using var backchannel = clients.CreateClient(BackchannelClient);
            var handler = await CreateHandlerAsync(context, credentials, backchannel,
                state => state.GetString(AttemptKey) == attempt.Id.ToString() && flow.IsCurrent(attempt));
            var identity = await ReadIdentityAsync(handler);
            if (identity is null) return false;

            var currentAccount = await accounts.GetAsync(ct);
            var settings = await store.ReadAsync(attempt.AccountId, ct);
            return currentAccount is not null && flow.Read(context.User, currentAccount) == attempt &&
                settings is { AccountLabel: null } && settings.Revision == attempt.ProviderRevision &&
                flow.StageIdentity(attempt, identity);
        }
        catch (Exception exception) when (IsProtocolFailure(exception, ct))
        {
            logger.LogWarning("Could not complete the OIDC binding ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    internal bool IsSignInCallback(HttpRequest request) =>
        ReadState(request)?.Items.ContainsKey(SignInAccountKey) == true;

    internal async Task<bool> StartSignInAsync(HttpContext context)
    {
        if (!context.Request.IsHttps) return false;

        var ct = context.RequestAborted;
        try
        {
            var binding = await store.ReadSignInBindingAsync(ct);
            if (binding is null) return false;
            var credentials = await store.ReadCredentialsAsync(binding.AccountId, binding.ProviderRevision, ct);
            if (credentials is null) return false;

            using var backchannel = clients.CreateClient(BackchannelClient);
            var handler = await CreateHandlerAsync(context, credentials, backchannel);
            var properties = new OpenIdConnectChallengeProperties
            {
                Prompt = OpenIdConnectPrompt.Login,
                ExpiresUtc = clock.GetUtcNow().Add(OidcBindingFlow.Lifetime)
            };
            properties.Items[SignInAccountKey] = binding.AccountId.ToString();
            properties.Items[SignInRevisionKey] = binding.ProviderRevision.ToString();
            await handler.ChallengeAsync(properties);
            return true;
        }
        catch (Exception exception) when (IsProtocolFailure(exception, ct))
        {
            logger.LogWarning("Could not start the OIDC sign-in ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    internal async Task<bool> CompleteSignInAsync(HttpContext context)
    {
        if (!context.Request.IsHttps || context.User.Identity?.IsAuthenticated == true ||
            ReadState(context.Request) is not { } state || state.ExpiresUtc is not { } expires ||
            expires <= clock.GetUtcNow() ||
            !Guid.TryParse(state.GetString(SignInAccountKey), out var accountId) ||
            !Guid.TryParse(state.GetString(SignInRevisionKey), out var revision)) return false;

        var ct = context.RequestAborted;
        try
        {
            var binding = await store.ReadSignInBindingAsync(ct);
            if (binding is null || binding.AccountId != accountId || binding.ProviderRevision != revision) return false;
            var credentials = await store.ReadCredentialsAsync(accountId, revision, ct);
            if (credentials is null) return false;

            using var backchannel = clients.CreateClient(BackchannelClient);
            var handler = await CreateHandlerAsync(context, credentials, backchannel,
                properties => properties.GetString(SignInAccountKey) == accountId.ToString() &&
                    properties.GetString(SignInRevisionKey) == revision.ToString());
            var identity = await ReadIdentityAsync(handler);
            if (identity is null || !string.Equals(binding.Issuer, identity.Issuer, StringComparison.Ordinal) ||
                !string.Equals(binding.Subject, identity.Subject, StringComparison.Ordinal)) return false;

            // A settings change during token validation supersedes the original challenge.
            var account = await accounts.GetAsync(ct);
            if (account?.Id != accountId || await store.ReadSignInBindingAsync(ct) != binding) return false;

            await context.SignOutAsync(ElfAuthSchemes.LocalAccountSetup);
            await context.SignOutAsync(ElfAuthSchemes.LocalAccountTwoFactor);
            await context.SignInAsync(ElfAuthSchemes.Local,
                LocalAccountPrincipalFactory.CreateSession(account, binding.SessionRevision));
            return true;
        }
        catch (Exception exception) when (IsProtocolFailure(exception, ct))
        {
            logger.LogWarning("Could not complete the OIDC sign-in ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    private AuthenticationProperties? ReadState(HttpRequest request) =>
        request.Query.TryGetValue("state", out var state) && state.Count == 1
            ? _state.Unprotect(state[0])
            : null;

    private async Task<OidcBindingIdentity?> ReadIdentityAsync(ProtocolHandler handler)
    {
        var result = await handler.ReadResponseAsync();
        if (!result.Succeeded || result.Principal is not { } principal)
        {
            logger.LogWarning("The OIDC response was rejected ({ErrorType}).", result.Failure?.GetType().Name);
            return null;
        }

        return TryReadIdentity(principal, result.Properties?.GetString(IssuerKey), out var identity) ? identity : null;
    }

    private async Task<ProtocolHandler> CreateHandlerAsync(HttpContext context, OidcProviderCredentials credentials,
        HttpClient backchannel, Func<AuthenticationProperties, bool>? validateState = null)
    {
        var options = new OpenIdConnectOptions
        {
            Authority = credentials.Authority,
            ClientId = credentials.ClientId,
            ClientSecret = credentials.ClientSecret,
            CallbackPath = OidcBindingFlow.CallbackPath,
            ResponseType = OpenIdConnectResponseType.Code,
            ResponseMode = OpenIdConnectResponseMode.Query,
            UsePkce = true,
            RequireHttpsMetadata = true,
            MapInboundClaims = false,
            SaveTokens = false,
            StateDataFormat = _state,
            Backchannel = backchannel,
            RemoteAuthenticationTimeout = OidcBindingFlow.Lifetime,
            TimeProvider = clock,
            TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true
            },
            Events = new OpenIdConnectEvents
            {
                OnRedirectToIdentityProvider = ctx =>
                    endpoints.ValidateAuthorizationAsync(ctx.ProtocolMessage.IssuerAddress, ctx.HttpContext.RequestAborted),
                OnMessageReceived = ctx =>
                {
                    if (validateState is null || ctx.Properties is null || !validateState(ctx.Properties))
                    {
                        ctx.Fail("The OIDC request is invalid or has expired.");
                    }
                    return Task.CompletedTask;
                },
                OnTokenValidated = ctx =>
                {
                    if (string.IsNullOrEmpty(ctx.SecurityToken.RawSignature))
                        ctx.Fail("The provider must return a signed ID token.");
                    else
                        ctx.Properties!.Items[IssuerKey] = ctx.SecurityToken.Issuer;
                    return Task.CompletedTask;
                }
            }
        };

        new OpenIdConnectPostConfigureOptions(protection).PostConfigure(Scheme.Name, options);
        options.Validate();
        var handler = new ProtocolHandler(options, htmlEncoder, urlEncoder);
        await handler.InitializeAsync(Scheme, context);
        return handler;
    }

    private static bool TryReadIdentity(ClaimsPrincipal principal, string? issuer, out OidcBindingIdentity identity)
    {
        identity = null!;
        var subject = principal.FindFirstValue("sub");
        if (issuer is null || issuer.Length > OidcProviderEntity.EndpointLimit ||
            !Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || !OidcPublicEndpoints.IsPublicHttpsUri(uri) ||
            uri.Query.Length != 0 || string.IsNullOrWhiteSpace(subject) || subject.Length > OidcProviderEntity.IdentityValueLimit)
        {
            return false;
        }

        var label = new[] { "preferred_username", "email", "name" }
            .Select(principal.FindFirstValue).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? subject;
        identity = new OidcBindingIdentity(issuer, subject, label[..Math.Min(label.Length, OidcProviderEntity.IdentityValueLimit)]);
        return true;
    }

    private static bool IsProtocolFailure(Exception exception, CancellationToken ct) =>
        !ct.IsCancellationRequested && exception is InvalidOperationException or HttpRequestException or
            CryptographicException or SocketException or OperationCanceledException or SecurityTokenException;

    // Read the framework-validated ticket without invoking remote sign-in or issuing a cookie.
    private sealed class ProtocolHandler(OpenIdConnectOptions options, HtmlEncoder html, UrlEncoder url)
        : OpenIdConnectHandler(new FixedOptions(options), NullLoggerFactory.Instance, html, url)
    {
        public Task<HandleRequestResult> ReadResponseAsync() => HandleRemoteAuthenticateAsync();
    }

    private sealed class FixedOptions(OpenIdConnectOptions value) : IOptionsMonitor<OpenIdConnectOptions>
    {
        public OpenIdConnectOptions CurrentValue => value;
        public OpenIdConnectOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<OpenIdConnectOptions, string?> listener) => null;
    }
}
