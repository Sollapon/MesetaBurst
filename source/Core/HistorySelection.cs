using System;
using System.Collections.Generic;
using System.Linq;
namespace Meseta.Measurement;
public sealed class HistorySelection
{
    readonly HashSet<Guid> selected=[];
    Guid? original;int index;
    public int Count=>selected.Count;
    public bool Contains(Guid id)=>selected.Contains(id);
    public void Begin(Guid? current,int currentIndex){original=current;index=currentIndex;selected.Clear();}
    public void Check(Guid id,bool value){if(value)selected.Add(id);else selected.Remove(id);}
    public void SelectAll(IEnumerable<Guid> visible){selected.Clear();selected.UnionWith(visible);}
    public void Filter(IEnumerable<Guid> visible)=>selected.IntersectWith(visible);
    public Guid? Finish(IReadOnlyList<Guid> visible){
        selected.Clear();if(visible.Count==0)return null;
        return original.HasValue&&visible.Contains(original.Value)?original:visible[Math.Clamp(index,0,visible.Count-1)];
    }
}
