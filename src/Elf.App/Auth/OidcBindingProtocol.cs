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

public sealed class OidcBindingProtocol(
    OidcProviderStore store,
    ILocalAccountStore accounts,
    OidcBindingFlow flow,
    OidcPublicEndpoints endpoints,
    IHttpClientFactory clients,
    IDataProtectionProvider protection,
    HtmlEncoder htmlEncoder,
    UrlEncoder urlEncoder,
    TimeProvider clock,
    ILogger<OidcBindingProtocol> logger)
{
    internal const string BackchannelClient = "ElfOidc";
    private const string AttemptKey = "elf:oidc-binding";
    private const string IssuerKey = "elf:oidc-issuer";
    private static readonly AuthenticationScheme Scheme = new("ElfOidc", null, typeof(BindingHandler));

    internal async Task<bool> StartAsync(HttpContext context, LocalAccountSettings account, Guid revision)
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
                var handler = await CreateHandlerAsync(context, credentials, attempt, backchannel);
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

    internal async Task<bool> CompleteAsync(HttpContext context)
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
            var handler = await CreateHandlerAsync(context, credentials, attempt, backchannel);
            var result = await handler.ReadResponseAsync();
            if (!result.Succeeded || result.Principal is not { } principal)
            {
                logger.LogWarning("The OIDC binding response was rejected ({ErrorType}).", result.Failure?.GetType().Name);
                return false;
            }
            if (!TryReadIdentity(principal, result.Properties?.GetString(IssuerKey), out var identity)) return false;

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

    private async Task<BindingHandler> CreateHandlerAsync(
        HttpContext context, OidcProviderCredentials credentials, OidcBindingAttempt attempt, HttpClient backchannel)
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
                    if (ctx.Properties?.Items.TryGetValue(AttemptKey, out var value) != true ||
                        value != attempt.Id.ToString() || !flow.IsCurrent(attempt))
                    {
                        ctx.Fail("The OIDC binding request is invalid or has expired.");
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
        var handler = new BindingHandler(options, htmlEncoder, urlEncoder);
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
    private sealed class BindingHandler(OpenIdConnectOptions options, HtmlEncoder html, UrlEncoder url)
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
