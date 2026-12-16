using Edi.AspNetCore.Utils;
using Elf.App.Features;
using Elf.App.Filters;
using Elf.App.Services;
using Elf.Data;
using Elf.Shared;
using Elf.Shared.Models;
using LiteBus.Queries.Abstractions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;
using Microsoft.FeatureManagement;
using System.Text.Json;
using System.Threading.Channels;

namespace Elf.App.Controllers;

[ApiController]
[EnableRateLimiting("fixed-ip")]
public class ForwardController(
        ILogger<ForwardController> logger,
        IConfiguration configuration,
        IMemoryCache cache,
        ILinkVerifier linkVerifier,
    IRedirectLoopDetector loopDetector,
        IFeatureManager featureManager,
        IQueryMediator queryMediator,
        Channel<LinkTrackingRequest> trackingQueue) : ControllerBase
{
    private StringValues UserAgent => Request.Headers.UserAgent;

    [AddElfHeader]
    [HttpGet("/aka/{akaName:" + IdentifierRules.AkaNameRouteConstraint + "}")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Aka(string akaName)
    {
        var validationResult = ValidateRequest(akaName);
        if (validationResult != null) return validationResult;

        var token = await queryMediator.QueryAsync(new GetTokenByAkaNameQuery(akaName));
        if (token is null) return NotFound();

        return await PerformTokenRedirectionAsync(token);
    }

    [AddElfHeader]
    [HttpGet("/fw/{token}")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Forward(string token)
    {
        var validationResult = ValidateRequest(token);
        if (validationResult != null) return validationResult;

        return await PerformTokenRedirectionAsync(token);
    }

    private BadRequestObjectResult ValidateRequest(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            return BadRequest("Invalid identifier");

        if (string.IsNullOrWhiteSpace(UserAgent))
            return BadRequest("User agent is required");

        return null;
    }

    private async Task<IActionResult> PerformTokenRedirectionAsync(string token)
    {
        if (!ShortGuidTokenGenerator.IsValidToken(token))
        {
            return BadRequest("Invalid token format");
        }

        var linkEntry = await GetOrCacheLinkAsync(token);
        if (linkEntry is null)
        {
            return await HandleNotFoundLinkAsync(token);
        }

        return await RedirectToVerifiedUrlAsync(token, linkEntry.OriginUrl, linkEntry.Id);
    }

    private async Task<IActionResult> RedirectToVerifiedUrlAsync(string token, string url, int? linkId = null)
    {
        if (await featureManager.IsEnabledAsync(nameof(FeatureFlags.EnableRedirectLoopDetection)) &&
            !loopDetector.TryRecordHop(HttpContext, token))
        {
            logger.LogWarning("Redirect loop detected for token {Token}", token);
            return new ContentResult
            {
                StatusCode = StatusCodes.Status508LoopDetected,
                ContentType = "text/html; charset=utf-8",
                Content = """
                    <!doctype html>
                    <html lang="en">
                    <head>
                        <meta charset="utf-8">
                        <meta name="viewport" content="width=device-width, initial-scale=1">
                        <title>Redirect loop detected | Elf</title>
                    </head>
                    <body>
                        <main>
                            <h1>Redirect loop detected</h1>
                            <p>Elf stopped this redirect because the link appears to be looping.</p>
                            <p>Please contact the link owner if the problem persists.</p>
                        </main>
                    </body>
                    </html>
                    """
            };
        }

        if (linkId.HasValue)
            await TrackLinkRequestIfEnabledAsync(linkId.Value);

        return Redirect(url);
    }

    private async Task<LinkEntity> GetOrCacheLinkAsync(string token)
    {
        var cached = cache.Get<LinkEntity>(token);
        var link = cached ?? await queryMediator.QueryAsync(new GetLinkByTokenQuery(token));
        if (link is null) return null;

        if (!link.IsEnabled)
        {
            logger.LogWarning("Attempted to access disabled link with token: {Token}", token);
            return null;
        }

        var allowSelfRedirection = await featureManager.IsEnabledAsync(nameof(FeatureFlags.AllowSelfRedirection));
        var verificationResult = linkVerifier.Verify(link.OriginUrl, Url, Request, allowSelfRedirection);

        switch (verificationResult)
        {
            case LinkVerifyResult.Valid:
                if (cached is null && link.TTL is > 0)
                {
                    cache.Set(token, link, TimeSpan.FromSeconds(link.TTL.Value));
                }
                return link;

            case LinkVerifyResult.InvalidFormat:
                logger.LogError("Invalid URL format for link ID {LinkId}: {OriginUrl}", link.Id, link.OriginUrl);
                return null;

            case LinkVerifyResult.InvalidLocal:
                logger.LogWarning("Local redirection blocked for link: {Link}", JsonSerializer.Serialize(link));
                return null;

            case LinkVerifyResult.InvalidSelfReference:
                logger.LogWarning("Self reference redirection blocked for link: {Link}", JsonSerializer.Serialize(link));
                return null;

            default:
                logger.LogError("Unexpected link verification result: {Result} for link ID: {LinkId}", verificationResult, link.Id);
                throw new ArgumentOutOfRangeException(nameof(verificationResult), verificationResult, "Unexpected verification result");
        }
    }

    private async Task<IActionResult> HandleNotFoundLinkAsync(string token)
    {
        var defaultRedirectionUrl = configuration["DefaultRedirectionUrl"];
        if (string.IsNullOrWhiteSpace(defaultRedirectionUrl))
        {
            return NotFound();
        }

        var allowSelfRedirection = await featureManager.IsEnabledAsync(nameof(FeatureFlags.AllowSelfRedirection));
        var verificationResult = linkVerifier.Verify(defaultRedirectionUrl, Url, Request, allowSelfRedirection);

        if (verificationResult == LinkVerifyResult.Valid)
        {
            return await RedirectToVerifiedUrlAsync(token, defaultRedirectionUrl);
        }

        logger.LogError("DefaultRedirectionUrl is invalid or blocked. Result: {VerificationResult}, Url: {DefaultRedirectionUrl}",
            verificationResult, defaultRedirectionUrl);
        return NotFound();
    }

    private async Task TrackLinkRequestIfEnabledAsync(int linkId)
    {
        if (!await featureManager.IsEnabledAsync(nameof(FeatureFlags.EnableTracking)))
        {
            return;
        }

        var ip = ClientIPHelper.GetClientIP(HttpContext) ?? "N/A";
        Response.Headers.Append("X-Elf-Tracking-For", ip);
        var request = new LinkTrackingRequest(ip, UserAgent.ToString(), linkId, DateTime.UtcNow);
        if (!trackingQueue.Writer.TryWrite(request))
        {
            logger.LogWarning("Tracking queue is full. Dropped tracking request for IP: {IP}, LinkId: {LinkId}", ip, linkId);
        }
    }
}
