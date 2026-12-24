using System.Text.Json;
using System.Text.Json.Nodes;
using TRRCMS.Application.Audit;
using TRRCMS.Domain.Entities;

namespace TRRCMS.Infrastructure.Auditing;

/// <summary>
/// Some edits span two records: updating a claim also edits its source relation, and the handler
/// logs both under the claim. Keep those extra fields on the captured entry.
/// </summary>
internal static class AuditSnapshotMerger
{
    public static void AddHandlerChanges(AuditLog log, string? handlerOld, string? handlerNew)
    {
        // Only updates: a whole-record entry already holds every field of the record.
        if (log.OldValues is null || log.NewValues is null || handlerOld is null || handlerNew is null)
            return;

        var oldValues = JsonNode.Parse(log.OldValues)!.AsObject();
        var newValues = JsonNode.Parse(log.NewValues)!.AsObject();

        var extra = AuditChangeBuilder.Build(handlerOld, handlerNew)
            .Where(c => !newValues.ContainsKey(c.Field))
            .ToList();
        if (extra.Count == 0)
            return;

        foreach (var change in extra)
        {
            oldValues[change.Field] = JsonSerializer.SerializeToNode(change.OldValue);
            newValues[change.Field] = JsonSerializer.SerializeToNode(change.NewValue);
        }

        log.SetChanges(
            oldValues.ToJsonString(),
            newValues.ToJsonString(),
            string.Join(", ", newValues.Select(p => p.Key)));
    }
}
