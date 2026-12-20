using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Elf.App.Auth;

[AttributeUsage(AttributeTargets.Class)]
internal sealed class AllowDuringAccountSetupAttribute : Attribute;

internal sealed class LocalAccountSetupMiddleware(RequestDelegate next)
{
    private volatile bool _setupComplete;

    public async Task InvokeAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (_setupComplete || endpoint is null || endpoint.Metadata.GetMetadata<AllowDuringAccountSetupAttribute>() is not null)
        {
            await next(context);
            return;
        }

        var accounts = context.RequestServices.GetRequiredService<LocalAccountStore>();
        if ((await accounts.ReadSetupStateAsync(context.RequestAborted)).IsComplete)
        {
            // Completion is durable. Normal requests need no additional database read.
            _setupComplete = true;
            await next(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) &&
            endpoint.Metadata.GetMetadata<PageActionDescriptor>() is not null)
        {
            context.Response.Redirect(context.Request.PathBase.Add("/auth/setup-account"));
            return;
        }

        await Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Account setup is required.",
            detail: "The administrator account has not been configured.").ExecuteAsync(context);
    }
}
