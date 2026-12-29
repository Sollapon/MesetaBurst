using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Meseta.Measurement;
// Offsets and decoder state belong to one file identity. A different file gets its own reader.
public readonly record struct ResidualEvidence(long ReceiptId,IncomeWindow Window,long Amount,long Before,long After,long Signed,long FirstLine,long LastLine);
public sealed class ActionLogReader
{
    private const int MaxLineBytes = 1024 * 1024;
    private readonly MemoryStream line = new();
    private readonly TimeZoneInfo zone;
    private readonly IncomeLedger ledger;
    private int lowByte = -1;
    private bool skip, expectBom = true;
    private string? previousActor;
    private HashSet<(Guid,Guid)>? countedPickups;

    // Exact copies can reappear after the first new row ends recovery, or in a
    // normal append. Match the whole decoded row, including time, actor, sequence,
    // amount and balance. Retain only a session-local fingerprint, never the text.
    private bool FirstPickup(string text)
    {
        countedPickups ??= Generation is null ? new() : ledger.PickupRows(Generation);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan()),digest);
        return countedPickups.Add((new Guid(digest[..16]),new Guid(digest[16..])));
    }
    // Filename suffix is shared by the two NGS streams. Never persist it or the actor.
    public string? Generation {get;init;}
    private long balanceSeq=-1, priorSeq=-1;
    private bool clean;
    private bool listingSinceBalance;
    private readonly List<long> occupied=[];
    public bool Recovering {get;set;}
    public Action<string>? Fault {get;set;}
    // A replacement may itself be replaced before it has replayed the whole
    // prefix. Keep the high-water marks separate from this decoder's last row.
    public long LastSequence {get;private set;}=-1;
    public bool AwaitingContinuation {get;private set;}
    private long recoveryFloor=-1, recoveryTime=long.MinValue;
    public void RecoverFrom(long seq,long at){
        Recovering=true;
        AwaitingContinuation=seq>=0;
        LastSequence=recoveryFloor=seq;
        LatestTime=recoveryTime=at;
    }
    public long LatestTime {get;private set;}=long.MinValue;
    private long ObserveOrder(string[] f,long at,bool listing){
        if(!listing && f.Length>=5 && previousActor!=null && f[3].Length!=0 && f[4].Length!=0 && previousActor!=string.Concat(f[3],"\t",f[4]))BreakBalance();
        if(f.Length<2||!long.TryParse(f[1],NumberStyles.None,CultureInfo.InvariantCulture,out long seq)){
            clean=false;return -1;
        }
        if(seq<=priorSeq){
            BreakBalance();
            if(Generation!=null)ledger.Rewards.ResetAt(Generation,at);
        }
        priorSeq=seq;LastSequence=Math.Max(LastSequence,seq);LatestTime=Math.Max(LatestTime,at);
        return seq;
    }
    private long previousAt, previousBalance,previousLine,lineNumber;
    public Action<ResidualEvidence>? LargeResidual {get;set;}
    public int DamagedLines { get; private set; }
    public bool AtLineBoundary=>lowByte<0 && !skip && line.Length==0;
    // A pre-session fragment marked for skipping is not a new action.
    public bool PendingAction=>!skip && !AtLineBoundary;

    public ActionLogReader(TimeZoneInfo zone, IncomeLedger ledger)
    {
        this.zone = zone;
        this.ledger = ledger;
    }

    // Offline callers may supply exactly the prefix frozen at session start.
    public static void QueuePriorUses(Stream file,long length,TimeZoneInfo zone,IncomeLedger ledger)
    {
        var scan=new PriorRareUses(ledger.StartTime,zone);
        scan.Read(file,length);
        scan.Publish(ledger);
    }

    public void SkipPartialLine(byte? trailingLowByte)
    {
        line.SetLength(0);
        lowByte = trailingLowByte.HasValue ? trailingLowByte.Value : -1;
        skip = true;
        BreakBalance();
    }

    // Balance, kill-count evidence and already credited pickups have different
    // lifetimes. A balance is never restored just because a gap was resolved.
    private readonly record struct CountPosition(long At, long Sequence, string Account, string Character)
    {
        internal bool Follows(CountPosition previous) =>
            Sequence - 1 == previous.Sequence && At >= previous.At &&
            Account == previous.Account && Character == previous.Character;
    }

    private CountPosition? countAnchor;
    private ReadGap? pendingGap;
    private bool verified;
    private ReadBatch? lastRead;
    public bool SessionActivity { get; private set; }
    internal bool ReadIn(ReadBatch batch) => ReferenceEquals(lastRead, batch);

    private void ResetMoney()
    {
        previousActor = null;
        clean = listingSinceBalance = false;
        balanceSeq = -1;
        occupied.Clear();
    }

    public void BreakBalance()
    {
        countAnchor = null;
        pendingGap = null;
        verified = false;
        ResetMoney();
    }

    public void ReadThrough()
    {
        // Never close a gap with an incomplete pickup still in the decoder.
        if (!AtLineBoundary) return;
        lastRead = ledger.Pickups.CurrentBatch;
        if (verified && pendingGap != null)
        {
            ledger.Pickups.Recovered(pendingGap);
            pendingGap = null;
            verified = false;
        }
    }

    public void Disappeared(long? unreadFrom)
    {
        var last = countAnchor;
        BreakBalance();
        if (!SessionActivity) return;

        long from = lastRead?.ReceivedAt ?? unreadFrom ?? ledger.CountReadThrough;
        pendingGap = ledger.Pickups.MissedPoll(this, from);
        countAnchor = last;
    }

    private void CountRow(bool valid, long at, long sequence, string[] fields)
    {
        if (!valid || at < ledger.StartTime)
        {
            countAnchor = null;
            return;
        }

        SessionActivity = true;
        var row = new CountPosition(at, sequence, fields[3], fields[4]);
        if (countAnchor is {} before && row.Follows(before))
        {
            if (pendingGap != null && !verified) verified = true;
            else ledger.Pickups.Bracket(before.At, at);
        }
        else if (pendingGap != null && !verified)
        {
            ledger.Pickups.BrokenContinuation(pendingGap);
            pendingGap = null;
        }
        countAnchor = row;
    }

    public void Feed(ReadOnlySpan<byte> bytes, bool baselineOnly = false)
    {
        foreach (byte value in bytes)
        {
            if (lowByte < 0)
            {
                lowByte = value;
                continue;
            }

            int unit = lowByte | (value << 8);
            lowByte = -1;
            if (expectBom)
            {
                if (unit != 0xfeff)
                    throw new InvalidDataException("ActionLog requires a UTF-16LE BOM.");
                expectBom = false;
                continue;
            }

            if (unit == 10)
            {
                lineNumber++;
                if (!skip)
                    Parse(Encoding.Unicode.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r'), baselineOnly);
                line.SetLength(0);
                skip = false;
            }
            else if (!skip)
            {
                if (line.Length >= MaxLineBytes)
                {
                    skip = true;
                    DamagedLines++;
                    BreakBalance();
                    line.SetLength(0);
                }
                else
                {
                    line.WriteByte((byte)unit);
                    line.WriteByte(value);
                }
            }
        }
    }

    private static long? Field(string field, string name)
    {
        if (!field.StartsWith(name, StringComparison.Ordinal) || !field.EndsWith(')'))
            return null;
        var digits = field.AsSpan(name.Length, field.Length - name.Length - 1);
        return long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long n) && n is >= -1000000000000000 and <= 1000000000000000 ? n : null;
    }

    private static bool WarehouseTransfer(ReadOnlySpan<char> tag) =>
        tag is "[Warehouse-N-Meseta]" or "[Warehouse-Meseta]";

    private const string ListingTag = "[DisplayToShop-SetValue]";
    private static bool PositiveField(string field, string prefix) =>
        field.StartsWith(prefix, StringComparison.Ordinal) && field.EndsWith(')') &&
        long.TryParse(field.AsSpan(prefix.Length,field.Length-prefix.Length-1),
            NumberStyles.None,CultureInfo.InvariantCulture,out long value) &&
        value is >0 and <=1_000_000_000_000_000;

    // Called only for the exact event column. No listing layout has actor columns.
    private static bool ListingFields(string[] f) =>
        f.Length is 5 or 6 && !string.IsNullOrWhiteSpace(f[3]) &&
        (f.Length==5 || f[4]=="attr:NONE(0)" || PositiveField(f[4],"Num(")) &&
        PositiveField(f[^1],"N-Meseta(");

    // A frozen prefix can overlap the first recorded second. Only retain
    // sequence occupancy when the left balance can open an in-session window.
    private void Occupy(long sequence,bool baselineOnly)
    {
        if(Generation!=null && clean && sequence>=0 && (!baselineOnly || previousAt>=ledger.StartTime))
            occupied.Add(sequence);
    }

    // The backwards scan must also stop at transfers with no monetary fields.
    // Only the event column can identify a transfer or a listing.
    public static bool BalanceBoundary(ReadOnlySpan<char> row)
    {
        Span<Range> fields = stackalloc Range[4];
        int count = row.Split(fields, '\t');
        var tag = count >= 3 ? row[fields[2]] : default;
        if(tag is ListingTag) return !ListingFields(row.ToString().Split('\t'));
        return WarehouseTransfer(tag) || row.Contains("N-Meseta(", StringComparison.Ordinal);
    }

    private void Parse(string text, bool baselineOnly)
    {
        var f=text.Split('\t');
        bool transfer=f.Length>=3 && WarehouseTransfer(f[2]);
        bool listing=f.Length>=3 && f[2]==ListingTag;
        bool money=transfer || listing || text.Contains("N-Meseta(",StringComparison.Ordinal);
        if(!LogTime.Try(f[0],zone,out long at,out bool ambiguous)){
            if(money || f.Length>=5){DamagedLines++;BreakBalance();Fault?.Invoke("action_time");}
            return;
        }
        if(AwaitingContinuation){
            // This is a replay after an observed generation, not an initial scan
            // with an unknown offset. A copied row must not supply a balance,
            // a sequence restart, a movement, or any evidence for this generation.
            if(baselineOnly || ambiguous || at<ledger.StartTime || at<recoveryTime ||
                f.Length<5 || f[3].Length==0 || f[4].Length==0 ||
                !long.TryParse(f[1],NumberStyles.None,CultureInfo.InvariantCulture,out long next) ||
                next<=recoveryFloor)return;
            BreakBalance();
            AwaitingContinuation=Recovering=false;
        }
        long prev=priorSeq;
        long sequenceLimit=LastSequence, timeLimit=LatestTime;
        long sequence=ObserveOrder(f,at,listing);
        if(Recovering){
            // A frozen position was unavailable. Never infer a difference in this prefix.
            baselineOnly=at<ledger.StartTime || sequence<0 || sequence<=recoveryFloor || at<recoveryTime ||
                sequence<=prev || ambiguous || f.Length<5 || f[3].Length==0 || f[4].Length==0;
            recoveryFloor=Math.Max(sequence,recoveryFloor);recoveryTime=Math.Max(at,recoveryTime);
        }
        if((listing || listingSinceBalance) && (at<timeLimit || ambiguous || sequence<0))
            BreakBalance();
        if(listing){
            // Preserve order and occupancy, never infer the actor or fill a count gap.
            countAnchor=null;
            if(ambiguous || sequence<0 || !ListingFields(f)){DamagedLines++;BreakBalance();return;}
            if(!baselineOnly && at>=ledger.StartTime)SessionActivity = true;
            // A valid price cannot establish continuity. It also cannot
            // undo a bridge already verified before this file's read end.
            if (!verified) pendingGap = null;
            if(!clean){ResetMoney();return;}
            listingSinceBalance=true;
            Occupy(sequence,baselineOnly);
            return;
        }
        bool valid=!baselineOnly && !ambiguous && sequence>=0 && f.Length>=5 && f[3].Length>0 && f[4].Length>0;
        if(valid)ledger.Pickups.Observe(at,sequence,f);
        if(!money){
            CountRow(valid, at, sequence, f);
            Occupy(sequence,baselineOnly);
            return;
        }
        listingSinceBalance=false;
        if(f.Length<6){DamagedLines++;BreakBalance();return;}
        if (transfer)
        {
            // No receipt or delta. The row is still evidence of log coverage.
            CountRow(valid, at, sequence, f);
            ResetMoney();
            // Even after recovery has resumed, a repeated or out-of-order
            // transfer must never rewind the hand balance.
            if (ambiguous || sequence<=sequenceLimit || at<timeLimit || f[3].Length==0 || f[4].Length==0) return;
            long? hand = null;
            for (int i=5; i<f.Length; i++)
            {
                if (!f[i].StartsWith("CurrentN-Meseta(",StringComparison.Ordinal)) continue;
                if (hand.HasValue || Field(f[i],"CurrentN-Meseta(") is not long current || current<0)
                    return;
                hand=current;
            }
            if (hand.HasValue)
            {
                previousBalance=hand.Value;previousLine=lineNumber;previousAt=at;
                previousActor=string.Concat(f[3],"\t",f[4]);
                balanceSeq=sequence;clean=true;
            }
            return;
        }
        long? amount = null, balance = null;
        for (int i = 5; i < f.Length; i++)
        {
            amount = Field(f[i], "N-Meseta(") ?? amount;
            if (Field(f[i], "CurrentN-Meseta(")is long v && v >= 0)
                balance = v;
        }

        if (amount is null && balance is null)
        {
            DamagedLines++;
            BreakBalance();
            return;
        }


        // Keep ObserveOrder's existing sequence-break and reward rules. A replay
        // must not contribute money, cover unread time or seed a stale balance.
        if (valid && at>=ledger.StartTime && f[2]=="[Pickup]" && amount is >0 && !FirstPickup(text))
        {
            BreakBalance();
            return;
        }
        CountRow(valid, at, sequence, f);
        string actor = string.Concat(f[3], "\t", f[4]);
        if (!baselineOnly && amount is long n)
        {
            var explicitAmount = n < 0 ? new Income(Spending: -n) : f[2] == "[Pickup]" ? new Income(Direct: n) : new Income(Other: n);
            ledger.AddParsed(new(at, at + 1_000_000_000L, IncomeSource.Explicit), explicitAmount,f[2],
                !ambiguous && f[3].Length>0 && f[4].Length>0 ? sequence : -1,f,this);
            if (!Recovering && balance.HasValue && previousActor == actor && previousAt <= at)
            {
                long delta = balance.Value - previousBalance - n;
                var window=new IncomeWindow(previousAt,at+1_000_000_000L,IncomeSource.Residual);
                int count=ledger.Receipts.Count;
                ledger.Add(window,delta >= 0 ? new Income(Residual: delta) : new Income(Negative: -delta),f[2]);
                if(Generation!=null)
                    ledger.Rewards.Observe(Generation,balanceSeq,sequence,f[4],window,delta,
                        ledger.Receipts.Count>count?ledger.Receipts[^1].Id:0,
                        clean && !ambiguous,occupied);
                if(delta>=1000 && window.Until>ledger.StartTime && LargeResidual!=null){
                    try{LargeResidual(new(ledger.Receipts.Count>count?ledger.Receipts[^1].Id:0,window,delta,previousBalance,balance.Value,n,previousLine,lineNumber));}
                    catch(Exception err){System.Diagnostics.Trace.WriteLine($"{err.GetType().Name} 0x{err.HResult:X8}");}
                }
            }
        }

        clean=balance.HasValue && sequence>=0 && f[3].Length!=0 && !ambiguous;
        occupied.Clear();balanceSeq=sequence;
        previousActor = balance.HasValue ? actor : null;
        previousBalance = balance.GetValueOrDefault();
        previousAt = at;previousLine=lineNumber;
    }
}

