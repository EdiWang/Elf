using Elf.App.Models;
using Elf.Data;
using LiteBus.Queries.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Elf.App.Features;

public record GetLinkTrackingDateCountQuery(DateRangeRequest Request, int? LinkId = null) : IQuery<List<LinkTrackingDateCount>>;

public class GetLinkTrackingDateCountQueryHandler(ElfDbContext dbContext) :
        IQueryHandler<GetLinkTrackingDateCountQuery, List<LinkTrackingDateCount>>
{
    public async Task<List<LinkTrackingDateCount>> HandleAsync(GetLinkTrackingDateCountQuery request, CancellationToken ct)
    {
        var startDateUtc = request.Request.StartDateInclusiveUtc;
        var endDateUtc = request.Request.EndDateExclusiveUtc;

        var query = dbContext.LinkTracking
            .AsNoTracking()
            .Where(lt =>
                lt.RequestTimeUtc >= startDateUtc &&
                lt.RequestTimeUtc < endDateUtc);

        if (request.LinkId is int linkId)
            query = query.Where(lt => lt.LinkId == linkId);

        return await query
            .GroupBy(lt => lt.RequestTimeUtc.Date)
            .Select(g => new LinkTrackingDateCount
            {
                TrackingDateUtc = g.Key,
                RequestCount = g.Count()
            })
            .OrderBy(g => g.TrackingDateUtc)
            .ToListAsync(ct);
    }
}