using System;
using System.Collections.Generic;
using System.Linq;

namespace Meseta.Measurement;
public readonly record struct BurstBoundary(string Kind, long At, int Id, string Detail, double Duration);
public sealed record StartOptions(int YellowRows=70,double HoldSeconds=3.5);
public sealed class BurstFrame
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public object? Intro {get;internal set;}
    public object? Before {get;internal set;}
    public object? After {get;internal set;}
    public IReadOnlyList<LinkedNotice>? Notifications {get;internal set;}
    public string State { get; internal set; } = "IDLE";
    public string Quality { get; internal set; } = "NONE";
    public string Flag { get; internal set; } = "";

    public int Id { get; internal set; }
    public long? PreviousAnchorTime { get; internal set; }
    public int PreviousAnchorCount { get; internal set; }
    public int Count { get; internal set; }
    public int Segments { get; internal set; }
    public double Duration { get; internal set; }
    public double Speed { get; internal set; }
    public double Elapsed { get; internal set; }
    public double VisualRemaining { get; internal set; }
    public double Fill { get; internal set; }
    public long? PredictedEnd { get; internal set; }
    public List<BurstBoundary> Events { get; } = [];
}

// Times use a common nanosecond epoch across gauge and notice inputs.
public sealed class BurstTracker(bool simplified=false,StartOptions? intro=null)
{
    // Replay tools can inspect state snapshots. Measurement needs only the transitions.
    internal bool CollectFrameDetails { get; set; } = true;
    private const long Ms = 1_000_000, Second = 1000 * Ms;
    private static readonly (int Start, int End)[] Stages = [(35, 48), (59, 72), (81, 98), (105, 122), (132, 155)];
    private static readonly double[] Slopes = [.7429, .7311, .7211, .7260];
    private static readonly double[][] ReferenceCrossings = [[13.2, 13.4, 14.4, 15.4, 16.2, 16.2, 17.2, 18.2, 19, 19.2, 20.2, 21.2, 22.2], [27, 27, 28, 28.8, 29.6, 29.8, 30.8, 31.8, 32.81, 32.81, 33.8, 34.8, 35.4], [45.4, 46.4, 47.4, 47.4, 48.4, 49.2, 50, 50.2, 51.2, 52.2, 53.2, 53.2, 54.2, 55.2, 56, 56, 57], [63.8, 64.8, 65.8, 65.8, 66.8, 67.8, 68.4, 68.6, 69.6, 70.6, 71.6, 71.6, 72.6, 73.6, 74.6, 74.6, 75.4], [83.2, 84.2, 84.2, 85.2, 85.2, 86.2, 86.2, 87.2, 87.2, 88.2, 88.2, 89, 89, 90, 90, 91, 91, 92, 92, 93, 93, 94, 94.6]];
    private struct Crossing
    {
        public bool Seen;
        public int N;
        public long Since;
        public long? At;
    }

    private sealed class Track
    {
        public long? Start, Candidate, Missing, Empty, Refill, FixedSince, FixedExit, Anchor, Jump, NoRainbow, PredictedEnd;
        public int CandidateN, EmptyN, RefillN, AnchorCount, MinBottom = 23, Segments;
        public int BottomOnlyFrames;
        public bool Partial, CandidatePartial, FixedPartial, Fixed;
        public double Speed, Duration;
        public readonly Crossing[] Cross = new Crossing[180];
        public readonly List<GaugeObservation> Candidates = [], JumpWindow = [];
    }

