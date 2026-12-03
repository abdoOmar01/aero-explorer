namespace AeroExplorer.ViewModels;

/// <summary>One clickable part of the address bar, e.g. "Users" in This PC › C: › Users.</summary>
public sealed record BreadcrumbSegment(string Name, string Path);
