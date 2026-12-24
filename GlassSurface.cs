using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Effects;

namespace LeiWang;

/// <summary>
/// 液态玻璃表面：承载玻璃底、顶部光泽与内容。
/// 不再包含任何跟随鼠标的高光层，避免每帧更新画刷造成性能负担。
/// </summary>
public sealed class GlassSurface : ContentControl
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(GlassSurface),
        new FrameworkPropertyMetadata(new CornerRadius(22)));

    public static readonly DependencyProperty GlassShadowProperty = DependencyProperty.Register(
        nameof(GlassShadow), typeof(Effect), typeof(GlassSurface),
        new FrameworkPropertyMetadata(null));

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
}