    public bool YellowCandidate=>yellowAt.HasValue;
    private long? yellowAt,endedAt,firstValid;
    private bool sawNormal,sawTail;
    // An observed depletion arms exactly one post-gap transition. None of the
    // previous timing/notice candidates survives the break.
    private bool depleted, awaitingReturn, directRainbow;
    private long? returnedEmpty, lastReturnedEmpty;
    private int emptySamples;
    private void ForgetReturn(){
        depleted=awaitingReturn=directRainbow=false;
        returnedEmpty=lastReturnedEmpty=null;emptySamples=0;
    }
    private void ObserveReturn(long at,GaugeObservation o){
        if(!awaitingReturn)return;
        if(!o.Valid){
            if(returnedEmpty!=null)ForgetReturn();
            return;
        }
        // A held flash supplies neither a sample nor elapsed empty evidence.
        if(o.Obscured)return;
        if(!directRainbow && o.Count==0 && o.Rainbow==0){
            returnedEmpty??=at;lastReturnedEmpty=at;emptySamples++;return;
        }
        if(o.Rainbow>=20 && o.Top>=8 && emptySamples>=3 && lastReturnedEmpty-returnedEmpty>=350*Ms)
            directRainbow=true;
        else ForgetReturn();
    }
    private string reason="";
    private long? diagnosticRelight;private int relightFrames;
    private bool lastTerminal;
    private object? ObserveRelight(long at,GaugeObservation o,BurstFrame frame){
        // A diagnostic candidate also includes momentary full-white displays.
        if(diagnosticRelight==null && lastTerminal && o.Valid && o.Count>=80){diagnosticRelight=at;relightFrames=0;}
        lastTerminal=o.Valid && o.Bottom<=7 && o.Count<=7;
        if(diagnosticRelight is not long onset)return null;
        bool lit=o.Valid && o.Count>=80;
        if(lit)relightFrames++;
        bool confirmed=frame.Events.Any(e=>e.Kind=="BURST_START" && !e.Detail.StartsWith("partial"));
        string outcome=confirmed?"confirmed":!lit?"cancelled":"candidate";
        var row=CollectFrameDetails ? new {onset,at,frames=relightFrames,spanSeconds=Seconds(at-onset),outcome,o.Rainbow,o.Yellow} : null;
        if(confirmed||!lit){diagnosticRelight=null;relightFrames=0;}
        return row;
    }
    private void ResetIntro(){diagnosticRelight=null;lastTerminal=false;relightFrames=0;yellowAt=endedAt=firstValid=null;sawNormal=sawTail=false;}
    private void StartSequence(long at,GaugeObservation o,bool full,BurstFrame r){
        if(yellowAt.HasValue && (at-yellowAt>intro!.HoldSeconds*Second || (o.Count<78 && !PartialEvidence(o)))){
            reason="yellow_cancelled";yellowAt=null;sawNormal=false;ResetStartCandidate();
        }
        if(o.Count==83 && o.Yellow>=intro!.YellowRows && sawNormal && yellowAt==null && !full){
            yellowAt=at;sawNormal=false;reason="yellow_onset";
        }
        if(o.Count is >0 and <=23 && o.Top==0 && o.Rainbow>0)sawTail=true;
        if(o.Bottom==0 && sawTail){endedAt=at;sawTail=false;}
        // Legitimate normal gauge growth supersedes the empty tail. A visual
        // transition opens a start candidate, never an attribute or a group.
        if(!full && o.Count>23 && o.Count<78){endedAt=null;sawTail=false;}
        if(yellowAt.HasValue)endedAt=null;
        if(o.Count<78 && o.Rainbow<5 && !sawTail)sawNormal=true;
        bool encore=directRainbow || endedAt.HasValue && at>=endedAt.Value;
        if(full && (yellowAt.HasValue||encore)){
            if(track.CandidatePartial)ResetStartCandidate();
            track.CandidatePartial=false;track.Candidate??=at;track.CandidateN++;
            r.State="START_CANDIDATE";reason="persistent_rainbow_candidate";
            if(track.CandidateN>=3 && at-track.Candidate>=350*Ms){
                long start=yellowAt??track.Candidate.Value;
                reason=yellowAt.HasValue?"observed_yellow_transition":"observed_encore_refill";
                Begin(start,false,r);r.Events[^1]=r.Events[^1] with {Detail=reason};
                yellowAt=endedAt=null;sawNormal=sawTail=false;
            }
        }else{
            priorNormal=false;
            if(track.CandidateN>0 && !track.CandidatePartial){reason="brief_refill_cancelled";ResetStartCandidate();}
            TestStart(at,o,false,r);priorNormal=false;
            if(track.Start.HasValue){reason="partial_no_observed_onset";yellowAt=endedAt=null;sawNormal=sawTail=false;}
        }
    }
    private Track track = new();
    internal long? EmptyAt=>track.Empty;
    internal (long? Yellow,long? Rainbow,long? Refill) CandidatesAt=>(yellowAt,track.Candidate,diagnosticRelight);
    private int sequence, count;
    private long? last;
    private bool priorNormal;
    private static double Seconds(long nanos) => nanos / Second + (nanos % Second) / 1e9;
    private void Begin(long at, bool partial, BurstFrame result)
    {
        track = new Track
        {
            Start = at,
            Partial = partial
        };
        ForgetReturn();
        sequence++;
        if (!partial)
            count++;
        result.Events.Add(new("BURST_START", at, sequence, partial ? "partial_or_unknown_start" : "observed_rainbow", 0));
    }

