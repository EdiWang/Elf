using Elf.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elf.App.Auth;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddElfAdminAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<AuthenticationSettings>(configuration.GetSection("Authentication"));
        services.AddSingleton<ILocalAccountPasswordService, LocalAccountPasswordService>();
        services.AddSingleton<ILocalAccountTotpService, LocalAccountTotpService>();
        services.AddScoped<ILocalAccountStore, LocalAccountStore>();
        services.AddScoped<OidcProviderStore>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<OidcBindingFlow>();
        services.AddScoped<OidcBindingProtocol>();
        services.AddSingleton<OidcPublicEndpoints>();
        services.AddHttpClient(OidcBindingProtocol.BackchannelClient, client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() => new OidcPublicBackchannel())
            .RemoveAllLoggers();
        services.AddDataProtection()
            .SetApplicationName("Elf")
            .PersistKeysToDbContext<ElfDbContext>();

        // The new scheme uses a separate protection purpose from the former shared cookie.
        services.AddAuthentication(ElfAuthSchemes.Local)
            .AddCookie(ElfAuthSchemes.Local, ConfigureApplicationCookie)
            .AddCookie(ElfAuthSchemes.LocalAccountSetup, options =>
            {
                options.Cookie.Name = ".Elf.LocalAccount.Setup";
                options.LoginPath = "/auth/signin";
                options.ExpireTimeSpan = TimeSpan.FromMinutes(10);
                options.SlidingExpiration = false;
            })
            .AddCookie(ElfAuthSchemes.LocalAccountTwoFactor, options =>
            {
                options.Cookie.Name = ".Elf.LocalAccount.TwoFactor";
                options.LoginPath = "/auth/signin";
                options.ExpireTimeSpan = TimeSpan.FromMinutes(10);
                options.SlidingExpiration = false;
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(ElfAuthorizationPolicies.Admin, policy => policy
                .RequireAuthenticatedUser()
                .RequireRole("Administrator"));

        return services;
    }

    private static void ConfigureApplicationCookie(CookieAuthenticationOptions options)
    {
        options.AccessDeniedPath = "/auth/accessdenied";
        options.LoginPath = "/auth/signin";
        options.LogoutPath = "/auth/signout";
        options.Events.OnSigningOut = context =>
        {
            context.HttpContext.RequestServices.GetRequiredService<OidcBindingFlow>().Cancel(context.HttpContext.User);
            return Task.CompletedTask;
        };
    }
}
