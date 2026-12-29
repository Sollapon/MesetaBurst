using Meseta.Measurement;
namespace MesetaOverlayProbe;

// Owned by the UI thread. Freeze the last pair sent to the measurement tab,
// independent of newer worker checkpoints, the final history and the next draft.
internal sealed class MeasurementDisplay
{
    Guid? sessionId;
    bool stopped;
    (bool Meseta,bool Rare) lights;

    void Bind(Guid id){
        if(sessionId==id)return;
        sessionId=id;
        stopped=false;
        lights=default;
    }
    internal bool Stopped(MeterView view)=>stopped && sessionId==view.Session?.Id;
    internal void Stop(MeterView? view){
        if(view is not {Active:true,Session:{} active})return;
        Bind(active.Id);
        stopped=true; // Idempotent on save retries. Do not read the worker's current flags.
    }
    internal (bool Meseta,bool Rare) Tab(MeterView view,Checkpoint? shown){
        if(view.Active && view.Session is {} active)Bind(active.Id);
        if(shown==null || sessionId!=shown.Id)return default;
        if(stopped)return lights;
        if(!view.Active)return default;
        lights=(shown.MesetaWarning,shown.RareWarning);
        return lights;
    }

    // Read the same monotonic counter as internal.start, once per UI update.
    internal static bool SuppressPse(MeterView view,long counter100ns)=>
        view.Active && view.ScreenWarning && view.StartCounter100ns is long start &&
        counter100ns-start is >=0 and <TimeSpan.TicksPerSecond;
}
