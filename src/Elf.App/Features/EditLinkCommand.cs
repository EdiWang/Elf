using Elf.App.Models;
using Elf.Data;
using LiteBus.Commands.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Elf.App.Features;

public record EditLinkCommand(int Id, LinkEditModel Payload) : ICommand<string>;

public class EditLinkCommandHandler(ElfDbContext dbContext) : ICommandHandler<EditLinkCommand, string>
{
    public async Task<string> HandleAsync(EditLinkCommand request, CancellationToken ct)
    {
        var (id, payload) = request;

        var link = await dbContext.Link
            .Include(l => l.Tags)
            .FirstOrDefaultAsync(l => l.Id == id, ct);

        if (link is null) return null;

        link.AkaName = await LinkWrite.ValidateAkaAsync(dbContext, payload.AkaName, id, ct);
        await LinkWrite.SaveAsync(dbContext, link, payload, ct);
        return link.FwToken;
    }
}
