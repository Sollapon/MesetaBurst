namespace Meseta.Measurement;

/// Evidence local to one burst. Full observations always have priority.
/// Kept separately to avoid synthesizing a complete notification.
internal sealed class PartialEvidence
{
    const long Ms=1_000_000;
    int f,encore;
    public static bool Eligible(long previous,long at,bool valid,bool crossed)
        => valid && !crossed && at-previous>600*Ms && at-previous<=1350*Ms;

    public void Observe(int family,int hits,int fHits,long span)
    {
        if(hits<2 || span<=0 || fHits<0 || fHits>hits || family<1 || family>3)return;
        // F animation starts as an ordinary title. A short prefix is insufficient.
        if(fHits>=2) f|=2;
        else if(fHits==0 && hits>=7 && span>=1150*Ms) f|=1;
        // F and non-F share the start/encore distinction.
        if(hits>=4 && span>=550*Ms && family!=2) encore|=family==3?2:1;
    }
    static string Use(string current,bool conflict,int evidence)
        => current!="unknown" || conflict ? current :
           evidence==2?"yes":evidence==1?"no":current;
    public string F(string current,bool conflict) => Use(current,conflict,f);
    public string Encore(string current,bool conflict) => Use(current,conflict,encore);
}

/// A flash can obscure the heading even though all 83 colour rows are lit.
/// At most one such observation can corroborate an existing yellow onset.
/// The tracker still requires three rainbow samples and its usual time limit.
internal sealed class FlashSupport
{
    bool used;
    public bool Corroborates(int state,bool paused,bool yellowPending,
        int lit,int rainbow,int yellow,int top)
    {
        if(state!=2 || !paused || !yellowPending) { used=false;return false; }
        if(used || lit!=83 || rainbow<40 || yellow>20 || top<8)return false;
        used=true;
        return true;
    }
}

/// The same banner can show an ordinary title first, fade, then reveal F.
/// Recombine only while both observations are still in the unsent queue.
internal static class FTransition
{
    const long Ms=1_000_000;
    public static bool Fits(long head,long tail,long next,long now,int headF,int nextF,
        bool sameFamily,bool blocked)
    {
        if(!sameFamily || blocked || headF>=2 || nextF<2 || tail<head || next<=tail || now<=next)return false;
        return tail-head<=1150*Ms && next-tail<=1450*Ms &&
               next-head<=2250*Ms && now-head<=3800*Ms;
    }
}
