namespace FH6Manager.App.ViewModels;

public sealed record CarFilterOption(int? CarId, string Name, int Count)
{
    public string Display => CarId is null ? $"全部车型（{Count}）" : $"{Name}（{Count}）";
}
