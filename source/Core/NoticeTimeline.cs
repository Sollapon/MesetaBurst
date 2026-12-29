using System;
using System.Collections.Generic;
using System.Linq;

namespace Meseta.Measurement;
public readonly record struct TimedNotice(NoticeKind Kind, long First, long Last, long Confirmed, int Hits, int FHits, double Peak, bool Incomplete) { internal bool ShortLoss { get; init; } }
public readonly record struct NoticeAttributes(string F, string Encore, bool ClimaxSeen, bool Conflict,bool EncoreConflict=false)
{
    public static NoticeAttributes Unknown => new("unknown", "unknown", false, false);
}

public readonly record struct LinkedNotice(TimedNotice Event, int BurstId, string Association, bool Duplicate, NoticeAttributes Attributes);
public sealed class NoticeTimeline
{
    private const long Ms = 1_000_000, Second = 1000 * Ms;
    private const long MatchWindow = 25 * Second;
    private readonly List<BurstBoundary> boundaries = [];
    private readonly List<TimedNotice> pending = [];
    private readonly Dictionary<int, NoticeAttributes> attributes = [];
    private BurstBoundary? activeStart;
    // Keep just one fixed-5 transition. Its start may have aged out of
    // boundaries before an unmatched terminal Climax is published.
    private sealed class FixedExit(BurstBoundary start)
    {
        internal readonly BurstBoundary Start = start;
        internal long? End, ClimaxLast, CrossingLast;
        internal int Next;
    }
    private FixedExit? fixedExit;
    private TimedNotice? active;
    private long? last;
    private NoticeObservation? candidate;
    private long candidateAt;
    private static NoticeKind Family(NoticeKind kind) => kind switch
    {
        NoticeKind.FStart => NoticeKind.Start,
        NoticeKind.FClimax => NoticeKind.Climax,
        NoticeKind.FEncore => NoticeKind.Encore,
        _ => kind
    };
    private static bool IsF(NoticeKind kind) => kind != Family(kind);
    private NoticeKind? suppressed;
    private int withdrawnThrough;
    private long revokedAt=long.MinValue;
    internal void Withdraw(int id,long at){
        fixedExit=null;
        partialFacts.Remove(id);
        boundaries.RemoveAll(e=>e.Id==id);
        attributes.Remove(id);
        if(activeStart?.Id==id)activeStart=null;
        // Old evidence can still resolve an earlier real event, never a future start.
        withdrawnThrough=id;revokedAt=at;lastBreak=at;
        if(active.HasValue)Finish(at,true);
        candidate=null;
    }
    public void AddBoundary(BurstBoundary b)
    {
        if (b.Kind == "BURST_START")
        {
            if (fixedExit is { Next: 0 } exit && exit.End == b.At &&
                b.Id == exit.Start.Id + 1 && b.Detail == "observed_rainbow")
                exit.Next = b.Id;
            else
                fixedExit = b.Detail is "observed_fixed5" or "partial_fixed5" ? new(b) : null;
            // Notification evidence may label an observed partial start.
            // It must never edit its timestamp or participation.
            activeStart=b;
            boundaries.Add(b);
        }
        else if (b.Kind == "BURST_END")
        {
            if (fixedExit is { End: null } exit && b.Id == exit.Start.Id &&
                b.Detail is "fixed5_end_uncertain" or "fixed5_end_uncertain;partial_start")
                exit.End = b.At;
            else
                fixedExit = null;
            activeStart = null;
            if (b.Detail == "" || b.Detail.StartsWith("visual_depleted", StringComparison.Ordinal) || b.Detail.StartsWith("fixed5_end_uncertain", StringComparison.Ordinal) || b.Detail.StartsWith("rapid_refill_boundary_uncertain", StringComparison.Ordinal))
                boundaries.Add(b);
        }
    }

    private void Finish(long at, bool incomplete)
    {
        if (active is not TimedNotice e)
            return;
        active = null;
        var kind = e.FHits >= 2 ? e.Kind switch
        {
            NoticeKind.Start => NoticeKind.FStart,
            NoticeKind.Climax => NoticeKind.FClimax,
            NoticeKind.Encore => NoticeKind.FEncore,
            _ => e.Kind
        } : e.Kind;
        pending.Add(e with { Kind = kind, Confirmed = at, Incomplete = incomplete || e.FHits == 1 });
    }

