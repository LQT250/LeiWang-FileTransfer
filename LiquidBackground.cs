using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LeiWang;

/// <summary>
/// 动态液态玻璃背景：低分辨率逐像素渲染柔和的光斑 / 绸带 / 星河，再放大铺满窗口。
/// 使用 CompositionTarget.Rendering 与显示器刷新同步，画面高帧率且平滑；
/// 不包含任何鼠标跟随特效，随主题、配色与动效参数实时变化。
/// </summary>
public sealed class LiquidBackground : FrameworkElement
{
    private const int InternalHeight = 112;
    private const int MinInternalWidth = 120;
    private const int MaxInternalWidth = 260;

    private const int LutSize = 2048;
    private const double LutScale = LutSize / (Math.PI * 2.0);

    private static readonly float[] SinLut = BuildSinLut();

    private static readonly (double X, double Y, double Phase, double Speed, double Size, double Brightness)[] Stars = BuildStars();

    private ResolvedAppearance _resolved = AppearanceManager.Resolved;
    private WriteableBitmap? _bitmap;
    private byte[]? _pixels;
    private int _width;
    private int _height;
    private double _aspect;

    private float[] _baseR = [];
    private float[] _baseG = [];
    private float[] _baseB = [];
    private float[] _vignette = [];
    private float[] _dither = [];
    private float[] _colX = [];
    private float[] _rowY = [];
    private float[] _rowSinA = [];
    private float[] _rowCosA = [];
    private float[] _rowSinB = [];
    private float[] _rowCosB = [];
    private float[] _colSinA = [];
    private float[] _colCosA = [];
    private float[] _colSinB = [];
    private float[] _colCosB = [];
    private float[] _rowSilkSin = [];
    private float[] _rowSilkCos = [];
    private float[] _colSilkSin = [];
    private float[] _colSilkCos = [];

    private readonly float[] _blobR = new float[5];
    private readonly float[] _blobG = new float[5];
    private readonly float[] _blobB = new float[5];

    private Window? _window;
    private bool _windowHooked;
    private bool _windowActive = true;
    private bool _loaded;
    private bool _hasResources;
    private bool _dirty = true;
    private bool _renderingHooked;
    private bool _suspended;
    private double _lastRenderSeconds;
    private double _time = 4.0;

    public LiquidBackground()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        SnapsToDevicePixels = false;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private static float[] BuildSinLut()
    {
        float[] table = new float[LutSize];
        for (int i = 0; i < LutSize; i++)
        {
            table[i] = (float)Math.Sin(i * Math.PI * 2.0 / LutSize);
        }
        return table;
    }

    private static (double X, double Y, double Phase, double Speed, double Size, double Brightness)[] BuildStars()
    {
        var random = new Random(20260412);
        var stars = new (double, double, double, double, double, double)[74];
        for (int i = 0; i < stars.Length; i++)
        {
            stars[i] = (
                random.NextDouble(),
                random.NextDouble(),
                random.NextDouble() * Math.PI * 2.0,
                0.5 + random.NextDouble() * 1.6,
                0.6 + random.NextDouble() * 1.4,
                0.35 + random.NextDouble() * 0.65);
        }
        return stars;
    }

    private static float Clamp01(float value)
    {
        return value < 0f ? 0f : value > 1f ? 1f : value;
    }