public enum IncomeSource
{
    Explicit,
    Residual
}

public readonly record struct IncomeWindow(long From, long Until, IncomeSource Source);
public readonly record struct Income(long Direct = 0, long Residual = 0, long Other = 0, long Spending = 0, long Negative = 0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public long Correction {get;init;}
    public long Farming => checked(Direct + Residual + Correction);

    public static Income operator +(Income a, Income b) => new(a.Direct + b.Direct, a.Residual + b.Residual, a.Other + b.Other, a.Spending + b.Spending, a.Negative + b.Negative){Correction=checked(a.Correction+b.Correction)};
}

public readonly record struct LargeIncome(IncomeWindow Window, long Amount);
public sealed class IncomeLedger(long sessionStart, long threshold)
{
    // LogStart.Key adds #epoch on replacement/truncation. Keep that epoch for
    // balance and reward isolation but share pickup identity within one file name.
    private readonly Dictionary<string,HashSet<(Guid,Guid)>> pickupRows = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<(Guid,Guid)> PickupRows(string generation)
    {
        int epoch=generation.IndexOf('#');
        string file=epoch<0 ? generation : generation[..epoch];
        if (!pickupRows.TryGetValue(file,out var rows)) pickupRows.Add(file,rows=new());
        return rows;
    }
    internal PickupBook Pickups {get;}=new(sessionStart,threshold);
    // Count coverage is independent of the I/O and boost discontinuity flags.
    public long CountReadThrough=>Pickups.PolledThrough;
    public void NoteCountAccess(bool blocked,bool caughtUp,long? activeFrom,long? lostFrom,bool onlyIdleFaults=false)=>
        Pickups.NoteAccess(blocked,caughtUp,activeFrom,lostFrom,onlyIdleFaults);
    public RewardBook Rewards {get;}=new(sessionStart,threshold);
    public long StartTime=>sessionStart;
    private readonly Dictionary<IncomeWindow, Income> bins = [];
    private readonly List<LargeIncome> large = [];
    public IReadOnlyDictionary<IncomeWindow, Income> Bins => bins;
    public IReadOnlyList<LargeIncome> Large => large;

