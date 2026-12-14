using Elf.App.Models;
using Elf.Data;
using Elf.Shared;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace Elf.App.Features;

internal static class LinkWrite
{
    public static async Task<string> ValidateAkaAsync(ElfDbContext db, string akaName, int? linkId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(akaName)) return null;

        akaName = akaName.Trim();
        if (!IdentifierRules.IsValidAkaName(akaName))
            throw new ValidationException("Aka can only contain lowercase letters, numbers, and hyphens, and cannot start or end with a hyphen.");

        if (await db.Link.AnyAsync(l => l.AkaName == akaName && l.Id != linkId, ct))
            throw new DuplicateResourceException($"Aka '{akaName}' is already used by another link.");

        return akaName;
    }

    public static async Task SaveAsync(ElfDbContext db, LinkEntity link, LinkEditModel payload, CancellationToken ct)
    {
        link.OriginUrl = payload.OriginUrl;
        link.Note = payload.Note;
        link.IsEnabled = payload.IsEnabled;
        link.TTL = payload.TTL;
        link.UpdateTimeUtc = DateTime.UtcNow;

        var names = (payload.Tags ?? [])
            .Select(IdentifierRules.NormalizeTagName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct()
            .ToArray();

        link.Tags.Clear();
        if (names.Length > 0)
        {
            var existing = await db.Tag.Where(t => names.Contains(t.Name)).ToDictionaryAsync(t => t.Name, ct);
            foreach (var name in names)
                link.Tags.Add(existing.TryGetValue(name, out var tag) ? tag : new TagEntity { Name = name });
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueConstraintViolation())
        {
            throw new DuplicateResourceException("The link token, aka name, or tag already exists.");
        }
    }
}
