using Elf.App.Features;
using Elf.App.Services;
using Elf.Data;
using LiteBus.Commands;
using LiteBus.Extensions.Microsoft.DependencyInjection;
using LiteBus.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Threading.Channels;

namespace Elf.App.Tests;

public class LinkTrackingBackgroundServiceTests
{
    [Fact]
    public async Task Worker_HandlesLocationAndSaveFailuresSeparatelyAndContinuesInFreshScopes()
    {
        var ct = TestContext.Current.CancellationToken;
        var location = new Mock<IIPLocationService>();
        location.SetupSequence(s => s.GetLocationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException())
            .ReturnsAsync(new IPLocation { City = "Paris" })
            .ReturnsAsync(new IPLocation { City = "Taipei" });

        var services = new ServiceCollection();
        services.AddSingleton(location.Object);
        var database = Guid.NewGuid().ToString();
        var attempts = new List<int>();
        services.AddScoped(_ =>
        {
            var db = new ElfDbContext(new DbContextOptionsBuilder<ElfDbContext>().UseInMemoryDatabase(database).Options);
            db.SavingChanges += (_, _) =>
            {
                var linkId = db.ChangeTracker.Entries<LinkTrackingEntity>().Single().Entity.LinkId;
                attempts.Add(linkId);
                if (linkId == 2) throw new DbUpdateException("Simulated write failure");
            };
            return db;
        });
        services.AddLiteBus(bus =>
        {
            bus.AddMessaging(_ => { });
            bus.AddCommands(module => module.RegisterFromAssembly(typeof(TrackSuccessRedirectionCommand).Assembly));
        });
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var queue = Channel.CreateBounded<LinkTrackingRequest>(3);
        var timestamp = new DateTime(2026, 5, 31, 23, 59, 59, DateTimeKind.Utc);
        for (var id = 1; id <= 3; id++)
            Assert.True(queue.Writer.TryWrite(new LinkTrackingRequest("192.0.2.1", "agent", id, timestamp)));
        queue.Writer.Complete();

        using var worker = new LinkTrackingBackgroundService(queue, provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<LinkTrackingBackgroundService>.Instance);
        await worker.StartAsync(ct);
        await worker.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal([1, 2, 3], attempts);
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ElfDbContext>();
        var rows = await context.LinkTracking.OrderBy(r => r.LinkId).ToListAsync(ct);
        Assert.Equal([1, 3], rows.Select(r => r.LinkId));
        Assert.Null(rows[0].IPCity);
        Assert.Equal("Taipei", rows[1].IPCity);
        Assert.All(rows, row => Assert.Equal(timestamp, row.RequestTimeUtc));
    }
}
