using Elf.App.Models;
using Elf.Data;
using Elf.Shared;
using LiteBus.Commands.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Elf.App.Features;

public record CreateLinkCommand(LinkEditModel Payload) : ICommand;

public class CreateLinkCommandHandler(
    ElfDbContext dbContext,
    ILogger<CreateLinkCommandHandler> logger) : ICommandHandler<CreateLinkCommand>
{
    public async Task HandleAsync(CreateLinkCommand request, CancellationToken ct)
    {
        var akaName = await LinkWrite.ValidateAkaAsync(dbContext, request.Payload.AkaName, null, ct);

        var existingLink = await dbContext.Link
            .FirstOrDefaultAsync(p => p.OriginUrl == request.Payload.OriginUrl, ct);

        if (existingLink is not null)
        {
            if (ShortGuidTokenGenerator.IsValidToken(existingLink.FwToken))
            {
                logger.LogInformation("Link already exists for token '{Token}'", existingLink.FwToken);
                return;
            }

            logger.LogError("Invalid token '{Token}' found for existing url '{Url}'",
                existingLink.FwToken, request.Payload.OriginUrl);
        }

        var token = await GenerateUniqueTokenAsync(ct);
        logger.LogInformation("Generated Token '{Token}' for url '{Url}'", token, request.Payload.OriginUrl);

        var link = new LinkEntity { FwToken = token, AkaName = akaName };
        dbContext.Link.Add(link);
        await LinkWrite.SaveAsync(dbContext, link, request.Payload, ct);
    }

    private async Task<string> GenerateUniqueTokenAsync(CancellationToken ct)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var token = ShortGuidTokenGenerator.GenerateToken();
            if (!await dbContext.Link.AnyAsync(p => p.FwToken == token, ct))
                return token;
        }

        throw new InvalidOperationException("Failed to generate unique token after maximum attempts");
    }
}
