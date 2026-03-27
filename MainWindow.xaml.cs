using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace CoalLLCModManager;

public partial class MainWindow : Window
{
    private const string DefaultRootPath = @"C:\Program Files (x86)\Steam\steamapps\common\Coal LLC";
    private const string DefaultSteamUserdataPath = @"C:\Program Files (x86)\Steam\userdata";
    private const string DefaultSteamExePath = @"C:\Program Files (x86)\Steam\Steam.exe";
    private const string ModsFolderName = "mods";
    private const string DisabledFolderName = "_disabled";
    private const string LaunchOption = "--script \"addons/mod_loader/mod_loader_setup.gd\"";
    private const string LoaderDownloadUrl = "https://github.com/NanobotZ/godot-mod-loader/releases/download/v7.0.1.1/godot-mod-loader-Windows.zip";

    private readonly List<ModItem> allMods = [];
    private readonly List<RemoteModCatalogItem> catalogMods =
    [
        new RemoteModCatalogItem
        {
            Name = "Auto Passive Chooser",
            Author = "NanobotZ",
            RepositoryOwner = "NanobotZ",
            RepositoryName = "CoalLLC-AutoPassiveChooser",
            Description = "Automatically picks passives based on your configured order.",
        },
    ];
    private string gameRootPath = DefaultRootPath;

    public MainWindow()
    {
        InitializeComponent();
        GameRootPathTextBox.Text = gameRootPath;
        RefreshMods();
        _ = LoadCatalogAsync();
    }

    private string NestedGamePath => Path.Combine(gameRootPath, "Coal LLC");

    private string ModsPath => Path.Combine(NestedGamePath, ModsFolderName);

    private string DisabledModsPath => Path.Combine(ModsPath, DisabledFolderName);

