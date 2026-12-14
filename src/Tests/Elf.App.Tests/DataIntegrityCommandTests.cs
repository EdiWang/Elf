using Elf.App.Features;
using Elf.App.Models;
using Elf.Data;
using Elf.TokenGenerator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elf.App.Tests;

public class DataIntegrityCommandTests
{
    [Fact]
    public async Task CreateLink_WhenAkaNameAlreadyExists_ThrowsDuplicateResourceException()
    {
        await using var dbContext = CreateDbContext();
        await SeedLinkAsync(dbContext, id: 1, fwToken: "abc12345", akaName: "docs");

        var handler = new CreateLinkCommandHandler(
            dbContext,
            new FixedTokenGenerator("def67890"),
            NullLogger<CreateLinkCommandHandler>.Instance);

        var command = new CreateLinkCommand(new LinkEditModel
        {
            OriginUrl = "https://example.com/new",
            AkaName = "docs",
            IsEnabled = true,
            TTL = 0
        });

        await Assert.ThrowsAsync<DuplicateResourceException>(() =>
            handler.HandleAsync(command, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EditLink_WhenAkaNameAlreadyExistsOnAnotherLink_ThrowsDuplicateResourceException()
    {
        await using var dbContext = CreateDbContext();
        await SeedLinkAsync(dbContext, id: 1, fwToken: "abc12345", akaName: "docs");
        await SeedLinkAsync(dbContext, id: 2, fwToken: "def67890", akaName: "blog");

        var handler = new EditLinkCommandHandler(dbContext);
        var command = new EditLinkCommand(2, new LinkEditModel
        {
            OriginUrl = "https://example.com/blog",
            AkaName = "docs",
            IsEnabled = true,
            TTL = 0,
            Tags = []
        });

        await Assert.ThrowsAsync<DuplicateResourceException>(() =>
            handler.HandleAsync(command, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateTag_WhenNameAlreadyExists_ThrowsDuplicateResourceException()
    {
        await using var dbContext = CreateDbContext();
        dbContext.Tag.AddRange(
            new TagEntity { Id = 1, Name = "docs" },
            new TagEntity { Id = 2, Name = "blog" });
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        var handler = new UpdateTagCommandHandler(dbContext);
        var command = new UpdateTagCommand(2, new UpdateTagRequest { Name = " docs " });

        await Assert.ThrowsAsync<DuplicateResourceException>(() =>
            handler.HandleAsync(command, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CreateTag_WhenNameDiffersOnlyByWhitespace_DoesNotCreateDuplicate()
    {
        await using var dbContext = CreateDbContext();
        dbContext.Tag.Add(new TagEntity { Id = 1, Name = "docs" });
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        var handler = new CreateTagCommandHandler(dbContext);

        await handler.HandleAsync(new CreateTagCommand(" docs "), TestContext.Current.CancellationToken);

        Assert.Equal(1, await dbContext.Tag.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CreateTag_NormalizesNameToLowercase()
    {
        await using var dbContext = CreateDbContext();
        var handler = new CreateTagCommandHandler(dbContext);

        await handler.HandleAsync(new CreateTagCommand(" DOCS "), TestContext.Current.CancellationToken);

        var tag = Assert.Single(await dbContext.Tag.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal("docs", tag.Name);
    }

    [Fact]
    public async Task CreateLink_SavesNewAndExistingTagsTogether()
    {
        await using var dbContext = CreateDbContext();
        var ct = TestContext.Current.CancellationToken;
        dbContext.Tag.Add(new TagEntity { Name = "docs" });
        await dbContext.SaveChangesAsync(ct);
        dbContext.ChangeTracker.Clear();

        var saves = 0;
        dbContext.SavingChanges += (_, _) => saves++;
        var handler = new CreateLinkCommandHandler(dbContext, new FixedTokenGenerator("abc12345"),
            NullLogger<CreateLinkCommandHandler>.Instance);
        await handler.HandleAsync(new CreateLinkCommand(new LinkEditModel
        {
            OriginUrl = "https://example.com/docs",
            AkaName = " docs ",
            Tags = [" DOCS ", "docs", "Blog", " "]
        }), ct);

        Assert.Equal(1, saves);
        dbContext.ChangeTracker.Clear();
        var link = await dbContext.Link.Include(l => l.Tags).SingleAsync(ct);
        Assert.Equal("docs", link.AkaName);
        Assert.Equal(["blog", "docs"], link.Tags.Select(t => t.Name).Order());
        Assert.Equal(2, await dbContext.Tag.CountAsync(ct));
    }

    [Fact]
    public async Task EditLink_ReplacesTagsInOneSaveAndKeepsUnrelatedTags()
    {
        await using var dbContext = CreateDbContext();
        await SeedLinkAsync(dbContext, id: 1, fwToken: "abc12345", akaName: "docs");
        var ct = TestContext.Current.CancellationToken;
        var link = await dbContext.Link.SingleAsync(ct);
        link.Tags.Add(new TagEntity { Name = "docs" });
        link.Tags.Add(new TagEntity { Name = "old" });
        await dbContext.SaveChangesAsync(ct);
        dbContext.ChangeTracker.Clear();

        var saves = 0;
        dbContext.SavingChanges += (_, _) => saves++;
        var handler = new EditLinkCommandHandler(dbContext);

        var token = await handler.HandleAsync(new EditLinkCommand(1, new LinkEditModel
        {
            OriginUrl = "https://example.com/docs",
            AkaName = "docs",
            IsEnabled = true,
            Tags = [" DOCS ", "docs", "Blog"]
        }), TestContext.Current.CancellationToken);

        Assert.Equal("abc12345", token);
        Assert.Equal(1, saves);
        dbContext.ChangeTracker.Clear();
        var updated = await dbContext.Link.Include(l => l.Tags).SingleAsync(ct);
        Assert.Equal(["blog", "docs"], updated.Tags.Select(t => t.Name).Order());
        Assert.Equal(3, await dbContext.Tag.CountAsync(ct));
    }

    [Fact]
    public async Task EditLink_WhenTagAssignmentFails_DoesNotPersistPartialChanges()
    {
        await using var dbContext = CreateDbContext();
        var ct = TestContext.Current.CancellationToken;
        dbContext.Link.Add(new LinkEntity
        {
            Id = 1,
            OriginUrl = "https://example.com/original",
            AkaName = "docs",
            Tags = [new TagEntity { Name = "old" }]
        });
        await dbContext.SaveChangesAsync(ct);
        dbContext.ChangeTracker.Clear();

        dbContext.SavingChanges += (_, _) =>
        {
            if (dbContext.ChangeTracker.Entries<LinkTagEntity>().Any(e => e.State == EntityState.Added))
                throw new DbUpdateException("Simulated tag assignment failure.");
        };

        var handler = new EditLinkCommandHandler(dbContext);
        var command = new EditLinkCommand(1, new LinkEditModel
        {
            OriginUrl = "https://example.com/changed",
            Tags = ["new"]
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => handler.HandleAsync(command, ct));

        dbContext.ChangeTracker.Clear();
        var link = await dbContext.Link.Include(l => l.Tags).SingleAsync(ct);
        Assert.Equal("https://example.com/original", link.OriginUrl);
        Assert.Equal("docs", link.AkaName);
        Assert.Equal("old", Assert.Single(link.Tags).Name);
        Assert.Equal(1, await dbContext.Tag.CountAsync(ct));
    }

    [Fact]
    public async Task CreateLink_WhenAkaNameHasInvalidFormat_ThrowsValidationException()
    {
        await using var dbContext = CreateDbContext();
        var handler = new CreateLinkCommandHandler(
            dbContext,
            new FixedTokenGenerator("abc12345"),
            NullLogger<CreateLinkCommandHandler>.Instance);

        var command = new CreateLinkCommand(new LinkEditModel
        {
            OriginUrl = "https://example.com/new",
            AkaName = "Docs-",
            IsEnabled = true
        });

        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() =>
            handler.HandleAsync(command, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeleteLink_RemovesLinkAndClearsTagRelationship()
    {
        await using var dbContext = CreateDbContext();
        var tag = new TagEntity { Id = 1, Name = "docs" };
        var link = new LinkEntity
        {
            Id = 1,
            OriginUrl = "https://example.com/docs",
            FwToken = "abc12345",
            AkaName = "docs",
            IsEnabled = true,
            UpdateTimeUtc = DateTime.UtcNow
        };
        link.Tags.Add(tag);
        dbContext.Link.Add(link);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        dbContext.ChangeTracker.Clear();
        var handler = new DeleteLinkCommandHandler(dbContext);

        var deleted = await handler.HandleAsync(new DeleteLinkCommand(1), TestContext.Current.CancellationToken);

        Assert.Equal("abc12345", deleted.Token);
        dbContext.ChangeTracker.Clear();
        Assert.Empty(await dbContext.LinkTag.ToListAsync(TestContext.Current.CancellationToken));

        Assert.Empty(await dbContext.Link.ToListAsync(TestContext.Current.CancellationToken));
        var remainingTag = Assert.Single(await dbContext.Tag.Include(t => t.Links).ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal("docs", remainingTag.Name);
        Assert.Empty(remainingTag.Links);
    }

    [Fact]
    public async Task DeleteLink_WhenLinkDoesNotExist_ReturnsNull()
    {
        await using var dbContext = CreateDbContext();
        var handler = new DeleteLinkCommandHandler(dbContext);

        var deleted = await handler.HandleAsync(new DeleteLinkCommand(404), TestContext.Current.CancellationToken);
        Assert.Null(deleted);

        Assert.Empty(await dbContext.Link.ToListAsync(TestContext.Current.CancellationToken));
    }

    private static async Task SeedLinkAsync(ElfDbContext dbContext, int id, string fwToken, string akaName)
    {
        dbContext.Link.Add(new LinkEntity
        {
            Id = id,
            OriginUrl = $"https://example.com/{id}",
            FwToken = fwToken,
            AkaName = akaName,
            IsEnabled = true,
            UpdateTimeUtc = DateTime.UtcNow
        });
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static ElfDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ElfDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new ElfDbContext(options);
    }

    private sealed class FixedTokenGenerator(string token) : ITokenGenerator
    {
        public string GenerateToken() => token;

        public bool TryParseToken(string input, out string parsedToken)
        {
            parsedToken = input;
            return !string.IsNullOrWhiteSpace(input);
        }
    }
}