    private void End(long at, string detail, BurstFrame result)
    {
        result.Events.Add(new("BURST_END", at, sequence, detail + (track.Partial ? ";partial_start" : ""), track.Segments>0 ? track.Duration : 0));
        track = new();
    }

    private void EndMissing(BurstFrame result)
    {
        if (track.Jump < track.Missing)
            End(track.Jump!.Value, "fill_discontinuity_unresolved_incomplete", result);
        else
            End(track.Missing!.Value, "gauge_missing_incomplete", result);
    }

    public IReadOnlyList<BurstBoundary> Interrupt(long at, string reason)
    {
        var result = new BurstFrame();
        if (track.Start.HasValue)
            End(track.Jump ?? at, track.Jump.HasValue ? "fill_discontinuity_unresolved_incomplete" : reason, result);
        else
            track = new();
        priorNormal = false;
        last = null;ResetIntro();ForgetReturn();
        return result.Events;
    }

    private static bool PartialEvidence(GaugeObservation o) => o.Valid && o.Bottom > 0 && o.Rainbow >= 20 && o.Count >= 20;
    private static void Push(List<GaugeObservation> window, GaugeObservation o)
    {
        if (window.Count == 5)
            window.RemoveAt(0);
        window.Add(o);
    }

    private bool Jumped(long at, GaugeObservation o)
    {
        if (track.Anchor is not long anchor)
            return false;
        double rate = track.Speed > 0 ? Math.Clamp(1 / track.Speed + .5, 1.5, 3) : 3;
        return o.Count - track.AnchorCount > 10 || track.AnchorCount - o.Count > 10 + rate * Seconds(at - anchor);
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        int i = values.Count / 2;
        return values.Count % 2 == 1 ? values[i] : (values[i - 1] + values[i]) / 2;
    }

    // Only full stages that passed the existing regression are eligible.
    // Each non-adjacent pair has one vote regardless of its row count.
    private double? BetweenStages(ReadOnlySpan<bool> whole)
    {
        ReadOnlySpan<(int, int)> pairs = [(0, 2), (0, 3), (1, 3)];
        int count = 0;
        foreach (var (i, j) in pairs)
            if (whole[i] && whole[j]) count++;
        if (count < 2) return null;

        var estimates = new List<double>(count);
        var ratios = new List<double>(17 * 17);
        foreach (var (i, j) in pairs)
        {
            if (!whole[i] || !whole[j]) continue;
            ratios.Clear();
            for (int a = Stages[i].Start; a < Stages[i].End; a++)
                for (int b = Stages[j].Start; b < Stages[j].End; b++)
                {
                    double dt = Seconds(track.Cross[b].At!.Value - track.Cross[a].At!.Value);
                    double baseline = ReferenceCrossings[j][b - Stages[j].Start]
                                    - ReferenceCrossings[i][a - Stages[i].Start];
                    ratios.Add(100 * dt / baseline);
                }
            estimates.Add(Median(ratios));
        }
        return Median(estimates);
    }

