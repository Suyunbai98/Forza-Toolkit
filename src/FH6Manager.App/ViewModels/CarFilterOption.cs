namespace FH6Manager.App.ViewModels;

public sealed record CarFilterOption(string? Brand, int Count)
{
    public string Display => Brand is null ? $"全部车型 ({Count})" : $"{Brand} ({Count})";
}
