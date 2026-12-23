using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LeiWang;

/// <summary>窗口主题模式。</summary>
public enum AppearanceTheme
{
    Dark,
    Light,
    System
}

/// <summary>动态背景的视觉模式。</summary>
public enum BackdropMode
{
    Aurora,
    Silk,
    Nebula
}

/// <summary>
/// 一套配色方案：同时提供深色和浅色两套颜色，供桌面端窗口、液态背景与浏览器目录页共用。
/// 所有颜色使用 #RRGGBB 十六进制字符串，方便直接写入网页 CSS 变量。
/// </summary>
public sealed class PaletteDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;

    public string Accent { get; init; } = "#48D6FF";
    public string Accent2 { get; init; } = "#3B6EF6";
    public string Accent3 { get; init; } = "#8B6CFF";
    public string OnAccent { get; init; } = "#FFFFFF";
    public string[] Blobs { get; init; } = [];
    public string[] Background { get; init; } = [];

    public string LightAccent { get; init; } = "#0A6CFF";
    public string LightAccent2 { get; init; } = "#2F7BFF";
    public string LightAccent3 { get; init; } = "#7C5CFF";
    public string LightOnAccent { get; init; } = "#FFFFFF";
    public string[] LightBlobs { get; init; } = [];
    public string[] LightBackground { get; init; } = [];
}

public static class PaletteCatalog
{
    public const string DefaultId = "aurora";

    public static readonly IReadOnlyList<PaletteDefinition> All =
    [
        new PaletteDefinition
        {
            Id = "aurora",
            Name = "极光蓝",
            Description = "青蓝与紫罗兰极光，清透的科技感（默认）",
            Accent = "#3FC8FF", Accent2 = "#3B78FF", Accent3 = "#8B6CFF", OnAccent = "#FFFFFF",
            Blobs = ["#22D3EE", "#4F7CFF", "#A855F7", "#FF5FA2", "#2DD4BF"],
            Background = ["#040A16", "#081228", "#0E0722"],
            LightAccent = "#0A6CFF", LightAccent2 = "#2F7BFF", LightAccent3 = "#7C5CFF", LightOnAccent = "#FFFFFF",
            LightBlobs = ["#6DB8FF", "#8F9BFF", "#D9A6FF", "#FF9BC8", "#6FE7D2"],
            LightBackground = ["#EAF2FF", "#F3EEFF", "#E9FBF4"]
        },
        new PaletteDefinition
        {
            Id = "violet",
            Name = "暮光紫",
            Description = "紫罗兰与品红交织的暮色",
            Accent = "#A47BFF", Accent2 = "#7C5CFF", Accent3 = "#E06BF0", OnAccent = "#FFFFFF",
            Blobs = ["#A78BFA", "#8B5CF6", "#EC4899", "#6366F1", "#D946EF"],
            Background = ["#080617", "#150B2E", "#1B0A24"],
            LightAccent = "#6D4CFF", LightAccent2 = "#8B5CF6", LightAccent3 = "#DB2777", LightOnAccent = "#FFFFFF",
            LightBlobs = ["#B8A3FF", "#D8B4FE", "#FFA6D5", "#A5B4FC", "#F0ABFC"],
            LightBackground = ["#F5EEFF", "#FBF0FF", "#FFF0F8"]
        },
        new PaletteDefinition
        {
            Id = "mint",
            Name = "薄荷青",
            Description = "清爽的薄荷与湖蓝渐变",
            Accent = "#2FDCC4", Accent2 = "#18B58F", Accent3 = "#22B8E6", OnAccent = "#04211D",
            Blobs = ["#2DD4BF", "#34D399", "#22D3EE", "#60A5FA", "#A3E635"],
            Background = ["#03110F", "#051A1C", "#06161F"],
            LightAccent = "#0D9C8F", LightAccent2 = "#0E8FB8", LightAccent3 = "#16A34A", LightOnAccent = "#FFFFFF",
            LightBlobs = ["#6EE7D3", "#86EFAC", "#7DD3FC", "#A5F3FC", "#BEF264"],
            LightBackground = ["#E9FBF6", "#EAF7FF", "#F0FBEF"]
        },
        new PaletteDefinition
        {
            Id = "sunset",
            Name = "落日橙",
            Description = "暖橙与玫红的落日余晖",
            Accent = "#FF8A4C", Accent2 = "#F0506E", Accent3 = "#FFB347", OnAccent = "#240F04",
            Blobs = ["#FB923C", "#F97316", "#F43F5E", "#C084FC", "#FBBF24"],
            Background = ["#120805", "#1F0B0C", "#1A0716"],
            LightAccent = "#EA580C", LightAccent2 = "#E11D48", LightAccent3 = "#D97706", LightOnAccent = "#FFFFFF",
            LightBlobs = ["#FDBA74", "#FD8A5E", "#FDA4AF", "#D8B4FE", "#FDE68A"],
            LightBackground = ["#FFF3E8", "#FFEFE6", "#FFF0F3"]
        },
        new PaletteDefinition
        {
            Id = "rose",
            Name = "樱粉",
            Description = "柔和樱粉与淡紫，轻盈浪漫",
            Accent = "#FF7EB6", Accent2 = "#F472B6", Accent3 = "#C084FC", OnAccent = "#2A0A1A",
            Blobs = ["#FB7185", "#F472B6", "#E879F9", "#A78BFA", "#FDA4AF"],
            Background = ["#10060F", "#1E0A1B", "#160822"],
            LightAccent = "#DB2777", LightAccent2 = "#EC4899", LightAccent3 = "#A855F7", LightOnAccent = "#FFFFFF",
            LightBlobs = ["#F9A8D4", "#FBCFE8", "#F0ABFC", "#C4B5FD", "#FDA4AF"],
            LightBackground = ["#FFF0F7", "#FFF1F5", "#F8F0FF"]
        },
        new PaletteDefinition
        {
            Id = "gold",
            Name = "黑金",
            Description = "低调的黑金与香槟色流光",
            Accent = "#F2C879", Accent2 = "#D4A24A", Accent3 = "#FFE9B8", OnAccent = "#241905",
            Blobs = ["#F2C879", "#C9963F", "#8A6A3B", "#FDE6B0", "#6B7EA6"],
            Background = ["#0B0906", "#15100A", "#0C0A12"],
            LightAccent = "#B8860B", LightAccent2 = "#D97706", LightAccent3 = "#9A6B1F", LightOnAccent = "#FFFFFF",
            LightBlobs = ["#F5D08A", "#E7B96A", "#FDE6B0", "#C7B299", "#E8D5B5"],
            LightBackground = ["#FBF6EC", "#FFF9F0", "#F8F1E3"]
        }
    ];

