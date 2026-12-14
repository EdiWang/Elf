using Elf.App.Features;
using Elf.App.Models;
using Elf.Data;
using Microsoft.EntityFrameworkCore;

namespace Elf.App.Tests;

public class ReportAndListQueryTests
{
    [Fact]
    public async Task ListLinkQuery_ReturnsHitsAndTagsWithoutLoadingFullTrackingRows()
    {
        await using var dbContext = CreateDbContext();
        var tag = new TagEntity { Id = 1, Name = "docs" };
        var link = new LinkEntity
        {
            Id = 1,
            OriginUrl = "https://example.com/docs",
            FwToken = "abc12345",
            Note = "Docs",
            IsEnabled = true,
            UpdateTimeUtc = new DateTime(2026, 5, 31, 12, 0, 0, DateTimeKind.Utc),
            Tags = [tag],
            LinkTrackings =
            [
                CreateTracking(1, 1, new DateTime(2026, 5, 31, 12, 1, 0, DateTimeKind.Utc)),
                CreateTracking(2, 1, new DateTime(2026, 5, 31, 12, 2, 0, DateTimeKind.Utc))
            ]
        };

        dbContext.Link.Add(link);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        dbContext.ChangeTracker.Clear();

        var handler = new ListLinkQueryHandler(dbContext);

        var (links, totalRows) = await handler.HandleAsync(new ListLinkQuery(0, 10), TestContext.Current.CancellationToken);

        Assert.Equal(1, totalRows);
        var result = Assert.Single(links);
        Assert.Equal(2, result.Hits);
        var resultTag = Assert.Single(result.Tags);
        Assert.Equal("docs", resultTag.Name);

        dbContext.Link.Add(new LinkEntity { Id = 2, FwToken = "def45678" });
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        var (filtered, count) = await handler.HandleAsync(
            new ListLinkQuery(0, 10, TagIds: [99, tag.Id]), TestContext.Current.CancellationToken);

        Assert.Equal(1, count);
        var match = Assert.Single(filtered);
        Assert.Equal(result.Id, match.Id);
        Assert.Equal(result.Hits, match.Hits);
        Assert.Equal("docs", Assert.Single(match.Tags).Name);

        var (empty, emptyCount) = await handler.HandleAsync(
            new ListLinkQuery(0, 10, TagIds: []), TestContext.Current.CancellationToken);
        Assert.Empty(empty);
        Assert.Equal(0, emptyCount);
    }

    [Fact]
    public async Task GetLinkTrackingDateCount_IncludesFullEndDateAndExcludesNextDay()
    {
        await using var dbContext = CreateDbContext();
        await SeedDateRangeTrackingAsync(dbContext);
        var handler = new GetLinkTrackingDateCountQueryHandler(dbContext);

        var result = await handler.HandleAsync(new GetLinkTrackingDateCountQuery(CreateSingleDayRange()), TestContext.Current.CancellationToken);

        var day = Assert.Single(result);
        Assert.Equal(new DateTime(2026, 5, 31), day.TrackingDateUtc);
        Assert.Equal(2, day.RequestCount);
    }

    [Fact]
    public async Task GetMostRequestedLinkCount_IncludesFullEndDateAndExcludesNextDay()
    {
        await using var dbContext = CreateDbContext();
        await SeedDateRangeTrackingAsync(dbContext);
        var handler = new GetMostRequestedLinkCountQueryHandler(dbContext);

        var result = await handler.HandleAsync(new GetMostRequestedLinkCountQuery(CreateSingleDayRange()), TestContext.Current.CancellationToken);

        var linkCount = Assert.Single(result);
        Assert.Equal("abc12345", linkCount.FwToken);
        Assert.Equal(2, linkCount.RequestCount);
    }

    [Fact]
    public async Task GetClientTypeCounts_IncludesFullEndDateAndExcludesNextDay()
    {
        await using var dbContext = CreateDbContext();
        await SeedDateRangeTrackingAsync(dbContext);
        var handler = new GetClientTypeCountsQueryHandler(dbContext);

        var result = await handler.HandleAsync(new GetClientTypeCountsQuery(CreateSingleDayRange(), TopTypes: 5), TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Sum(p => p.Count));
    }

    [Theory]
    [InlineData(null, 3)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    public async Task ReportQueries_FilterByLinkBeforeGrouping(int? linkId, int expectedCount)
    {
        await using var dbContext = CreateDbContext();
        await SeedDateRangeTrackingAsync(dbContext);
        var range = CreateSingleDayRange();
        var ct = TestContext.Current.CancellationToken;
        dbContext.Link.Add(new LinkEntity
        {
            Id = 2,
            FwToken = "def45678",
            LinkTrackings = [CreateTracking(4, 2, range.StartDateUtc)]
        });
        await dbContext.SaveChangesAsync(ct);

        var days = await new GetLinkTrackingDateCountQueryHandler(dbContext)
            .HandleAsync(new GetLinkTrackingDateCountQuery(range, linkId), ct);
        var types = await new GetClientTypeCountsQueryHandler(dbContext)
            .HandleAsync(new GetClientTypeCountsQuery(range, 5, linkId), ct);

        Assert.Equal(expectedCount, days.Sum(day => day.RequestCount));
        Assert.Equal(expectedCount, types.Sum(type => type.Count));
    }

    private static async Task SeedDateRangeTrackingAsync(ElfDbContext dbContext)
    {
        dbContext.Link.Add(new LinkEntity
        {
            Id = 1,
            OriginUrl = "https://example.com/docs",
            FwToken = "abc12345",
            Note = "Docs",
            IsEnabled = true,
            UpdateTimeUtc = new DateTime(2026, 5, 31, 12, 0, 0, DateTimeKind.Utc),
            LinkTrackings =
            [
                CreateTracking(1, 1, new DateTime(2026, 5, 31, 0, 0, 0, DateTimeKind.Utc)),
                CreateTracking(2, 1, new DateTime(2026, 5, 31, 23, 59, 59, DateTimeKind.Utc)),
                CreateTracking(3, 1, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc))
            ]
        });

        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        dbContext.ChangeTracker.Clear();
    }

    private static DateRangeRequest CreateSingleDayRange() => new()
    {
        StartDateUtc = new DateTime(2026, 5, 31, 0, 0, 0, DateTimeKind.Utc),
        EndDateUtc = new DateTime(2026, 5, 31, 0, 0, 0, DateTimeKind.Utc)
    };

    private static LinkTrackingEntity CreateTracking(int id, int linkId, DateTime requestTimeUtc) => new()
    {
        Id = new Guid($"00000000-0000-0000-0000-{id:000000000000}"),
        LinkId = linkId,
        RequestTimeUtc = requestTimeUtc,
        UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/125.0 Safari/537.36",
        IpAddress = "203.0.113.10"
    };

    private static ElfDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ElfDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new ElfDbContext(options);
    }
}
