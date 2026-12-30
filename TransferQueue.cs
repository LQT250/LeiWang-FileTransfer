using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace LeiWang;

/// <summary>文件列表条目（远程列表与共享列表共用，便于统一排序）。</summary>
public interface IFileEntry
{
    string Name { get; }
    bool IsDirectory { get; }
    long Size { get; }
    DateTime Modified { get; }
}

/// <summary>传输任务的运行状态。</summary>
public enum TransferState
{
    Waiting,
    Running,
    Paused,
    Completed,
    Verified,
    Skipped,
    Failed,
    Canceled
}

/// <summary>传输队列中的单个任务，绑定到界面并支持暂停与取消。</summary>
public sealed class TransferTask : INotifyPropertyChanged
{
    private TransferState _state = TransferState.Waiting;
    private double _progress;
    private long _done;
    private long _total;
    private string _detail = "等待传输";
    private string _speed = string.Empty;

    public TransferTask(
        string name, string url, bool isDirectory, DateTime modified, long total, string savePath)
    {
        Name = name;
        Url = url;
        IsDirectory = isDirectory;
        Modified = modified;
        _total = total;
        SavePath = savePath;
    }

    public string Name { get; }
    public string Url { get; }
    public bool IsDirectory { get; }
    public DateTime Modified { get; }
    public string SavePath { get; }
    public bool PauseRequested { get; set; }
    internal CancellationTokenSource Cancellation { get; } = new();

    public TransferState State
    {
        get => _state;
        private set => Set(ref _state, value);
    }

    public double Progress
    {
        get => _progress;
        private set => Set(ref _progress, value);
    }

    public long Done
    {
        get => _done;
        private set => Set(ref _done, value);
    }

    public long Total
    {
        get => _total;
        private set
        {
            if (_total == value)
            {
                return;
            }
            _total = value;
            Raise(nameof(Total));
            Raise(nameof(SizeText));
        }
    }

    public string Detail
    {
        get => _detail;
        private set => Set(ref _detail, value);
    }

    public string SpeedText
    {
        get => _speed;
        private set => Set(ref _speed, value);
    }

    public string SizeText => IsDirectory ? "文件夹" : NetworkService.HumanSize(Total);

    public string StateText => State switch
    {
        TransferState.Waiting => "等待中",
        TransferState.Running => IsDirectory ? "读取目录" : "传输中",
        TransferState.Paused => "已暂停",
        TransferState.Completed => "已完成",
        TransferState.Verified => "已校验",
        TransferState.Skipped => "已跳过",
        TransferState.Failed => "失败",
        _ => "已取消"
    };

    public bool CanPause => State == TransferState.Running && !IsDirectory;
    public bool CanResume => State == TransferState.Paused;
    public bool CanCancel => State is TransferState.Waiting or TransferState.Running or TransferState.Paused;
    public bool IsRunning => State == TransferState.Running;
    public bool IsFailed => State == TransferState.Failed;
    public bool IsDone =>
        State is TransferState.Completed or TransferState.Verified or TransferState.Skipped;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void ReportProgress(long done, long total, string? speed)
    {
        Done = done;
        if (total > 0)
        {
            Total = total;
        }
        Progress = total > 0 ? Math.Min(100.0, done * 100.0 / total) : 0;
        if (speed is not null)
        {
            SpeedText = speed;
        }
    }

    internal void ChangeState(TransferState state, string detail, string? speed = null)
    {
        State = state;
        Detail = detail;
        if (speed is not null)
        {
            SpeedText = speed;
        }

        switch (state)
        {
            case TransferState.Paused:
                SpeedText = "已暂停";
                break;
            case TransferState.Completed:
            case TransferState.Verified:
            case TransferState.Skipped:
                SpeedText = string.Empty;
                Progress = 100;
                break;
            case TransferState.Failed:
            case TransferState.Canceled:
                SpeedText = string.Empty;
                break;
        }

        Raise(nameof(StateText));
        Raise(nameof(CanPause));
        Raise(nameof(CanResume));
        Raise(nameof(CanCancel));
        Raise(nameof(IsRunning));
        Raise(nameof(IsFailed));
        Raise(nameof(IsDone));
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }
        field = value;
        Raise(property);
    }

    private void Raise(string? property)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}

