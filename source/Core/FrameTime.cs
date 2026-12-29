namespace Meseta.Measurement;

// QPC in WGC's 100 ns units. A positive source time is evidence even when unusable.
public static class FrameTime
{
    public static long? Select(bool available,long source,long read,long floor,long previous){
        long time=available && source>0 ? source : read;
        if(time<floor || time>read || time<=previous || read-time>600_000_000L)return null;
        return time;
    }
}
