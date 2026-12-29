using System;
using System.Collections.Generic;
namespace Meseta.Measurement;

// Retain discontinuities only. Group attribution can then use backdated burst starts
// and the latest linked notification, including one confirmed after the burst ended.
public sealed class EncoreContinuity
{
    private const long TwoSeconds = 2_000_000_000;
    private readonly SortedSet<long> breaks = new();
    private long? lastCapture, firstInvalid;
    private bool marked;
    public void Break(long at) => breaks.Add(at);
    public void Capture(long at, bool valid)
    {
        if (lastCapture.HasValue && at <= lastCapture.Value) return;
        if (at - lastCapture >= TwoSeconds) Break(lastCapture!.Value + TwoSeconds);
        if (!valid) firstInvalid ??= at;
        if (!marked && at - firstInvalid >= TwoSeconds)
        {
            Break(firstInvalid!.Value + TwoSeconds);
            marked = true;
        }
        if (valid) { firstInvalid = null; marked = false; }
        lastCapture = at;
    }
    // A notification for a continuous next normal start closes a group. Time alone never does.
    public BurstRecord[] Assign(BurstRecord[] rows,long? observedThrough=null,long encoreWindow=0)
    {
        int? root = null;
        int rootIndex = -1;
        bool occurred = false;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            bool continuous = i > 0 && row.Start > rows[i-1].Start &&
                breaks.GetViewBetween(rows[i-1].Start + 1, row.Start).Count == 0;
            if (!continuous) { root = null; rootIndex = -1; }
            string attribute = row.Attributes.EncoreConflict ? "unknown" : row.Attributes.Encore;
            if (attribute == "no")
            {
                if (rootIndex >= 0 && !occurred)
                    rows[rootIndex] = rows[rootIndex] with { GroupEncore = "no" };
                root = row.Id; rootIndex = i; occurred = false;
                rows[i] = row with { GroupId = root, GroupEncore = "unknown" };
            }
            else if (attribute == "yes")
            {
                rows[i] = row with { GroupId = root, PreviousBurst = continuous ? rows[i-1].Id : null };
                if (rootIndex >= 0)
                {
                    occurred = true;
                    rows[rootIndex] = rows[rootIndex] with { GroupEncore = "yes" };
                }
            }
            else { root = null; rootIndex = -1; }
        }
        return rows;
    }
}
