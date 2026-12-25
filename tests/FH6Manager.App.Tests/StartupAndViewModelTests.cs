using System.IO;
using System.Text;
using System.Windows.Threading;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Save;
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
        });
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
