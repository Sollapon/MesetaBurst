using System.Windows;
using System.Windows.Controls;
namespace MesetaOverlayProbe;

// ScrollContentPresenter measures vertical content at infinity. Supply the
// finite outer constraint before measuring and keep true overflow scrollable.
internal sealed class SessionViewport(SessionPage page) : ScrollViewer
{
    protected override Size MeasureOverride(Size constraint)
    {
        page.SetBudget(constraint.Height-Padding.Top-Padding.Bottom-BorderThickness.Top-BorderThickness.Bottom);
        return base.MeasureOverride(constraint);
    }
}

internal sealed class SessionPage(DataGrid? first,DataGrid last) : StackPanel
{
    double budget;
    internal void SetBudget(double value)
    {
        if(budget==value)return;
        budget=value;
        InvalidateMeasure();
    }
    bool Fit(DataGrid list,double height)
    {
        if(list.Height==height)return false;
        list.Height=height;
        // The card and its content can still be marked valid for the same
        // infinite child constraint. Remeasure them before returning the extent.
        for(var node=list.Parent as FrameworkElement;node!=null && node!=this;node=node.Parent as FrameworkElement)
            node.InvalidateMeasure();
        return true;
    }
    protected override Size MeasureOverride(Size constraint)
    {
        Size natural=base.MeasureOverride(constraint);
        if(!double.IsFinite(budget)||budget<=0)return natural;
        bool bulk=first!=null && Children.Count>1 && Children[1].Visibility==Visibility.Collapsed;
        double fixedPart=natural.Height-(first?.DesiredSize.Height??0)-(bulk?0:last.DesiredSize.Height);
        var target=LayoutRules.Rows(budget-Margin.Top-Margin.Bottom-fixedPart,first!=null,bulk);
        bool changed=first!=null && Fit(first,target.First);
        if(!bulk)changed|=Fit(last,target.Last);
        return changed?base.MeasureOverride(constraint):natural;
    }
}
