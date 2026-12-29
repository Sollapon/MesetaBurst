namespace Meseta.Measurement;

/// Use with previously confirmed notices only. Time measurements are nanoseconds.
/// Each notice family pools its regular and F presentation.
internal static class Continuity
{
    public static bool Join(long firstHit, long lastHit, long lastInput, long now,
        bool sameFamily, bool extended, bool crossedBoundary)
    {
        // A gap in capture differs from consecutive acquired frames without a title.
        if(!sameFamily || crossedBoundary || lastInput<lastHit || now<=lastInput)return false;
        const long ms=1000000;
        long delta=now-lastInput;
        if(delta>1300*ms || now-lastHit>1450*ms)return false;
        // Allow at most two weak transition samples around an F animation.
        // Never manufacture an F hit. Require actual samples on both sides.
        if(extended && now-firstHit<=3800*ms && lastInput-lastHit<=480*ms)
            return delta>600*ms || now-lastHit>=800*ms;
        return lastInput==lastHit && delta>600*ms && now-firstHit<=2250*ms;
    }
}

/// Distinguish a corroborated visible flash from a lost gauge.
/// This gate alone makes no decision about intensity, onset, depletion or duration.
internal sealed class FlashGate
{
    long? first,previous;
    bool known;
    public bool Pause(long at,int state)
    {
        const long ms=1000000;
        if(previous is long p && (at<=p || at-p>=2000*ms)){first=null;known=false;}
        previous=at;
        if(state!=2){first=null;known=state==1;return false;}
        first??=at;
        if(at-first>=1500*ms)known=false;
        return known;
    }
}
