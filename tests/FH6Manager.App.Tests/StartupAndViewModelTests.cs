using System.Collections.Specialized;
using System.IO;
using System.Text;
using System.Windows.Threading;
using FH6Manager.App.Services;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;
using FH6Manager.Core.Tuning;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class StartupAndViewModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6vm_" + Guid.NewGuid().ToString("N"));

    private static byte[] BuildPayload(int car)
    {
        var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("vlrc"));
        ms.Write(BitConverter.GetBytes(2u));
        ms.Write(BitConverter.GetBytes(1u));
        ms.Write(BitConverter.GetBytes(0u));
        ms.Write(BitConverter.GetBytes((uint)car));
        ms.Write(BitConverter.GetBytes(0u));
        ms.Write(new byte[2]);
        ms.Write(Encoding.ASCII.GetBytes("yrvl"));
        ms.Write(BitConverter.GetBytes(4));
        ms.Write(new byte[4]);
        return ms.ToArray();
    }

    private string CreateSaveWithLiveries(int count)
    {
        var save = Path.Combine(_root, "ContainersRoot");
        Directory.CreateDirectory(save);
        for (var i = 1; i <= count; i++)
        {
            var dir = Path.Combine(save, $"Livery_{i:0000}_202601010000{i:00}");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "C_livery"), LiveryCodec.EncodeEnvelope(BuildPayload(i)));
        }

        return save;
    }

    private static Task RunOnStaDispatcherAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();

            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await action();
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
                finally
                {
                    frame.Continue = false;
                }
            });

            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    [Fact]
    public async Task TrailingBooleanFlagAndConcurrentLoadsAreSafe()
    {
        // 1) 单参数末尾布尔标志正确解析（旧循环 i < Length - 1 会丢失）
        App.ParseArgs(["--preview"]);
        Assert.True(App.PreviewMode);
        Assert.False(App.StartHud);

        App.ParseArgs(["--hud"]);
        Assert.True(App.StartHud);
        Assert.False(App.PreviewMode);

        App.ParseArgs(["--zoom", "125.5", "--sort", "2", "--tuning"]);
        Assert.Equal(125.5, App.ZoomOverride);
        Assert.Equal(2, App.SortIndex);
        Assert.True(App.StartInTuningMode);

        // 1.5) CLI --preset 别名与 ID 解析（含预设 04 流光弧影）
        Assert.Equal("aero-curve", Services.StartupCoordinator.ResolvePresetOverride("aero-curve"));
        Assert.Equal("aero-curve", Services.StartupCoordinator.ResolvePresetOverride("4"));
        Assert.Equal("aero-curve", Services.StartupCoordinator.ResolvePresetOverride("流光弧影"));
        Assert.Equal("f1-classic", Services.StartupCoordinator.ResolvePresetOverride("f1-classic"));
        Assert.Equal("racing-classic", Services.StartupCoordinator.ResolvePresetOverride("1"));

        // 2) 并发调用两次 LoadLiveryAsync 后 Items.Count 不翻倍（由 _loadGeneration 串行保护）
        var save = CreateSaveWithLiveries(3);
        var profile = new SaveProfile
        {
            Key = "u_test",
            AccountId = "test",
            DisplayName = "Test",
            Location = new SaveLocation
            {
                ContainersRoot = save,
                PgsUserRoot = _root,
                CurrentLink = _root,
                VersionFolder = "1",
                Game = GameTitle.FH6,
            },
            ContainerCount = 3,
            TotalBytes = 100,
            LastModified = DateTimeOffset.Now,
            GameRunning = false,
        };

        await RunOnStaDispatcherAsync(async () =>
        {
            using var vm = new MainViewModel();
            var t1 = vm.LoadLiveryAsync(profile);
            var t2 = vm.LoadLiveryAsync(profile);
            await Task.WhenAll(t1, t2);

            Assert.Equal(3, vm.Items.Count);
            Assert.StartsWith("涂装 3 个", vm.Status);
            Assert.DoesNotContain(profile.DisplayName, vm.Status);
        });
    }

    [Theory]
    [InlineData("1997 Nissan Skyline GT-R", "Nissan")]
    [InlineData("2021 Porsche 911 GT3", "Porsche")]
    [InlineData("2015 Mercedes-AMG GT S", "Mercedes-AMG")]
    [InlineData("1954 Mercedes-Benz 300 SL Coupé", "Mercedes-Benz")]
    [InlineData("2018 Rolls-Royce Wraith", "Rolls-Royce")]
    [InlineData("2015 Aston Martin V12 Vantage S", "Aston Martin")]
    [InlineData("1965 Alfa Romeo Giulia Sprint GTA Stradale", "Alfa Romeo")]
    [InlineData("2020 Land Rover Defender 110 X", "Land Rover")]
    [InlineData("2011 Hot Wheels Bone Shaker", "Hot Wheels")]
    [InlineData("1971 De Tomaso Pantera GT5", "De Tomaso")]
    [InlineData("2021 Lynk & Co 03+", "Lynk & Co")]
    [InlineData("2015 Formula Drift #13 Ford Mustang", "Formula Drift")]
    [InlineData("2020 SIERRA Cars #23 Yokohama ALPHA", "Sierra Cars")]
    [InlineData("2020 Gordon Murray Automotive T.50", "Gordon Murray Automotive")]
    [InlineData("2022 Extreme E #44 X44", "Extreme E")]
    [InlineData("1971 Meyers Manx", "Meyers Manx")]
    [InlineData("2014 Local Motors Rally Fighter", "Local Motors")]
    [InlineData("1939 Auto Union Type D", "Auto Union")]
    [InlineData("2019 Fast & Furious Dodge Charger", "Fast & Furious")]
    [InlineData("2020 Alumi Craft Class 10 Race Car", "Alumi Craft")]
    [InlineData("1991 #55 Mazda 787B", "Mazda")]
    [InlineData("1967 #24 Ferrari Spa 330 P4", "Ferrari")]
    [InlineData("1986 #2 Audi Sport quattro S1", "Audi")]
    [InlineData("2002 Enzo Ferrari", "Ferrari")]
    [InlineData("2013 LaFerrari", "Ferrari")]
    [InlineData("Car #9999", "未知车型")]
    [InlineData("车号 1234", "未知车型")]
    [InlineData("未知车型", "未知车型")]
    [InlineData("", "未知车型")]
    [InlineData(null, "未知车型")]
    public void ExtractBrandHandlesForzaCatalogNaming(string? carName, string expectedBrand)
    {
        Assert.Equal(expectedBrand, CarNameKey.ExtractBrand(carName));
    }

    [Fact]
    public async Task BrandFilterGroupsAlphabeticallyAndFiltersLiveriesAndTunes()
    {
        await RunOnStaDispatcherAsync(() =>
        {
            using var vm = new MainViewModel();
            Assert.False(vm.IsSidebarCollapsed);
            Assert.False(vm.HasSearchText);

            var c1 = new LiveryCard(new LiveryItem
            {
                ContainerName = "Livery_0100_20260101000001",
                DirectoryPath = _root,
                ContainerCarId = 100,
                CarId = 100,
                CarName = "2021 Aston Martin Vantage",
                Description = "   ",
                ModifiedAt = DateTimeOffset.UtcNow,
            });
            var c2 = new LiveryCard(new LiveryItem
            {
                ContainerName = "Livery_0101_20260101000002",
                DirectoryPath = _root,
                ContainerCarId = 102,
                CarId = 101,
                CarName = "1964 Aston Martin DB5",
                Description = "Classic Bond",
                ModifiedAt = DateTimeOffset.UtcNow,
            });
            var c3 = new LiveryCard(new LiveryItem
            {
                ContainerName = "Livery_0200_20260101000003",
                DirectoryPath = _root,
                ContainerCarId = 200,
                CarId = 200,
                CarName = "1991 #55 Mazda 787B",
                ModifiedAt = DateTimeOffset.UtcNow,
            });
            var c4 = new LiveryCard(new LiveryItem
            {
                ContainerName = "Livery_9999_20260101000004",
                DirectoryPath = _root,
                ContainerCarId = 9999,
                CarId = 9999,
                CarName = null,
                ModifiedAt = DateTimeOffset.UtcNow,
            });

            Assert.False(c1.HasDescription);
            Assert.False(c1.Mismatch);
            Assert.True(c2.HasDescription);
            Assert.True(c2.Mismatch);

            vm.Items.Add(c1);
            vm.Items.Add(c2);
            vm.Items.Add(c3);
            vm.Items.Add(c4);
            vm.RebuildCarFilters();

            Assert.Equal(
                ["全部车型 (4)", "Aston Martin (2)", "Mazda (1)", "未知车型 (1)"],
                vm.CarFilters.Select(f => f.Display).ToArray());

            vm.SelectedCarFilter = vm.CarFilters.Single(f => f.Brand == "Aston Martin");
            var filtered = vm.View.Cast<LiveryCard>().ToList();
            Assert.Equal(2, filtered.Count);
            Assert.All(filtered, c => Assert.Equal("Aston Martin", c.Brand));

            vm.SelectedCarFilter = vm.CarFilters[0];
            Assert.Equal(4, vm.View.Cast<LiveryCard>().Count());

            vm.SearchText = "787b";
            Assert.True(vm.HasSearchText);
            Assert.Single(vm.View.Cast<LiveryCard>());
            vm.SearchText = string.Empty;
            Assert.False(vm.HasSearchText);

            // 同步校验调校库品牌筛选与描述标记
            var t1 = new TuningCard(new TuningItem
            {
                ContainerName = "Tuning_0300_20260101000001",
                DirectoryPath = _root,
                ContainerCarId = 300,
                CarId = 300,
                CarName = "2020 Land Rover Defender 110 X",
                Description = null,
                ModifiedAt = DateTimeOffset.UtcNow,
            });
            var t2 = new TuningCard(new TuningItem
            {
                ContainerName = "Tuning_0301_20260101000002",
                DirectoryPath = _root,
                ContainerCarId = 301,
                CarId = 301,
                CarName = "1965 Alfa Romeo Giulia Sprint GTA Stradale",
                Description = "Track setup",
                ModifiedAt = DateTimeOffset.UtcNow,
            });

            Assert.False(t1.HasDescription);
            Assert.True(t2.HasDescription);

            vm.Tuning.Items.Add(t1);
            vm.Tuning.Items.Add(t2);
            vm.Tuning.RebuildCarFilters();

            Assert.Equal(
                ["全部车型 (2)", "Alfa Romeo (1)", "Land Rover (1)"],
                vm.Tuning.CarFilters.Select(f => f.Display).ToArray());

            vm.Tuning.SelectedCarFilter = vm.Tuning.CarFilters.Single(f => f.Brand == "Land Rover");
            Assert.Single(vm.Tuning.View.Cast<TuningCard>());
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void SoftwareRenderingCliAndEnvFlagsWork()
    {
        App.ParseArgs(["--software", "--native-chrome"]);
        Assert.True(App.SoftwareRenderingOverride);
        Assert.True(App.NativeChromeOverride);
        Assert.True(App.ShouldUseSoftwareRendering(settingValue: false, envValue: ""));

        App.ParseArgs([]);
        Assert.False(App.SoftwareRenderingOverride);
        Assert.False(App.NativeChromeOverride);
        Assert.False(App.ShouldUseSoftwareRendering(settingValue: false, envValue: ""));
        Assert.True(App.ShouldUseSoftwareRendering(settingValue: true, envValue: ""));
        Assert.True(App.ShouldUseSoftwareRendering(settingValue: false, envValue: "1"));
        Assert.True(App.ShouldUseSoftwareRendering(settingValue: false, envValue: "true"));
    }

    [Fact]
    public async Task LoadLiveryConsolidatesViewRefreshAndManifestPollingSkipsUnfilteredRefresh()
    {
        var save = CreateSaveWithLiveries(12);
        var profile = new SaveProfile
        {
            Key = "u_refresh_test",
            AccountId = "test",
            DisplayName = "Test",
            Location = new SaveLocation
            {
                ContainersRoot = save,
                PgsUserRoot = _root,
                CurrentLink = _root,
                VersionFolder = "1",
                Game = GameTitle.FH6,
            },
            ContainerCount = 12,
            TotalBytes = 100,
            LastModified = DateTimeOffset.Now,
            GameRunning = false,
        };

        await RunOnStaDispatcherAsync(async () =>
        {
            using var vm = new MainViewModel();
            var resetCount = 0;
            ((INotifyCollectionChanged)vm.View).CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset)
                    resetCount++;
            };

            await vm.LoadLiveryAsync(profile);

            // 启动加载期间合并为 <= 1 次全量 View.Refresh（旧版为 3 次 + 逐项 Add）
            Assert.Equal(12, vm.Items.Count);
            Assert.True(resetCount <= 1, $"Expected <= 1 View Reset during LoadLiveryAsync, got {resetCount}");

            // 非筛选态（SelectedAppliedFilterIndex == 0）刷新 .manifest 不得触发 View.Refresh()
            resetCount = 0;
            Assert.Equal(0, vm.SelectedAppliedFilterIndex);
            await vm.RefreshAppliedStateAsync(force: true);
            Assert.Equal(0, resetCount);
        });
    }

    [Fact]
    public void StartupDiagnosticsWritesRotatesAt256KbAndIgnoresUnwritableTargets()
    {
        var logDir = Path.Combine(_root, "diag-logs");
        var logPath = Path.Combine(logDir, "startup.log");

        Assert.True(StartupDiagnostics.BeginSession(softwareRendering: true, logPath: logPath));
        Assert.True(StartupDiagnostics.Mark("Phase.Scan", "count=42", logPath: logPath));
        var text = File.ReadAllText(logPath, Encoding.UTF8);
        Assert.Contains("Startup Session", text);
        Assert.Contains("SoftwareRequested=True", text);
        Assert.Contains("Phase.Scan | count=42", text);

        // 超过 256 KB 自动轮转到 startup.log.1
        using (var fs = new FileStream(logPath, FileMode.Create, FileAccess.Write))
            fs.SetLength(StartupDiagnostics.MaxLogBytes);

        Assert.True(StartupDiagnostics.TryWriteLine("after-rotation-line", logPath));
        Assert.True(File.Exists(logPath + ".1"));
        Assert.Equal(StartupDiagnostics.MaxLogBytes, new FileInfo(logPath + ".1").Length);
        Assert.True(new FileInfo(logPath).Length < 4096);
        Assert.Contains("after-rotation-line", File.ReadAllText(logPath, Encoding.UTF8));

        // 不可写路径（父目录被普通文件占用 / 只读文件）绝不抛异常，安全返回 false
        var blockingFile = Path.Combine(_root, "block-diag");
        File.WriteAllText(blockingFile, "x");
        Assert.False(StartupDiagnostics.TryWriteLine("ignored", Path.Combine(blockingFile, "startup.log")));

        var roPath = Path.Combine(logDir, "ro-startup.log");
        File.WriteAllText(roPath, "locked");
        File.SetAttributes(roPath, FileAttributes.ReadOnly);
        try
        {
            Assert.False(StartupDiagnostics.TryWriteLine("ignored", roPath));
        }
        finally
        {
            File.SetAttributes(roPath, FileAttributes.Normal);
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
