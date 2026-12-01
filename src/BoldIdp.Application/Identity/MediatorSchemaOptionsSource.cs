using BoldIdp.Application.SchemaPackages.Catalog;
using MediatR;

namespace BoldIdp.Application.Identity;

/// <summary>Reads the existing schema catalog (GetSchemaCatalogQuery). Archived packages are excluded.</summary>
public sealed class MediatorSchemaOptionsSource : ISchemaOptionsSource
{
    private readonly IMediator _mediator;

    public MediatorSchemaOptionsSource(IMediator mediator) => _mediator = mediator;

    public async Task<IReadOnlyList<SchemaOption>> ListAsync(CancellationToken cancellationToken = default)
    {
        var catalog = await _mediator.Send(new GetSchemaCatalogQuery(false, false), cancellationToken);
        return catalog.Items
            .Select(i => new SchemaOption(i.Id, i.SchemaName))
            .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
