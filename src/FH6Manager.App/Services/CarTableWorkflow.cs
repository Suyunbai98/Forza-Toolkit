using System.Windows;
using FH6Manager.Core.Cars;

namespace FH6Manager.App.Services;

/// <summary>在线车型表更新的业务编排（对话框 + 更新 + 重新加载）。</summary>
public sealed class CarTableWorkflow
{
    private readonly IDialogService _dialogs;

    public CarTableWorkflow(IDialogService dialogs) => _dialogs = dialogs;

    /// <summary>成功返回条目数；失败或用户取消返回 null。</summary>
    public async Task<int?> UpdateAsync(Window owner, Func<Task> reloadAsync)
    {
        try
        {
            var result = await CarTableUpdater.UpdateAsync();
            if (!result.Ok)
            {
                _dialogs.Warning(owner, "更新失败：" + result.Error, "更新车型表");
                return null;
            }

            await reloadAsync();
            _dialogs.Info(owner, $"车型表已更新：{result.Entries} 条\n{result.Path}", "更新车型表");
            return result.Entries;
        }
        catch (Exception ex)
        {
            _dialogs.Error(owner, ex.Message, "更新车型表");
            return null;
        }
    }
}
