using System;
namespace Meseta.Measurement;

// The empirical scale is expressed in percentage points, not fractions.
// Do not use display-rounded percentages to evaluate any rule.
internal static class RareRules
{
    public const string Criteria="registered_182;step=200;N/up/down=400/50/70,1200/40/45,2400/34/34,4800/28/28,9600/23/23;watch=2400/15;plan=60/35,z4.5;restore=2400/5,4800/10";
    const decimal Intercept=22.6355m, Slope=.197427m;
    public static decimal Expected(decimal s)=>Intercept+Slope*s;
    public static decimal Delta(decimal s,int n,int h)=>(100m*h-n*Expected(s))/(Slope*n);
    public static bool Gate(int n,int h,int k,int m)=>n>0 && k*2>=n && m>=3 && k-m>=3 && h*100<99*n && m*100<99*k;
    public static bool Pass(decimal d,decimal main,decimal left,decimal right,decimal threshold)
    {
        int sign=Math.Sign(d);
        return Math.Abs(d)>=threshold && main*sign>=.75m*threshold && left*sign>=10 && right*sign>=10;
    }
    public static bool Restore(decimal d,decimal main,decimal left,decimal right,int width)
    {
        if(width!=2400 && width!=4800)return false;
        bool shortWindow=width==2400;
        return Math.Abs(d)<=(shortWindow?5:10) && Math.Abs(main)<=(shortWindow?10:13) &&
            Math.Max(Math.Abs(left),Math.Abs(right))<=(shortWindow?12:15);
    }
    public static bool Plan(int net,int n,decimal d,decimal main,decimal pp,double z,int leftSign,int rightSign)
    {
        int sign=Math.Sign(net),t=n==200?60:35;
        return Math.Abs((long)net)>=50 && n is 200 or 400 or 600 or 800 or 1000 &&
            leftSign==sign && rightSign==sign && pp*sign>=5 && z*sign>=4.5 && d*sign>=t && main*sign>=.75m*t;
    }
    // Each empirical cell has one designated main pair. Learned and PT
    // hypotheses remain available for money and discovery only.
    public static (PricePair Main,PricePair B,PricePair C) Cell(string name)=>name switch {
        "D1+40"=>(new(30,72),new(28,70),default),
        "D1+50"=>(new(33,78),new(30,75),default),
        "D2+30"=>(new(36,75),new(33,72),new(67,106)),
        "D2+40"=>(new(39,81),new(36,78),new(72,114)),
        "D2+50"=>(new(42,87),new(39,84),new(77,122)),
        "E5+30"=>(new(32,71),new(136,175),default),
        "E5+40"=>(new(35,77),new(147,189),default),
        "E5+50"=>(new(37,82),new(158,203),default),
        _=>default
    };
}
