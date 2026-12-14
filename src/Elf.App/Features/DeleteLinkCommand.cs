using Elf.Data;
using LiteBus.Commands.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Elf.App.Features;

public record DeleteLinkCommand(int Id) : ICommand<DeletedLink>;

public record DeletedLink(string Token);

public class DeleteLinkCommandHandler(ElfDbContext dbContext) : ICommandHandler<DeleteLinkCommand, DeletedLink>
{
    public async Task<DeletedLink> HandleAsync(DeleteLinkCommand request, CancellationToken ct)
    {
        var link = await dbContext.Link
            .Include(l => l.Tags)
            .FirstOrDefaultAsync(l => l.Id == request.Id, ct);

        if (link is null) return null;

        dbContext.Link.Remove(link);
        await dbContext.SaveChangesAsync(ct);
        return new DeletedLink(link.FwToken);
    }
}
