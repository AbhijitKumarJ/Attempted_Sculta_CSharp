using System.Text.Json.Serialization;

namespace Sculta.Application.State;

public sealed record SceneSyncStatus(
    [property: JsonPropertyName("rev")] ulong Revision,
    [property: JsonPropertyName("stale_render")] bool StaleRender,
    [property: JsonPropertyName("stale_export")] bool StaleExport,
    [property: JsonPropertyName("last_rendered_rev")] ulong? LastRenderedRevision,
    [property: JsonPropertyName("last_exported_rev")] ulong? LastExportedRevision,
    [property: JsonPropertyName("text")] string Text);
