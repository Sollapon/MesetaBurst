using Meseta.Measurement;
namespace MesetaOverlayProbe;
// WGC acquisition times are in 100 ns units on the same counter as Stopwatch.
internal sealed record SessionClock(long UtcNs,long Counter100ns)
{
    internal static long Counter(TimeProvider time)=>
        (long)((Int128)time.GetTimestamp()*TimeSpan.TicksPerSecond/time.TimestampFrequency);
    internal static SessionClock Sample(TimeProvider time)=>
        new((time.GetUtcNow().UtcTicks-DateTime.UnixEpoch.Ticks)*100,Counter(time));
    internal long At(long counter100ns)=>UtcNs+(counter100ns-Counter100ns)*100;
}
internal sealed class StartRequest
{
    int state;
    internal void Cancel()=>Interlocked.CompareExchange(ref state,2,0);
    internal bool Claim()=>Interlocked.CompareExchange(ref state,1,0)==0;
}
internal sealed class FinalSave
{
    public Checkpoint? Body {get;private set;}
    public Checkpoint Seal(Func<Checkpoint> collect)=>Body??=collect();
    public void Commit(Action<Checkpoint> save)=>save(Body??throw new InvalidOperationException());
}