    private void Fit()
    {
        List<double> durations = [], speeds = [];
        Span<bool> whole = stackalloc bool[4];
        whole.Clear();
        int complete = 0;
        for (int i = 0; i < 4; i++)
        {
            int n = 0, first = 0, lastRow = 0;
            double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0;
            for (int j = Stages[i].Start; j < Stages[i].End; j++)
            {
                if (track.Cross[j].At is not long at)
                    continue;
                if (n++ == 0)
                    first = j;
                lastRow = j;
                double y = Seconds(at - track.Start!.Value);
                sx += j;
                sy += y;
                sxx += j * j;
                syy += y * y;
                sxy += j * y;
            }

            if (n < 8 || lastRow - first < 7)
                continue;
            double dx = sxx - sx * sx / n, dy = syy - sy * sy / n, cov = sxy - sx * sy / n;
            if (dx <= 0 || dy <= 0)
                continue;
            double slope = cov / dx;
            if (slope < .25 || slope > 2.5 || cov * cov / (dx * dy) < .94)
                continue;
            durations.Add(100 * slope / Slopes[i]);
            speeds.Add(slope);
            if (n == Stages[i].End - Stages[i].Start)
            {
                whole[i] = true;
                complete++;
            }
        }

        if (durations.Count == 0){
            // Keep the last estimate for live reference only.
            track.Segments=0;
            track.PredictedEnd=null;
            return;
        }
        double? between = complete >= 3 ? BetweenStages(whole) : null;
        track.Duration = between ?? Median(durations);
        track.Speed = Median(speeds);
        track.Segments = durations.Count;
        List<double> ends = [];
        for (int i = Stages.Length - 1; i >= 0; i--)
        {
            ends.Clear();
            for (int j = Stages[i].Start; j < Stages[i].End; j++)
                if (track.Cross[j].At is long at)
                    ends.Add(Seconds(at - track.Start!.Value) + (95 - ReferenceCrossings[i][j - Stages[i].Start]) * track.Duration / 100);
            if (ends.Count < 5)
                continue;
            track.PredictedEnd = track.Start + (long)(Median(ends) * Second);
            break;
        }
    }

    private void ObserveRows(long at, GaugeObservation o)
    {
        bool changed = false;
        foreach (var(start, end)in Stages)
            for (int j = start; j < end; j++)
            {
                ref Crossing c = ref track.Cross[j];
                if (o.Rows.IsLit(j))
                {
                    c.Seen = true;
                    c.N = 0;
                }
                else if (c.Seen && c.At is null)
                {
                    if (c.N++ == 0)
                        c.Since = at;
                    if (c.N >= 3 && at - c.Since >= 750 * Ms)
                    {
                        c.At = c.Since;
                        changed = true;
                    }
                }
            }

        if (changed)
            Fit();
    }

    private void ResetCrossingCandidates()
    {
        for (int i = 0; i < track.Cross.Length; i++)
            track.Cross[i].N = 0;
    }

    private void ResetStartCandidate()
    {
        track.Candidate = null;
        track.CandidateN = 0;
        track.Candidates.Clear();
    }

    private void TestStart(long at, GaugeObservation o, bool full, BurstFrame result)
    {
        if (full && priorNormal && (track.CandidateN == 0 || !track.CandidatePartial))
        {
            if (track.CandidateN++ == 0)
            {
                track.Candidate = at;
                track.CandidatePartial = false;
            }

            result.State = "START_CANDIDATE";
            if (track.CandidateN >= 3 && at - track.Candidate >= 350 * Ms)
            {
                Begin(track.Candidate!.Value, false, result);
                priorNormal = false;
            }

            return;
        }

        if (track.CandidateN > 0 && !track.CandidatePartial)
            ResetStartCandidate();
        if (track.CandidateN == 0 && PartialEvidence(o))
        {
            track.Candidate = at;
            track.CandidateN = 1;
            track.CandidatePartial = true;
            track.Candidates.Clear();
        }

        if (track.CandidateN > 0)
        {
            Push(track.Candidates, o);
            result.State = "START_CANDIDATE";
            int hits = track.Candidates.Count(PartialEvidence);
            if (PartialEvidence(o) && hits >= 3 && at - track.Candidate >= 350 * Ms)
            {
                Begin(track.Candidate!.Value, true, result);
                priorNormal = false;
            }
            else if ((track.Candidates.Count == 5 && hits == 0) || o.Bottom == 0 || at - track.Candidate > 2 * Second)
            {
                ResetStartCandidate();
                result.State = "IDLE";
                result.Flag = "short_refill_rejected";
            }
        }

        if (track.CandidateN == 0 && track.Start is null && o.Rainbow < 5)
            priorNormal = true;
    }