    public event Action<IncomeWindow,Income>? Added;
    public List<Receipt> Receipts {get;}=[];
    public event Action<IncomeWindow,Income,string?>? Classified;
    public void Add(IncomeWindow key, Income value,string? tag=null)=>AddParsed(key,value,tag,null);
    internal void AddParsed(IncomeWindow key, Income value,string? tag,long? sequence,string[]? fields=null,ActionLogReader? source=null)
    {
        if (value == default || key.Until <= sessionStart)
            return;
        if(key.Source==IncomeSource.Explicit && value.Direct>0 && tag is null or "[Pickup]")
            Pickups.Add(key,value.Direct,sequence,fields,source);
        var route=key.Source==IncomeSource.Residual?Route.Unclassified:IncomeCorrections.Classify(tag);
        if(value.Direct>0)route=Route.Pickup;
        bool sale=IncomeCorrections.Sale(route) && value.Other>0;
        if(sale || value.Farming>=threshold && value.Farming>0)
            Receipts.Add(new(Receipts.Count+1,key,sale?value.Other:value.Farming,route,tag));
        Classified?.Invoke(key,value,tag);
        Added?.Invoke(key,value);
        bins[key] = bins.GetValueOrDefault(key) + value;
        if (value.Farming > 0 && value.Farming >= threshold)
            large.Add(new(key, value.Farming));
    }
}