    public static PaletteDefinition Get(string? id)
    {
        if (!string.IsNullOrEmpty(id))
        {
            foreach (PaletteDefinition palette in All)
            {
                if (string.Equals(palette.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return palette;
                }
            }
        }
        return All[0];
    }
}

/// <summary>外观设置：主题、配色、动态背景、玻璃质感与动效参数。</summary>
public sealed class AppearanceSettings
{
    public string PaletteId { get; set; } = PaletteCatalog.DefaultId;
    public AppearanceTheme Theme { get; set; } = AppearanceTheme.Dark;
    public BackdropMode Backdrop { get; set; } = BackdropMode.Aurora;
    public double Speed { get; set; } = 1.0;
    public double Intensity { get; set; } = 0.72;
    public double GlassOpacity { get; set; } = 0.62;
    public bool Specular { get; set; } = true;
    public bool ReduceMotion { get; set; }

    public AppearanceSettings Clone()
    {
        return new AppearanceSettings
        {
            PaletteId = PaletteId,
            Theme = Theme,
            Backdrop = Backdrop,
            Speed = Speed,
            Intensity = Intensity,
            GlassOpacity = GlassOpacity,
            Specular = Specular,
            ReduceMotion = ReduceMotion
        };
    }

    public void Normalize()
    {
        PaletteId = PaletteCatalog.Get(PaletteId).Id;
        if (!Enum.IsDefined(Theme))
        {
            Theme = AppearanceTheme.Dark;
        }
        if (!Enum.IsDefined(Backdrop))
        {
            Backdrop = BackdropMode.Aurora;
        }
        Speed = Math.Clamp(Speed, 0.2, 2.0);
        Intensity = Math.Clamp(Intensity, 0.0, 1.0);
        GlassOpacity = Math.Clamp(GlassOpacity, 0.30, 1.0);
    }
}

/// <summary>
/// 外观设置的加载、保存、主题解析与资源注入。所有方法都在 UI 线程调用。
/// </summary>
public static class AppearanceManager
{
    private const string StorageEnvironmentVariable = "LEIWANG_APPEARANCE_PATH";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly object Gate = new();

    private static bool _initialized;
    private static bool _tokensApplied;
    private static bool _systemEventsHooked;
    private static AppearanceSettings _current = new();
    private static ResolvedAppearance _resolved = ThemeTokens.Resolve(new AppearanceSettings());
    private static DispatcherTimer? _saveTimer;
    private static bool _savePending;

    /// <summary>外观设置发生变化（颜色、主题、动效参数已生效）后触发。</summary>
    public static event EventHandler? Changed;

    public static AppearanceSettings Current => _current;

    public static ResolvedAppearance Resolved => _resolved;

