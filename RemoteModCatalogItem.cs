namespace CoalLLCModManager;

public sealed class RemoteModCatalogItem
{
    public required string Name { get; init; }

    public required string Author { get; init; }

    public required string RepositoryOwner { get; init; }

    public required string RepositoryName { get; init; }

    public required string Description { get; init; }

    public string Version { get; set; } = "Loading...";

    public string Status { get; set; } = "Available";

    public string? DownloadUrl { get; set; }
}