/// <summary>
/// 接收端传输队列：按顺序处理文件，支持暂停、继续、取消、传输后 SHA-256 校验，
/// 并自动跳过目标目录里已经存在的相同文件（增量投递）。
/// </summary>
public sealed class TransferQueue
{
    private readonly ReceiverService _receiver;
    private readonly IProgress<string> _log;
    private readonly SynchronizationContext? _uiContext = SynchronizationContext.Current;
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _lifetime = new();

    public TransferQueue(ReceiverService receiver, IProgress<string> log)
    {
        _receiver = receiver;
        _log = log;
        _ = Task.Run(() => WorkerAsync(_lifetime.Token));
    }

    public ObservableCollection<TransferTask> Items { get; } = [];

    /// <summary>传输完成后用 SHA-256 校验一致性。</summary>
    public bool Verify { get; set; } = true;

    /// <summary>目标目录里已有相同文件时直接跳过。</summary>
    public bool SkipDuplicates { get; set; } = true;

    /// <summary>队列任何变化（进度、状态、条目增删），始终在界面线程触发。</summary>
    public event Action? Changed;

    public double OverallPercent
    {
        get
        {
            long total = 0;
            long done = 0;
            foreach (TransferTask task in Items)
            {
                if (task.IsDirectory || task.Total <= 0)
                {
                    continue;
                }
                total += task.Total;
                done += Math.Min(task.Done, task.Total);
            }
            return total > 0 ? Math.Min(100.0, done * 100.0 / total) : 0;
        }
    }

    public string Summary
    {
        get
        {
            int running = Items.Count(task => task.State == TransferState.Running);
            int waiting = Items.Count(task => task.State == TransferState.Waiting);
            int paused = Items.Count(task => task.State == TransferState.Paused);
            int done = Items.Count(task => task.IsDone);
            int failed = Items.Count(task => task.State == TransferState.Failed);
            var parts = new List<string> { $"{Items.Count} 个任务" };
            if (running > 0)
            {
                parts.Add($"{running} 个传输中");
            }
            if (waiting > 0)
            {
                parts.Add($"{waiting} 个等待");
            }
            if (paused > 0)
            {
                parts.Add($"{paused} 个已暂停");
            }
            if (done > 0)
            {
                parts.Add($"{done} 个完成");
            }
            if (failed > 0)
            {
                parts.Add($"{failed} 个失败");
            }
            return string.Join("  ·  ", parts);
        }
    }

    public bool HasActiveTasks => Items.Any(task => task.CanCancel);

    public void Enqueue(IReadOnlyCollection<RemoteItem> items, string baseDirectory)
    {
        var created = new List<TransferTask>();
        foreach (RemoteItem item in items)
        {
            created.Add(new TransferTask(
                item.Name, item.Url, item.IsDirectory, item.Modified, item.Size,
                Path.Combine(baseDirectory, Sanitize(item.Name))));
        }

        if (created.Count == 0)
        {
            return;
        }

        OnUi(() =>
        {
            foreach (TransferTask task in created)
            {
                Items.Add(task);
            }
        });
        _signal.Release(created.Count);
        RaiseChanged();
    }

    public void Pause(TransferTask task)
    {
        if (task.State != TransferState.Running || task.IsDirectory)
        {
            return;
        }
        task.PauseRequested = true;
        task.ChangeState(TransferState.Paused, "已暂停");
        RaiseChanged();
    }

    public void Resume(TransferTask task)
    {
        if (task.State != TransferState.Paused)
        {
            return;
        }
        task.PauseRequested = false;
        task.ChangeState(TransferState.Running, "传输中");
        RaiseChanged();
    }

    public void Cancel(TransferTask task)
    {
        task.PauseRequested = false;
        if (!task.CanCancel)
        {
            return;
        }
        try
        {
            task.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 任务已经结束。
        }
        task.ChangeState(TransferState.Canceled, "已取消");
        RaiseChanged();
    }

