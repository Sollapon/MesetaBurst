using System;

namespace Meseta.Measurement;

// Reuse one instance per capture stream. Opaque, densely packed RGBA8.
// Outputs 0 for absent / ambiguous, 1 to 3 for start, climax and encore,
// or 4 to 6 for the same families with independent F evidence.
internal sealed class RefinedNotice
{
    const int W=432,H=52,D=W-4,Unit=1<<22;
    readonly float[] strip=new float[W*H];
    readonly float[] sums=new float[D+1];
    // Separable bilinear with pixel centres and per-pass rounding. Only sample
    // the title strip, caching the tap ranges on resolution changes.
    readonly record struct Tap(int Left,int[] Weight);
    static Tap[] Plan(int src,int dst,int start,int count)
    {
        var plan=new Tap[count];
        double step=(double)src/dst,radius=Math.Max(1,step);
        for(int i=0;i<count;i++)
        {
            double at=(start+i+.5)*step;
            int a=Math.Max(0,(int)(at-radius+.5)),b=Math.Min(src,(int)(at+radius+.5));
            var weights=new int[b-a];
            double SumAt(int j)=>Math.Max(0,1-Math.Abs((j-at+.5)/radius));
            double total=0;
            for(int j=a;j<b;j++)total+=SumAt(j);
            for(int j=a;j<b;j++)weights[j-a]=(int)(SumAt(j)/total*Unit+.5);
            plan[i]=new(a,weights);
        }
        return plan;
    }
    int sourceW,sourceH;
    Tap[] xp=[],yp=[];
    byte[] scratch=[];
    void Resize(ReadOnlySpan<byte> image,int w,int h)
    {
        if(w!=sourceW || h!=sourceH)
        {
            xp=Plan(w,800,184,W);yp=Plan(h,140,26,H);
            sourceW=w;sourceH=h;
            scratch=new byte[(yp[^1].Left+yp[^1].Weight.Length-yp[0].Left)*W*3];
        }
        int start=yp[0].Left,rows=scratch.Length/(W*3);
        int t=0;
        for(int y=start;y<start+rows;y++)
            foreach(var x in xp)
            {
                int p=4*(y*w+x.Left),r=Unit/2,g=r,b=r;
                foreach(int v in x.Weight)
                {
                    r+=v*image[p];g+=v*image[p+1];b+=v*image[p+2];p+=4;
                }
                scratch[t++]=(byte)(r>>22);scratch[t++]=(byte)(g>>22);scratch[t++]=(byte)(b>>22);
            }
        t=0;
        foreach(var y in yp)
            for(int x=0;x<W;x++)
            {
                int p=3*((y.Left-start)*W+x),r=Unit/2,g=r,b=r;
                foreach(int v in y.Weight)
                {
                    r+=v*scratch[p];g+=v*scratch[p+1];b+=v*scratch[p+2];p+=W*3;
                }
                strip[t++]=((r>>22)+(g>>22)+(b>>22))*(1f/3);
            }
    }

    const int Pad=4;
    // Mean horizontal contrast, with optional spatial bounds for the F extension.
    float Texture(int a,int b,int left=0,int right=420)
    {
        float sum=0;
        for(int y=a+Pad;y<b+Pad;y++)
            for(int p=y*W+Pad+left;p<y*W+Pad+right;p++)
                sum+=Math.Abs(strip[p+4]-strip[p]);
        return sum/((b-a)*(right-left));
    }

    // Find a title's vertical displacement. Both cap height and the outer
    // baseline must agree, so the top edge alone cannot relabel a shifted line.
    float FitY(int radius,bool start,out int offset)
    {
        float best=0;
        offset=0;
        int top=start?8:12;
        for(int y=-radius;y<=radius;y++)
        {
            float onset=Edge(top+y,top+y+2);
            float surrounding=Edge(top+y-1,top+y+5);
            float bottom=Edge((start?31:29)+y,(start?33:31)+y);
            float before=Texture(top-2+y,top+1+y);
            float below=Texture(34+y,37+y);
            float inside=Texture(top+2+y,top+5+y);
            float shape=(onset+1)/(surrounding+1);
            if(shape<1.15f)continue;
            float score=onset+.45f*bottom+.55f*inside-before-below;
            if(score>best){best=score;offset=y;}
        }
        return best;
    }

