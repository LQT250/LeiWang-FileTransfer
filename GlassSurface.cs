using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace LeiWang;

/// <summary>
/// 液态玻璃表面：承载玻璃底、顶部光泽、跟随光源的镜面高光与内容。
/// 模板中需要名为 PART_Specular 的 Border 用于绘制流动高光。
/// </summary>
public sealed class GlassSurface : ContentControl
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(GlassSurface),
        new FrameworkPropertyMetadata(new CornerRadius(22)));

    public static readonly DependencyProperty GlassShadowProperty = DependencyProperty.Register(
        nameof(GlassShadow), typeof(Effect), typeof(GlassSurface),
        new FrameworkPropertyMetadata(null));

    private Border? _specular;
    private RadialGradientBrush? _brush;
    private GradientStop? _centerStop;
    private GradientStop? _midStop;
    private GradientStop? _edgeStop;
    private bool _loaded;
    private bool _appearanceHooked;
    private double _lastX = double.NaN;
    private double _lastY = double.NaN;

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public Effect? GlassShadow
    {
        get => (Effect?)GetValue(GlassShadowProperty);
        set => SetValue(GlassShadowProperty, value);
    }

    public GlassSurface()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _specular = GetTemplateChild("PART_Specular") as Border;
        _brush = null;
        _centerStop = null;
        _midStop = null;
        _edgeStop = null;
        if (_specular is not null)
        {
            _specular.Background = BuildBrush();
            ApplyAppearance();
            _lastX = double.NaN;
            _lastY = double.NaN;
        }
    }

    private RadialGradientBrush BuildBrush()
    {
        var brush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            Center = new Point(0.24, 0.06),
            GradientOrigin = new Point(0.24, 0.06),
            RadiusX = 0.95,
            RadiusY = 0.95,
            SpreadMethod = GradientSpreadMethod.Pad
        };
        _centerStop = new GradientStop(Colors.White, 0.0);
        _midStop = new GradientStop(Colors.White, 0.42);
        _edgeStop = new GradientStop(Colors.White, 1.0);
        brush.GradientStops.Add(_centerStop);
        brush.GradientStops.Add(_midStop);
        brush.GradientStops.Add(_edgeStop);
        _brush = brush;
        return brush;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        if (!_appearanceHooked)
        {
            AppearanceManager.Changed += OnAppearanceChanged;
            _appearanceHooked = true;
        }
        LightField.Subscribe(OnLightMoved);
        ApplyAppearance();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        LightField.Unsubscribe(OnLightMoved);
        if (_appearanceHooked)
        {
            AppearanceManager.Changed -= OnAppearanceChanged;
            _appearanceHooked = false;
        }
    }

    private void OnAppearanceChanged(object? sender, EventArgs e)
    {
        ApplyAppearance();
    }

    private void ApplyAppearance()
    {
        ResolvedAppearance resolved = AppearanceManager.Resolved;
        if (_specular is not null)
        {
            _specular.Visibility = resolved.SpecularEnabled ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_brush is null)
        {
            return;
        }
        double alpha = resolved.SpecularEnabled ? resolved.SpecularAlpha : 0.0;
        if (_centerStop is not null)
        {
            _centerStop.Color = Color.FromArgb((byte)Math.Round(alpha * 255), 255, 255, 255);
        }
        if (_midStop is not null)
        {
            _midStop.Color = Color.FromArgb((byte)Math.Round(alpha * 0.32 * 255), 255, 255, 255);
        }
        if (_edgeStop is not null)
        {
            _edgeStop.Color = Color.FromArgb(0, 255, 255, 255);
        }
    }

    private void OnLightMoved(Vector normalized)
    {
        if (!_loaded || _specular is null || _brush is null)
        {
            return;
        }
        if (!AppearanceManager.Resolved.SpecularEnabled)
        {
            return;
        }
        if (Window.GetWindow(this) is not { } window)
        {
            return;
        }
        double windowWidth = window.ActualWidth;
        double windowHeight = window.ActualHeight;
        double ownWidth = ActualWidth;
        double ownHeight = ActualHeight;
        if (windowWidth <= 0 || windowHeight <= 0 || ownWidth <= 0 || ownHeight <= 0)
        {
            return;
        }
        Point origin = TranslatePoint(new Point(0, 0), window);
        double localX = (normalized.X * windowWidth - origin.X) / ownWidth;
        double localY = (normalized.Y * windowHeight - origin.Y) / ownHeight;
        Position(localX, localY);
    }

    private void Position(double localX, double localY)
    {
        if (_brush is null)
        {
            return;
        }
        if (Math.Abs(localX - _lastX) < 0.0005 && Math.Abs(localY - _lastY) < 0.0005)
        {
            return;
        }
        _lastX = localX;
        _lastY = localY;
        Point center = new(localX, localY);
        _brush.Center = center;
        _brush.GradientOrigin = center;
    }
}