    public void CancelAll()
    {
        foreach (TransferTask task in Items.ToList())
        {
            Cancel(task);
        }
    }

    public void ClearFinished()
    {
        OnUi(() =>
        {
            for (int index = Items.Count - 1; index >= 0; index--)
            {
                TransferState state = Items[index].State;
                if (state is TransferState.Completed or TransferState.Verified or
                    TransferState.Skipped or TransferState.Failed or TransferState.Canceled)
                {
                    Items.RemoveAt(index);
                }
            }
        });
        RaiseChanged();
    }

    private async Task WorkerAsync(CancellationToken lifetimeToken)
    {
        while (!lifetimeToken.IsCancellationRequested)
        {
            TransferTask? next = null;
            await OnUiAsync(() =>
            {
                next = Items.FirstOrDefault(task => task.State == TransferState.Waiting);
            });

            if (next is null)
            {
                try
                {
                    await _signal.WaitAsync(TimeSpan.FromSeconds(1), lifetimeToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                continue;
            }

            try
            {
                await ProcessAsync(next, lifetimeToken);
            }
            catch (OperationCanceledException) when (next.State == TransferState.Canceled)
            {
                // 用户主动取消，状态已经更新。
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                next.ChangeState(TransferState.Failed, ex.Message);
                _log.Report($"[失败] {next.Name}：{ex.Message}");
            }
            RaiseChanged();
        }
    }

    private async Task ProcessAsync(TransferTask task, CancellationToken lifetimeToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            lifetimeToken, task.Cancellation.Token);
        CancellationToken token = linked.Token;

        if (task.IsDirectory)
        {
            await ExpandAsync(task, token);
            return;
        }

        await DownloadAsync(task, token);
    }

    private async Task ExpandAsync(TransferTask task, CancellationToken token)
    {
        task.ChangeState(TransferState.Running, "正在读取目录…");
        RaiseChanged();

        Directory.CreateDirectory(task.SavePath);
        List<RemoteItem> children = await _receiver.GetDirectoryAsync(task.Url, token);

        var created = new List<TransferTask>();
        foreach (RemoteItem child in children)
        {
            created.Add(new TransferTask(
                child.Name, child.Url, child.IsDirectory, child.Modified, child.Size,
                Path.Combine(task.SavePath, Sanitize(child.Name))));
        }

        await OnUiAsync(() =>
        {
            int index = Items.IndexOf(task);
            index = index < 0 ? Items.Count : index;
            foreach (TransferTask child in created)
            {
                Items.Insert(index++, child);
            }
        });

        if (created.Count > 0)
        {
            _signal.Release(created.Count);
        }
        task.ChangeState(TransferState.Completed, $"已展开 {created.Count} 项");
        _log.Report($"[目录] {task.Name}：{created.Count} 个条目");
    }

    private async Task DownloadAsync(TransferTask task, CancellationToken token)
    {
        task.ChangeState(TransferState.Running, "传输中");
        RaiseChanged();

        if (SkipDuplicates && IsIdentical(task))
        {
            task.ChangeState(TransferState.Skipped, "目标目录已有相同文件");
            _log.Report($"[跳过] {task.Name}（内容已存在）");
            return;
        }

        string destination = File.Exists(task.SavePath) ? UniquePath(task.SavePath) : task.SavePath;
        string? parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        long lastBytes = 0;
        long lastTick = Environment.TickCount64;

        void OnProgress(long done, long total)
        {
            long now = Environment.TickCount64;
            if (done < total && now - lastTick < 220)
            {
                return;
            }
            double seconds = Math.Max(1, now - lastTick) / 1000.0;
            double speed = (done - lastBytes) / seconds;
            lastBytes = done;
            lastTick = now;
            task.ReportProgress(done, total, done < total ? HumanSpeed(speed) : string.Empty);
            RaiseChanged();
        }

        await _receiver.DownloadFileAsync(
            task.Url, destination, OnProgress, ct => WaitWhilePaused(task, ct), token);

        if (task.Modified != default)
        {
            try
            {
                File.SetLastWriteTimeUtc(destination, task.Modified);
            }
            catch (Exception)
            {
                // 修改时间对齐失败不影响文件内容。
            }
        }

        if (!Verify)
        {
            task.ChangeState(TransferState.Completed, "已完成");
            _log.Report($"[完成] {destination}");
            return;
        }

        task.ChangeState(TransferState.Running, "正在校验 SHA-256…", "校验中");
        string? remoteHash = null;
        try
        {
            remoteHash = await _receiver.GetFileSha256Async(task.Url, token);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            remoteHash = null;
        }

        if (remoteHash is null)
        {
            task.ChangeState(TransferState.Completed, "已完成（对方版本不支持校验）");
            _log.Report($"[完成] {destination}（对方未提供校验码）");
            return;
        }

        string localHash = await ComputeFileSha256Async(destination, token);
        if (string.Equals(localHash, remoteHash, StringComparison.OrdinalIgnoreCase))
        {
            task.ChangeState(TransferState.Verified, "SHA-256 校验通过");
            _log.Report($"[校验通过] {Path.GetFileName(destination)}");
        }
        else
        {
            task.ChangeState(TransferState.Failed, "SHA-256 校验不一致，文件可能已损坏");
            _log.Report($"[校验失败] {Path.GetFileName(destination)}");
        }
    }

    private static async Task WaitWhilePaused(TransferTask task, CancellationToken token)
    {
        while (task.PauseRequested && !token.IsCancellationRequested)
        {
            await Task.Delay(120, token);
        }
    }

    private static bool IsIdentical(TransferTask task)
    {
        var info = new FileInfo(task.SavePath);
        if (!info.Exists)
        {
            return false;
        }
        if (task.Total > 0 && info.Length != task.Total)
        {
            return false;
        }
        if (task.Modified == default)
        {
            return true;
        }
        return Math.Abs((info.LastWriteTimeUtc - task.Modified).TotalSeconds) <= 2;
    }

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken token)
    {
        await using var input = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
        byte[] hash = await System.Security.Cryptography.SHA256.HashDataAsync(input, token);
        return Convert.ToHexString(hash);
    }

