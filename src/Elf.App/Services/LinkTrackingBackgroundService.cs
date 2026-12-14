using Elf.App.Features;
using LiteBus.Commands.Abstractions;
using System.Threading.Channels;

namespace Elf.App.Services;

public sealed class LinkTrackingBackgroundService(
    Channel<LinkTrackingRequest> queue,
    IServiceScopeFactory scopeFactory,
    ILogger<LinkTrackingBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in queue.Reader.ReadAllAsync(stoppingToken))
        {
            stoppingToken.ThrowIfCancellationRequested();
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var location = await GetLocationAsync(services.GetRequiredService<IIPLocationService>(), request, stoppingToken);
                var mediator = services.GetRequiredService<ICommandMediator>();
                await mediator.SendAsync(new TrackSuccessRedirectionCommand(request, location), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Failed to track request for link {LinkId}", request.LinkId);
            }
        }
    }

    private async Task<IPLocation> GetLocationAsync(IIPLocationService service, LinkTrackingRequest request, CancellationToken ct)
    {
        try
        {
            return await service.GetLocationAsync(request.IpAddress, request.UserAgent, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "IP location lookup failed for link {LinkId}", request.LinkId);
            return null;
        }
    }
}
