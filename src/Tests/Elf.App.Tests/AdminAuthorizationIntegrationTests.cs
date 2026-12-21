using Elf.App.Auth;
using Elf.App.Controllers;
using Elf.App.Features;
using Elf.App.Models;
using Elf.App.Pages.Auth;
using Elf.App.Setup;
using Elf.Data;
using LiteBus.Messaging.Abstractions;
using LiteBus.Queries.Abstractions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Moq;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Elf.App.Tests;

public class AdminAuthorizationIntegrationTests
{
    private static readonly Guid AccountId = Guid.NewGuid();
    private static readonly Guid SetupRevision = Guid.NewGuid();

    [Fact]
    public async Task Home_WhenAuthenticated_ShowsUserMenuWithAccountAndSignOutLinks()
    {
        using var factory = CreateFactory();
        using var client = CreateAdminClient(factory, new WebApplicationFactoryClientOptions());

        var html = await client.GetStringAsync("/", TestContext.Current.CancellationToken);

        Assert.Contains("class=\"user-menu\"", html);
        Assert.Contains("aria-label=\"User menu\"", html);
        Assert.Contains("href=\"/Account\"", html);
        Assert.Contains("Account Settings", html);
        Assert.Contains("href=\"/auth/signout\"", html);
        Assert.Contains("Sign Out", html);
    }

