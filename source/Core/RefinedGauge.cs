using System;

namespace Meseta.Measurement;

/// <summary>Structural visibility gate. Input is tightly packed RGBA8.</summary>
internal sealed class RefinedGauge
{
    static int Warm(ReadOnlySpan<byte> a, int p) => Math.Min(a[p], a[p+1]);

    // Position of the most concentrated strip of horizontal edges in the
    // heading. No letter shapes or individual edge positions are compared.
    static int Vertical(ReadOnlySpan<byte> a, int w, int h)
    {
        int x0 = w*30/165, x1 = w*112/165;
        int y0 = (int)Math.Round(17d*h/180), y1 = (int)Math.Round(25d*h/180);
        Span<int> scores = stackalloc int[7];
        scores.Clear();
        for(int y=y0-3; y<y1+3; y++)
        {
            int energy=0, last=0;
            for(int x=x0; x<x1; x++)
            {
                int p = (y*w+x)*4;
                int total=a[p]+a[p+1]+a[p+2];
                if(x>x0) energy+=Math.Min(Math.Abs(total-last),300);
                last=total;
            }
            for(int s=-3; s<=3; s++)
                if(y>=y0+s && y<y1+s) scores[3+s]+=energy;
        }
        int best=3;
        for(int i=0; i<7; i++) if(scores[i]>scores[best]) best=i;
        return scores[best]>scores[3]*1.015 ? best-3 : 0;
    }

    // Scan for the long outer edge of the right rim, independent of how
    // many bars are lit. A weak or ambiguous edge defaults to no shift.
    static int Horizontal(ReadOnlySpan<byte> a, int w, int h)
    {
        int x0=(int)Math.Round(133d*w/165), y0=h*39/180, y1=h*152/180;
        // At low resolution the right border is a single sharp step. An
        // extra sample beyond that step can pull the estimate left.
        int beyond=w<150 ? 0 : 4;
        int best=0, peak=0, zero=0;
        for(int s=-3; s<=3; s++)
        {
            int score=0;
            for(int y=y0; y<y1; y++)
            {
                int p=(y*w+x0+s)*4;
                score+=Math.Clamp(Warm(a,p-4)-Warm(a,p+beyond),-100,120);
            }
            if(s==0) zero=score;
            if(score>peak){peak=score;best=s;}
        }
        return peak>(y1-y0)*20 && peak>zero*1.08 ? best : 0;
    }