    private bool ResolveJump(long at, GaugeObservation o, BurstFrame result)
    {
        if (track.Jump is null)
        {
            track.Jump = at;
            track.JumpWindow.Clear();
            track.EmptyN = track.RefillN = 0;
            track.Empty = track.Refill = null;
        }

        var window = track.JumpWindow;
        Push(window, o);
        result.Flag = "continuity_candidate";
        ResetCrossingCandidates();
        long start = track.Jump.Value, age = at - start;
        if (age >= 3 * Second && window.Count == 5 && window.Max(v => v.Count) - window.Min(v => v.Count) <= 4)
        {
            int hits = window.Count(PartialEvidence);
            if (!Jumped(at, o) && (o.Count < 20 || hits >= 2))
            {
                track.Jump = null;
                window.Clear();
                result.Flag = "continuity_restored";
                return true;
            }

            if (hits >= 2 && o.Bottom > 0)
            {
                End(start, "fill_discontinuity_incomplete", result);
                Begin(start, true, result);
                priorNormal = false;
                result.Flag = "continuity_split";
                return true;
            }

            if (o.Bottom == 0 || age >= 5 * Second || window.All(v => v.Rainbow < 5))
            {
                End(start, "fill_discontinuity_incomplete", result);
                priorNormal = false;
                result.Flag = "continuity_split";
            }
        }
        else if (age >= 5 * Second)
        {
            End(start, "fill_discontinuity_unresolved_incomplete", result);
            priorNormal = false;
            result.Flag = "continuity_unresolved";
        }

        return false;
    }

    private void Active(long at, GaugeObservation o, bool full, BurstFrame result)
    {
        bool near = track.MinBottom <= 5 && at - track.Start > 10 * Second;
        if(simplified){
            // Require sustained evidence of the last stage followed by the existing full-start confirmation.
            if(!full && o.Bottom>0 && o.Top==0 && o.Count<=o.Bottom+2)
                track.BottomOnlyFrames=Math.Min(3,track.BottomOnlyFrames+1);
            else if(!full && o.Count>0)track.BottomOnlyFrames=0;
            near=track.BottomOnlyFrames>=3 || (near && track.AnchorCount<=23);
        }
        if (!simplified && !(near && (full || o.Bottom == 0) && track.Jump is null) && (track.Jump.HasValue || Jumped(at, o)))
            if (!ResolveJump(at, o, result))
                return;
        if (o.Count >= 20 && o.Bottom > 0 && o.Rainbow < 5)
        {
            track.NoRainbow ??= at;
            if (at - track.NoRainbow >= 2 * Second)
            {
                End(track.NoRainbow.Value, "rainbow_lost_incomplete", result);
                priorNormal = true;
                result.Flag = "rainbow_lost";
                return;
            }
        }
        else
            track.NoRainbow = null;
        if (full && near)
        {
            if (track.RefillN++ == 0)
                track.Refill = at;
            result.Flag = "refill_candidate";
            if (track.RefillN >= 3 && at - track.Refill >= 350 * Ms)
            {
                long refill = track.Refill!.Value;
                End(track.Empty ?? refill, "rapid_refill_boundary_uncertain", result);
                Begin(refill, false, result);
                if(simplified)result.Flag="confirmed_full_after_terminal_stage";
                if(intro!=null){result.Events[^1]=result.Events[^1] with {Detail="observed_encore_refill"};reason="confirmed_full_after_terminal_stage";}
            }
        }
        else
        {
            if (track.RefillN > 0)
                result.Flag = "short_refill_rejected";
            track.RefillN = 0;
            track.Refill = null;
        }

        if (o.Bottom == 0)
        {
            if (track.EmptyN++ == 0)
                track.Empty = at;
            if (track.EmptyN >= 3 && at - track.Empty >= 350 * Ms)
            {
                End(track.Empty!.Value, track.MinBottom > 5 ? "unexpected_empty_uncertain" : "visual_depleted", result);
                priorNormal = true;
                return;
            }
        }
        else
        {
            track.EmptyN = 0;
            track.Empty = null;
        }

        if (track.RefillN == 0 && o.Bottom > 0)
        {
            track.MinBottom = Math.Min(track.MinBottom, o.Bottom);
            track.Anchor = at;
            track.AnchorCount = o.Count;
            ObserveRows(at, o);
        }
    }