    // ------------------------------------------------------------------
    // 生命周期
    // ------------------------------------------------------------------
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        _resolved = AppearanceManager.Resolved;
        AppearanceManager.Changed += OnAppearanceChanged;
        HookWindowEvents();
        EnsureRendering();
        _dirty = true;
        InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        AppearanceManager.Changed -= OnAppearanceChanged;
        UnhookWindowEvents();
        EnsureRendering();
    }

    private void HookWindowEvents()
    {
        if (_windowHooked)
        {
            return;
        }
        _window = Window.GetWindow(this);
        if (_window is null)
        {
            return;
        }
        _window.Activated += OnWindowActivated;
        _window.Deactivated += OnWindowDeactivated;
        _window.StateChanged += OnWindowStateChanged;
        _windowHooked = true;
    }

    private void UnhookWindowEvents()
    {
        if (!_windowHooked || _window is null)
        {
            return;
        }
        _window.Activated -= OnWindowActivated;
        _window.Deactivated -= OnWindowDeactivated;
        _window.StateChanged -= OnWindowStateChanged;
        _windowHooked = false;
        _window = null;
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        _windowActive = true;
        EnsureRendering();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        // 窗口失焦后暂停背景逐帧渲染，重新激活时无缝继续，降低后台 CPU 占用。
        _windowActive = false;
        EnsureRendering();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        EnsureRendering();
    }

    private void OnAppearanceChanged(object? sender, EventArgs e)
    {
        ResolvedAppearance previous = _resolved;
        _resolved = AppearanceManager.Resolved;
        bool themeChanged = previous.IsDark != _resolved.IsDark || previous.Palette.Id != _resolved.Palette.Id;
        if (themeChanged)
        {
            // 主题或配色变化后，底图渐变要按新色板重建。
            _bitmap = null;
            _hasResources = false;
            EnsureResources();
        }
        _dirty = true;
        EnsureRendering();
        InvalidateVisual();
    }

    /// <summary>
    /// 拖动 / 缩放窗口期间暂停背景逐帧渲染：让窗口能紧跟鼠标，不在拖拽时掉帧。
    /// 只停画面刷新，传输服务、下载等后台任务不受影响。
    /// </summary>
    public void SuspendRendering()
    {
        if (_suspended)
        {
            return;
        }
        _suspended = true;
        EnsureRendering();
    }

    /// <summary>拖动结束后恢复背景渲染，从暂停时的画面无缝继续。</summary>
    public void ResumeRendering()
    {
        if (!_suspended)
        {
            return;
        }
        _suspended = false;
        _lastRenderSeconds = 0;
        EnsureRendering();
    }

    private void EnsureRendering()
    {
        Window? window = _window ?? Window.GetWindow(this);
        bool minimized = window is not null && window.WindowState == WindowState.Minimized;
        bool shouldRun = _loaded && _windowActive && !minimized && !_suspended
            && _resolved.AnimationsEnabled && IsVisible;
        if (shouldRun)
        {
            if (!_renderingHooked)
            {
                _lastRenderSeconds = 0;
                CompositionTarget.Rendering += OnRendering;
                _renderingHooked = true;
            }
        }
        else if (_renderingHooked)
        {
            CompositionTarget.Rendering -= OnRendering;
            _renderingHooked = false;
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_loaded || !_windowActive || _suspended || !_resolved.AnimationsEnabled || _bitmap is null)
        {
            return;
        }
        // 不限制帧率：每个合成帧都刷新，帧率完全跟随显示器刷新率（60/120/144/165Hz…）。
        double now = e is RenderingEventArgs rendering
            ? rendering.RenderingTime.TotalSeconds
            : Environment.TickCount64 / 1000.0;
        if (_lastRenderSeconds <= 0)
        {
            _lastRenderSeconds = now;
            return;
        }
        double dt = now - _lastRenderSeconds;
        _lastRenderSeconds = now;
        dt = Math.Clamp(dt, 0.0, 0.1);
        _time += dt * _resolved.Speed;
        RenderFrame();
        InvalidateVisual();
    }

    // ------------------------------------------------------------------
    // 资源与预计算
    // ------------------------------------------------------------------
    private void EnsureResources()
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 2 || height < 2)
        {
            return;
        }
        double aspect = width / height;
        int targetHeight = InternalHeight;
        int targetWidth = Math.Clamp((int)Math.Round(targetHeight * aspect), MinInternalWidth, MaxInternalWidth);
        if (_bitmap is not null && _width == targetWidth && _height == targetHeight && _hasResources)
        {
            return;
        }

        _width = targetWidth;
        _height = targetHeight;
        _aspect = aspect;
        _bitmap = new WriteableBitmap(targetWidth, targetHeight, 96, 96, PixelFormats.Bgra32, null);
        _pixels = new byte[targetWidth * targetHeight * 4];

        int count = targetWidth * targetHeight;
        _baseR = new float[count];
        _baseG = new float[count];
        _baseB = new float[count];
        _vignette = new float[count];
        _dither = new float[count];
        _colX = new float[targetWidth];
        _rowY = new float[targetHeight];

        _colSinA = new float[targetWidth];
        _colCosA = new float[targetWidth];
        _colSinB = new float[targetWidth];
        _colCosB = new float[targetWidth];
        _colSilkSin = new float[targetWidth];
        _colSilkCos = new float[targetWidth];
        for (int i = 0; i < targetWidth; i++)
        {
            double u = (i + 0.5) / targetWidth;
            float x = (float)((u - 0.5) * aspect);
            _colX[i] = x;
            _colSinA[i] = (float)Math.Sin(x * 3.8);
            _colCosA[i] = (float)Math.Cos(x * 3.8);
            _colSinB[i] = (float)Math.Sin(x * 7.5);
            _colCosB[i] = (float)Math.Cos(x * 7.5);
            // 绸带模式只依赖列坐标的 sin/cos，按宽度预先算好，避免每帧每像素调用三角函数。
            _colSilkSin[i] = (float)Math.Sin(x * 2.4);
            _colSilkCos[i] = (float)Math.Cos(x * 2.4);
        }

        _rowSinA = new float[targetHeight];
        _rowCosA = new float[targetHeight];
        _rowSinB = new float[targetHeight];
        _rowCosB = new float[targetHeight];
        _rowSilkSin = new float[targetHeight];
        _rowSilkCos = new float[targetHeight];
        for (int j = 0; j < targetHeight; j++)
        {
            double v = (j + 0.5) / targetHeight;
            float y = (float)(v - 0.5);
            _rowY[j] = y;
            _rowSinA[j] = (float)Math.Sin(y * 4.2);
            _rowCosA[j] = (float)Math.Cos(y * 4.2);
            _rowSinB[j] = (float)Math.Sin(y * 9.0);
            _rowCosB[j] = (float)Math.Cos(y * 9.0);
            _rowSilkSin[j] = (float)Math.Sin(y * 3.0);
            _rowSilkCos[j] = (float)Math.Cos(y * 3.0);
        }

        ResolvedAppearance r = _resolved;
        float bg1R = r.Bg1.R / 255f, bg1G = r.Bg1.G / 255f, bg1B = r.Bg1.B / 255f;
        float bg2R = r.Bg2.R / 255f, bg2G = r.Bg2.G / 255f, bg2B = r.Bg2.B / 255f;
        float bg3R = r.Bg3.R / 255f, bg3G = r.Bg3.G / 255f, bg3B = r.Bg3.B / 255f;
        double vignetteStrength = r.IsDark ? 0.26 : 0.22;
        var random = new Random(424242);
        int pixelIndex = 0;
        for (int j = 0; j < targetHeight; j++)
        {
            float y = _rowY[j];
            for (int i = 0; i < targetWidth; i++, pixelIndex++)
            {
                double u = (i + 0.5) / targetWidth;
                double v = (j + 0.5) / targetHeight;
                // 背景渐变：略带对角偏移，避免呆板
                double g = Math.Clamp(v * 0.86 + u * 0.14, 0.0, 1.0);
                float br, bg, bb;
                if (g < 0.5)
                {
                    float t = (float)(g * 2.0);
                    br = bg1R + (bg2R - bg1R) * t;
                    bg = bg1G + (bg2G - bg1G) * t;
                    bb = bg1B + (bg2B - bg1B) * t;
                }
                else
                {
                    float t = (float)((g - 0.5) * 2.0);
                    br = bg2R + (bg3R - bg2R) * t;
                    bg = bg2G + (bg3G - bg2G) * t;
                    bb = bg2B + (bg3B - bg2B) * t;
                }
                // 左上角柔光，增加体积感
                float x = _colX[i];
                float corner = Clamp01(1f - (float)Math.Sqrt((x + 0.42f) * (x + 0.42f) + (y + 0.40f) * (y + 0.40f)) * 1.05f);
                corner *= corner;
                br += 0.10f * corner;
                bg += 0.10f * corner;
                bb += 0.12f * corner;

                _baseR[pixelIndex] = br;
                _baseG[pixelIndex] = bg;
                _baseB[pixelIndex] = bb;

                float distance = (float)Math.Sqrt((u - 0.5) * (u - 0.5) * 1.1 + (v - 0.5) * (v - 0.5));
                float edge = Clamp01((distance - 0.34f) / 0.56f);
                _vignette[pixelIndex] = 1f - (float)vignetteStrength * edge * edge * (0.55f + 0.45f * edge);
                _dither[pixelIndex] = ((float)random.NextDouble() - 0.5f) / 255f;
            }
        }
        _hasResources = true;
        _dirty = true;
    }

    private void EnsureBlobColors()
    {
        ResolvedAppearance r = _resolved;
        for (int k = 0; k < 5; k++)
        {
            Color c = r.Blobs[k];
            _blobR[k] = c.R / 255f;
            _blobG[k] = c.G / 255f;
            _blobB[k] = c.B / 255f;
        }
    }

    // ------------------------------------------------------------------
    // 渲染
    // ------------------------------------------------------------------
    protected override void OnRender(DrawingContext drawingContext)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width < 2 || height < 2)
        {
            return;
        }
        EnsureResources();
        if (_bitmap is null || _pixels is null)
        {
            return;
        }
        if (_dirty)
        {
            RenderFrame();
        }
        drawingContext.DrawImage(_bitmap, new Rect(0, 0, width, height));
    }

    private void RenderFrame()
    {
        _dirty = false;
        if (_bitmap is null || _pixels is null || !_hasResources)
        {
            return;
        }
        EnsureBlobColors();

        switch (_resolved.Backdrop)
        {
            case BackdropMode.Silk:
                RenderSilk();
                break;
            case BackdropMode.Nebula:
                RenderNebula();
                break;
            default:
                RenderAurora();
                break;
        }

        _bitmap.WritePixels(new Int32Rect(0, 0, _width, _height), _pixels, _width * 4, 0);
    }

    private void WritePixel(int offset, float r, float g, float b, float vig, float dither)
    {
        r = Clamp01(r * vig + dither);
        g = Clamp01(g * vig + dither);
        b = Clamp01(b * vig + dither);
        _pixels![offset] = (byte)(b * 255f + 0.5f);
        _pixels[offset + 1] = (byte)(g * 255f + 0.5f);
        _pixels[offset + 2] = (byte)(r * 255f + 0.5f);
        _pixels[offset + 3] = 255;
    }

    private void AddBlob(ref float r, ref float g, ref float b, int k, float w, bool dark, float lightMix)
    {
        if (dark)
        {
            r += _blobR[k] * w * (1f - r);
            g += _blobG[k] * w * (1f - g);
            b += _blobB[k] * w * (1f - b);
        }
        else
        {
            float a = w * lightMix;
            r += (_blobR[k] - r) * a;
            g += (_blobG[k] - g) * a;
            b += (_blobB[k] - b) * a;
        }
    }

    private void RenderAurora()
    {
        double t = _time * 0.42;
        bool dark = _resolved.IsDark;
        float strength = 0.42f + 0.58f * (float)_resolved.Intensity;

        Span<float> cx = stackalloc float[5];
        Span<float> cy = stackalloc float[5];
        Span<float> invR2 = stackalloc float[5];
        for (int k = 0; k < 5; k++)
        {
            double phaseX = k * 1.9 + 0.35;
            double phaseY = k * 2.6 + 0.8;
            double speedX = 0.33 + 0.045 * k;
            double speedY = 0.29 + 0.038 * k;
            double ux = 0.5 + 0.40 * Math.Sin(t * speedX + phaseX) * (0.86 + 0.07 * k);
            double uy = 0.5 + 0.36 * Math.Cos(t * speedY + phaseY);
            cx[k] = (float)((ux - 0.5) * _aspect);
            cy[k] = (float)(uy - 0.5);
            float radius = 0.30f + 0.055f * (k % 3) + 0.02f * k;
            invR2[k] = 1f / (radius * radius);
        }
        // 预计算每帧的三角项
        float cosT1 = (float)Math.Cos(t * 0.55), sinT1 = (float)Math.Sin(t * 0.55);
        float cosT2 = (float)Math.Cos(t * 0.30), sinT2 = (float)Math.Sin(t * 0.30);
        float cosT3 = (float)Math.Cos(t * 0.45), sinT3 = (float)Math.Sin(t * 0.45);
        float cosT4 = (float)Math.Cos(t * 0.25), sinT4 = (float)Math.Sin(t * 0.25);

        int width = _width;
        int height = _height;
        float[] colSinA = _colSinA, colCosA = _colCosA, colSinB = _colSinB, colCosB = _colCosB;
        float[] rowSinA = _rowSinA, rowCosA = _rowCosA, rowSinB = _rowSinB, rowCosB = _rowCosB;
        float[] colX = _colX;
        float[] baseR = _baseR, baseG = _baseG, baseB = _baseB, vignette = _vignette, dither = _dither;
        byte[] pixels = _pixels!;

        for (int j = 0; j < height; j++)
        {
            float y = (j + 0.5f) / height - 0.5f;
            float sa = rowSinA[j], ca = rowCosA[j], sb = rowSinB[j], cb = rowCosB[j];
            float warpX = 0.050f * (sa * cosT1 + ca * sinT1) + 0.020f * (sb * cosT2 - cb * sinT2);
            int rowOffset = j * width;
            for (int i = 0; i < width; i++)
            {
                int index = rowOffset + i;
                float csa = colSinA[i], cca = colCosA[i], csb = colSinB[i], ccb = colCosB[i];
                float wx = colX[i] + warpX;
                float wy = y
                    + 0.050f * (cca * cosT3 + csa * sinT3)
                    + 0.020f * (ccb * cosT4 - csb * sinT4);

                float r = baseR[index];
                float g = baseG[index];
                float b = baseB[index];

                for (int k = 0; k < 5; k++)
                {
                    float dx = wx - cx[k];
                    float dy = wy - cy[k];
                    float f = 1f - (dx * dx + dy * dy) * invR2[k];
                    if (f > 0f)
                    {
                        f *= f;
                        AddBlob(ref r, ref g, ref b, k, f * strength, dark, 0.72f);
                    }
                }

                int offset = index * 4;
                r = Clamp01(r * vignette[index] + dither[index]);
                g = Clamp01(g * vignette[index] + dither[index]);
                b = Clamp01(b * vignette[index] + dither[index]);
                pixels[offset] = (byte)(b * 255f + 0.5f);
                pixels[offset + 1] = (byte)(g * 255f + 0.5f);
                pixels[offset + 2] = (byte)(r * 255f + 0.5f);
                pixels[offset + 3] = 255;
            }
        }
    }

    private void RenderSilk()
    {
        double t = _time * 0.42;
        bool dark = _resolved.IsDark;
        float strength = 0.42f + 0.58f * (float)_resolved.Intensity;
        float cosT1 = (float)Math.Cos(t * 0.33), sinT1 = (float)Math.Sin(t * 0.33);
        float cosT2 = (float)Math.Cos(t * 0.27), sinT2 = (float)Math.Sin(t * 0.27);
        int width = _width;
        int height = _height;
        float[] colX = _colX;
        float[] colSilkSin = _colSilkSin, colSilkCos = _colSilkCos;
        float[] rowSilkSin = _rowSilkSin, rowSilkCos = _rowSilkCos;
        float[] baseR = _baseR, baseG = _baseG, baseB = _baseB, vignette = _vignette, dither = _dither;
        byte[] pixels = _pixels!;
        float[] sinLut = SinLut;

        for (int j = 0; j < height; j++)
        {
            float y = (j + 0.5f) / height - 0.5f;
            float rowMod = 0.62f * (rowSilkSin[j] * cosT1 + rowSilkCos[j] * sinT1);
            int rowOffset = j * width;
            for (int i = 0; i < width; i++)
            {
                int index = rowOffset + i;
                float x = colX[i];
                float colMod = 0.44f * (colSilkSin[i] * cosT2 - colSilkCos[i] * sinT2);
                float phase = (y * 1.65f + x * 0.62f) * 2.05f + rowMod + colMod;
                int baseIndex = (int)(phase * 2048f) & (LutSize - 1);

                float r = baseR[index];
                float g = baseG[index];
                float b = baseB[index];

                for (int k = 0; k < 4; k++)
                {
                    float band = 0.5f + 0.5f * sinLut[(baseIndex + k * 512) & (LutSize - 1)];
                    band = band * band * band;
                    AddBlob(ref r, ref g, ref b, k, band * strength * 0.72f, dark, 0.78f);
                }

                int offset = index * 4;
                r = Clamp01(r * vignette[index] + dither[index]);
                g = Clamp01(g * vignette[index] + dither[index]);
                b = Clamp01(b * vignette[index] + dither[index]);
                pixels[offset] = (byte)(b * 255f + 0.5f);
                pixels[offset + 1] = (byte)(g * 255f + 0.5f);
                pixels[offset + 2] = (byte)(r * 255f + 0.5f);
                pixels[offset + 3] = 255;
            }
        }
    }

    private void RenderNebula()
    {
        double t = _time * 0.42;
        bool dark = _resolved.IsDark;
        float strength = 0.42f + 0.58f * (float)_resolved.Intensity;

        const int cloudCount = 8;
        Span<float> cx = stackalloc float[cloudCount];
        Span<float> cy = stackalloc float[cloudCount];
        Span<float> invR2 = stackalloc float[cloudCount];
        Span<int> colorIndex = stackalloc int[cloudCount];
        for (int k = 0; k < cloudCount; k++)
        {
            double ux = 0.5 + 0.46 * Math.Sin(t * (0.24 + 0.035 * k) + k * 1.7);
            double uy = 0.5 + 0.42 * Math.Cos(t * (0.21 + 0.03 * k) + k * 2.2 + 0.4);
            cx[k] = (float)((ux - 0.5) * _aspect);
            cy[k] = (float)(uy - 0.5);
            float radius = 0.17f + 0.035f * (k % 4);
            invR2[k] = 1f / (radius * radius);
            colorIndex[k] = k % 4 switch { 0 => 0, 1 => 2, 2 => 3, _ => 4 };
        }
        float cosT = (float)Math.Cos(t * 0.2), sinT = (float)Math.Sin(t * 0.2);

        int width = _width;
        int height = _height;
        float[] colX = _colX;
        float[] baseR = _baseR, baseG = _baseG, baseB = _baseB, vignette = _vignette, dither = _dither;
        byte[] pixels = _pixels!;
        float[] sinLut = SinLut;

        for (int j = 0; j < height; j++)
        {
            float y = (j + 0.5f) / height - 0.5f;
            float rowMod = (float)Math.Sin(y * 2.6) * cosT + (float)Math.Cos(y * 2.6) * sinT;
            int rowOffset = j * width;
            for (int i = 0; i < width; i++)
            {
                int index = rowOffset + i;
                float x = colX[i];
                float r = baseR[index];
                float g = baseG[index];
                float b = baseB[index];

                // 斜向银河带
                float phase = (y * 1.35f - x * 0.72f + 0.20f * rowMod + 0.12f) * 2.2f;
                int bandIndex = (int)(phase * 2048f) & (LutSize - 1);
                float band = 0.5f + 0.5f * sinLut[bandIndex];
                band = band * band * band * band;
                AddBlob(ref r, ref g, ref b, 1, band * strength * (dark ? 0.52f : 0.42f), dark, 1f);

                for (int k = 0; k < cloudCount; k++)
                {
                    float dx = x - cx[k];
                    float dy = y - cy[k];
                    float f = 1f - (dx * dx + dy * dy) * invR2[k];
                    if (f > 0f)
                    {
                        f *= f;
                        AddBlob(ref r, ref g, ref b, colorIndex[k], f * strength * 0.82f, dark, 0.75f);
                    }
                }

                int offset = index * 4;
                r = Clamp01(r * vignette[index] + dither[index]);
                g = Clamp01(g * vignette[index] + dither[index]);
                b = Clamp01(b * vignette[index] + dither[index]);
                pixels[offset] = (byte)(b * 255f + 0.5f);
                pixels[offset + 1] = (byte)(g * 255f + 0.5f);
                pixels[offset + 2] = (byte)(r * 255f + 0.5f);
                pixels[offset + 3] = 255;
            }
        }

        DrawStars(t, dark);
    }

    private void DrawStars(double t, bool dark)
    {
        int width = _width;
        int height = _height;
        byte[] pixels = _pixels!;
        float starScale = 0.55f + 0.6f * (float)_resolved.Intensity;

        foreach ((double nx, double ny, double phase, double speed, double size, double brightness) in Stars)
        {
            double driftX = Math.Sin(t * 0.23 * speed + phase) * 0.012;
            double driftY = Math.Cos(t * 0.19 * speed + phase * 1.7) * 0.010;
            float px = (float)((nx + driftX) * width);
            float py = (float)((ny + driftY) * height);
            if (px < 2 || py < 2 || px > width - 3 || py > height - 3)
            {
                continue;
            }
            double twinkle = 0.5 + 0.5 * Math.Sin(t * 1.1 * speed + phase * 2.3);
            float tw = (float)(twinkle * twinkle * twinkle * twinkle);
            float energy = tw * starScale * (float)brightness;
            if (energy < 0.02f)
            {
                continue;
            }
            int cxp = (int)px;
            int cyp = (int)py;
            float radius = (float)size * 1.35f;
            int reach = (int)Math.Ceiling(radius) + 1;
            for (int oy = -reach; oy <= reach; oy++)
            {
                int yy = cyp + oy;
                if (yy < 0 || yy >= height)
                {
                    continue;
                }
                for (int ox = -reach; ox <= reach; ox++)
                {
                    int xx = cxp + ox;
                    if (xx < 0 || xx >= width)
                    {
                        continue;
                    }
                    float dx = xx + 0.5f - px;
                    float dy = yy + 0.5f - py;
                    float f = 1f - (dx * dx + dy * dy) / (radius * radius);
                    if (f <= 0f)
                    {
                        continue;
                    }
                    f *= f;
                    float add = f * energy * (dark ? 0.9f : 0.45f);
                    int offset = (yy * width + xx) * 4;
                    float bb = pixels[offset] / 255f + add;
                    float gg = pixels[offset + 1] / 255f + add;
                    float rr = pixels[offset + 2] / 255f + add;
                    pixels[offset] = (byte)(Clamp01(bb) * 255f + 0.5f);
                    pixels[offset + 1] = (byte)(Clamp01(gg) * 255f + 0.5f);
                    pixels[offset + 2] = (byte)(Clamp01(rr) * 255f + 0.5f);
                }
            }
        }
    }
}
