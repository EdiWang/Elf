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
        services.AddScoped<LocalAccountStore>();
        services.AddScoped<ILocalAccountStore>(provider => provider.GetRequiredService<LocalAccountStore>());
        services.AddScoped<LocalAccountSetupService>();
        services.AddScoped<OidcProviderStore>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<OidcBindingFlow>();
        services.AddScoped<OidcProtocol>();
        services.AddScoped<LocalAccountCookieEvents>();
        services.AddSingleton<OidcPublicEndpoints>();
        services.AddHttpClient(OidcProtocol.BackchannelClient, client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() => new OidcPublicBackchannel())
            .RemoveAllLoggers();
        services.AddDataProtection()
            .SetApplicationName("Elf")
            .PersistKeysToDbContext<ElfDbContext>();

        // The new scheme uses a separate protection purpose from the former shared cookie.
        services.AddAuthentication(ElfAuthSchemes.Local)
            .AddCookie(ElfAuthSchemes.Local, ConfigureApplicationCookie)
            .AddCookie(ElfAuthSchemes.InitialAccountSetup, options =>
            {
                options.Cookie.Name = ".Elf.InitialAccountSetup";
                options.SlidingExpiration = false;
            })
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
        options.EventsType = typeof(LocalAccountCookieEvents);
    }
}
