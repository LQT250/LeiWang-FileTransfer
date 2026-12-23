using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace LeiWang;

/// <summary>
/// 带滑动胶囊指示器的分段标签页。模板需要 PART_SelectionPill（Border，带 TranslateTransform）、
/// PART_TabPanel（TabPanel）与 PART_SelectedContentHost。
/// </summary>
public sealed class GlassTabControl : TabControl
{
    private Border? _pill;
    private TabPanel? _panel;
    private TranslateTransform? _pillTransform;
    private bool _positioned;

    public GlassTabControl()
    {
        Loaded += OnLoaded;
        SelectionChanged += (_, _) => UpdatePill(true);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _pill = GetTemplateChild("PART_SelectionPill") as Border;
        _panel = GetTemplateChild("PART_TabPanel") as TabPanel;
        // 模板里声明的 Freezable（Transform）会被冻结，改用新建的实例以便做滑动动画。
        _pillTransform = null;
        if (_pill is not null)
        {
            _pillTransform = new TranslateTransform(0, 0);
            _pill.RenderTransform = _pillTransform;
        }
        _positioned = false;
        if (_panel is not null)
        {
            _panel.SizeChanged += (_, _) => UpdatePill(false);
        }
        if (_pill is not null)
        {
            _pill.SizeChanged += (_, _) =>
            {
                if (!_positioned)
                {
                    UpdatePill(false);
                }
            };
        }
        UpdatePill(false);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(
            new Action(() => UpdatePill(false)),
            DispatcherPriority.Loaded);
    }

    private void UpdatePill(bool animate)
    {
        if (_pill is null || _panel is null || _pillTransform is null)
        {
            return;
        }
        if (SelectedIndex < 0 ||
            ItemContainerGenerator.ContainerFromIndex(SelectedIndex) is not TabItem item ||
            !item.IsLoaded)
        {
            _pill.Opacity = 0;
            return;
        }
        item.UpdateLayout();
        double width = item.ActualWidth;
        if (width <= 1)
        {
            _pill.Opacity = 0;
            return;
        }
        Point origin = item.TranslatePoint(new Point(0, 0), _panel);
        double left = origin.X;
        _pill.Opacity = 1;

        if (animate && _positioned)
        {
            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = TimeSpan.FromMilliseconds(280);
            _pillTransform.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(left, duration) { EasingFunction = easing });
            _pill.BeginAnimation(
                FrameworkElement.WidthProperty,
                new DoubleAnimation(width, duration) { EasingFunction = easing });
        }
        else
        {
            _pillTransform.BeginAnimation(TranslateTransform.XProperty, null);
            _pillTransform.X = left;
            _pill.BeginAnimation(FrameworkElement.WidthProperty, null);
            _pill.Width = width;
            _positioned = true;
        }
    }
}
