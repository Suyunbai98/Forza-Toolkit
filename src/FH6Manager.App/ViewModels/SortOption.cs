using System.ComponentModel;

namespace FH6Manager.App.ViewModels;

public sealed record SortOption(string Label, string Property, ListSortDirection Direction);