    // A title can move from ordinary to F in the same presentation. Combine only
    // unpublished parts, never across an explicit interruption or a burst boundary.
    private long lastBreak=long.MinValue;
    private void JoinF(long at)
    {
        if(pending.Count==0 || active is not TimedNotice later || later.FHits!=2)return;
        var earlier=pending[^1];
        if(!FTransition.Fits(earlier.First,earlier.Last,later.First,at,
            earlier.FHits,later.FHits,Family(earlier.Kind)==later.Kind,
            lastBreak>earlier.Last || boundaries.Any(b=>b.At>earlier.Last && b.At<=at)))return;
        pending.RemoveAt(pending.Count-1);
        active=later with {First=earlier.First,Hits=earlier.Hits+later.Hits,
            FHits=earlier.FHits+later.FHits,Peak=Math.Max(earlier.Peak,later.Peak)};
    }
    private readonly Dictionary<int,PartialEvidence> partialFacts = new();
    private void Track(long at, NoticeObservation o)
    {
        if(at==revokedAt){
            suppressed=o.Valid && o.Kind!=NoticeKind.None?Family(o.Kind):null;
            last=at;return;
        }
        if(suppressed.HasValue && o.Valid){
            if(Family(o.Kind)==suppressed){last=at;return;}
            suppressed=null;
        }
        bool bridge=o.Valid && last is long previous &&
            active is TimedNotice open && (at-previous>600*Ms || at-open.Last>=800*Ms) &&
            Continuity.Join(open.First,open.Last,previous,at,
                Family(o.Kind)==open.Kind,IsF(o.Kind)||open.FHits!=0,
                boundaries.Any(b=>b.At>open.Last&&b.At<=at));
        if (!bridge && last.HasValue && (at <= last || at - last > 600 * Ms))
        {
            if(active is TimedNotice partial &&
                PartialEvidence.Eligible(last.Value,at,o.Valid,
                    boundaries.Any(b=>b.At>partial.Last && b.At<=at)))
                active=partial with {ShortLoss=true};
            Finish(last.Value, true);
            candidate = null;
        }

        last = at;
        if (!bridge && active is TimedNotice old && at - old.Last >= 800 * Ms)
            Finish(at, false);
        if (!o.Valid)
        {
            Finish(at, true);
            candidate = null;
            return;
        }

        if (o.Kind == NoticeKind.None)
        {
            candidate = null;
            return;
        }

        var family = Family(o.Kind);
        if (active is TimedNotice e && family == e.Kind)
        {
            active = e with
            {
                Last = at,
                Hits = e.Hits + 1,
                FHits = e.FHits + (IsF(o.Kind) ? 1 : 0),
                Peak = Math.Max(o.Score, e.Peak)
            };
            candidate = null;
            return;
        }

        if (candidate is not NoticeObservation first || Family(first.Kind) != family)
        {
            candidate = o;
            candidateAt = at;
            return;
        }

        Finish(at, false);
        active = new(family, candidateAt, at, 0, 2, (IsF(first.Kind) ? 1 : 0) + (IsF(o.Kind) ? 1 : 0), Math.Max(first.Score, o.Score), false);
        candidate = null;
    }

    private (int, string) Associate(TimedNotice e)
    {
        bool climax = Family(e.Kind) == NoticeKind.Climax;
        string kind = climax ? "BURST_END" : "BURST_START";
        int id = 0;
        foreach (var b in boundaries)
        {
            if(withdrawnThrough>0 && b.Id>withdrawnThrough &&
               (e.First<=revokedAt || (!climax && b.Id==withdrawnThrough+1 && e.First<b.At)))continue;
            long delta = e.First - b.At;
            if (b.Kind != kind || delta < -2 * Second || delta > MatchWindow)
                continue;
            if(!climax && delta<0 && b.Detail.StartsWith("partial",StringComparison.Ordinal))continue;
            if(!climax && boundaries.Exists(end=>end.Kind=="BURST_END" && end.Id==b.Id && end.At<=e.First))continue;
            if (id != 0)
                return (0, "ambiguous");
            id = b.Id;
        }

        if (id != 0)
            return (id, "matched");
        if (!climax && !e.Incomplete && activeStart is BurstBoundary start && (e.First>revokedAt || start.Id<=withdrawnThrough) && e.First - start.At > MatchWindow && e.First - start.At <= 60 * Second && attributes.GetValueOrDefault(start.Id, NoticeAttributes.Unknown).Encore == "unknown" && !boundaries.Exists(b => b.Kind == "BURST_START" && b.Id != start.Id && e.First - b.At >= -2 * Second && e.First - b.At <= 60 * Second))
            return (start.Id, "matched_delayed");
        return (0, "unmatched");
    }

    // Consume consecutive, complete observations in publication order. Never
    // attach the Climax retrospectively or suppress the ordinary Start up front.
    private bool ReplacesCrossingStart(TimedNotice e, int id, string status, NoticeAttributes a)
    {
        if (fixedExit is not FixedExit exit) return false;
        bool complete = !e.Incomplete && e.First > lastBreak;
        if (complete && e.Kind == NoticeKind.Climax && e.First >= exit.Start.At &&
            (exit.End == null || e.Last < exit.End) &&
            (status == "unmatched" || (status == "matched" && id == exit.Start.Id)))
        {
            exit.ClimaxLast = e.Last;
            exit.CrossingLast = null;
            return false;
        }
        if (complete && status == "matched" && id == exit.Next && id != 0 &&
            exit.End is long boundary && exit.ClimaxLast is long climax &&
            boundary - climax <= MatchWindow && e.First > climax)
        {
            // Only a fresh no can be removed. Prior no/yes, other evidence,
            // duplicate notices and any F conflicts retain normal precedence.
            if (e.Kind == NoticeKind.Start && e.First < boundary && e.Last > boundary &&
                a.Encore == "unknown" && !a.EncoreConflict && !partialFacts.ContainsKey(id))
            {
                exit.CrossingLast = e.Last;
                return false;
            }
            if (e.Kind == NoticeKind.Encore && e.First > exit.CrossingLast &&
                a.Encore == "no" && !a.EncoreConflict)
            {
                fixedExit = null;
                return true;
            }
        }
        exit.ClimaxLast = exit.CrossingLast = null;
        return false;
    }

