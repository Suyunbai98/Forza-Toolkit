using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
using FH6Manager.Render.Baking;
using FH6Manager.Render.Discovery;
using FH6Manager.Render.Livery;
using FH6Manager.Render.Models;

namespace FH6Manager.App.Services;

public sealed record CameraPose(double Px, double Py, double Pz, double Tx, double Ty, double Tz);

/// <summary>
/// 3D 预览生命周期与共享缓存服务：
/// - 懒加载：主程序启动时绝不初始化 WebView2 或扫描车模目录；
/// - 单窗复用 + 关窗 2 秒延迟回收释放全部显存与 Skia/图元缓存；
/// - 严格便携：缓存均位于 程序\cache\render\ 下，绝不写 C 盘。
/// </summary>
public sealed class Livery3DService
{
    public static Livery3DService Instance { get; } = new();

    private readonly Dictionary<string, CameraPose> _cameraMemory = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly string _sessionId = Guid.NewGuid().ToString("N")[..6];
    private int _globalRenderGeneration;
    private string? _lastLiveBodyFile;
    private string? _lastLiveGlassFile;
    private string? _prevLiveBodyFile;
    private string? _prevLiveGlassFile;

    private Livery3DViewerWindow? _window;
    private DispatcherTimer? _disposeTimer;
    private RefCountedResource<VinylMeshLibrary>? _vinylLibrary;
    private string? _vinylMediaRoot;
    private RefCountedResource<CarZoneMaskCache>? _zoneMaskCache;
    private string? _zoneMaskZipPath;
    private long _zoneMaskFileLength;
    private long _zoneMaskLastWriteUtcTicks;
    private CarAssetIndex? _carIndex;
    private string? _carIndexDir;
    private CarCatalog? _carCatalog;
    private CarModelCache? _modelCache;
    private Timer? _cameraSaveTimer;
    private bool _cameraMemoryLoaded;

    public string CacheRoot => Path.Combine(AppContext.BaseDirectory, "cache", "render");
    public string ModelsCacheDir => Path.Combine(CacheRoot, "models");
    public string LiveCacheDir => Path.Combine(CacheRoot, "live");
    public string WebView2DataDir => Path.Combine(AppContext.BaseDirectory, "cache", "webview2");
    public string CameraMemoryPath => Path.Combine(CacheRoot, "camera-memory.json");

    public bool IsWindowOpen => _window is { IsVisible: true };

    public void ShowOrSwitch(Window owner, LiveryCard card)
    {
        CancelDelayedDispose();
        EnsureCameraMemoryLoaded();

        if (_window is null)
        {
            _window = new Livery3DViewerWindow(this)
            {
                Owner = owner,
            };
            _window.Closed += (_, _) => ScheduleDelayedDispose();
            _window.Show();
        }
        else
        {
            if (!_window.IsVisible) _window.Show();
            if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
            _window.Activate();
        }

        _ = _window.LoadLiveryAsync(card);
    }

    public void SwitchIfOpen(LiveryCard card)
    {
        if (_window is { IsVisible: true, IsLoaded: true })
            _ = _window.LoadLiveryAsync(card);
    }

    public int NextRenderGeneration() => Interlocked.Increment(ref _globalRenderGeneration);