    internal object Inspect(long at,GaugeObservation o) => new {sequence,priorNormal,track.Start,track.Partial,track.Fixed,track.Missing,track.Candidate,track.CandidateN,track.Jump,track.Refill,track.Empty,track.EmptyN,track.RefillN,track.Anchor,track.AnchorCount,delta=o.Count-track.AnchorCount,upLimit=10,downLimit=track.Anchor.HasValue?10+(track.Speed>0?Math.Clamp(1/track.Speed+.5,1.5,3):3)*Seconds(at-track.Anchor.Value):(double?)null,track.MinBottom,track.Segments,track.PredictedEnd};
    public BurstFrame Step(long at, GaugeObservation o)=>Step(at,o,null);
    internal BurstFrame Step(long at, GaugeObservation o,long? provisional)
    {
        var result = new BurstFrame
        {
            Before=CollectFrameDetails ? Inspect(at,o) : null, PreviousAnchorTime = track.Anchor, PreviousAnchorCount = track.AnchorCount,
            Fill = o.Count * 100d / 83
        };
        if (at <= last)
        {
            result.State = "UNKNOWN";
            result.Flag = "non_increasing_timestamp";
            result.Count = count;
            return result;
        }

        bool gap=at-last>=2*Second;
        bool recoverable=depleted && track.Start==null && (gap || at-track.Missing>=2*Second);
        if (gap)
        {
            result.Events.AddRange(Interrupt(last!.Value, "capture_gap_incomplete"));
            result.Flag = "capture_gap";
        }

        if(recoverable){
            ForgetReturn();awaitingReturn=true;
        }
        ObserveReturn(at,o);
        last = at;
        var priorYellow=yellowAt;var firstRainbow=track.Candidate;int priorFrames=track.CandidateN;reason="";
        Process(at,o,result,provisional);
        if(intro!=null){
            if(result.Events.Any(e=>e.Kind=="BURST_END" && e.Detail.StartsWith("visual_depleted")))depleted=true;
            foreach(var e in result.Events)if(e.Kind=="BURST_END" && (e.Detail.StartsWith("visual_depleted") ||
                (e.Detail.StartsWith("fixed5_end_uncertain") && o.Bottom==0)))endedAt=e.At;
            if(track.Start!=null){sawNormal=sawTail=false;endedAt=null;}
            var relight=ObserveRelight(at,o,result);
            if(CollectFrameDetails)result.Intro=new {relight,firstValid,firstFrame=at==firstValid,yellowRows=o.Yellow,yellowAt,priorYellow,endedAt,sawNormal,sawTail,firstRainbow=track.Candidate??firstRainbow,candidateFrames=track.CandidateN,priorFrames,reason};
        }
        if(CollectFrameDetails)result.After=Inspect(at,o);
        result.Id = sequence;
        result.Count = count;
        if (track.Start is null)
            return result;
        if (result.State != "UNKNOWN")
            result.State = track.Jump.HasValue ? "CONTINUITY_CANDIDATE" : track.EmptyN > 0 ? "END_CANDIDATE" : track.RefillN > 0 ? "REFILL_CANDIDATE" : "BURST";
        result.Elapsed = Seconds(at - track.Start.Value);
        if (track.PredictedEnd is long end)
            result.VisualRemaining = Math.Max(0, Seconds(end - at));
        result.Duration = track.Duration;
        result.Speed = track.Speed;
        result.Segments = track.Segments;
        result.PredictedEnd = track.PredictedEnd;
        result.Quality = track.Fixed ? "FIXED5" : track.Segments >= 2 ? "MULTI_STAGE" : track.Segments == 1 ? "PROVISIONAL" : "PENDING";
        if (track.Fixed)
            result.Flag = "fixed5_no_prediction";
        if (track.Partial)
            result.Quality += "_PARTIAL";
        return result;
    }

