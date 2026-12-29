using System.IO;
using System.Text.Json;
using Meseta.Measurement;
namespace MesetaOverlayProbe;

// Both the single file and folder selection paths use this exact serializer.
internal static class SessionExport
{
    static readonly JsonSerializerOptions formatted=new(){WriteIndented=true};
    internal static string Participation(Checkpoint s,BurstRecord b)=>s.Current==b.Id?
        (b.StartReason.StartsWith("partial")?"途中参加・進行中":b.StartReason.Contains("fixed5")?"固定5・進行中":"進行中"):
        IncomeCorrections.Eligible(s,b,3)?"完全":b.StartReason.Contains("fixed5")?"固定5":b.StartReason.StartsWith("partial")?"途中参加":"部分・参考";
    static object Attributes(string spec,NoticeAttributes a){
        bool unresolved=(!ProductVersion.Supported(spec)||spec=="1.57") && a.Conflict && !a.EncoreConflict;
        return new {
            F=unresolved?"unknown":a.F, Encore=unresolved?"unknown":a.Encore, a.ClimaxSeen,
            FConflict=!unresolved&&a.Conflict, a.EncoreConflict
        };
    }
    internal static byte[] Encode(Checkpoint raw){
        var s=IncomeCorrections.Project(raw);var c=s.Conditions;
        var payload=new {
            schema=ProductVersion.ExportSchema,tool=typeof(SessionExport).Assembly.GetName().Version?.ToString(3),
            s.Id,s.Start,s.Elapsed,s.Status,conditions=new{c.Field,c.Rank,c.Meseta,c.Rare,c.Notes},
            income=new{total=s.Total.Farming,burst=s.Burst.Farming,normal=s.Normal.Farming,unknown=s.Unknown.Farming,
                s.SessionExtra,excluded=IncomeCorrections.Excluded(s),autoSale=IncomeCorrections.SmallIncluded(s)?IncomeCorrections.SmallResidual(s):0},
            s.BurstNs,s.NormalNs,s.UnknownNs,
            bursts=s.Bursts.Select(b=>new{b.Id,b.Start,b.End,b.KnownNs,b.NominalClass,
                Attributes=Attributes(s.Specification,b.Attributes),b.GroupId,b.GroupEncore,
                participation=Participation(s,b),eligible=IncomeCorrections.Eligible(s,b,3),income=b.Amount.Farming}),
            s.Specification,s.MissingNs,s.ReadErrors,s.Resets
        };
        var node=JsonSerializer.SerializeToNode(payload)!.AsObject();
        if(ProductVersion.HasKills(s.Specification)){
            for(int i=0;i<s.Bursts.Length;i++)node["bursts"]![i]!["estimatedKills"]=s.Bursts[i].EstimatedKills;
        }
        if(ProductVersion.Supported(s.Specification)){node.Remove("UnknownNs");node["income"]!.AsObject().Remove("unknown");}
        else {node.Remove("MissingNs");node["income"]!["manual"]=IncomeCorrections.Lines(s).Where(x=>x.Raw.Route==Route.Manual).Sum(x=>x.Included);}
        if(ProductVersion.HasRewardGroups(s.Specification))
            node["income"]!["groups"]=JsonSerializer.SerializeToNode(IncomeCorrections.Groups(s));
        return JsonSerializer.SerializeToUtf8Bytes(node,formatted);
    }
    internal enum Status { Saved, Declined, Failed }
    internal sealed record Outcome(Guid Id,string File,Status State,string? Notice,bool Renamed);
    internal static Outcome[] Write(Checkpoint[] rows,string folder,string? chosenFile,Func<string,bool> confirm){
        if(rows.Length==0)return [];
        folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        using var destination=new Meseta.Storage.JsonDestination(folder,PortablePaths.Data);
        var results=new List<Outcome>(rows.Length);
        foreach(var s in rows){
            string name=chosenFile??"";
            try{
                var options=ExportName.Candidates(folder,s,DateTimeOffset.FromUnixTimeMilliseconds(s.Start/1000000).LocalDateTime,chosenFile);
                string requested=name=options.First();
                if(chosenFile!=null&&(rows.Length!=1||Path.GetDirectoryName(Path.GetFullPath(chosenFile,folder))!=folder))
                    throw new IOException("選択した出力先を確認できません。");
                var result=destination.Write(options,s.Id,Encode(s),path=>confirm(path),path=>name=path);
                results.Add(new(s.Id,result.Path,result.Declined?Status.Declined:Status.Saved,result.Notice,result.Path!=requested));
            }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or OverflowException or NotSupportedException){
                results.Add(new(s.Id,name,Status.Failed,ex.Message,false));
            }
        }
        return results.ToArray();
    }
}