    private static string UniquePath(string path)
    {
        string directory = Path.GetDirectoryName(path) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        string candidate = path;
        int index = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(directory, $"{name} ({index}){extension}");
            index++;
        }
        return candidate;
    }

    private static string Sanitize(string name)
    {
        string cleaned = name;
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            cleaned = cleaned.Replace(invalid, '_');
        }
        return string.IsNullOrWhiteSpace(cleaned) ? "未命名" : cleaned;
    }

    private static string HumanSpeed(double bytesPerSecond)
    {
        return bytesPerSecond < 1 ? string.Empty : NetworkService.HumanSize((long)bytesPerSecond) + "/s";
    }

    private void RaiseChanged()
    {
        if (_uiContext is null)
        {
            Changed?.Invoke();
            return;
        }
        _uiContext.Post(_ => Changed?.Invoke(), null);
    }

    private void OnUi(Action action)
    {
        if (_uiContext is null)
        {
            action();
            return;
        }
        _uiContext.Post(_ => action(), null);
    }

    private Task OnUiAsync(Action action)
    {
        return OnUiAsync(() =>
        {
            action();
            return true;
        });
    }

    private Task<T> OnUiAsync<T>(Func<T> function)
    {
        if (_uiContext is null)
        {
            return Task.FromResult(function());
        }

        var completion = new TaskCompletionSource<T>();
        _uiContext.Post(_ =>
        {
            try
            {
                completion.SetResult(function());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        }, null);
        return completion.Task;
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        foreach (TransferTask task in Items)
        {
            task.Cancellation.Cancel();
        }
        _signal.Release();
    }
}

/// <summary>发送端队列里的一行：对方正在下载的文件。</summary>
public sealed class OutgoingRow : INotifyPropertyChanged
{
    private double _progress;
    private string _speed = string.Empty;
    private string _stateText = "对方下载中";

    public OutgoingRow(string name, string remote)
    {
        Name = name;
        Remote = remote;
    }

    public string Name { get; }
    public string Remote { get; }
    public string Detail => Remote;