    // 0 hidden, 1 usable, 2 severe whiteout. A whiteout cannot itself
    // prove that the gauge has lit up, gone dark or changed color.
    public int Read(ReadOnlySpan<byte> image,int w,int h,bool align,
                    out int dx,out int dy,out double gain)
    {
        dx=dy=0;
        gain=1;
        if(w<82 || h<90 || image.IsEmpty) return 0;
        if((long)w*h>image.Length/4) throw new ArgumentException("Incomplete gauge");
        int sx=align ? Horizontal(image,w,h) : 0;
        int sy=align ? Vertical(image,w,h) : 0;
        int X(int x)=>(int)Math.Round((double)w*x/165)+sx;
        int Y(int y)=>(int)Math.Round((double)h*y/180)+sy;
        int x0=X(27),x1=X(115),y0=Y(14),y1=Y(17),y2=Y(25);
        long before=0,inside=0,variation=0;
        for(int y=y0; y<y2; y++)
        {
            int prev=0;
            for(int x=x0; x<x1; x++)
            {
                int p=4*(y*w+x),sum=image[p]+image[p+1]+image[p+2];
                if(y<y1) before+=sum;
                else
                {
                    inside+=sum;
                    if(x>x0) variation+=Math.Abs(sum-prev);
                    prev=sum;
                }
            }
        }
        double lift=inside/(3d*(x1-x0)*(y2-y1))-before/(3d*(x1-x0)*(y1-y0));
        double texture=variation/(3d*(x1-x0-1)*(y2-y1));
        if(lift<6 || texture<4) return 0;
        // A dimmed border supplies an exposure bound. Clipped highlights
        // cannot be recovered, so keep neutral gain for bright controls.
        x0=X(28); x1=X(120); y0=Y(27); y1=Y(31);
        int red=0;
        for(int y=y0; y<y1; y++)
            for(int x=x0; x<x1; x++)
                red=Math.Max(red,image[4*(y*w+x)]);
        double factor=align && red>=135 && red<=232 ? Math.Min(1.5,255d/red) : 1;
        lift*=factor;
        texture*=factor;
        if(lift<10 || texture<6) return 0;

        int minimum=(int)Math.Round(140/factor), delta=(int)Math.Round(30/factor);
        bool Gold(ReadOnlySpan<byte> a,int p)
        {
            int rg=Warm(a,p);
            return rg>=minimum && rg-a[p+2]>=delta;
        }
        int n=0;
        for(int x=x0; x<x1; x++)
            for(int y=y0; y<y1; y++)
                if(Gold(image,4*(y*w+x))){n++;break;}
        double top=(double)n/(x1-x0);
        x0=X(130); x1=X(134); y0=Y(39); y1=Y(152);
        n=0;
        for(int y=y0; y<y1; y++)
            for(int x=x0; x<x1; x++)
                if(Gold(image,4*(y*w+x))){n++;break;}
        double rim=(double)n/(y1-y0);

        // Color evidence is unreliable when a large share of the bar
        // column itself is nearly neutral white. Warm yellow is excluded.
        x0=X(124); x1=X(128); y0=Y(35); y1=Y(155);
        int white=0;
        for(int y=y0; y<y1; y++)
            for(int x=x0; x<x1; x++)
            {
                int p=4*(y*w+x);
                int lo=Math.Min(Warm(image,p),image[p+2]);
                int hi=Math.Max(Math.Max(image[p],image[p+1]),image[p+2]);
                if(lo*factor>=210 && hi-lo<=22) white++;
            }
        double fraction=(double)white / ((x1-x0)*(y1-y0));

        // During the flare the pale band spills well outside the column.
        // Check whether the neighbouring background is washed out too.
        int bright=0,pixels=0;
        if(fraction>=.08)
        {
            int left=X(88),right=X(115);
            for(int y=y0; y<y1; y+=2)
                for(int x=left; x<right; x+=3)
                {
                    int p=4*(y*w+x);
                    int lo=Math.Min(Warm(image,p),image[p+2]);
                    int hi=Math.Max(Math.Max(image[p],image[p+1]),image[p+2]);
                    if(lo*factor>=210 && hi-lo<=22) bright++;
                    pixels++;
                }
        }
        double spill=(double)bright / Math.Max(1,pixels);
        bool flash=spill>=.14 && (fraction>=.63 || (fraction>=.12 && top<.85));
        bool pale=fraction>=.37 || (fraction>=.19 && (texture<13 || top<.45));
        bool visible=(lift>=25 && texture>=18 && top>=.70)
                  || (lift>=15 && texture>=12 && top>=.35 && (rim>=.30 || pale))
                  || (pale && lift>=16 && texture>=6
                      && (rim>=.35 || top>=.20 || (lift>=24 && texture>=15)));
        if(!visible && rim>=.65 && top>=.55)
        {
            int separators=0;
            x0=X(119);x1=X(131);
            ReadOnlySpan<int> centres=[52,76,101,127];
            foreach(int c in centres)
            {
                y0=Y(c-4);y1=Y(c+4);
                n=0;
                for(int y=y0; y<y1; y++)
                    for(int x=x0; x<x1; x++)
                        if(Gold(image,4*(y*w+x))) n++;
                if(n*4>=(x1-x0)*(y1-y0)) separators++;
            }
            visible=separators>=3;
        }
        if(!visible) return 0;
        dx=sx; dy=sy; gain=factor;
        return flash ? 2 : 1;
    }
}