    private LinkedNotice Link(TimedNotice e, int id, string status)
    {
        var a = attributes.GetValueOrDefault(id, NoticeAttributes.Unknown);
        if (ReplacesCrossingStart(e, id, status, a))
            a = a with { Encore = "unknown" };
        if (id == 0)
            return new(e, id, status, false, NoticeAttributes.Unknown);
        var family = Family(e.Kind);
        bool duplicate = family == NoticeKind.Climax && a.ClimaxSeen;
        if (family == NoticeKind.Climax)
            a = a with
            {
                ClimaxSeen = true
            };
        if (!e.Incomplete)
        {
            if (IsF(e.Kind))
                a = a with
                {
                    F = "yes",
                    Conflict = a.Conflict || a.F == "no"
                };
            else if (family is NoticeKind.Start or NoticeKind.Climax or NoticeKind.Encore)
                a = a.F == "yes" ? a with
                {
                    Conflict = true
                }

                : a with
                {
                    F = "no"
                };
            if (family == NoticeKind.Encore)
                a = a with
                {
                    Encore = "yes",
                    EncoreConflict = a.EncoreConflict || a.Encore == "no"
                };
            else if (family == NoticeKind.Start)
                a = a.Encore == "yes" ? a with
                {
                    EncoreConflict = true
                }

                : a with
                {
                    Encore = "no"
                };
        }

        attributes[id] = a;
        // Only the output observes partial facts. Keep them separate from complete
        // evidence so they neither block a delayed match nor establish a conflict.
        if(e.Incomplete && e.ShortLoss && status=="matched" && !duplicate) {
            if(!partialFacts.TryGetValue(id,out var fact)) partialFacts[id]=fact=new();
            fact.Observe((int)family,e.Hits,e.FHits,e.Last-e.First);
        }
        if(partialFacts.TryGetValue(id,out var known))
            a=a with { F=known.F(a.F,a.Conflict),Encore=known.Encore(a.Encore,a.EncoreConflict) };
        return new(e, id, status, duplicate, a);
    }

    private List<LinkedNotice> Drain(long at, bool force)
    {
        var result = new List<LinkedNotice>();
        long cutoff = at - 70 * Second;
        if (active.HasValue)
            cutoff = Math.Min(cutoff, active.Value.First - 60 * Second);
        int kept = 0;
        for (int i = 0; i < pending.Count; i++)
        {
            var e = pending[i];
            bool early = at - e.First < 3 * Second;
            if (early && !force)
            {
                pending[kept++] = e;
                cutoff = Math.Min(cutoff, e.First - 60 * Second);
                continue;
            }

            var(id, status) = early ? (0, "interrupted") : Associate(e);
            result.Add(Link(e, id, status));
        }

        pending.RemoveRange(kept, pending.Count - kept);
        boundaries.RemoveAll(b => b.At < cutoff);
        if (attributes.Count > 0)
        {
            int min = attributes.Keys.Max() - 16;
            foreach (int key in partialFacts.Keys.Where(k => k < min).ToArray())partialFacts.Remove(key);
            foreach (int key in attributes.Keys.Where(k => k < min).ToArray())
                attributes.Remove(key);
        }

        return result;
    }

    public IReadOnlyList<LinkedNotice> Step(long at, NoticeObservation o)
    {
        // A direct exit publishes both boundaries in the same frame.
        if (fixedExit is { End: not null, Next: 0 }) fixedExit = null;
        if(!o.Valid || (last.HasValue && (at<=last || at-last>1350*Ms)))
        {
            lastBreak=at;
            if (fixedExit is FixedExit exit)
                exit.ClimaxLast = exit.CrossingLast = null;
        }
        Track(at, o);
        JoinF(at);
        return Drain(at, false);
    }

    public IReadOnlyList<LinkedNotice> Interrupt(long at, bool clear)
    {
        fixedExit = null;
        Finish(at, true);
        var result = Drain(at, true);
        candidate = null;
        last = null;
        if (clear)
        {
            suppressed=null;withdrawnThrough=0;revokedAt=long.MinValue;boundaries.Clear();
            attributes.Clear();
            partialFacts.Clear();
            lastBreak=long.MinValue;
            activeStart = null;
        }

        return result;
    }
}
