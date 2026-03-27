namespace CoalLLCModManager;

public sealed class ModItem
{
    public required string Name { get; init; }

    public required string FullPath { get; init; }

    public required long FileSizeBytes { get; init; }

    public required DateTime LastUpdated { get; init; }

    public required bool IsEnabled { get; init; }

    public string FolderLabel => IsEnabled ? "Active" : "Disabled";
}
