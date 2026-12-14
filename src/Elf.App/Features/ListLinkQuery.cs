using Elf.App.Models;
using Elf.Data;
using LiteBus.Queries.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Elf.App.Features;

public record ListLinkQuery(int Offset, int Take, string NoteKeyword = null, int[] TagIds = null) :
    IQuery<(List<LinkModel> Links, int TotalRows)>;

public class ListLinkQueryHandler(ElfDbContext dbContext) : IQueryHandler<ListLinkQuery, (List<LinkModel> Links, int TotalRows)>
{
    public async Task<(List<LinkModel> Links, int TotalRows)> HandleAsync(ListLinkQuery request, CancellationToken ct)
    {
        var (offset, take, noteKeyword, tagIds) = request;

        var query = dbContext.Link.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(noteKeyword))
        {
            query = query.Where(l =>
                (l.Note != null && l.Note.Contains(noteKeyword)) ||
                (l.FwToken != null && l.FwToken.Contains(noteKeyword)));
        }

        if (tagIds is not null)
        {
            if (tagIds.Length == 0) return ([], 0);
            query = query.Where(l => l.Tags.Any(t => tagIds.Contains(t.Id)));
        }

        var totalRows = await query.CountAsync(ct);
        if (totalRows == 0) return ([], 0);

        var data = await query
            .OrderByDescending(p => p.UpdateTimeUtc)
            .ThenByDescending(p => p.Id)
            .Skip(offset)
            .Take(take)
            .Select(p => new LinkModel
            {
                Id = p.Id,
                OriginUrl = p.OriginUrl,
                Note = p.Note,
                TTL = p.TTL,
                UpdateTimeUtc = p.UpdateTimeUtc,
                AkaName = p.AkaName,
                FwToken = p.FwToken,
                IsEnabled = p.IsEnabled,
                Tags = p.Tags
                    .Select(t => new TagEntity { Id = t.Id, Name = t.Name })
                    .ToArray(),
                Hits = p.LinkTrackings.Count()
            })
            .ToListAsync(ct);

        return (data, totalRows);
    }
}