    public double Progress
    {
        get => _progress;
        private set
        {
            if (Math.Abs(_progress - value) < 0.01)
            {
                return;
            }
            _progress = value;
            Raise(nameof(Progress));
        }
    }

    public string SpeedText
    {
        get => _speed;
        private set
        {
            if (_speed == value)
            {
                return;
            }
            _speed = value;
            Raise(nameof(SpeedText));
        }
    }

    public string StateText
    {
        get => _stateText;
        private set
        {
            if (_stateText == value)
            {
                return;
            }
            _stateText = value;
            Raise(nameof(StateText));
        }
    }

    public bool IsDone { get; private set; }

    public void Report(long sent, long total, string speedText)
    {
        Progress = total > 0 ? Math.Min(100.0, sent * 100.0 / total) : 0;
        SpeedText = speedText;
    }

    public void Finish()
    {
        IsDone = true;
        Progress = 100;
        SpeedText = string.Empty;
        StateText = "已完成";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string property)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}

/// <summary>记住上次使用的共享文件夹与保存目录，下次启动直接回填。</summary>
public static class TransferPreferences
{
    public sealed record Stored(string? ShareFolder, string? SaveFolder);

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LeiWang", "transfer.json");

    public static (string? ShareFolder, string? SaveFolder) Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return (null, null);
            }
            Stored? stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath));
            return (stored?.ShareFolder, stored?.SaveFolder);
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    public static void Save(string? shareFolder, string? saveFolder)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new Stored(shareFolder, saveFolder)));
        }
        catch (Exception)
        {
            // 记住目录只是便利功能，写入失败不影响传输。
        }
    }
}

/// <summary>夹在文件列表里的本地共享条目。</summary>
public sealed class SharedFileItem : IFileEntry
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }

    public string Type => IsDirectory ? "文件夹" : "文件";
    public string SizeText => IsDirectory ? "—" : NetworkService.HumanSize(Size);
    public string TimeText => Modified == default ? "—" : Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

/// <summary>文件列表排序：文件夹永远在前，再按名称（自然排序）/大小/时间排列。</summary>
public sealed class FileEntryComparer(string property, ListSortDirection direction) : IComparer
{
    public int Compare(object? x, object? y)
    {
        if (x is not IFileEntry left || y is not IFileEntry right)
        {
            return 0;
        }

        if (left.IsDirectory != right.IsDirectory)
        {
            return left.IsDirectory ? -1 : 1;
        }

        int result = property switch
        {
            nameof(IFileEntry.Size) => left.Size.CompareTo(right.Size),
            nameof(IFileEntry.Modified) => left.Modified.CompareTo(right.Modified),
            "Type" => string.Compare(left.IsDirectory ? "0" : "1", right.IsDirectory ? "0" : "1", StringComparison.Ordinal),
            _ => NaturalCompare(left.Name, right.Name)
        };

        if (result == 0)
        {
            result = string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
        }
        return direction == ListSortDirection.Ascending ? result : -result;
    }

    /// <summary>自然排序：文件 2 排在文件 10 前面。</summary>
    private static int NaturalCompare(string left, string right)
    {
        int i = 0;
        int j = 0;
        while (i < left.Length && j < right.Length)
        {
            if (char.IsDigit(left[i]) && char.IsDigit(right[j]))
            {
                int startLeft = i;
                int startRight = j;
                while (i < left.Length && char.IsDigit(left[i]))
                {
                    i++;
                }
                while (j < right.Length && char.IsDigit(right[j]))
                {
                    j++;
                }

                string numberLeft = left[startLeft..i].TrimStart('0');
                string numberRight = right[startRight..j].TrimStart('0');
                int compare = numberLeft.Length != numberRight.Length
                    ? numberLeft.Length.CompareTo(numberRight.Length)
                    : string.CompareOrdinal(numberLeft, numberRight);
                if (compare != 0)
                {
                    return compare;
                }
                continue;
            }

            int character = char.ToUpperInvariant(left[i]).CompareTo(char.ToUpperInvariant(right[j]));
            if (character != 0)
            {
                return character;
            }
            i++;
            j++;
        }
        return (left.Length - i).CompareTo(right.Length - j);
    }
}