    float Edge(int a,int b)
    {
        float sum=0;
        for(int i=(a+Pad)*W;i<(b+Pad)*W;i++)
            sum+=Math.Abs(strip[i+2*W]-strip[i]);
        return sum/((b-a)*W);
    }

    // Ignore a wide blank strip only when horizontal contrast is
    // consistently negligible through the full height of the lettering.
    int leftGap,rightGap;
    bool Occluded(int a,int b)=>rightGap>leftGap && a<rightGap && b>leftGap;
    void LocateGap(int dy)
    {
        leftGap=rightGap=0;
        int start=0;
        for(int x=0;x<424;x++)
        {
            float c=0;
            for(int y=8+dy+Pad;y<35+dy+Pad && c<32;y++)
            {
                int j=y*W+x+Pad;
                c+=Math.Abs(strip[j+1]-strip[j]);
            }
            if(c>=32)start=x+1;
            else if(x+1-start>=34 && x+1-start>rightGap-leftGap)
            {
                leftGap=start;rightGap=x+1;
            }
        }
        if(rightGap-leftGap>120)leftGap=rightGap=0;
    }
    float Projection(int dy)
    {
        Array.Clear(sums);
        for(int y=14+dy+Pad;y<32+dy+Pad;y++)
            for(int x=0;x<D;x++)
            {
                int p=y*W+x;
                sums[x+1]+=Math.Abs(strip[p+4]-strip[p]);
            }
        for(int i=1;i<=D;i++) sums[i]=sums[i-1]+sums[i]/18;
        float power=(sums[D-Pad]-sums[Pad])/420;
        if(power<=0)return 0;
        for(int i=1;i<=D;i++)sums[i]/=power;
        LocateGap(dy);
        for(int i=Pad;i<420+Pad;i+=105)
            if(sums[i+105]-sums[i]<.14f*105 && !Occluded(i-Pad,i+105-Pad))return 0;
        return power;
    }

    // Horizontal difference samples are centred two columns from their origin.
    float Span(int a,int b)=>(sums[b+Pad-2]-sums[a+Pad-2])/(b-a);
    float Join(int edge,int length)
    {
        if(Occluded(edge-3,edge+4))return .5f;
        float gap=Span(edge-length,edge);
        float stroke=Span(edge,edge+7);
        return (1-Math.Min(1.5f,gap))*.6f + Math.Min(1.5f,stroke)*.4f;
    }

    // Geometric word boundaries, not a stored pattern of glyph pixels.
    // The F variant moves the first gap left, but moves the suffix right.
    float Spacing(int family,bool wide,int dx)
    {
        if(family==1)
        {
            int left=(wide?32:51)+dx, word=(wide?166:184)+dx, end=(wide?338:357)+dx;
            return .4f*Join(word,25)+.3f*Join(left,13)
                +.30f*(.4f*Math.Min(1.5f,Span(end-7,end))+.6f*(1-Math.Min(1.5f,Span(end,end+23))));
        }
        bool encore=family==3;
        int word1=(encore?105:114)-(wide?21:0)+dx;
        int suffix=(encore?247:254)+(wide?22:0)+dx;
        int margin=(encore?15:26)-(wide?21:0)+dx;
        float first=Join(word1,8);
        float second=Join(suffix,7);
        float outer=wide ? (encore?Join(11+dx,7):Join(6+dx,4)) : Join(margin,10);
        float agreement=.43f*first+.34f*second+.23f*outer;
        if(wide)
        {
            if(!Occluded(402,424))
            {
                // A wide title should reach the right margin. If the first
                // gaps disappear, use the last visible edge as a tie-breaker.
                float tail=Math.Min(1.0f,Span(406+dx,416+dx));
                agreement+=.17f*(2*tail-1);
                if(!Occluded(0,118))return agreement;
                float boundary=Math.Min(1f,Span(411+dx,416+dx));
                agreement+=.12f*(encore?1-2*boundary:2*boundary-1);
            }
            return agreement;
        }
        // A shifted short title and a longer title can put both initial
        // spaces at the same coordinates. Check where the suffix ends.
        int suffixEnd=(encore?403:394)+dx;
        float stroke=Math.Min(1.3f,Span(suffixEnd-9,suffixEnd));
        float space=Math.Min(1.3f,Span(suffixEnd+2,suffixEnd+18));
        return agreement+.15f*(Math.Min(1f,stroke)-2f*space);
    }