    [Fact]
    public async Task Home_WhenAnonymous_RedirectsToAdminSignIn()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/auth/signin", response.Headers.Location?.AbsolutePath);
    }

    [Fact]
    public async Task Api_WhenAnonymous_IsUnauthorized()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/api/tag/list", TestContext.Current.CancellationToken);

        Assert.True(
            response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect,
            $"Expected unauthorized or redirect response, got {(int)response.StatusCode}.");
    }

    [Fact]
    public async Task AuthSignIn_WhenAnonymous_IsAllowed()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/auth/signin", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AccessDenied_ReturnsForbidden()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/auth/accessdenied", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Access Denied", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalSignIn_WhenTotpSucceeds_KeepsAdminAuthenticated(bool totpConfigured)
    {
        var account = new LocalAccountSettings
        {
            Id = AccountId,
            SetupRevision = SetupRevision,
            Username = "admin",
            TotpSecret = new LocalAccountTotpService().GenerateSecret(),
            IsTotpEnabled = totpConfigured
        };
        var passwordService = new LocalAccountPasswordService();
        account.PasswordHash = passwordService.HashPassword(account, "test-password");
        var store = new Mock<ILocalAccountStore>();
        store.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(account);
        store.Setup(x => x.SaveAsync(It.IsAny<LocalAccountSettings>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        using var factory = CreateFactory(new Dictionary<string, string>
        {
            ["Authentication:Totp:Enabled"] = "true"
        }, configureTestServices: services =>
        {
            services.RemoveAll<ILocalAccountStore>();
            services.AddSingleton(store.Object);
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf-Auth-Test/1.0");
        var ct = TestContext.Current.CancellationToken;
        var signIn = await client.GetStringAsync("/auth/signin", ct);
        var passwordResponse = await client.PostAsync("/auth/signin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = account.Username,
            ["Password"] = "test-password",
            ["__RequestVerificationToken"] = ReadAntiforgeryToken(signIn)
        }), ct);
        Assert.Equal(HttpStatusCode.Redirect, passwordResponse.StatusCode);

        var totpPath = passwordResponse.Headers.Location!;
        var totpPage = await client.GetStringAsync(totpPath, ct);
        Assert.Equal(6, Regex.Matches(totpPage, "<fluent-text-input\\b").Count);
        Assert.Equal(6, Regex.Matches(totpPage, "pattern=\"\\[0-9\\]\"").Count);
        Assert.Contains("name=\"AuthenticatorCode\"", totpPage);
        Assert.Contains("/js/authenticator-code.mjs", totpPage);
        var code = new OtpNet.Totp(OtpNet.Base32Encoding.ToBytes(account.TotpSecret)).ComputeTotp();
        var totpResponse = await client.PostAsync(totpPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["AuthenticatorCode"] = code,
            ["__RequestVerificationToken"] = ReadAntiforgeryToken(totpPage)
        }), ct);
        Assert.Equal(HttpStatusCode.Redirect, totpResponse.StatusCode);

        Assert.Equal("/", totpResponse.Headers.Location?.OriginalString);
        var home = await client.GetAsync(totpResponse.Headers.Location, ct);
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        var profile = await client.GetAsync("/api/account", ct);
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
    }

    private static string ReadAntiforgeryToken(string page) => WebUtility.HtmlDecode(
        Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);

    [Fact]
    public async Task AuthSignIn_WhenBrowsingRepeatedly_DoesNotConsumeSubmissionLimit()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf-Auth-Test/1.0");
        var ct = TestContext.Current.CancellationToken;

        for (var i = 0; i < 9; i++)
        {
            using var get = await client.GetAsync("/auth/signin", ct);
            using var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/auth/signin"), ct);
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        }

        var page = await client.GetStringAsync("/auth/signin", ct);
        var response = await client.PostAsync("/auth/signin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ReadAntiforgeryToken(page)
        }), ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AuthSignIn_WhenAuthRateLimitIsExceeded_ReturnsTooManyRequests()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf-Auth-Test/1.0");
        var ct = TestContext.Current.CancellationToken;
        var page = await client.GetStringAsync("/auth/signin", ct);
        var token = ReadAntiforgeryToken(page);

        HttpResponseMessage response = null;
        for (var i = 0; i < 9; i++)
        {
            response = await client.PostAsync("/auth/signin", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token
            }), ct);
            if (i < 8)
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
        }

        Assert.NotNull(response);
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("0", response.Headers.GetValues("x-ratelimit-remaining").Single());
        Assert.Equal("8", response.Headers.GetValues("x-ratelimit-limit").Single());
        Assert.Equal("Too Many Requests", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/auth/signin", ct)).StatusCode);
        using var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/auth/signin"), ct);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
    }

    [Fact]
    public async Task Health_WhenAnonymous_IsAllowed()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var health = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("healthy", health.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("/admin")]
    [InlineData("/admin/")]
    [InlineData("/admin/api/tag/list")]
    [InlineData("/admin/auth/signin")]
    [InlineData("/admin/signin-oidc")]
    [InlineData("/admin/js/main.mjs")]
    [InlineData("/admin/health")]
    public async Task LegacyAdminPaths_AreNotMapped(string path)
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Root_ServesAssetsAndSignInPage()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/css/site.css", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/js/main.mjs", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/lib/alpinejs/dist/module.esm.min.js", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/favicon.ico", TestContext.Current.CancellationToken)).StatusCode);
        var signIn = await client.GetAsync("/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.Equal("/auth/signin", signIn.RequestMessage?.RequestUri?.AbsolutePath);
        Assert.Equal("DENY", signIn.Headers.GetValues("X-Frame-Options").Single());
    }

    [Theory]
    [InlineData("OpenIdConnect")]
    [InlineData("External")]
    public async Task LegacyModeSettings_StillRequireLocalAdminLogin(string legacyMode)
    {
        using var factory = CreateFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Provider"] = legacyMode,
            ["Authentication:OpenIdConnect:Authority"] = "retired",
            ["Authentication:OpenIdConnect:AllowedSubjects:0"] = "legacy-admin"
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var ct = TestContext.Current.CancellationToken;

        var admin = await client.GetAsync("/", ct);
        Assert.Equal(HttpStatusCode.Redirect, admin.StatusCode);
        Assert.Equal("/auth/signin", admin.Headers.Location?.AbsolutePath);

        var signIn = await client.GetAsync("/auth/signin", ct);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.Contains("Sign in with your local administrator account.", await signIn.Content.ReadAsStringAsync(ct));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/account", ct)).StatusCode);
        var identity = await client.GetAsync("/auth/me", ct);
        Assert.Equal(HttpStatusCode.Redirect, identity.StatusCode);
        Assert.Equal("/auth/signin", identity.Headers.Location?.AbsolutePath);
    }

    [Theory]
    [InlineData("/auth/identity")]
    [InlineData("/signout-callback-oidc")]
    public async Task LegacyOidcEndpoints_AreNotMapped(string path)
    {
        using var factory = CreateFactory();
        using var client = CreateAdminClient(factory, new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyCookie_EvenWithAnAdministratorClaim_CannotAuthorizeAdmin(bool useCurrentCookieName)
    {
        using var factory = CreateFactory(configureTestServices: services => services
            .AddAuthentication().AddCookie(CookieAuthenticationDefaults.AuthenticationScheme));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var cookieOptions = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
        var formerScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        var formerCookie = cookieOptions.Get(formerScheme);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", "legacy-admin"), new Claim(ClaimTypes.Role, "Administrator")], "oidc"));
        var ticket = formerCookie.TicketDataFormat.Protect(new AuthenticationTicket(principal, formerScheme));
        var cookieName = useCurrentCookieName ? cookieOptions.Get(ElfAuthSchemes.Local).Cookie.Name : formerCookie.Cookie.Name;
        client.DefaultRequestHeaders.Add("Cookie", $"{cookieName}={ticket}");

        var response = await client.GetAsync("/api/account", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AdminEndpoints_UseAdminAuthorizationPolicy()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await client.GetAsync("/health", TestContext.Current.CancellationToken);
        var endpoints = factory.Services
            .GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>();

        var adminEndpoint = Assert.Single(endpoints, candidate =>
            candidate.RoutePattern.RawText == "api/Tag/list");
        var adminAuthorizeData = adminEndpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();

        var adminPolicy = Assert.Single(adminAuthorizeData);
        Assert.Equal(ElfAuthorizationPolicies.Admin, adminPolicy.Policy);

        var meEndpoint = Assert.Single(endpoints, candidate =>
            candidate.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.AsType() == typeof(AuthController) &&
            candidate.Metadata.GetMetadata<ControllerActionDescriptor>()?.ActionName == nameof(AuthController.Me));
        var mePolicy = Assert.Single(meEndpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
        Assert.Equal(ElfAuthorizationPolicies.Admin, mePolicy.Policy);
    }

    [Fact]
    public async Task Home_WhenRendered_ContainsAntiforgeryToken()
    {
        using var factory = CreateFactory();
        using var client = CreateAdminClient(factory, new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/", TestContext.Current.CancellationToken);
        var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("__RequestVerificationToken", content);
        Assert.Contains("<base href=\"/\"", content);
        Assert.Contains("/js/main.mjs", content);
        Assert.DoesNotContain("Forwarder API", content);
        Assert.Contains("/Account", content);
    }

    [Fact]
    public async Task ForwarderRoutes_ArePublicAndAdminApiRemainsProtected()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf integration test");

        var forwardResponse = await client.GetAsync("/fw/not-a-token", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, forwardResponse.StatusCode);

        var adminResponse = await client.GetAsync("/api/tag/list", TestContext.Current.CancellationToken);
        Assert.True(adminResponse.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);

        var endpoints = factory.Services
            .GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>())
            .Where(action => action?.ControllerTypeInfo.AsType() == typeof(ForwardController))
            .ToList();

        Assert.Contains(endpoints, action => action?.ActionName == nameof(ForwardController.Forward));
        Assert.Contains(endpoints, action => action?.ActionName == nameof(ForwardController.Aka));
    }

    [Fact]
    public async Task Admin_WhenQueryThrowsInProduction_StillUsesErrorPage()
    {
        using var factory = CreateFactory()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        using var client = CreateAdminClient(factory, new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        factory.Services.GetRequiredService<TestQueryMediator>().ThrowOnTagLookup = true;

        var response = await client.GetAsync("/api/tag/list", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("An error occurred", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ForwardAndAka_ShareLoopHistoryAcrossRequests()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://go.example.com")
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf integration test");
        var mediator = factory.Services.GetRequiredService<TestQueryMediator>();
        mediator.Link = new LinkEntity
        {
            OriginUrl = "https://example.com/destination",
            FwToken = "a1b2c3d4",
            IsEnabled = true,
            TTL = 60
        };
        mediator.AkaToken = "a1b2c3d4";
        var ct = TestContext.Current.CancellationToken;

        using var first = await client.GetAsync("/fw/a1b2c3d4", ct);
        using var second = await client.GetAsync("/aka/good-name", ct);
        using var third = await client.GetAsync("/fw/a1b2c3d4", ct);

        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode);
        Assert.Equal(HttpStatusCode.LoopDetected, third.StatusCode);
        Assert.Null(third.Headers.Location);
        Assert.True(third.Headers.CacheControl?.NoStore);
        Assert.Contains("Redirect loop detected", await third.Content.ReadAsStringAsync(ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FallbackRedirect_RespectsLoopDetectionSettings(bool enabled)
    {
        using var factory = CreateFactory(settings: new Dictionary<string, string>
        {
            ["FeatureManagement:EnableRedirectLoopDetection"] = enabled.ToString(),
            ["RedirectLoopDetection:MaxTokenOccurrences"] = "1"
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://go.example.com")
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf integration test");
        var ct = TestContext.Current.CancellationToken;

        using var first = await client.GetAsync("/fw/a1b2c3d4", ct);
        using var second = await client.GetAsync("/fw/a1b2c3d4", ct);

        Assert.Equal("https://fallback.example/not-found", first.Headers.Location?.ToString());
        Assert.Equal(enabled, first.Headers.Contains("Set-Cookie"));
        Assert.Equal(enabled ? HttpStatusCode.LoopDetected : HttpStatusCode.Redirect, second.StatusCode);
        Assert.Equal(enabled ? null : first.Headers.Location, second.Headers.Location);
    }

    [Fact]
    public async Task ForwardAndAka_WhenLinkIsValid_RedirectWithoutCaching()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf integration test");

        var mediator = factory.Services.GetRequiredService<TestQueryMediator>();
        mediator.Link = new LinkEntity
        {
            OriginUrl = "https://example.com/destination",
            FwToken = "a1b2c3d4",
            AkaName = "good-name",
            IsEnabled = true,
            TTL = 60
        };
        mediator.AkaToken = "a1b2c3d4";

        var forward = await client.GetAsync("/fw/a1b2c3d4", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, forward.StatusCode);
        Assert.Equal("https://example.com/destination", forward.Headers.Location?.ToString());
        Assert.Contains("no-store", forward.Headers.CacheControl?.ToString());

        var aka = await client.GetAsync("/aka/good-name", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, aka.StatusCode);
        Assert.Equal("https://example.com/destination", aka.Headers.Location?.ToString());
        Assert.Contains("no-store", aka.Headers.CacheControl?.ToString());

        var invalidAka = await client.GetAsync("/aka/-invalid", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, invalidAka.StatusCode);
        Assert.Equal(1, mediator.AkaQueryCount);
    }

    [Fact]
    public async Task Forward_WhenCachedDestinationBecomesSelfReference_UsesFallback()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf integration test");
        var mediator = factory.Services.GetRequiredService<TestQueryMediator>();
        const string target = "https://second.example/fw/abc12345";
        mediator.Link = new LinkEntity { OriginUrl = target, FwToken = "abc12345", IsEnabled = true, TTL = 60 };

        using var first = await client.GetAsync("https://first.example/fw/abc12345", TestContext.Current.CancellationToken);
        Assert.Equal(target, first.Headers.Location?.ToString());

        mediator.Link = new LinkEntity { OriginUrl = "https://uncached.example", IsEnabled = true };
        using var second = await client.GetAsync(target, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode);
        Assert.Equal("https://fallback.example/not-found", second.Headers.Location?.ToString());
    }

    [Theory]
    [InlineData("ABCDEF12")]
    [InlineData("abc1234١")]
    [InlineData("1234567")]
    public async Task Forward_WhenTokenIsNotLowercaseAsciiHex_ReturnsBadRequest(string token)
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf integration test");
        using var response = await client.GetAsync($"/fw/{token}", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Forward_WhenLinkIsMissingOrDisabled_UsesConfiguredFallback()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf integration test");
        var mediator = factory.Services.GetRequiredService<TestQueryMediator>();

        var missing = await client.GetAsync("/fw/a1b2c3d4", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, missing.StatusCode);
        Assert.Equal("https://fallback.example/not-found", missing.Headers.Location?.ToString());

        mediator.Link = new LinkEntity
        {
            OriginUrl = "https://example.com/disabled",
            FwToken = "a1b2c3d4",
            IsEnabled = false,
            TTL = 60
        };
        var disabled = await client.GetAsync("/fw/a1b2c3d4", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, disabled.StatusCode);
        Assert.Equal("https://fallback.example/not-found", disabled.Headers.Location?.ToString());
    }

    [Theory]
    [InlineData("not-a-url")]
    [InlineData("http://127.0.0.1/private")]
    [InlineData("https://go.edi.wang/fw/another-token")]
    [InlineData("https://go.edi.wang/aka/another-name")]
    public async Task Forward_WhenStoredOriginIsInvalidOrSelfReferential_UsesFallback(string originUrl)
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://go.edi.wang")
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf integration test");
        factory.Services.GetRequiredService<TestQueryMediator>().Link = new LinkEntity
        {
            OriginUrl = originUrl,
            FwToken = "a1b2c3d4",
            IsEnabled = true,
            TTL = 60
        };

        var response = await client.GetAsync("/fw/a1b2c3d4", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("https://fallback.example/not-found", response.Headers.Location?.ToString());
    }

    [Theory]
    [InlineData("https://go.edi.wang/fw/another-token")]
    [InlineData("https://go.edi.wang/aka/another-name")]
    public async Task AdminCreate_WhenOriginTargetsSameHostForwardEndpoint_IsRejected(string originUrl)
    {
        using var factory = CreateFactory();
        using var client = CreateAdminClient(factory, new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://go.edi.wang")
        });

        var home = await client.GetAsync("/", TestContext.Current.CancellationToken);
        var html = await home.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var antiforgeryToken = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");
        Assert.True(antiforgeryToken.Success, "Expected an antiforgery token on the Admin page.");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/link/create")
        {
            Content = JsonContent.Create(new LinkEditModel
            {
                OriginUrl = originUrl,
                IsEnabled = true,
                TTL = 60
            })
        };
        request.Headers.Add("RequestVerificationToken", antiforgeryToken.Groups[1].Value);

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("pointing to this site", body);
    }

    [Fact]
    public async Task ForwarderRateLimit_GroupsIpv6ClientsBy64Subnet()
    {
        using var factory = CreateFactory(
            settings: new Dictionary<string, string>
            {
                ["RateLimit:PermitLimit"] = "2",
                ["RateLimit:WindowSeconds"] = "60"
            },
            configureTestServices: services => services.AddTransient<IStartupFilter, RemoteIpHeaderStartupFilter>());
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Elf integration test");

        HttpResponseMessage response = null;
        var addresses = new[]
        {
            "2001:db8:abcd:1234::1",
            "2001:db8:abcd:1234::2",
            "2001:db8:abcd:1234::3"
        };
        foreach (var address in addresses)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/fw/not-a-token");
            request.Headers.Add("X-Test-Remote-IP", address);
            response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        Assert.NotNull(response);
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("2", response.Headers.GetValues("x-ratelimit-limit").Single());
    }

    [Fact]
    public async Task UnsafeApiRequest_WhenAntiforgeryTokenIsMissing_ReturnsBadRequest()
    {
        using var factory = CreateFactory();
        using var client = CreateAdminClient(factory, new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.PostAsJsonAsync(
            "/api/tag",
            new { name = "docs" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(typeof(SignInModel))]
    [InlineData(typeof(SetupAuthenticatorModel))]
    [InlineData(typeof(VerifyAuthenticatorModel))]
    public void AuthPages_HaveAuthRateLimitPolicy(Type pageModelType)
    {
        var attribute = pageModelType.GetCustomAttribute<EnableRateLimitingAttribute>();

        Assert.NotNull(attribute);
        Assert.Equal(ElfRateLimitPolicies.Auth, attribute.PolicyName);
    }

    [Fact]
    public void AuthRateLimitPartitionKey_WhenIpv6AddressesShare64Subnet_ReturnsSameSubnetKey()
    {
        var firstContext = new DefaultHttpContext();
        firstContext.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8:abcd:1234::1");

        var secondContext = new DefaultHttpContext();
        secondContext.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8:abcd:1234::ffff");

        var firstKey = InvokeGetRateLimitPartitionKey(firstContext);
        var secondKey = InvokeGetRateLimitPartitionKey(secondContext);

        Assert.Equal("2001:db8:abcd:1234::/64", firstKey);
        Assert.Equal(firstKey, secondKey);
    }

    internal static WebApplicationFactory<Program> CreateFactory(
        IReadOnlyDictionary<string, string> settings = null,
        Action<IServiceCollection> configureTestServices = null,
        bool setupComplete = true) =>
        new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                var testDatabase = Guid.NewGuid().ToString();
                builder.UseSetting("DefaultRedirectionUrl", "https://fallback.example/not-found");
                builder.UseSetting("FeatureManagement:EnableTracking", "false");
                builder.UseSetting(
                    "ConnectionStrings:ElfDatabase",
                    "Server=(localdb)\\MSSQLLocalDB;Database=elf-test;Trusted_Connection=True;");
                foreach (var setting in settings ?? new Dictionary<string, string>())
                {
                    builder.UseSetting(setting.Key, setting.Value);
                }

                builder.ConfigureTestServices(services =>
                {
                    UseSuccessfulStartupInitializer(services, setupComplete);
                    services.PostConfigure<KeyManagementOptions>(options =>
                        options.XmlRepository = new TestKeyRepository());
                    services.RemoveAll<DbContextOptions<ElfDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<ElfDbContext>>();
                    services.AddDbContext<ElfDbContext>(options => options.UseInMemoryDatabase(testDatabase));
                    if (setupComplete)
                    {
                        var accounts = new Mock<ILocalAccountStore>();
                        accounts.Setup(x => x.GetAsync(It.IsAny<CancellationToken>()))
                            .ReturnsAsync(new LocalAccountSettings { Id = AccountId, SetupRevision = SetupRevision, Username = "admin" });
                        services.RemoveAll<ILocalAccountStore>();
                        services.AddSingleton(accounts.Object);
                    }
                    services.RemoveAll<IQueryMediator>();
                    services.AddSingleton<TestQueryMediator>();
                    services.AddSingleton<IQueryMediator>(serviceProvider =>
                        serviceProvider.GetRequiredService<TestQueryMediator>());
                    configureTestServices?.Invoke(services);
                });
            });

    private static HttpClient CreateAdminClient(WebApplicationFactory<Program> factory, WebApplicationFactoryClientOptions options)
    {
        var client = factory.CreateClient(options);
        var cookie = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ElfAuthSchemes.Local);
        var principal = LocalAccountPrincipalFactory.CreateSession(new LocalAccountSettings { Id = AccountId, SetupRevision = SetupRevision, Username = "admin" });
        var ticket = cookie.TicketDataFormat.Protect(new AuthenticationTicket(principal, ElfAuthSchemes.Local));
        client.DefaultRequestHeaders.Add("Cookie", $"{cookie.Cookie.Name}={ticket}");
        return client;
    }

    private static void UseSuccessfulStartupInitializer(IServiceCollection services, bool setupComplete)
    {
        services.RemoveAll<IStartUpInitializer>();
        services.AddScoped<IStartUpInitializer>(provider =>
            new SuccessfulStartupInitializer(provider.GetRequiredService<ElfDbContext>(), setupComplete));
    }

    private sealed class SuccessfulStartupInitializer(ElfDbContext db, bool setupComplete) : IStartUpInitializer
    {
        public async Task<InitStartUpResult> InitStartUpAsync(CancellationToken cancellationToken = default)
        {
            if (setupComplete)
            {
                db.ElfConfiguration.Add(new ElfConfigurationEntity
                {
                    CfgKey = LocalAccountStore.ConfigurationKey,
                    LocalAccountId = AccountId,
                    CfgValue = JsonSerializer.Serialize(new LocalAccountSettings
                    {
                        Username = "admin",
                        PasswordHash = "fixture-hash",
                        SetupRevision = SetupRevision
                    }, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                });
                await db.SaveChangesAsync(cancellationToken);
            }
            return InitStartUpResult.Success;
        }
    }

    private sealed class TestKeyRepository : IXmlRepository
    {
        private readonly ConcurrentBag<XElement> _keys = [];

        public IReadOnlyCollection<XElement> GetAllElements() => _keys.ToArray();

        public void StoreElement(XElement element, string friendlyName) => _keys.Add(element);
    }

    internal sealed class TestQueryMediator : IQueryMediator
    {
        public LinkEntity Link { get; set; }

        public string AkaToken { get; set; }

        public int AkaQueryCount { get; private set; }

        public bool ThrowOnTagLookup { get; set; }

        public Task<TQueryResult> QueryAsync<TQueryResult>(
            IQuery<TQueryResult> query,
            QueryMediationSettings settings,
            CancellationToken cancellationToken = default)
        {
            object result = query switch
            {
                GetLinkByTokenQuery => Link,
                GetTokenByAkaNameQuery => QueryAkaToken(),
                GetTagsQuery when ThrowOnTagLookup => throw new InvalidOperationException("Simulated query failure"),
                _ => null
            };

            return Task.FromResult(result is null ? default : (TQueryResult)result);
        }

        public Task<MediationResult<TQueryResult>> TryQueryAsync<TQueryResult>(
            IQuery<TQueryResult> query,
            QueryMediationSettings settings = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediationDecision> EvaluateAsync(
            IQuery query,
            QueryMediationSettings settings = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TQueryResult> StreamAsync<TQueryResult>(
            IStreamQuery<TQueryResult> query,
            QueryMediationSettings settings,
            CancellationToken cancellationToken = default) =>
            AsyncEnumerable.Empty<TQueryResult>();

        private string QueryAkaToken()
        {
            AkaQueryCount++;
            return AkaToken;
        }
    }

    private sealed class RemoteIpHeaderStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextRequest) =>
            {
                if (IPAddress.TryParse(context.Request.Headers["X-Test-Remote-IP"], out var ipAddress))
                {
                    context.Connection.RemoteIpAddress = ipAddress;
                }

                await nextRequest();
            });
            next(app);
        };
    }

    private static string InvokeGetRateLimitPartitionKey(HttpContext httpContext)
    {
        var method = typeof(Program).GetMethod(
            "GetRateLimitPartitionKey",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);
        return Assert.IsType<string>(method.Invoke(null, [httpContext]));
    }
}
