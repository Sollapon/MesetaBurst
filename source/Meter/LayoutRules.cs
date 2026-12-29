using System;
using Meseta.Measurement;

namespace MesetaOverlayProbe;

// All positions are relative to the session, in the same nanoseconds as the ledger.
internal sealed class HistoryRange
{
    internal const long Span = 180 * ProductMetrics.Minute;
    const long Step = 60 * ProductMetrics.Minute;
    Guid? id;
    long duration;
    public long Start { get; private set; }
    public long End => Start + Math.Min(Span, duration);
    public long Limit => Math.Max(0, duration - Span);
    public bool Visible => Limit > 0;
    public bool Left => Start > 0;
    public bool Right => Start < Limit;
    public void Select(Guid? next, long elapsed)
    {
        duration = Math.Max(0, elapsed);
        Start = next == id ? Math.Min(Start,Limit) : 0;
        id = next;
    }
    public void Move(bool forward) => Start = forward
        ? Start + Math.Min(Step, Limit - Start) : Math.Max(0, Start - Step);
    public void Drag(long anchor, double displacement, double plotWidth)
    {
        if(!Visible || plotWidth<=0 || !double.IsFinite(displacement)) return;
        double shift=Math.Clamp(-displacement / plotWidth * Span, -anchor, Limit-anchor);
        Start=Math.Clamp(anchor+(long)Math.Round(shift),0,Limit);
    }
    public string Label {
        get {
            string At(long ns) {
                long seconds=ns/1_000_000_000;
                return seconds%60==0 ? $"{seconds/60}分" : $"{seconds/60}分{seconds%60:00}秒";
            }
            return $"{At(Start)}～{At(End)}";
        }
    }
}

internal static class LayoutRules
{
    public static int GripShift(int start,int end,int left,int right)=>
        end<=left?left-end+1:start>=right?right-start-1:0;
    public static double IncomeInset(double width)=>Math.Clamp(Math.Round((width-52)*.66),10,70);
    internal static (double First,double Last) Rows(double budget,bool history,bool bulk)
    {
        var available=Math.Floor(budget);
        if(!history)return (0,Math.Max(78,available));
        if(bulk)return (Math.Max(130,available),0);
        available=Math.Max(260,available);
        double first=Math.Clamp(Math.Floor(available*.56),154,available-106);
        return (first,available-first);
    }
    // Reserve scrollbar and rounding space before distributing the column widths.
    internal static double[] Columns(double width,double scrollbar,bool bulk)
    {
        double total=Math.Floor(width-Math.Max(17,scrollbar)-2);
        double[] cols=[bulk?28:0,110,0,48,48,66,88,88,44];
        double reserved=0;
        foreach(double w in cols)reserved+=w;
        // Below the reference desktop width, spend surplus padding first.
        // Use the same non-area widths for both modes and leave the state intact.
        double deficit=Math.Max(0,520+48-total);
        double[] floors=[0,85,0,39,39,53,64,64,44];
        foreach(int i in new[]{1,5,3,4,6,7}){
            double take=Math.Min(deficit,cols[i]-floors[i]);
            cols[i]-=take;reserved-=take;deficit-=take;
        }
        cols[2]=Math.Max(32,total-reserved);
        return cols;
    }
}
