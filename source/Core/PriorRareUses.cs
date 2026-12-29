using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Meseta.Measurement;

// One private collector per lookback. No ledger access on the file reading thread.
// Accept only complete UTF-16LE [Use] rows. Do not establish coverage or update
// balances, generation, rewards, sequence numbers, pickup counts or current offsets.
public sealed class PriorRareUses(long start,TimeZoneInfo zone)
{
    private readonly List<((string,string) Owner,Observation Item)> items=[];
    internal static bool InRange(long at,long origin)=>
        at<origin && unchecked((ulong)(origin-at))<=3600UL*1_000_000_000;
    private static readonly Encoding Utf16=new UnicodeEncoding(false,false,true);

    private static readonly byte[] UseMarker=Encoding.Unicode.GetBytes("\t[Use]\t");

    public void Read(Stream file,long length,CancellationToken token=default)
    {
        const int chunk=65536; // never read beyond the frozen end, even on concurrent append
        if(length<2)return;
        if(file.Length<length)throw new EndOfStreamException();
        file.Position=0;
        if(file.ReadByte()!=255||file.ReadByte()!=254)throw new InvalidDataException("encoding");
        byte[] block=new byte[chunk];
        long end=length&~1L,until=-1,undated=0;
        // Parse only tiny timestamp and event prefixes for ordinary rows. A block
        // with no in-range timestamps marks the lower bound in chronological logs.
        while(end>2){
            token.ThrowIfCancellationRequested();
            int size=(int)Math.Min(end-2,chunk);
            long from=end-size;
            file.Position=from;
            file.ReadExactly(block,0,size);
            bool old=false,recent=false;
            for(int pos=size-2;pos>=(from==2?-2:0);pos-=2){
                if(pos>=0 && (block[pos]!=10||block[pos+1]!=0))continue;
                long offset=from+pos+2;
                long bytes=until-offset;
                until=offset-2;
                if(bytes<40)continue;
                int count=(int)Math.Min(bytes,160);
                ReadOnlySpan<byte> prefix;
                if(pos+2+count<=size)prefix=block.AsSpan(pos+2,count);
                else{
                    file.Position=offset;
                    var small=new byte[count];file.ReadExactly(small);prefix=small;
                }
                if(prefix[38]!=9||prefix[39]!=0||
                    !LogTime.Try(Encoding.Unicode.GetString(prefix[..38]),zone,out long at,out bool ambiguous)||
                    ambiguous)continue;
                if(at>=start){recent=true;continue;}
                if(!InRange(at,start)){old=true;continue;}
                recent=true;
                if(prefix[40..].IndexOf(UseMarker)<0)continue;
                if(bytes>1024*1024)throw new InvalidDataException("line");
                string row;
                if(pos+2+bytes<=size)row=Utf16.GetString(block,pos+2,(int)bytes);
                else{
                    file.Position=offset;
                    var data=new byte[(int)bytes];file.ReadExactly(data);row=Utf16.GetString(data);
                }
                var fields=row.TrimEnd('\r').Split('\t');
                if(fields.Length<6 || fields[2]!="[Use]" || fields[3].Length==0 || fields[4].Length==0 ||
                    !long.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out long seq))continue;
                if(PickupBook.ReadItem(fields[5],at,seq,true) is {} item)
                    items.Add(((fields[3],fields[4]),item));
            }
            if(old&&!recent)break;
            // A malformed file must not cause an unbounded scan looking for a
            // first timestamp. Allow the normal 1 MiB line plus the end block.
            undated=recent?0:undated+size;
            if(undated>1024*1024+chunk)throw new InvalidDataException("timestamps");
            end=from;
        }
    }

    // Called once on the meter worker after all split files are available.
    public void Publish(IncomeLedger ledger)
    {
        if(ledger.StartTime!=start)throw new ArgumentException("session");
        foreach(var (owner,item) in items.OrderBy(x=>x.Item.At).ThenBy(x=>x.Item.Sequence))
            ledger.Pickups.Use(owner,item);
        items.Clear();
    }
}
