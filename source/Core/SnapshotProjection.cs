namespace Meseta.Measurement;
public sealed class SnapshotProjection
{
    private Checkpoint? source,projected;
    // Edits may replace a checkpoint with the same ID and revision. Compare immutable instances.
    public Checkpoint? Get(Checkpoint? next){
        if(!ReferenceEquals(next,source)){projected=next==null?null:IncomeCorrections.Project(next);source=next;}
        return projected;
    }
}
