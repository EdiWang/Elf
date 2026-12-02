namespace Elf.App.Setup;

public static class WebApplicationExtensions
{
    private static readonly Dictionary<InitStartUpResult, string> ErrorMessages = new()
    {
        { InitStartUpResult.FailedDatabaseConnection, "Database connection test failed, please check your connection string and firewall settings, then RESTART Elf manually." },
        { InitStartUpResult.FailedCreateDatabase, "Failed to create database schema, please check error log, then RESTART Elf manually." },
        { InitStartUpResult.FailedDatabaseMigration, "This database needs the OIDC storage upgrade. Run docs/upgrade-oidc-storage.sql for SQL Server or docs/upgrade-oidc-storage.postgresql.sql for PostgreSQL, then restart Elf." }
    };

    /// <summary>
    /// Runs Elf startup initialization and handles failures gracefully.
    /// </summary>
    /// <param name="app">The web application.</param>
    public static async Task<bool> InitStartUp(this WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var initializer = scope.ServiceProvider.GetRequiredService<IStartUpInitializer>();
        var result = await initializer.InitStartUpAsync();

        if (result == InitStartUpResult.Success)
        {
            return true;
        }

        var message = ErrorMessages.TryGetValue(result, out var msg)
            ? msg
            : $"Unknown startup failure: {result}";

        app.Logger.LogCritical("{ErrorMessage}", message);
        await FailFast(app, message);
        return false;
    }

    private static async Task FailFast(WebApplication app, string detail)
    {
        // Remove all endpoints, only expose the error
        app.Map("/", () => Results.Problem(
            detail: detail,
            statusCode: 500
        ));

        await app.RunAsync();
    }
}
