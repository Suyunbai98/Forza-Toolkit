using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using FH6Manager.App.Services;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Cars;
using FH6Manager.Render.Baking;
using FH6Manager.Render.IO;
using FH6Manager.Render.Livery;
using FH6Manager.Render.Models;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace FH6Manager.App;

public partial class Livery3DViewerWindow : Window
{
    private const string ViewerHost = "fh6-viewer.local";
    private const string ModelsHost = "fh6-models.local";
    private const string LiveHost = "fh6-live.local";

    private readonly Livery3DService _service;
    private int _renderGeneration;
    private CancellationTokenSource? _loadCts;
    private bool _webViewReady;
    private bool _webViewInitialized;
    private bool _webViewFailed;
    private bool _isClosed;
    private bool _loadingResolution = true;
    private bool _updatingBodyKits;
    private int _selectedBodyVariantIndex;
    private int? _currentCarId;
    private LiveryCard? _currentCard;
    private object? _pendingLoadMessage;

    public Livery3DViewerWindow(Livery3DService service)
    {
        _service = service;
        InitializeComponent();

        var res = SettingsStore.Current.Viewer3DResolution;
        ResolutionBox.SelectedIndex = res switch
        {
            1024 => 0,
            4096 => 2,
            _ => 1,
        };
        _loadingResolution = false;

        ThemeManager.Changed += OnThemeChanged;
        Loaded += async (_, _) => await EnsureWebViewInitializedAsync();
        Closed += OnWindowClosed;
    }

    private void OnThemeChanged()
    {
        if (!_webViewReady) return;
        PostJson(new { type = "setTheme", theme = ThemeManager.Current });
    }