    /// <summary>设置文件位置；可用环境变量 LEIWANG_APPEARANCE_PATH 重定向（测试用）。</summary>
    public static string StoragePath
    {
        get
        {
            string? overridden = Environment.GetEnvironmentVariable(StorageEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(overridden))
            {
                return overridden;
            }
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LeiWang",
                "appearance.json");
        }
    }

    /// <summary>确保设置已加载且主题资源已注入 Application.Resources（可重复调用）。</summary>
    public static void Initialize()
    {
        lock (Gate)
        {
            if (_initialized)
            {
                return;
            }
            _initialized = true;
            _current = LoadFromDisk();
        }

        HookSystemEvents();
        ApplyCore(_current, save: false);
    }

    /// <summary>系统深浅色变化或“跟随系统”被重新选择时，重新解析并刷新界面。</summary>
    private static void HookSystemEvents()
    {
        if (_systemEventsHooked)
        {
            return;
        }
        _systemEventsHooked = true;
        try
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        catch
        {
            // 某些受限制的环境无法订阅系统事件，忽略即可。
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color)
        {
            return;
        }
        if (_current.Theme != AppearanceTheme.System)
        {
            return;
        }
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }
        dispatcher.BeginInvoke(new Action(RefreshSystemTheme), DispatcherPriority.Background);
    }

    private static void RefreshSystemTheme()
    {
        if (_current.Theme != AppearanceTheme.System)
        {
            return;
        }
        ResolvedAppearance next = ThemeTokens.Resolve(_current);
        if (next.IsDark == _resolved.IsDark)
        {
            return;
        }
        ApplyCore(_current.Clone(), save: false);
    }

    /// <summary>应用一份新的外观设置（会立即刷新界面并自动保存）。</summary>
    public static void Apply(AppearanceSettings settings)
    {
        Initialize();
        AppearanceSettings next = settings.Clone();
        next.Normalize();
        ApplyCore(next, save: true);
    }

    public static void ResetToDefault()
    {
        Apply(new AppearanceSettings());
    }

    /// <summary>立即把尚未落盘的设置写入磁盘（退出程序前调用）。</summary>
    public static void Flush()
    {
        _saveTimer?.Stop();
        if (_savePending)
        {
            SaveToDisk(_current);
            _savePending = false;
        }
    }

    private static void ApplyCore(AppearanceSettings settings, bool save)
    {
        ResolvedAppearance previous = _resolved;
        _current = settings;
        _resolved = ThemeTokens.Resolve(settings);
        // 只有会影响画刷 / 阴影令牌的项变化时才重建 Application.Resources：
        // 拖动速度、强度、追光开关等滑杆时不必每帧重建 60+ 个画刷和阴影特效。
        bool tokensDirty = !_tokensApplied
            || previous.IsDark != _resolved.IsDark
            || !string.Equals(previous.Palette.Id, _resolved.Palette.Id, StringComparison.Ordinal)
            || Math.Abs(previous.GlassOpacity - _resolved.GlassOpacity) > 0.0005;
        if (tokensDirty)
        {
            ThemeTokens.Apply(_resolved);
            _tokensApplied = true;
        }
        if (save)
        {
            ScheduleSave();
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static AppearanceSettings LoadFromDisk()
    {
        AppearanceSettings settings = new();
        bool loaded = false;
        try
        {
            string path = StoragePath;
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                AppearanceSettings? parsed = JsonSerializer.Deserialize<AppearanceSettings>(json, JsonOptions);
                if (parsed is not null)
                {
                    settings = parsed;
                    loaded = true;
                }
            }
        }
        catch
        {
            // 设置文件损坏或无权限时回退到默认外观。
            settings = new AppearanceSettings();
        }

        if (!loaded)
        {
            try
            {
                // 首次启动时尊重系统“显示动画”开关。
                settings.ReduceMotion = !SystemParameters.ClientAreaAnimation;
            }
            catch
            {
                settings.ReduceMotion = false;
            }
        }

        settings.Normalize();
        return settings;
    }

    private static void ScheduleSave()
    {
        _savePending = true;
        if (_saveTimer is null)
        {
            _saveTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(400)
            };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer?.Stop();
                if (_savePending)
                {
                    SaveToDisk(_current);
                    _savePending = false;
                }
            };
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private static void SaveToDisk(AppearanceSettings settings)
    {
        try
        {
            string path = StoragePath;
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            string temp = path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            // 写入失败不应影响程序运行，下一次变更时会再次尝试。
        }
    }

    /// <summary>解析“跟随系统”时使用的 Windows 主题（浅色为 true）。</summary>
    public static bool IsSystemLightTheme()
    {
        try
        {
            object? value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                1);
            return value is int mode && mode != 0;
        }
        catch
        {
            return false;
        }
    }
}
