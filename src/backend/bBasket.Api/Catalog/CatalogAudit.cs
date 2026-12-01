using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace bBasket.Api.Catalog;

/// <summary>
/// Global catalog audit (curator-only, never public): entity, id, action, actor, correlation and a sanitized delta of
/// field names and states. Values of private data never enter the delta; workspaces are never recorded here.
/// </summary>
internal static class CatalogAudit
{
    private static readonly Type[] Tracked =
    [
        typeof(RetailChain), typeof(RetailerLegalEntity), typeof(Store), typeof(Brand), typeof(MerchandiseCategory),
        typeof(MerchandiseProduct), typeof(CommercialProduct), typeof(ProductFormat), typeof(ProductIdentifier),
        typeof(RetailerProductCode), typeof(GlobalReceiptAlias), typeof(NutritionProfile)
    ];

    /// <summary>Adds one audit event per added or modified global record; call right before SaveChanges.</summary>
    public static void Capture(BasketDbContext db, Guid actorId, string correlationId, string source)
    {
        var entries = db.ChangeTracker.Entries().Where(entry =>
            entry.State is EntityState.Added or EntityState.Modified && Array.IndexOf(Tracked, entry.Entity.GetType()) >= 0).ToArray();
        foreach (var entry in entries)
        {
            var added = entry.State == EntityState.Added;
            var delta = new Dictionary<string, object?> { ["source"] = source };
            if (entry.Metadata.FindProperty("Status") is not null) delta["status"] = entry.Property("Status").CurrentValue?.ToString();
            if (!added)
                delta["changed"] = entry.Properties.Where(property => property.IsModified).Select(property => property.Metadata.Name)
                    .Order(StringComparer.Ordinal).ToArray();
            db.CatalogAuditEvents.Add(new CatalogAuditEvent
            {
                Id = Guid.NewGuid(), OccurredAt = DateTimeOffset.UtcNow, EntityType = entry.Entity.GetType().Name,
                EntityId = (Guid)entry.Property("Id").CurrentValue!, Action = added ? "Created" : "Updated", ActorId = actorId,
                CorrelationId = correlationId, DeltaJson = JsonSerializer.Serialize(delta)
            });
        }
    }

    /// <summary>An explicit audit event for actions that are not a row change (approval, rejection, suspension...).</summary>
    public static void Record(BasketDbContext db, string entityType, Guid entityId, string action, Guid? actorId,
        string correlationId, object delta)
        => db.CatalogAuditEvents.Add(new CatalogAuditEvent
        {
            Id = Guid.NewGuid(), OccurredAt = DateTimeOffset.UtcNow, EntityType = entityType, EntityId = entityId, Action = action,
            ActorId = actorId, CorrelationId = correlationId, DeltaJson = JsonSerializer.Serialize(delta)
        });
}