    private async Task EnsureWebViewInitializedAsync()
    {
        if (_webViewInitialized) return;
        _webViewInitialized = true;

        try
        {
            var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            if (string.IsNullOrWhiteSpace(version))
            {
                ShowFallback("缺少 WebView2 运行时", "当前系统未检测到 Microsoft Edge WebView2 运行时。主程序其余功能不受影响，安装后即可使用 3D 预览。", showWebView2Link: true);
                return;
            }
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowFallback("缺少 WebView2 运行时", "当前系统未检测到 Microsoft Edge WebView2 运行时。主程序其余功能不受影响，安装后即可使用 3D 预览。", showWebView2Link: true);
            return;
        }

        try
        {
            Directory.CreateDirectory(_service.WebView2DataDir);
            Directory.CreateDirectory(_service.ModelsCacheDir);
            Directory.CreateDirectory(_service.LiveCacheDir);

            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: _service.WebView2DataDir);
            if (_isClosed) return;
            await WebView.EnsureCoreWebView2Async(env);
            if (_isClosed) return;

            var core = WebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;

            var viewerDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Viewer3D");
            core.SetVirtualHostNameToFolderMapping(ViewerHost, viewerDir, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping(ModelsHost, _service.ModelsCacheDir, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping(LiveHost, _service.LiveCacheDir, CoreWebView2HostResourceAccessKind.Allow);

            // 100% 离线安全护栏：拦截除本地虚拟主机外的一切外部请求、导航与弹窗
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;
            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationStarting += OnNavigationStarting;
            core.NewWindowRequested += OnNewWindowRequested;

            core.Navigate($"https://{ViewerHost}/index.html");
        }
        catch (Exception ex)
        {
            ShowFallback("3D 视口初始化失败", ex.Message, showWebView2Link: false);
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, ViewerHost, StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(uri.Host, ViewerHost, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, ModelsHost, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, LiveHost, StringComparison.OrdinalIgnoreCase)))
        {
            return; // 仅放行 HTTPS 本地三虚拟主机
        }

        // 阻断一切外网请求与非 HTTPS 协议请求
        e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(
            Stream.Null, 403, "Blocked (Offline)", "Content-Type: text/plain");
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (!doc.RootElement.TryGetProperty("type", out var typeProp)) return;
            var type = typeProp.GetString();

            switch (type)
            {
                case "ready":
                    _webViewReady = true;
                    PostJson(new { type = "setTheme", theme = ThemeManager.Current });
                    if (_pendingLoadMessage is not null)
                    {
                        PostJson(_pendingLoadMessage);
                        _pendingLoadMessage = null;
                    }
                    break;

                case "cameraChanged":
                    if (doc.RootElement.TryGetProperty("carSlug", out var slugEl) &&
                        doc.RootElement.TryGetProperty("camera", out var camEl))
                    {
                        var slug = slugEl.GetString() ?? string.Empty;
                        var pose = new CameraPose(
                            camEl.GetProperty("px").GetDouble(),
                            camEl.GetProperty("py").GetDouble(),
                            camEl.GetProperty("pz").GetDouble(),
                            camEl.GetProperty("tx").GetDouble(),
                            camEl.GetProperty("ty").GetDouble(),
                            camEl.GetProperty("tz").GetDouble());
                        _service.SaveRememberedCamera(slug, pose);
                    }
                    break;

                case "coverCaptured":
                    if (doc.RootElement.TryGetProperty("dataUrl", out var urlEl))
                        SaveCapturedCover(urlEl.GetString());
                    break;

                case "loaded":
                    var expectedBody = !doc.RootElement.TryGetProperty("expectedBodyTex", out var expBodyEl) || expBodyEl.GetBoolean();
                    if (expectedBody && doc.RootElement.TryGetProperty("hasBodyTex", out var hasBodyEl) && !hasBodyEl.GetBoolean())
                    {
                        if (!StatusText.Text.Contains("涂装贴图未加载", StringComparison.Ordinal))
                            StatusText.Text += " [警告: 涂装贴图未加载]";
                    }
                    break;

                case "contextRestored":
                    if (_currentCard is not null && !_isClosed)
                        _ = LoadLiveryAsync(_currentCard, _selectedBodyVariantIndex);
                    break;

                case "error":
                    if (doc.RootElement.TryGetProperty("message", out var msgEl))
                        StatusText.Text = "3D 渲染提示：" + msgEl.GetString();
                    break;
            }
        }
        catch (Exception) { /* 忽略非预期消息 */ }
    }

    public async Task LoadLiveryAsync(LiveryCard card, int? bodyVariantIndex = null)
    {
        if (_webViewFailed || _isClosed) return;

        var sameCar = _currentCarId == card.Item.CarId;
        _currentCarId = card.Item.CarId;
        if (bodyVariantIndex.HasValue)
            _selectedBodyVariantIndex = Math.Max(0, bodyVariantIndex.Value);
        else if (!sameCar)
            _selectedBodyVariantIndex = 0;

        var requestedKit = _selectedBodyVariantIndex;

        _currentCard = card;
        var generation = _service.NextRenderGeneration();
        _renderGeneration = generation;
        var prevCts = _loadCts;
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        prevCts?.Cancel();
        var token = cts.Token;

        TitleText.Text = card.Item.DisplayTitle;
        SubtitleText.Text = string.Empty;
        StatusText.Text = "正在解析车模与烘焙双平面贴纸…";
        FallbackPanel.Visibility = Visibility.Collapsed;

        var resolution = SettingsStore.Current.Viewer3DResolution;
        var liveryPath = Path.Combine(card.Item.DirectoryPath, "C_livery");

        try
        {
            if (!File.Exists(liveryPath))
            {
                if (_webViewReady)
                    PostJson(new { type = "clearScene", message = "该涂装缺少 C_livery 文件，无法进行 3D 预览。" });
                StatusText.Text = "该涂装缺少 C_livery 文件，无法进行 3D 预览。";
                return;
            }

            // 阶段 1：快速准备车模 .glb、解析 C_livery 与 Masks.xml（与 4K/大图层烘焙解耦）
            var prep = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var install = _service.LocateGame();
                if (install is null)
                    throw new InvalidOperationException("未找到 Forza Horizon 6 安装目录，可在「设置 → 游戏目录 (3D)」手动指定。");
                if (!install.IsReadable)
                    throw new InvalidOperationException(install.ReadabilityNote ?? "游戏车模目录不可读。");

                var index = _service.GetCarIndex(install.CarsDirectory);
                var catalog = _service.GetCarCatalog();
                if (!index.TryResolveCarZip(card.Item.CarId, catalog, out var carEntry) || carEntry is null)
                    throw new InvalidOperationException($"未在游戏目录找到车号 #{card.Item.CarId} 对应的车模包。");

                token.ThrowIfCancellationRequested();
                var bodyVariants = CarArchiveReader.GetBodyVariants(carEntry.ZipPath);
                var kitIdx = Math.Clamp(requestedKit, 0, Math.Max(0, bodyVariants.Count - 1));
                var modelCache = _service.GetModelCache();
                var glbPath = modelCache.GetOrBuildGlb(carEntry.Slug, carEntry.ZipPath, kitIdx, token);
                var glbInfo = new FileInfo(glbPath);
                var glbVersion = $"{glbInfo.Length}_{glbInfo.LastWriteTimeUtc.Ticks}";

                token.ThrowIfCancellationRequested();
                var liveryDoc = LiveryDetailParser.ParseFile(liveryPath);
                LiveryMasksDefinition? masks = null;
                using (var zip = SharedFileAccess.OpenZipRead(carEntry.ZipPath))
                    masks = CarArchiveReader.TryReadMasksXml(zip);

                var baseColorHex = liveryDoc.BodyBaseColor is { } c
                    ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
                    : "#E6E9EF";
                var secondaryColorHex = liveryDoc.BodySecondaryColor is { } sc
                    ? $"#{sc.R:X2}{sc.G:X2}{sc.B:X2}"
                    : null;
                var finishCode = liveryDoc.BodyFinishCode;

                return (install.MediaRoot, carEntry.Slug, carEntry.ZipPath, glbFile: Path.GetFileName(glbPath), glbVersion, liveryDoc, masks, baseColorHex, secondaryColorHex, finishCode, bodyVariants, kitIdx);
            }, token);

            if (generation != _renderGeneration || token.IsCancellationRequested)
                return;

            _selectedBodyVariantIndex = prep.kitIdx;
            UpdateBodyKitSelector(prep.bodyVariants, prep.kitIdx);

            var remembered = _service.GetRememberedCamera(prep.Slug);
            var cameraObj = remembered is null ? null : new
            {
                px = remembered.Px,
                py = remembered.Py,
                pz = remembered.Pz,
                tx = remembered.Tx,
                ty = remembered.Ty,
                tz = remembered.Tz,
            };
            var modelUrl = $"https://{ModelsHost}/{Uri.EscapeDataString(prep.glbFile)}?v={prep.glbVersion}";
            var kitHint = prep.bodyVariants.Count > 1 ? $" · {prep.bodyVariants[prep.kitIdx].Label}" : string.Empty;

            // P4 渐进呈现：大图层或高分辨率（>=2048）烘焙前先秒出车模与原厂底漆，烘焙完成后再热挂涂装贴图。
            if (prep.liveryDoc.TotalLeaves > 0 && (!sameCar || prep.liveryDoc.TotalLeaves > 1500 || resolution >= 2048))
            {
                var preMsg = new
                {
                    type = "loadScene",
                    carSlug = prep.Slug,
                    modelUrl,
                    bodyTextureUrl = (string?)null,
                    glassTextureUrl = (string?)null,
                    baseColor = prep.baseColorHex,
                    secondaryColor = prep.secondaryColorHex,
                    finishCode = prep.finishCode,
                    camera = cameraObj,
                };
                if (_webViewReady) PostJson(preMsg);
                else _pendingLoadMessage = preMsg;

                StatusText.Text = $"{prep.Slug}{kitHint} · 车模已就绪，正在后台烘焙 {prep.liveryDoc.TotalLeaves} 层贴纸…";
            }

            // 阶段 2：后台烘焙双平面贴纸（空平面短路 + 双核并行 + 无锁图元缓存）
            var baked = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using var vinylLease = _service.AcquireVinylLibrary(prep.MediaRoot);
                using var maskCacheLease = _service.AcquireZoneMaskCache(prep.ZipPath);
                return LiveryPreviewBaker.Bake(prep.liveryDoc, prep.masks, vinylLease?.Value, resolution, prep.ZipPath, token, maskCacheLease?.Value);
            }, token);

            if (generation != _renderGeneration || token.IsCancellationRequested)
                return;

            var (bodyFile, glassFile) = _service.WriteLiveTextures(generation, baked.BodyPng, baked.GlassPng);

            var msg = new
            {
                type = "loadScene",
                carSlug = prep.Slug,
                modelUrl,
                bodyTextureUrl = bodyFile is null ? null : $"https://{LiveHost}/{bodyFile}",
                glassTextureUrl = glassFile is null ? null : $"https://{LiveHost}/{glassFile}",
                baseColor = prep.baseColorHex,
                secondaryColor = prep.secondaryColorHex,
                finishCode = prep.finishCode,
                camera = cameraObj,
            };

            if (_webViewReady)
                PostJson(msg);
            else
                _pendingLoadMessage = msg;

            var layerHint = prep.liveryDoc.TotalLeaves == 0 ? "（纯车漆/无贴纸图层）" : $"（{prep.liveryDoc.TotalLeaves} 层）";
            StatusText.Text = $"{prep.Slug}{kitHint} · {baked.Width}×{baked.Height} · 烘焙 {baked.ElapsedMs} ms {layerHint}";
        }
        catch (OperationCanceledException)
        {
            // 被新一代切换取消
        }
        catch (Exception ex)
        {
            if (generation == _renderGeneration)
                StatusText.Text = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
                _loadCts = null;
            cts.Dispose();
        }
    }

    private void SaveCapturedCover(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl)) return;
        const int maxCoverDataUrlLength = 16 * 1024 * 1024;
        if (dataUrl.Length > maxCoverDataUrlLength)
        {
            StatusText.Text = "保存封面失败：图像数据超过体积上限。";
            return;
        }
        const string prefix = "data:image/png;base64,";
        if (!dataUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            var bytes = Convert.FromBase64String(dataUrl[prefix.Length..]);
            var dlg = new SaveFileDialog
            {
                Title = "保存 3D 抓拍封面 (670×376)",
                Filter = "PNG 图片 (*.png)|*.png",
                FileName = $"{_currentCard?.Item.ContainerName ?? "livery"}_cover.png",
            };
            if (dlg.ShowDialog(this) == true)
            {
                File.WriteAllBytes(dlg.FileName, bytes);
                StatusText.Text = $"已保存 670×376 封面：{Path.GetFileName(dlg.FileName)}";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"保存封面失败：{ex.Message}";
        }
    }

    private void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if (!_webViewReady || sender is not Button { Tag: string preset }) return;
        PostJson(new { type = "setCameraPreset", preset });
    }

    private void UpdateBodyKitSelector(IReadOnlyList<CarBinBodyVariant> variants, int selectedIndex)
    {
        _updatingBodyKits = true;
        try
        {
            if (variants.Count <= 1)
            {
                BodyKitBox.Items.Clear();
                BodyKitBox.Visibility = Visibility.Collapsed;
                return;
            }

            BodyKitBox.Items.Clear();
            foreach (var v in variants)
            {
                BodyKitBox.Items.Add(new ComboBoxItem
                {
                    Content = v.Label,
                    Tag = v.Index,
                });
            }

            BodyKitBox.SelectedIndex = Math.Clamp(selectedIndex, 0, variants.Count - 1);
            BodyKitBox.Visibility = Visibility.Visible;
        }
        finally
        {
            _updatingBodyKits = false;
        }
    }

    private void OnBodyKitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingBodyKits || BodyKitBox.SelectedItem is not ComboBoxItem { Tag: int idx }) return;
        if (_currentCard is null || idx == _selectedBodyVariantIndex) return;
        _ = LoadLiveryAsync(_currentCard, idx);
    }

    private void OnResolutionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingResolution || ResolutionBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        if (!int.TryParse(tag, out var res)) return;
        SettingsStore.Current.Viewer3DResolution = res;
        SettingsStore.SaveDebounced();
        if (_currentCard is not null)
            _ = LoadLiveryAsync(_currentCard, _selectedBodyVariantIndex);
    }

    private void OnCaptureCoverClick(object sender, RoutedEventArgs e)
    {
        if (!_webViewReady) return;
        PostJson(new { type = "captureCover" });
    }

    private void OnOpenWebView2DownloadClick(object sender, RoutedEventArgs e)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"无法打开浏览器：{ex.Message}";
        }
    }

    private void ShowFallback(string title, string message, bool showWebView2Link)
    {
        _webViewFailed = true;
        BodyKitBox.IsEnabled = false;
        ResolutionBox.IsEnabled = false;
        CaptureButton.IsEnabled = false;
        FallbackTitle.Text = title;
        FallbackMessage.Text = message;
        FallbackLinkButton.Visibility = showWebView2Link ? Visibility.Visible : Visibility.Collapsed;
        FallbackPanel.Visibility = Visibility.Visible;
        StatusText.Text = title;
    }

    private void PostJson(object payload)
    {
        try
        {
            WebView.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
        }
        catch (Exception) { /* 忽略关闭竞态 */ }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        ThemeManager.Changed -= OnThemeChanged;
        _loadCts?.Cancel();
        try
        {
            if (WebView.CoreWebView2 is not null)
            {
                WebView.CoreWebView2.WebResourceRequested -= OnWebResourceRequested;
                WebView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                WebView.CoreWebView2.NavigationStarting -= OnNavigationStarting;
                WebView.CoreWebView2.NewWindowRequested -= OnNewWindowRequested;
            }
            WebView.Dispose();
        }
        catch (Exception) { /* 忽略 */ }
    }
}
