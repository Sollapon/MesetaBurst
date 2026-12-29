using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace Meseta.Measurement;
public static class ExportName
{
    public static string Stem(Checkpoint session,DateTime startLocal)
    {
        string area=string.Concat(session.Conditions.Field.Select(c=>c<' '||"<>:\"/\\|?*".Contains(c)?'_':c)).Trim().TrimEnd('.');
        // Keep room for rank and collision suffix within the Windows component limit.
        if(area.Length>160)area=area[..(char.IsHighSurrogate(area[159])?159:160)];
        string stem="MB_"+startLocal.ToString("yyyyMMdd_HHmmss",System.Globalization.CultureInfo.InvariantCulture);
        if(area.Length>0)stem+="_"+area;
        if(session.Conditions.Rank is int rank)stem+="_R"+rank;
        return stem;
    }
    // Generate names only. The storage layer verifies origin and identity before asking
    // about replacement. Even a byte-for-byte copy with the right ID is not sufficient.
    public static IEnumerable<string> Candidates(string folder,Checkpoint session,DateTime startLocal,string? chosenFile=null){
        string stem=chosenFile==null?Stem(session,startLocal):Path.GetFileName(chosenFile);
        var extension=".json";
        if(chosenFile!=null&&stem.EndsWith(".json",StringComparison.OrdinalIgnoreCase)){
            extension=stem[^5..];stem=stem[..^5];
        }
        if(string.IsNullOrWhiteSpace(stem))stem=Stem(session,startLocal);
        for(long n=1;n<long.MaxValue;n++){
            string suffix=n==1?"":"_"+n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string part=stem;
            if(n>1&&part.Length+suffix.Length+extension.Length>255){
                int cut=255-suffix.Length-extension.Length;
                part=part[..(char.IsHighSurrogate(part[cut-1])?cut-1:cut)];
            }
            yield return Path.Combine(folder,part+suffix+extension);
        }
    }

}
