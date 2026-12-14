using Elf.App.Auth;
using Elf.App.Features;
using Elf.App.Models;
using Elf.Shared;
using Elf.Shared.Models;
using LiteBus.Commands.Abstractions;
using LiteBus.Queries.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.FeatureManagement;
using System.ComponentModel.DataAnnotations;

namespace Elf.App.Controllers;

[ApiController]
[Authorize(Policy = ElfAuthorizationPolicies.Admin)]
[Route("api/[controller]")]
public class LinkController(
        ILinkVerifier linkVerifier,
        IMemoryCache cache,
        IFeatureManager featureManager,
        ICommandMediator commandMediator,
        IQueryMediator queryMediator) : ControllerBase
{
    [HttpPost("create")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Create(LinkEditModel model) => SaveLinkAsync(model);

    [HttpPut("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Edit(int id, LinkEditModel model) => SaveLinkAsync(model, id);

    private async Task<IActionResult> SaveLinkAsync(LinkEditModel model, int? id = null)
    {
        var allowSelf = await featureManager.IsEnabledAsync(nameof(FeatureFlags.AllowSelfRedirection));
        switch (linkVerifier.Verify(model.OriginUrl, Url, Request, allowSelf))
        {
            case LinkVerifyResult.InvalidFormat:
                return BadRequest(id.HasValue ? "Invalid URL." : "Not a valid URL.");
            case LinkVerifyResult.InvalidLocal:
                return BadRequest("Can not use local URL.");
            case LinkVerifyResult.InvalidSelfReference:
                return BadRequest(id.HasValue ? "Can not use url from this site." : "Can not use url pointing to this site.");
        }

        try
        {
            if (id is int linkId)
            {
                var token = await commandMediator.SendAsync(new EditLinkCommand(linkId, model));
                if (token is not null) cache.Remove(token);
            }
            else
            {
                await commandMediator.SendAsync(new CreateLinkCommand(model));
            }
        }
        catch (ValidationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (DuplicateResourceException ex)
        {
            return Conflict(ex.Message);
        }

        return NoContent();
    }

    [HttpPut("{id:int}/enable")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetEnable(int id, bool isEnabled)
    {
        var token = await commandMediator.SendAsync(new SetEnableCommand(id, isEnabled));
        if (token is not null) cache.Remove(token);
        return NoContent();
    }

    [HttpGet("list")]
    [ProducesResponseType<PagedLinkResult>(StatusCodes.Status200OK)]
    public Task<IActionResult> List(
        string term,
        [Range(1, int.MaxValue)] int take,
        [Range(0, int.MaxValue)] int offset)
    {
        return ListAsync(new ListLinkQuery(offset, take, term));
    }

    [HttpPost("list/tags")]
    [ProducesResponseType<PagedLinkResult>(StatusCodes.Status200OK)]
    public Task<IActionResult> ListByTags(ListByTagsRequest request)
    {
        return ListAsync(new ListLinkQuery(request.Offset, request.Take, TagIds: request.TagIds));
    }

    private async Task<IActionResult> ListAsync(ListLinkQuery request)
    {
        var (links, totalRows) = await queryMediator.QueryAsync(request);

        var result = new PagedLinkResult
        {
            Links = links,
            TotalRows = totalRows,
            PageSize = request.Take
        };

        return Ok(result);
    }

    [HttpGet("{id:int}")]
    [ProducesResponseType<LinkEditModel>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(int id)
    {
        var link = await queryMediator.QueryAsync(new GetLinkQuery(id));
        if (link is null) return NotFound();

        return Ok(new LinkEditModel
        {
            OriginUrl = link.OriginUrl,
            Note = link.Note,
            AkaName = link.AkaName,
            IsEnabled = link.IsEnabled,
            TTL = link.TTL ?? 0,
            Tags = link.Tags.Select(tag => tag.Name).ToArray()
        });
    }

    [HttpDelete("{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(int id)
    {
        var deleted = await commandMediator.SendAsync(new DeleteLinkCommand(id));
        if (deleted is null) return NotFound();

        if (deleted.Token is not null) cache.Remove(deleted.Token);
        return Ok();
    }
}
