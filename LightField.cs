using System.Windows;
using System.Windows.Threading;

namespace LeiWang;

/// <summary>
/// 全局“光源”：把鼠标位置平滑成一条缓慢游走的光带（鼠标静止时自动漂移），
/// 供液态背景与各玻璃表面的高光共用，形成统一的光影语言。
/// 坐标均为窗口内的归一化坐标（0~1）。
/// </summary>
public static class LightField
{
    private const double IdleSeconds = 1.6;

    private static readonly List<Action<Vector>> Listeners = [];
    private static DispatcherTimer? _timer;
    private static Vector _pointer;
    private static bool _hasPointer;
    private static bool _windowActive = true;
    private static DateTime _lastPointerMoveUtc;
    private static Vector _current = new(0.26, 0.10);
    private static double _clock;

    static LightField()
    {
        AppearanceManager.Changed += (_, _) => EnsureTimer();
    }

    /// <summary>当前光源位置（窗口归一化坐标）。</summary>
    public static Vector Current => _current;

    public static void Subscribe(Action<Vector> listener)
    {
        Listeners.Add(listener);
        EnsureTimer();
        listener(_current);
    }

    public static void Unsubscribe(Action<Vector> listener)
    {
        Listeners.Remove(listener);
        if (Listeners.Count == 0)
        {
            _timer?.Stop();
        }
    }

    /// <summary>鼠标移动时调用，windowPoint 为窗口内坐标。</summary>
    public static void SetPointer(Point windowPoint, Size windowSize)
    {
        if (windowSize.Width <= 0 || windowSize.Height <= 0)
        {
            return;
        }
        _pointer = new Vector(
            Math.Clamp(windowPoint.X / windowSize.Width, 0.0, 1.0),
            Math.Clamp(windowPoint.Y / windowSize.Height, 0.0, 1.0));
        _hasPointer = true;
        _lastPointerMoveUtc = DateTime.UtcNow;
        EnsureTimer();
    }

    public static void ClearPointer()
    {
        _hasPointer = false;
    }

    /// <summary>窗口激活状态变化时调用：失焦/最小化时停止光源刷新，重新激活后恢复。</summary>
    public static void SetWindowActive(bool active)
    {
        if (_windowActive == active)
        {
            return;
        }
        _windowActive = active;
        if (!active)
        {
            _timer?.Stop();
        }
        else
        {
            EnsureTimer();
        }
    }

    private static void EnsureTimer()
    {
        if (Listeners.Count == 0 || !_windowActive)
        {
            _timer?.Stop();
            return;
        }
        ResolvedAppearance resolved = AppearanceManager.Resolved;
        bool pointerRecent = _hasPointer &&
            (DateTime.UtcNow - _lastPointerMoveUtc).TotalSeconds < IdleSeconds;
        // 关闭鼠标追光后，背景光斑和玻璃高光都不再使用光源，可以完全停表。
        // 开启动效时持续游走；减少动态效果时只在鼠标互动期间临时运行，收敛后自动停表。
        bool shouldRun = resolved.SpecularEnabled && (resolved.AnimationsEnabled || pointerRecent);
        if (!shouldRun)
        {
            _timer?.Stop();
            return;
        }
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(40)
            };
            _timer.Tick += (_, _) => Tick();
        }
        if (!_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    private static void Tick()
    {
        if (Listeners.Count == 0 || !_windowActive)
        {
            _timer?.Stop();
            return;
        }

        ResolvedAppearance resolved = AppearanceManager.Resolved;
        if (!resolved.SpecularEnabled)
        {
            _timer?.Stop();
            return;
        }
        const double dt = 0.040;

        if (!resolved.AnimationsEnabled)
        {
            bool pointerActive = _hasPointer &&
                (DateTime.UtcNow - _lastPointerMoveUtc).TotalSeconds < IdleSeconds;
            Vector target = pointerActive ? _pointer : new Vector(0.28, 0.10);
            var next = new Vector(
                _current.X + (target.X - _current.X) * 0.35,
                _current.Y + (target.Y - _current.Y) * 0.35);
            double delta = Math.Abs(next.X - _current.X) + Math.Abs(next.Y - _current.Y);
            _current = next;
            Notify();
            if (!pointerActive && delta < 0.002)
            {
                _timer?.Stop();
            }
            return;
        }

        _clock += dt;
        bool pointerMovedRecently = _hasPointer &&
            (DateTime.UtcNow - _lastPointerMoveUtc).TotalSeconds < IdleSeconds;
        Vector drift = pointerMovedRecently
            ? _pointer
            : new Vector(
                0.30 + 0.14 * Math.Sin(_clock * 0.55),
                0.14 + 0.10 * Math.Cos(_clock * 0.41));
        _current = new Vector(
            _current.X + (drift.X - _current.X) * 0.14,
            _current.Y + (drift.Y - _current.Y) * 0.14);
        Notify();
    }

    private static void Notify()
    {
        List<Action<Vector>> snapshot = [.. Listeners];
        foreach (Action<Vector> listener in snapshot)
        {
            listener(_current);
        }
    }
}
