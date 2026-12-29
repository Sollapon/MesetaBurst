using System.Collections.Generic;

namespace Meseta.Measurement;

// One token per interruption. Even two gaps with identical timestamps may
// belong to different readers and must be resolved independently.
internal sealed class ReadGap(long from, ReadBatch missingAt)
{
    internal long From { get; } = from;
    internal ReadBatch MissingAt { get; } = missingAt;
}

// Track the readers supplying the latest recorded second for this target.
// Input order within a second is immaterial. A later second replaces the set,
// so an old, inactive file cannot keep interrupting the comparison.
internal sealed class PriceContinuity
{
    private readonly HashSet<ActionLogReader> current = [];
    private readonly HashSet<ActionLogReader> incoming = [];
    private readonly HashSet<ReadGap> waiting = [];
    private bool replace, broken, idleInterruption;

    internal bool OnlyIdleFaults { private get; set; }

    internal void Supplied(ActionLogReader reader, bool newGroup)
    {
        if (newGroup)
        {
            incoming.Clear();
            replace = true;
        }
        incoming.Add(reader);
    }

    internal void Missing(ActionLogReader reader, ReadGap gap)
    {
        if (current.Contains(reader)) waiting.Add(gap);
    }

    internal void Recovered(ReadGap gap) => waiting.Remove(gap);

    internal void Broken(ReadGap gap)
    {
        if (waiting.Contains(gap)) broken = true;
    }

    private bool ReadThrough(ReadBatch? batch)
    {
        if (batch == null || current.Count == 0) return false;
        foreach (var reader in current)
            if (!reader.ReadIn(batch)) return false;
        return true;
    }

    internal bool Finish(ReadBatch? batch, bool readable, bool damaged)
    {
        // A quiet sibling can hide yesterday's readable log at midnight.
        // Preserve its history only while the supplying logs remain intact.
        idleInterruption = !readable && (OnlyIdleFaults || idleInterruption && !damaged)
            && ReadThrough(batch);
        bool cut = (!readable && !idleInterruption) || (damaged && !OnlyIdleFaults)
            || broken || (waiting.Count != 0 && incoming.Count != 0);
        if (cut) waiting.Clear();

        // Decide the cut against the previous group before publishing this one.
        if (replace) current.Clear();
        foreach (var reader in incoming) current.Add(reader);
        incoming.Clear();
        replace = broken = OnlyIdleFaults = false;
        return cut;
    }
}
