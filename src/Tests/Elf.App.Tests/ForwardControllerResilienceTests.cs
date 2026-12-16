using Elf.App.Controllers;
using Elf.App.Features;
using Elf.App.Services;
using Elf.Data;
using Elf.Shared;
using LiteBus.Messaging.Abstractions;
using LiteBus.Queries.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.FeatureManagement;
using System.Threading.Channels;

namespace Elf.App.Tests;

public class ForwardControllerResilienceTests
{
    [Fact]
    public async Task Forward_WhenStoredOriginUrlIsInvalid_ReturnsDefaultRedirectWithoutThrowing()
    {
        var controller = CreateController(
            new LinkEntity
            {
                Id = 1,
                OriginUrl = "not-a-url",
                FwToken = "abc12345",
                IsEnabled = true
            },
            new SequenceLinkVerifier(LinkVerifyResult.InvalidFormat, LinkVerifyResult.Valid),
            new Dictionary<string, string> { ["DefaultRedirectionUrl"] = "https://example.com/fallback" });

        var result = await controller.Forward("abc12345");

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("https://example.com/fallback", redirect.Url);
    }

    [Fact]
    public async Task Forward_WhenDefaultRedirectionUrlIsInvalid_ReturnsNotFoundWithoutThrowing()
    {
        var controller = CreateController(
            link: null,
            new SequenceLinkVerifier(LinkVerifyResult.InvalidFormat),
            new Dictionary<string, string> { ["DefaultRedirectionUrl"] = "not-a-url" });

        var result = await controller.Forward("abc12345");

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Forward_WhenTrackingIsEnabled_QueuesTrackingAndAddsResponseHeader()
    {
        var queue = Channel.CreateBounded<LinkTrackingRequest>(1);
        var controller = CreateController(
            new LinkEntity
            {
                Id = 1,
                OriginUrl = "https://example.com",
                FwToken = "abc12345",
                IsEnabled = true
            },
            new SequenceLinkVerifier(LinkVerifyResult.Valid),
            new Dictionary<string, string>(),
            new DisabledFeatureManager(isEnabled: true),
            queue);

        var result = await controller.Forward("abc12345");

        Assert.IsType<RedirectResult>(result);
        Assert.True(controller.Response.Headers.ContainsKey("X-Elf-Tracking-For"));
        Assert.True(queue.Reader.TryRead(out var request));
        Assert.Equal(1, request.LinkId);
        Assert.Equal("test-agent", request.UserAgent);
        Assert.Equal(DateTimeKind.Utc, request.RequestTimeUtc.Kind);
    }

    [Fact]
    public async Task Forward_WhenTrackingIsDisabled_DoesNotQueueTracking()
    {
        var queue = Channel.CreateBounded<LinkTrackingRequest>(1);
        var controller = CreateController(
            new LinkEntity
            {
                Id = 1,
                OriginUrl = "https://example.com",
                FwToken = "abc12345",
                IsEnabled = true
            },
            new SequenceLinkVerifier(LinkVerifyResult.Valid),
            new Dictionary<string, string>(),
            new DisabledFeatureManager(),
            queue);

        var result = await controller.Forward("abc12345");

        Assert.IsType<RedirectResult>(result);
        Assert.False(controller.Response.Headers.ContainsKey("X-Elf-Tracking-For"));
        Assert.False(queue.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Forward_WhenLoopDetected_DoesNotTrackOrRedirect()
    {
        var queue = Channel.CreateBounded<LinkTrackingRequest>(1);
        var controller = CreateController(
            new LinkEntity { Id = 1, OriginUrl = "https://example.com", IsEnabled = true },
            new SequenceLinkVerifier(LinkVerifyResult.Valid),
            new Dictionary<string, string>(), new DisabledFeatureManager(true), queue);
        controller.Request.Headers.Cookie = "__Host-Elf-RC=abc12345.abc12345";

        var result = Assert.IsType<ContentResult>(await controller.Forward("abc12345"));

        Assert.Equal(StatusCodes.Status508LoopDetected, result.StatusCode);
        Assert.False(controller.Response.Headers.ContainsKey("X-Elf-Tracking-For"));
        Assert.False(queue.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Forward_WhenQueueIsFull_RedirectsWithoutReplacingPendingRequest()
    {
        var queue = Channel.CreateBounded<LinkTrackingRequest>(1);
        var pending = new LinkTrackingRequest("192.0.2.1", "pending", 2, DateTime.UtcNow);
        Assert.True(queue.Writer.TryWrite(pending));
        var controller = CreateController(
            new LinkEntity { Id = 1, OriginUrl = "https://example.com", IsEnabled = true },
            new SequenceLinkVerifier(LinkVerifyResult.Valid),
            new Dictionary<string, string>(), new DisabledFeatureManager(true), queue);

        var result = await controller.Forward("abc12345").WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.IsType<RedirectResult>(result);
        Assert.True(queue.Reader.TryRead(out var remaining));
        Assert.Same(pending, remaining);
    }

    [Fact]
    public async Task Forward_WhenLinkHasPositiveTtl_CachesLink()
    {
        using var cache = CreateCache();
        var controller = CreateController(
            new LinkEntity
            {
                Id = 1,
                OriginUrl = "https://example.com",
                FwToken = "abc12345",
                IsEnabled = true,
                TTL = 30
            },
            new SequenceLinkVerifier(LinkVerifyResult.Valid),
            new Dictionary<string, string>(),
            cache: cache);

        var result = await controller.Forward("abc12345");

        Assert.IsType<RedirectResult>(result);
        Assert.True(cache.TryGetValue("abc12345", out LinkEntity cachedLink));
        Assert.Equal(1, cachedLink.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Forward_WhenLinkTtlIsNotPositive_DoesNotCacheLink(int? ttl)
    {
        using var cache = CreateCache();
        var controller = CreateController(
            new LinkEntity
            {
                Id = 1,
                OriginUrl = "https://example.com",
                FwToken = "abc12345",
                IsEnabled = true,
                TTL = ttl
            },
            new SequenceLinkVerifier(LinkVerifyResult.Valid),
            new Dictionary<string, string>(),
            cache: cache);

        var result = await controller.Forward("abc12345");

        Assert.IsType<RedirectResult>(result);
        Assert.False(cache.TryGetValue("abc12345", out _));
    }

    private static ForwardController CreateController(
        LinkEntity link,
        ILinkVerifier linkVerifier,
        IReadOnlyDictionary<string, string> configurationValues,
        IFeatureManager featureManager = null,
        Channel<LinkTrackingRequest> queue = null,
        IMemoryCache cache = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configurationValues)
            .Build();

        var controller = new ForwardController(
            NullLogger<ForwardController>.Instance,
            configuration,
            cache ?? CreateCache(),
            linkVerifier,
            new RedirectLoopDetector(Options.Create(new RedirectLoopOptions())),
            featureManager ?? new DisabledFeatureManager(),
            new StaticQueryMediator(link),
            queue ?? Channel.CreateBounded<LinkTrackingRequest>(1));

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext()
        };
        controller.Request.Headers.UserAgent = "test-agent";

        return controller;
    }

    private static MemoryCache CreateCache() => new(new MemoryCacheOptions());

    private sealed class StaticQueryMediator(LinkEntity link) : IQueryMediator
    {
        public Task<TQueryResult> QueryAsync<TQueryResult>(IQuery<TQueryResult> query, QueryMediationSettings settings, CancellationToken cancellationToken = default)
        {
            return Task.FromResult((TQueryResult)(object)link);
        }

        public Task<MediationResult<TQueryResult>> TryQueryAsync<TQueryResult>(
            IQuery<TQueryResult> query,
            QueryMediationSettings settings = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<MediationDecision> EvaluateAsync(
            IQuery query,
            QueryMediationSettings settings = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TQueryResult> StreamAsync<TQueryResult>(IStreamQuery<TQueryResult> query, QueryMediationSettings settings, CancellationToken cancellationToken = default)
        {
            return AsyncEnumerable.Empty<TQueryResult>();
        }
    }

    private sealed class SequenceLinkVerifier(params LinkVerifyResult[] results) : ILinkVerifier
    {
        private int _index;

        public LinkVerifyResult Verify(string url, IUrlHelper urlHelper, HttpRequest currentRequest, bool allowSelfRedirection = false)
        {
            var result = results[Math.Min(_index, results.Length - 1)];
            _index++;
            return result;
        }
    }

    private sealed class DisabledFeatureManager(bool isEnabled = false) : IFeatureManager
    {
        public IAsyncEnumerable<string> GetFeatureNamesAsync() => AsyncEnumerable.Empty<string>();

        public Task<bool> IsEnabledAsync(string feature) => Task.FromResult(isEnabled);

        public Task<bool> IsEnabledAsync<TContext>(string feature, TContext context) => Task.FromResult(isEnabled);
    }
}