    // A wider heading is only an F if local strokes extend both above and
    // below the capitals, relative to the adjacent background and title.
    float Extension(bool tall,int dx,int dy,float power)
    {
        int left=(tall?365:220)+dx,right=(tall?408:270)+dx;
        float a=Texture(dy,9+dy,left,right);
        float b=Texture(34+dy,44+dy,left,right);
        float other=Texture(dy,9+dy,50,200)+Texture(34+dy,44+dy,50,200);
        return (Math.Min(a,b)*1.4f+.3f*(a+b)-.65f*other)/power;
    }

    public int Read(ReadOnlySpan<byte> image,int w,int h,bool align, out double score, out double margin)
    {
        score=margin=0;
        if(image.IsEmpty || w==0 || h==0)return 0;
        if(w<0 || h<0 || (long)w*h>image.Length/4)throw new ArgumentException("Incomplete image");
        if(w==800 && h==140)
        {
            int t=0;
            for(int y=26;y<78;y++)
                for(int p=4*(y*w+184);p<4*(y*w+616);p+=4)
                    strip[t++]=(image[p]+image[p+1]+image[p+2])*(1f/3);
        }
        else Resize(image,w,h);

        // Early rejection does not assume the exact row of the top edge.
        float centre=Texture(17,28);
        float floor=align?2.5f:5;
        if(centre<floor)return 0;
        float away=(Texture(0,6)+Texture(38,44))*.5f;
        if(centre<1.65f*(away+.5f))return 0;
        int radius=align?(w<800 || h<140 ? 4 : 3):0;
        float start=FitY(radius,true,out int startY);
        float suffix=FitY(radius,false,out int suffixY);
        bool tall=start>suffix;
        float rowConfidence=Math.Max(start,suffix);
        if(rowConfidence<centre*.92f || rowConfidence<Math.Min(start,suffix)*1.10f)return 0;
        int dy=tall?startY:suffixY;
        float power=Projection(dy);
        if(power<floor)return 0;
        float border=(Texture(dy,8+dy)*8+Texture(35+dy,44+dy)*9)/17;
        if(power<2.0f*(border+.6f))return 0;

        // Optimize shifts for each hypothesis, never count different shifts
        // of the same class as independent detections.
        Span<float> fit=stackalloc float[6];
        Span<int> shifts=stackalloc int[6];
        fit.Clear();shifts.Clear();
        for(int family=tall?1:2;family<=(tall?1:3);family++)
            for(int f=0;f<=1;f++)
            {
                int k=family-1+3*f;
                for(int dx=-radius;dx<=radius;dx++)
                {
                    float s=Spacing(family,f!=0,dx);
                    if(s>fit[k]){fit[k]=s;shifts[k]=dx;}
                }
            }

        // Family confidence pools both widths. Decide the variant separately.
        float climax=Math.Max(fit[1],fit[4]),encore=Math.Max(fit[2],fit[5]);
        if(!tall && Math.Abs(climax-encore)<.09f)return 0;
        int familyIndex=tall?0:climax>encore?1:2;
        float normal=fit[familyIndex],wide=fit[familyIndex+3];
        if(Math.Max(normal,wide)<.76f || Math.Abs(normal-wide)<.12f)return 0;
        bool moved=wide>normal;
        int pick=familyIndex+(moved?3:0);
        float ext=Extension(tall,shifts[pick],dy,power);
        // A partially covered F can still be identified by the independent
        // width cues from the two remaining word boundaries.
        bool blocked=Occluded(tall?365:220,tall?409:270);
        if(moved && ext<.10f && !(blocked && wide>.80f && wide-normal>.22f))return 0;
        if(!moved && ext>.28f && !blocked)return 0;
        // Shape fit and separation are diagnostic only, not template correlation.
        score=fit[pick];
        margin=tall ? Math.Abs(normal-wide) : Math.Min(Math.Abs(normal-wide),Math.Abs(climax-encore));
        return pick+1;
    }
}
