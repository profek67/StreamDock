using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

internal static class Motion
{
    private static readonly DependencyProperty ProgressOwner = DependencyProperty.RegisterAttached(
        "ProgressOwner", typeof(object), typeof(Motion));
    private static readonly Duration ProgressDuration = TimeSpan.FromMilliseconds(180);
    private static readonly Duration RevealDuration = TimeSpan.FromMilliseconds(150);
    private static readonly QuadraticEase Ease = CreateEase();
    private static bool registered;

    public static void Register()
    {
        if (registered) return;
        EventManager.RegisterClassHandler(typeof(ProgressBar), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(TrackProgressOwner));
        EventManager.RegisterClassHandler(typeof(ProgressBar), RangeBase.ValueChangedEvent,
            new RoutedPropertyChangedEventHandler<double>(ProgressChanged));
        registered = true;
    }

    private static QuadraticEase CreateEase()
    {
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static void TrackProgressOwner(object sender, RoutedEventArgs args)
    {
        var bar = (ProgressBar)sender;
        bar.DataContextChanged -= ProgressContextChanged;
        bar.DataContextChanged += ProgressContextChanged;
        Reset(bar, bar.Tag ?? bar.DataContext);
    }

    private static void ProgressContextChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        var bar = (ProgressBar)sender;
        if (bar.Tag != null) return;
        object owner = args.NewValue;
        Reset(bar, null);
        // A recycled row's bindings can update on either side of DataContextChanged.
        bar.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (bar.Tag == null && ReferenceEquals(bar.DataContext, owner)) bar.SetValue(ProgressOwner, owner);
        }));
    }

    public static void SetProgress(ProgressBar bar, object owner, double value)
    {
        bool changed = !Equals(bar.Tag, owner);
        if (changed)
        {
            bar.Tag = owner;
            Reset(bar, null);
        }
        bar.Value = value;
        if (changed) bar.SetValue(ProgressOwner, owner);
    }

    private static void Reset(ProgressBar bar, object owner)
    {
        bar.SetValue(ProgressOwner, owner);
        var fill = bar.Template == null ? null : bar.Template.FindName("PART_Indicator", bar) as FrameworkElement;
        var scale = fill == null ? null : fill.RenderTransform as ScaleTransform;
        if (scale != null && !scale.IsFrozen) scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
    }

    private static void ProgressChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        var bar = (ProgressBar)sender;
        if (!bar.IsLoaded || !ReferenceEquals(args.OriginalSource, bar)) return;
        var fill = bar.Template == null ? null : bar.Template.FindName("PART_Indicator", bar) as FrameworkElement;
        if (fill == null) return;
        object owner = bar.Tag ?? bar.DataContext;
        bool sameOwner = owner != null && Equals(owner, bar.GetValue(ProgressOwner));
        bar.SetValue(ProgressOwner, owner);
        var scale = fill.RenderTransform as ScaleTransform;
        if (scale == null || scale.IsFrozen)
        {
            scale = new ScaleTransform();
            fill.RenderTransform = scale;
        }

        // Animate the fill while the control's Value remains accurate for binding and automation.
        double visible = scale.ScaleX * (args.OldValue - bar.Minimum);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        if (sameOwner && args.NewValue > args.OldValue && SystemParameters.ClientAreaAnimation)
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Animation(visible / (args.NewValue - bar.Minimum), 1, ProgressDuration));
    }

    public static void Reveal(UIElement content)
    {
        content.BeginAnimation(UIElement.OpacityProperty, null);
        var offset = content.RenderTransform as TranslateTransform;
        if (offset != null && !offset.IsFrozen) offset.BeginAnimation(TranslateTransform.YProperty, null);
        if (!content.IsVisible || !SystemParameters.ClientAreaAnimation) return;
        if (offset == null || offset.IsFrozen)
        {
            offset = new TranslateTransform();
            content.RenderTransform = offset;
        }
        content.BeginAnimation(UIElement.OpacityProperty, Animation(0.78, 1, RevealDuration));
        offset.BeginAnimation(TranslateTransform.YProperty, Animation(5, 0, RevealDuration));
    }

    private static DoubleAnimation Animation(double from, double to, Duration duration)
    {
        return new DoubleAnimation(from, to, duration) { EasingFunction = Ease, FillBehavior = FillBehavior.Stop };
    }
}
