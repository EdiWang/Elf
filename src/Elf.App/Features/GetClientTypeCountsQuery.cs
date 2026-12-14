using Elf.App.Models;
using Elf.Data;
using LiteBus.Queries.Abstractions;
using Microsoft.EntityFrameworkCore;
using UAParser;

namespace Elf.App.Features;

public record GetClientTypeCountsQuery(DateRangeRequest Request, int TopTypes, int? LinkId = null) : IQuery<List<ClientTypeCount>>;

public class GetClientTypeCountsQueryHandler(ElfDbContext dbContext) : IQueryHandler<GetClientTypeCountsQuery, List<ClientTypeCount>>
{
    public async Task<List<ClientTypeCount>> HandleAsync(GetClientTypeCountsQuery request, CancellationToken ct)
    {
        var uaParser = Parser.GetDefault();
        var startDateUtc = request.Request.StartDateInclusiveUtc;
        var endDateUtc = request.Request.EndDateExclusiveUtc;

        string GetClientTypeName(string userAgent)
        {
            if (string.IsNullOrWhiteSpace(userAgent)) return "N/A";

            var c = uaParser.Parse(userAgent);
            return $"{c.OS.Family}-{c.UA.Family}";
        }

        var tracking = dbContext.LinkTracking
            .AsNoTracking()
            .Where(p =>
                p.RequestTimeUtc >= startDateUtc &&
                p.RequestTimeUtc < endDateUtc);

        if (request.LinkId is int linkId)
            tracking = tracking.Where(p => p.LinkId == linkId);

        IQueryable<UserAgentCount> query = tracking
            .GroupBy(p => p.UserAgent)
            .Select(p => new UserAgentCount
            {
                RequestCount = p.Count(),
                UserAgent = p.Key
            })
            .OrderByDescending(p => p.RequestCount);

        if (request.TopTypes > 0)
        {
            query = query.Take(Math.Max(request.TopTypes * 20, 100));
        }

        var userAgents = await query.ToListAsync(ct);
        var types = userAgents.GroupBy(d => GetClientTypeName(d.UserAgent))
            .Select(g => new ClientTypeCount
            {
                ClientTypeName = g.Key,
                Count = g.Sum(p => p.RequestCount)
            });

        if (request.TopTypes > 0)
            types = types.OrderByDescending(p => p.Count).Take(request.TopTypes);

        return types.ToList();
    }
}