    public (string? BodyFile, string? GlassFile) WriteLiveTextures(int generation, byte[] bodyPng, byte[] glassPng)
    {
        string? bodyFile = null;
        string? glassFile = null;

        if (bodyPng.Length > 0 || glassPng.Length > 0)
            Directory.CreateDirectory(LiveCacheDir);

        if (bodyPng.Length > 0)
        {
            bodyFile = $"body_{_sessionId}_{generation}.png";
            WriteAtomic(Path.Combine(LiveCacheDir, bodyFile), bodyPng);
        }

        if (glassPng.Length > 0)
        {
            glassFile = $"glass_{_sessionId}_{generation}.png";
            WriteAtomic(Path.Combine(LiveCacheDir, glassFile), glassPng);
        }

        HashSet<string> keep;
        lock (_gate)
        {
            _prevLiveBodyFile = _lastLiveBodyFile;
            _prevLiveGlassFile = _lastLiveGlassFile;
            _lastLiveBodyFile = bodyFile;
            _lastLiveGlassFile = glassFile;

            keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (_lastLiveBodyFile is not null) keep.Add(_lastLiveBodyFile);
            if (_lastLiveGlassFile is not null) keep.Add(_lastLiveGlassFile);
            if (_prevLiveBodyFile is not null) keep.Add(_prevLiveBodyFile);
            if (_prevLiveGlassFile is not null) keep.Add(_prevLiveGlassFile);
        }

        // 仅保留最近 2 代实时烘焙贴图，清理其余所有历史会话或过期世代残留 .png
        if (Directory.Exists(LiveCacheDir))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(LiveCacheDir, "*.png"))
                {
                    var name = Path.GetFileName(file);
                    if (!keep.Contains(name))
                    {
                        try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return (bodyFile, glassFile);
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { /* 忽略 */ }
            }
        }
    }

    public GameInstallInfo? LocateGame() =>
        GameInstallLocator.Locate(SettingsStore.Current.GameInstallDirectory);

    public CarAssetIndex GetCarIndex(string carsDir)
    {
        lock (_gate)
        {
            if (_carIndex is not null && string.Equals(_carIndexDir, carsDir, StringComparison.OrdinalIgnoreCase))
                return _carIndex;

            _carIndex = new CarAssetIndex(carsDir);
            _carIndexDir = carsDir;
            return _carIndex;
        }
    }

    public CarCatalog GetCarCatalog()
    {
        lock (_gate)
            return _carCatalog ??= CarCatalog.LoadDefault();
    }

    public void InvalidateCarCatalog()
    {
        lock (_gate)
            _carCatalog = null;
    }

    public CarModelCache GetModelCache()
    {
        lock (_gate)
            return _modelCache ??= new CarModelCache(ModelsCacheDir);
    }

    internal ResourceLease<CarZoneMaskCache>? AcquireZoneMaskCache(string carZipPath)
    {
        if (string.IsNullOrWhiteSpace(carZipPath) || !File.Exists(carZipPath))
            return null;

        var fi = new FileInfo(carZipPath);
        var length = fi.Length;
        var ticks = fi.LastWriteTimeUtc.Ticks;

        RefCountedResource<CarZoneMaskCache>? stale = null;
        ResourceLease<CarZoneMaskCache>? lease = null;

        lock (_gate)
        {
            if (_zoneMaskCache is not null &&
                string.Equals(_zoneMaskZipPath, carZipPath, StringComparison.OrdinalIgnoreCase) &&
                _zoneMaskFileLength == length &&
                _zoneMaskLastWriteUtcTicks == ticks)
            {
                lease = _zoneMaskCache.TryAcquire();
                if (lease is not null) return lease;
            }

            stale = _zoneMaskCache;
            var fresh = new CarZoneMaskCache(carZipPath, length, ticks);
            _zoneMaskCache = new RefCountedResource<CarZoneMaskCache>(fresh);
            _zoneMaskZipPath = carZipPath;
            _zoneMaskFileLength = length;
            _zoneMaskLastWriteUtcTicks = ticks;
            lease = _zoneMaskCache.TryAcquire();
        }

        stale?.RequestDispose();
        return lease;
    }

    internal ResourceLease<VinylMeshLibrary>? AcquireVinylLibrary(string mediaRoot)
    {
        lock (_gate)
        {
            if (_vinylLibrary is not null && string.Equals(_vinylMediaRoot, mediaRoot, StringComparison.OrdinalIgnoreCase))
            {
                var fastLease = _vinylLibrary.TryAcquire();
                if (fastLease is not null) return fastLease;
            }
        }

        // 在锁外执行磁盘 ZIP 打开与索引构建，避免阻塞其它并发调用方
        var opened = VinylMeshLibrary.TryOpenFromMediaRoot(mediaRoot);
        RefCountedResource<VinylMeshLibrary>? stale = null;
        ResourceLease<VinylMeshLibrary>? lease = null;
        var disposeOpened = false;

        lock (_gate)
        {
            if (_vinylLibrary is not null && string.Equals(_vinylMediaRoot, mediaRoot, StringComparison.OrdinalIgnoreCase))
            {
                lease = _vinylLibrary.TryAcquire();
                if (lease is not null)
                {
                    disposeOpened = true;
                }
            }

            if (lease is null)
            {
                stale = _vinylLibrary;
                _vinylLibrary = null;
                _vinylMediaRoot = mediaRoot;
                if (opened is not null)
                {
                    _vinylLibrary = new RefCountedResource<VinylMeshLibrary>(opened);
                    lease = _vinylLibrary.TryAcquire();
                }
            }
        }

        if (disposeOpened) opened?.Dispose();
        stale?.RequestDispose();
        return lease;
    }

    public CameraPose? GetRememberedCamera(string carSlug)
    {
        EnsureCameraMemoryLoaded();
        lock (_gate)
            return _cameraMemory.TryGetValue(carSlug, out var pose) ? pose : null;
    }

    public void SaveRememberedCamera(string carSlug, CameraPose pose)
    {
        if (string.IsNullOrWhiteSpace(carSlug)) return;
        lock (_gate)
        {
            _cameraMemory[carSlug] = pose;
            _cameraSaveTimer ??= new Timer(_ => FlushCameraMemory(), null, Timeout.Infinite, Timeout.Infinite);
            _cameraSaveTimer.Change(400, Timeout.Infinite);
        }
    }

    private void FlushCameraMemory()
    {
        string json;
        lock (_gate)
        {
            if (_cameraMemory.Count == 0) return;
            json = JsonSerializer.Serialize(_cameraMemory);
        }

        try
        {
            Directory.CreateDirectory(CacheRoot);
            var tmp = CameraMemoryPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                File.WriteAllText(tmp, json);
                File.Move(tmp, CameraMemoryPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp))
                {
                    try { File.Delete(tmp); } catch { /* 忽略 */ }
                }
            }
        }
        catch { /* 忽略 */ }
    }

    private void EnsureCameraMemoryLoaded()
    {
        lock (_gate)
        {
            if (_cameraMemoryLoaded) return;
            _cameraMemoryLoaded = true;
            try
            {
                if (!File.Exists(CameraMemoryPath)) return;
                var loaded = JsonSerializer.Deserialize<Dictionary<string, CameraPose>>(File.ReadAllText(CameraMemoryPath));
                if (loaded is not null)
                {
                    foreach (var (k, v) in loaded)
                        _cameraMemory[k] = v;
                }
            }
            catch { /* 损坏忽略 */ }
        }
    }

    private void ScheduleDelayedDispose()
    {
        CancelDelayedDispose();
        _window = null;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            ReleaseResources();
            return;
        }

        _disposeTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) =>
        {
            CancelDelayedDispose();
            ReleaseResources();
        }, dispatcher);
        _disposeTimer.Start();
    }

    private void CancelDelayedDispose()
    {
        if (_disposeTimer is null) return;
        _disposeTimer.Stop();
        _disposeTimer = null;
    }

    public void DisposeNow()
    {
        var win = _window;
        _window = null;
        if (win is not null)
        {
            try { win.Close(); } catch { /* 忽略 */ }
        }

        // 在 Close() 之后取消延迟回收计时器，避免 Closed 事件再次拉起游离计时器
        CancelDelayedDispose();

        Timer? timerToDispose;
        lock (_gate)
        {
            timerToDispose = _cameraSaveTimer;
            _cameraSaveTimer = null;
        }
        try { timerToDispose?.Dispose(); } catch { /* 忽略 */ }
        FlushCameraMemory();

        ReleaseResources();
    }

    private void ReleaseResources()
    {
        try
        {
            if (Directory.Exists(LiveCacheDir))
            {
                foreach (var file in Directory.EnumerateFiles(LiveCacheDir))
                {
                    try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        RefCountedResource<VinylMeshLibrary>? vinylToDispose;
        RefCountedResource<CarZoneMaskCache>? maskCacheToDispose;
        lock (_gate)
        {
            vinylToDispose = _vinylLibrary;
            _vinylLibrary = null;
            _vinylMediaRoot = null;
            maskCacheToDispose = _zoneMaskCache;
            _zoneMaskCache = null;
            _zoneMaskZipPath = null;
            _zoneMaskFileLength = 0;
            _zoneMaskLastWriteUtcTicks = 0;
            _carIndex = null;
            _carIndexDir = null;
        }

        vinylToDispose?.RequestDispose();
        maskCacheToDispose?.RequestDispose();
    }
}

/// <summary>轻量引用计数生命周期包装：确保后台烘焙线程持有租借期间不被主线程提前 Dispose。</summary>
internal sealed class RefCountedResource<T> where T : class, IDisposable
{
    private readonly object _lock = new();
    private T? _value;
    private int _refCount;
    private bool _disposeRequested;

    public RefCountedResource(T value) => _value = value;

    public ResourceLease<T>? TryAcquire()
    {
        lock (_lock)
        {
            if (_disposeRequested || _value is null) return null;
            _refCount++;
            return new ResourceLease<T>(this, _value);
        }
    }

    public void RequestDispose()
    {
        T? toDispose = null;
        lock (_lock)
        {
            _disposeRequested = true;
            if (_refCount == 0)
            {
                toDispose = _value;
                _value = null;
            }
        }
        toDispose?.Dispose();
    }

    internal void Release()
    {
        T? toDispose = null;
        lock (_lock)
        {
            if (--_refCount == 0 && _disposeRequested)
            {
                toDispose = _value;
                _value = null;
            }
        }
        toDispose?.Dispose();
    }
}

internal sealed class ResourceLease<T> : IDisposable where T : class, IDisposable
{
    private RefCountedResource<T>? _owner;

    public T Value { get; }

    internal ResourceLease(RefCountedResource<T> owner, T value)
    {
        _owner = owner;
        Value = value;
    }

    public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
}
