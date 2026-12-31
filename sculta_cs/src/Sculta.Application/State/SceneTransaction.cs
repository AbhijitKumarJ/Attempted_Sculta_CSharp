using System.Collections.Immutable;

namespace Sculta.Application.State;

/// <summary>
/// ACID savepoint captured before a script evaluation. It also snapshots the
/// checkpoint map and undo stack so a failed evaluation cannot leak script-local
/// state into the session.
/// </summary>
public sealed record SceneTransaction(
    SceneSnapshot PreSnapshot,
    ulong PreRevision,
    ImmutableSortedDictionary<string, SceneSnapshot> SavedCheckpoints,
    ImmutableArray<SceneSnapshot> SavedUndoHistory);
