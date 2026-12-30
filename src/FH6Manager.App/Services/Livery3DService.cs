using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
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

    private Livery3DViewerWindow? _window;
    private DispatcherTimer? _disposeTimer;
    private VinylMeshLibrary? _vinylLibrary;
    private string? _vinylMediaRoot;
    private CarAssetIndex? _carIndex;
    private string? _carIndexDir;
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

        if (_window is null || !_window.IsLoaded)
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

    public (string BodyFile, string GlassFile) WriteLiveTextures(int generation, byte[] bodyPng, byte[] glassPng)
    {
        Directory.CreateDirectory(LiveCacheDir);
        var bodyFile = $"body_{generation}.png";
        var glassFile = $"glass_{generation}.png";

        WriteAtomic(Path.Combine(LiveCacheDir, bodyFile), bodyPng);
        WriteAtomic(Path.Combine(LiveCacheDir, glassFile), glassPng);

        // 仅保留最近 2 代实时烘焙贴图，避免磁盘占用累积
        try
        {
            foreach (var file in Directory.EnumerateFiles(LiveCacheDir, "*.png"))
            {
                var stem = Path.GetFileNameWithoutExtension(file);
                var us = stem.LastIndexOf('_');
                if (us > 0 && int.TryParse(stem[(us + 1)..], out var gen) && gen < generation - 1)
                {
                    try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return (bodyFile, glassFile);
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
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

    public VinylMeshLibrary? GetVinylLibrary(string mediaRoot)
    {
        lock (_gate)
        {
            if (_vinylLibrary is not null && string.Equals(_vinylMediaRoot, mediaRoot, StringComparison.OrdinalIgnoreCase))
                return _vinylLibrary;

            _vinylLibrary?.Dispose();
            _vinylLibrary = VinylMeshLibrary.TryOpenFromMediaRoot(mediaRoot);
            _vinylMediaRoot = mediaRoot;
            return _vinylLibrary;
        }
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
            try
            {
                Directory.CreateDirectory(CacheRoot);
                var json = JsonSerializer.Serialize(_cameraMemory);
                var tmp = CameraMemoryPath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, CameraMemoryPath, overwrite: true);
            }
            catch { /* 忽略 */ }
        }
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
        CancelDelayedDispose();
        if (_window is not null)
        {
            try { _window.Close(); } catch { /* 忽略 */ }
            _window = null;
        }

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

        lock (_gate)
        {
            _vinylLibrary?.Dispose();
            _vinylLibrary = null;
            _vinylMediaRoot = null;
            _carIndex = null;
            _carIndexDir = null;
        }
    }
}
