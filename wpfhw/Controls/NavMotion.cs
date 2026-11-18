using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace wpfhw.Controls;

public enum NavAxis { Horizontal, Vertical }

/// <summary>一级胶囊与二级竖排导航共用同一套选中态动效。</summary>
public static class NavMotion
{
    public static readonly TimeSpan IndicatorTime = TimeSpan.FromMilliseconds(380);
    public static readonly IEasingFunction Ease =
        new CubicEase { EasingMode = EasingMode.EaseOut };

    public static void Select(UIElementCollection items, Button active, NavAxis axis,
                              FrameworkElement host, FrameworkElement pill, bool animate)
    {
        foreach (Button b in items.OfType<Button>())
        {
            b.SetResourceReference(Control.ForegroundProperty, "ThemeSecondaryText");
            b.FontWeight = FontWeights.Normal;
        }

        active.SetResourceReference(Control.ForegroundProperty, "ThemeAccent");
        active.FontWeight = FontWeights.SemiBold;
        MovePill(pill, active, host, axis, animate);
    }

    public static void MovePill(FrameworkElement pill, FrameworkElement active,
                                FrameworkElement host, NavAxis axis, bool animate)
    {
        if (active.ActualWidth <= 0)
        {
            if (!active.IsVisible) return;
            active.Dispatcher.BeginInvoke(
                () => MovePill(pill, active, host, axis, false),
                DispatcherPriority.Loaded);
            return;
        }

        bool horizontal = axis == NavAxis.Horizontal;
        Point pos = active.TransformToAncestor(host).Transform(new Point(0, 0));
        double offset = horizontal ? pos.X : pos.Y;
        double size = horizontal ? active.ActualWidth : active.ActualHeight;

        var move = pill.RenderTransform as TranslateTransform;
        if (move == null)
        {
            move = new TranslateTransform();
            pill.RenderTransform = move;
        }

        DependencyProperty offsetProp = horizontal
            ? TranslateTransform.XProperty : TranslateTransform.YProperty;
        DependencyProperty sizeProp = horizontal
            ? FrameworkElement.WidthProperty : FrameworkElement.HeightProperty;

        if (!animate)
        {
            move.BeginAnimation(offsetProp, null);
            pill.BeginAnimation(sizeProp, null);
            if (horizontal) move.X = offset; else move.Y = offset;
            if (horizontal) pill.Width = size; else pill.Height = size;
            pill.Opacity = 1;
            return;
        }

        move.BeginAnimation(offsetProp,
            new DoubleAnimation(offset, IndicatorTime) { EasingFunction = Ease });
        pill.BeginAnimation(sizeProp,
            new DoubleAnimation(size, IndicatorTime) { EasingFunction = Ease });
        pill.Opacity = 1;
    }

    public static TranslateTransform Slide(FrameworkElement el)
    {
        if (el.RenderTransform is TranslateTransform t) return t;
        t = new TranslateTransform();
        el.RenderTransform = t;
        return t;
    }
}
