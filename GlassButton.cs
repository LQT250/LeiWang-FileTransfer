using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Effects;

namespace LeiWang;

/// <summary>
/// 带独立投影的玻璃按钮：把阴影只画在背景层，避免文字被 Effect 二次模糊。
/// </summary>
public sealed class GlassButton : Button
{
    public static readonly DependencyProperty ShadowEffectProperty = DependencyProperty.Register(
        nameof(ShadowEffect), typeof(Effect), typeof(GlassButton),
        new FrameworkPropertyMetadata(null));

    public Effect? ShadowEffect
    {
        get => (Effect?)GetValue(ShadowEffectProperty);
        set => SetValue(ShadowEffectProperty, value);
    }
}