    private async void Window_OnDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) && e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths)
        {
            await ImportModsAsync(paths);
        }
    }

    private void Window_OnDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            e.Handled = true;
            return;
        }

        e.Effects = System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void BrowseGameRootButton_OnClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog { Description = "Select the Coal LLC game root folder.", InitialDirectory = Directory.Exists(gameRootPath) ? gameRootPath : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) };

        if (dialog.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            gameRootPath = dialog.SelectedPath;
            GameRootPathTextBox.Text = gameRootPath;
            RefreshMods();
            SetStatus("Game folder updated.");
        }
    }

    private async void InstallLoaderButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!Directory.Exists(gameRootPath) || !Directory.Exists(NestedGamePath))
        {
            SetStatus("Coal LLC install paths were not found. Set the correct game folder first.");
            return;
        }

        SetStatus("Downloading mod loader...");

        try
        {
            var tempZipPath = Path.Combine(Path.GetTempPath(), $"coal-llc-loader-{Guid.NewGuid():N}.zip");
            var extractPath = Path.Combine(Path.GetTempPath(), $"coal-llc-loader-{Guid.NewGuid():N}");

            using var httpClient = new HttpClient();
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("CoalLLCModManager");

            await using (var downloadStream = await httpClient.GetStreamAsync(LoaderDownloadUrl))
            await using (var fileStream = File.Create(tempZipPath))
            {
                await downloadStream.CopyToAsync(fileStream);
            }

            ZipFile.ExtractToDirectory(tempZipPath, extractPath, overwriteFiles: true);

            var sourceAddons = Directory.EnumerateDirectories(extractPath, "addons", SearchOption.AllDirectories).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(sourceAddons))
            {
                throw new DirectoryNotFoundException("The downloaded loader archive did not contain an addons folder.");
            }

            CopyDirectory(sourceAddons, Path.Combine(gameRootPath, "addons"));
            CopyDirectory(sourceAddons, Path.Combine(NestedGamePath, "addons"));

            var steamWasRunning = await CloseSteamAsync();
            var updatedConfigCount = ApplySteamLaunchOptions();
            if (steamWasRunning)
            {
                RestartSteam();
            }

            File.Delete(tempZipPath);
            Directory.Delete(extractPath, recursive: true);

            SetStatus(updatedConfigCount > 0 ? $"Mod loader installed and Steam launch options were updated in {updatedConfigCount} userdata config(s)." : "Mod loader installed, but no Steam userdata config with Coal LLC was updated.");
        }
        catch (Exception ex)
        {
            SetStatus($"Loader install failed: {ex.Message}");
        }
    }

    private async void InstallSelectedCatalogModButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (ModsListView.SelectedItem is not RemoteModCatalogItem item)
        {
            SetStatus("Select a catalog mod first.");
            return;
        }

        if (string.IsNullOrWhiteSpace(item.DownloadUrl))
        {
            SetStatus("This mod does not have a downloadable release asset yet.");
            return;
        }

        try
        {
            EnsureModsFolders();
            SetStatus($"Downloading {item.Name}...");

            var targetPath = GetUniqueDestinationPath(Path.Combine(ModsPath, $"{item.RepositoryName}.zip"));
            using var httpClient = new HttpClient();
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("CoalLLCModManager");
            await using var downloadStream = await httpClient.GetStreamAsync(item.DownloadUrl);
            await using var fileStream = File.Create(targetPath);
            await downloadStream.CopyToAsync(fileStream);

            RefreshMods();
            await LoadCatalogAsync();
            SetStatus($"Installed {item.Name}.");
        }
        catch (Exception ex)
        {
            SetStatus($"Failed to install {item.Name}: {ex.Message}");
        }
    }

    private async void ImportModsButton_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "ZIP files (*.zip)|*.zip",
            Multiselect = true,
            Title = "Select Coal LLC mod ZIPs",
        };

        if (dialog.ShowDialog() == true)
        {
            await ImportModsAsync(dialog.FileNames);
        }
    }

    private void RefreshButton_OnClick(object sender, RoutedEventArgs e)
    {
        RefreshMods();
        _ = LoadCatalogAsync();
        SetStatus("Refreshed mod list.");
    }

    private void SearchTextBox_OnTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        RefreshVisibleMods();
    }

    private void FilterComboBox_OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            RefreshVisibleMods();
        }
    }

    private async Task ImportModsAsync(IEnumerable<string> paths)
    {
        try
        {
            EnsureModsFolders();

            var importedCount = 0;
            foreach (var path in paths.Where(static path => string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase)))
            {
                var destination = GetUniqueDestinationPath(Path.Combine(ModsPath, Path.GetFileName(path)));
                File.Copy(path, destination, overwrite: false);
                importedCount++;
            }

            RefreshMods();
            SetStatus(importedCount == 0 ? "No ZIP files were found in the selection." : $"Imported {importedCount} mod ZIP file(s).");
        }
        catch (Exception ex)
        {
            SetStatus($"Import failed: {ex.Message}");
        }

        await Task.CompletedTask;
    }

    private void RefreshMods()
    {
        allMods.Clear();

        if (Directory.Exists(ModsPath))
        {
            allMods.AddRange(LoadModsFromDirectory(ModsPath, isEnabled: true));
        }

        if (Directory.Exists(DisabledModsPath))
        {
            allMods.AddRange(LoadModsFromDirectory(DisabledModsPath, isEnabled: false));
        }

        RefreshVisibleMods();
    }

    private void RefreshVisibleMods()
    {
        var searchText = SearchTextBox.Text?.Trim() ?? string.Empty;
        var filterText = (FilterComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "All Mods";

        if (filterText is "Catalog Mods" or "All Mods")
        {
            var catalogFiltered = catalogMods
                .Where(mod => string.IsNullOrWhiteSpace(searchText) || mod.Name.Contains(searchText, StringComparison.OrdinalIgnoreCase) || mod.Author.Contains(searchText, StringComparison.OrdinalIgnoreCase) || mod.Description.Contains(searchText, StringComparison.OrdinalIgnoreCase))
                .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (filterText == "Catalog Mods" || catalogFiltered.Count > 0)
            {
                ModsListView.ItemsSource = catalogFiltered;
                return;
            }
        }

        var installedFiltered = allMods
            .Where(mod =>
                filterText switch
                {
                    "Installed Mods" => true,
                    "Active Mods" => mod.IsEnabled,
                    "Disabled Mods" => !mod.IsEnabled,
                    _ => true,
                }
            )
            .Where(mod => string.IsNullOrWhiteSpace(searchText) || mod.Name.Contains(searchText, StringComparison.OrdinalIgnoreCase) || mod.FullPath.Contains(searchText, StringComparison.OrdinalIgnoreCase))
            .Select(mod => new RemoteModCatalogItem
            {
                Name = mod.Name,
                Author = "Local",
                RepositoryOwner = string.Empty,
                RepositoryName = mod.Name,
                Description = mod.FullPath,
                Version = "-",
                Status = mod.FolderLabel,
            })
            .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        ModsListView.ItemsSource = installedFiltered;
    }

    private List<ModItem> LoadModsFromDirectory(string directory, bool isEnabled)
    {
        return Directory
            .EnumerateFiles(directory, "*.zip", SearchOption.TopDirectoryOnly)
            .Select(path =>
            {
                var info = new FileInfo(path);
                return new ModItem
                {
                    Name = Path.GetFileNameWithoutExtension(path),
                    FullPath = path,
                    FileSizeBytes = info.Length,
                    LastUpdated = info.LastWriteTime,
                    IsEnabled = isEnabled,
                };
            })
            .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void EnsureModsFolders()
    {
        Directory.CreateDirectory(ModsPath);
        Directory.CreateDirectory(DisabledModsPath);
    }

    private async Task LoadCatalogAsync()
    {
        using var httpClient = new HttpClient();
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("CoalLLCModManager");

        foreach (var mod in catalogMods)
        {
            try
            {
                var apiUrl = $"https://api.github.com/repos/{mod.RepositoryOwner}/{mod.RepositoryName}/releases/latest";
                await using var stream = await httpClient.GetStreamAsync(apiUrl);
                var release = await JsonSerializer.DeserializeAsync<GithubRelease>(stream);

                if (release is null)
                {
                    mod.Version = "Unknown";
                    mod.Status = IsInstalled(mod) ? "Installed" : "Available";
                    mod.DownloadUrl = null;
                    continue;
                }

                mod.Version = string.IsNullOrWhiteSpace(release.tag_name) ? "Latest" : release.tag_name;
                mod.DownloadUrl = release.assets?.FirstOrDefault(asset => asset.browser_download_url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !asset.name.StartsWith("Source code", StringComparison.OrdinalIgnoreCase))?.browser_download_url;
                mod.Status = IsInstalled(mod) ? "Installed" : "Available";
            }
            catch
            {
                mod.Version = "Error";
                mod.Status = IsInstalled(mod) ? "Installed" : "Unavailable";
                mod.DownloadUrl = null;
            }
        }

        Dispatcher.Invoke(RefreshVisibleMods);
    }

    private bool IsInstalled(RemoteModCatalogItem catalogMod)
    {
        return allMods.Any(mod => mod.Name.Contains(catalogMod.RepositoryName, StringComparison.OrdinalIgnoreCase) || mod.Name.Contains(catalogMod.Name, StringComparison.OrdinalIgnoreCase));
    }

    private int ApplySteamLaunchOptions()
    {
        const string appId = "3361510";
        var userdataPath = DefaultSteamUserdataPath;
        if (!Directory.Exists(userdataPath))
        {
            return 0;
        }

        var updatedCount = 0;
        foreach (var userDirectory in Directory.EnumerateDirectories(userdataPath))
        {
            var localConfigPath = Path.Combine(userDirectory, "config", "localconfig.vdf");
            if (!File.Exists(localConfigPath))
            {
                continue;
            }

            try
            {
                var original = File.ReadAllText(localConfigPath);
                var updated = UpsertLaunchOptions(original, appId, LaunchOption);
                if (!string.Equals(original, updated, StringComparison.Ordinal))
                {
                    File.WriteAllText(localConfigPath, updated);
                    updatedCount++;
                }
            }
            catch
            {
                continue;
            }
        }

        return updatedCount;
    }

    private static async Task<bool> CloseSteamAsync()
    {
        var steamProcesses = Process
            .GetProcesses()
            .Where(process =>
            {
                try
                {
                    return process.ProcessName.Equals("steam", StringComparison.OrdinalIgnoreCase) || process.ProcessName.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    return false;
                }
            })
            .ToList();

        if (steamProcesses.Count == 0)
        {
            return false;
        }

        foreach (var process in steamProcesses)
        {
            try
            {
                process.CloseMainWindow();
            }
            catch { }
        }

        await Task.Delay(3000);

        foreach (var process in steamProcesses)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch { }
        }

        await Task.Delay(1500);
        return true;
    }

    private static void RestartSteam()
    {
        if (!File.Exists(DefaultSteamExePath))
        {
            return;
        }

        Process.Start(new ProcessStartInfo { FileName = DefaultSteamExePath, UseShellExecute = true });
    }

    private static string UpsertLaunchOptions(string content, string appId, string launchOption)
    {
        var appsBlockStart = content.IndexOf("\"apps\"", StringComparison.Ordinal);
        if (appsBlockStart < 0)
        {
            return content;
        }

        var appsOpenBraceIndex = content.IndexOf('{', appsBlockStart);
        if (appsOpenBraceIndex < 0)
        {
            return content;
        }

        var appsCloseBraceIndex = FindMatchingBrace(content, appsOpenBraceIndex);
        if (appsCloseBraceIndex < 0)
        {
            return content;
        }

        var appSearchStart = appsOpenBraceIndex + 1;
        var appSectionLength = appsCloseBraceIndex - appSearchStart;
        var relativeKeyIndex = content.IndexOf($"\"{appId}\"", appSearchStart, appSectionLength, StringComparison.Ordinal);
        if (relativeKeyIndex < 0)
        {
            return content;
        }

        var openBraceIndex = content.IndexOf('{', relativeKeyIndex);
        if (openBraceIndex < 0 || openBraceIndex > appsCloseBraceIndex)
        {
            return content;
        }

        var closeBraceIndex = FindMatchingBrace(content, openBraceIndex);
        if (closeBraceIndex < 0 || closeBraceIndex > appsCloseBraceIndex)
        {
            return content;
        }

        var bodyStartIndex = openBraceIndex + 1;
        var body = content[bodyStartIndex..closeBraceIndex];
        var launchOptionsPattern = new Regex("\"LaunchOptions\"\\s+\"(?<value>(?:\\\\.|[^\"])*)\"", RegexOptions.Singleline);
        var launchOptionsMatch = launchOptionsPattern.Match(body);

        string newBody;
        if (launchOptionsMatch.Success)
        {
            var existingValue = UnescapeVdfString(launchOptionsMatch.Groups["value"].Value);
            var mergedValue = MergeLaunchOptions(existingValue, launchOption);
            var escapedMergedValue = EscapeVdfString(mergedValue);
            var valueStart = launchOptionsMatch.Groups["value"].Index;
            var valueLength = launchOptionsMatch.Groups["value"].Length;
            newBody = body[..valueStart] + escapedMergedValue + body[(valueStart + valueLength)..];
        }
        else
        {
            var indentationMatch = Regex.Match(body, "\n(?<indent>\\s+)\"[^\"]+\"");
            var indentation = indentationMatch.Success ? indentationMatch.Groups["indent"].Value : "\n\t\t\t\t\t";
            var trimmedBody = body.TrimEnd();
            var trailingWhitespace = body[trimmedBody.Length..];
            newBody = trimmedBody + $"{indentation}\"LaunchOptions\"\t\t\"{EscapeVdfString(launchOption)}\"" + trailingWhitespace;
        }

        return content[..bodyStartIndex] + newBody + content[closeBraceIndex..];
    }

    private sealed class GithubRelease
    {
        public string tag_name { get; set; } = string.Empty;

        public List<GithubAsset>? assets { get; set; }
    }

    private sealed class GithubAsset
    {
        public string name { get; set; } = string.Empty;

        public string browser_download_url { get; set; } = string.Empty;
    }

    private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);

        foreach (var directory in Directory.GetDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(directory.Replace(sourceDirectory, destinationDirectory, StringComparison.Ordinal));
        }

        foreach (var file in Directory.GetFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var destination = file.Replace(sourceDirectory, destinationDirectory, StringComparison.Ordinal);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private static string GetUniqueDestinationPath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path)!;
        var fileName = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);

        for (var index = 1; index < 1000; index++)
        {
            var candidate = Path.Combine(directory, $"{fileName} ({index}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException($"Could not find a free filename for {path}.");
    }

    private void SetStatus(string message)
    {
        StatusTextBlock.Text = message;
    }

    private static int FindMatchingBrace(string content, int openBraceIndex)
    {
        var depth = 0;
        var inString = false;
        var escaped = false;

        for (var index = openBraceIndex; index < content.Length; index++)
        {
            var current = content[index];

            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (current == '\\')
                {
                    escaped = true;
                }
                else if (current == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (current == '"')
            {
                inString = true;
                continue;
            }

            if (current == '{')
            {
                depth++;
            }
            else if (current == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return index;
                }
            }
        }

        return -1;
    }

    private static string MergeLaunchOptions(string existingValue, string requiredOption)
    {
        var cleaned = Regex.Replace(existingValue, @"\s*--script\s+\\?""addons/mod_loader/mod_loader_setup\.gd\\?""", string.Empty, RegexOptions.IgnoreCase);

        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? requiredOption : $"{cleaned} {requiredOption}";
    }

    private static string EscapeVdfString(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
    }

    private static string UnescapeVdfString(string value)
    {
        return value.Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
    }
}