    private void Process(long at, GaugeObservation o, BurstFrame result, long? provisional)
    {
        // Presence is corroborated, but colour cannot be trusted. This frame
        // adds no evidence and cannot extend the original two-second cutoff.
        if(o.Valid && o.Obscured && track.Missing==null) {
            // Only row crossing evidence is admitted. No start, refill or
            // depletion decision from an obscured mid-burst observation.
            if(track.Start.HasValue && !track.Fixed && track.MinBottom>5 && track.RefillN==0 &&
                o.Count<83 && o.Rainbow>=20 && o.Bottom>=20) ObserveRows(at,o);
            result.Flag="flash_visible";
            return;
        }
        if(!o.Valid && o.Obscured) {
            track.Missing ??= at;
            if(at-track.Missing < 1500 * Ms) {
                result.Flag="flash_obscured";
                result.State="UNKNOWN";
                return;
            }
        }
        if (!o.Valid)
        {
            track.Missing ??= at;
            result.Flag = "gauge_unavailable";
            result.State = "UNKNOWN";
            if (at - track.Missing >= 2 * Second)
            {
                ResetIntro();reason="gap_reset";
                priorNormal = false;
                if (track.Start.HasValue)
                    EndMissing(result);
            }

            track.FixedSince = track.FixedExit = track.NoRainbow = track.Empty = track.Refill = null;
            track.EmptyN = track.RefillN = 0;
            track.JumpWindow.Clear();
            ResetStartCandidate();
            ResetCrossingCandidates();
            return;
        }

        if (at - track.Missing >= 2 * Second)
        {
            ResetIntro();reason="gap_reset";
            if (track.Start.HasValue)
                EndMissing(result);
            priorNormal = false;
        }

        track.Missing = null;
        bool full = o.Rainbow >= 20 && o.Top >= 8, fixedColor = o.Count == 83 && o.Rainbow < 5;
        if (track.Fixed)
        {
            if (fixedColor)
            {
                track.FixedExit = null;ResetStartCandidate();
                return;
            }

            track.FixedExit ??= at;
            if(intro!=null){
                if(full){track.Candidate??=at;track.CandidateN++;}
                else ResetStartCandidate();
            }
            if (at - track.FixedExit >= 400 * Ms)
            {
                long end = track.FixedExit.Value;var firstFull=track.Candidate;int hits=track.CandidateN;
                End(end, o.Bottom > 0 && !full ? "fixed5_exit_incomplete" : "fixed5_end_uncertain", result);
                priorNormal = true;
                if (full){
                    if(intro==null)Begin(end,false,result);
                    else {
                        endedAt=end;
                        // Preserve only consecutive refill samples, not fixed-5 history.
                        track.Candidate=firstFull;track.CandidateN=Math.Max(0,hits-1);
                        StartSequence(at,o,true,result);
                        if(track.Start.HasValue)result.Events[^1]=result.Events[^1] with {Detail="observed_rainbow"};
                    }
                    priorNormal=false;
                }
            }

            return;
        }

        if(intro!=null && track.Start==null && !track.Fixed){
            firstValid??=at;
            if(fixedColor){
                if(!track.FixedSince.HasValue && sawNormal && o.Yellow>=intro.YellowRows){yellowAt=at;reason="yellow_onset";}
                sawNormal=false;
                if(at-yellowAt>intro.HoldSeconds*Second){yellowAt=null;reason="yellow_timeout";}
            }
        }
        if (track.Start is null && fixedColor)
        {
            if (track.FixedSince is null)
            {
                track.FixedSince = provisional ?? at;
                track.FixedPartial = !priorNormal;
                ResetStartCandidate();
            }

            result.State = "START_CANDIDATE";
            result.Flag = "fixed5_candidate";
            if (at - track.FixedSince >= 4 * Second)
            {
                bool partial = track.FixedPartial;
                Begin(track.FixedSince.Value, partial, result);
                track.Fixed = true;
                priorNormal = false;
                result.Events[^1] = result.Events[^1] with
                {
                    Detail = partial ? "partial_fixed5" : "observed_fixed5"
                };
            }

            return;
        }

        if (track.FixedSince.HasValue && track.Start is null)
            priorNormal = true;
        track.FixedSince = null;
        if (track.Start is null)
            {if(intro==null)TestStart(at,o,full,result);else StartSequence(at,o,full,result);}
        if (track.Start.HasValue)
            Active(at, o, full, result);
    }
}
