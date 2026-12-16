using PKForge.Domain;
using PKForge.Infrastructure;

namespace PKForge.App;

/// <summary>
/// Finds Pokémon saves on iPhone: a single file opened from the Files app, or every save inside a
/// linked folder (RetroArch's or another emulator's Documents folder, a folder in iCloud Drive).
/// Folders are walked a few levels deep, skipping folders that never hold saves.
/// </summary>
public sealed class IosEmulatorScanner(ISaveEngine engine) : IEmulatorDetectionService
{
    private const int MaxDepth = 8;
    private const long MaxSaveBytes = 32 * 1024 * 1024;

    private static readonly HashSet<string> PrunedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "assets", "autoconfig", "cheats", "config", "cores", "database", "downloads", "filters",
        "info", "logs", "overlays", "playlists", "remaps", "screenshots", "shaders", "states",
        "system", "thumbnails", "cache", "temp", "shader_cache",
    };

    public ValueTask<EmulatorScanResult> ScanAsync(string treeId, EmulatorKind kind, CancellationToken cancellationToken = default) =>
        new(Task.Run(() => kind == EmulatorKind.LinkedFile ? ScanFile(treeId) : ScanFolder(treeId, kind, cancellationToken), cancellationToken));

    private EmulatorScanResult ScanFile(string documentId)
    {
        var diagnostics = new List<string> { $"Scanner={nameof(IosEmulatorScanner)} kind={EmulatorKind.LinkedFile}" };
        string name = "Pokémon save";
        try
        {
            name = IosFiles.NameOf(documentId);
            var (bytes, modified) = IosFiles.WithPath(documentId, path =>
            {
                var info = new FileInfo(path);
                if (info.Length > MaxSaveBytes) throw new IOException($"larger than {MaxSaveBytes} bytes");
                return (IosFiles.Read(documentId), (DateTimeOffset?)info.LastWriteTimeUtc);
            });
            var description = engine.TryDescribe(bytes, name);
            if (description is null)
            {
                diagnostics.Add($"PARSER REJECTED: {engine.DescribeRejection(bytes) ?? "not a save"}");
                return new EmulatorScanResult([], 1, [name], diagnostics);
            }
            var guess = SaveIdentityRules.Guess(description.GameName, description.Generation, name, null, name);
            var save = new DetectedSave(documentId, name, guess.Label, EmulatorKind.LinkedFile,
                RequiresExtraCare: false, modified, description.Generation, description.TrainerName,
                description.PlayTime, guess, Language: description.Language, TrainerId: description.TrainerId, Dex: description.Dex);
            return new EmulatorScanResult([save], 1, [], diagnostics);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            diagnostics.Add($"LINKED FILE UNREADABLE {error.Message}");
            return new EmulatorScanResult([], 1, [$"{name} (not readable: {error.Message})"], diagnostics);
        }
    }

    private EmulatorScanResult ScanFolder(string treeId, EmulatorKind kind, CancellationToken cancellationToken)
    {
        var diagnostics = new List<string> { $"Scanner={nameof(IosEmulatorScanner)} kind={kind}" };
        var rejected = new List<string>();
        var found = new List<DetectedSave>();
        var seen = 0;
        try
        {
            IosFiles.WithPath(treeId, root =>
            {
                var pending = new Stack<(string Folder, int Depth)>();
                pending.Push((root, 0));
                while (pending.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (folder, depth) = pending.Pop();
                    var directory = new DirectoryInfo(folder);
                    var siblings = directory.EnumerateFiles().Select(f => f.Name).ToList();
                    foreach (var file in directory.EnumerateFiles())
                    {
                        if (file.Name.StartsWith('.')) continue;
                        seen++;
                        var candidate = kind == EmulatorKind.Eden
                            ? EmulatorSaveHeuristics.IsEdenSaveFileName(file.Name)
                            : EmulatorSaveHeuristics.IsCandidateFileName(file.Name, kind)
                              || (kind == EmulatorKind.Dolphin && EmulatorSaveHeuristics.IsDolphinMemoryCard(file.Name));
                        if (!candidate || file.Length == 0 || file.Length > MaxSaveBytes) continue;
                        var relative = Path.GetRelativePath(root, file.FullName).Replace('\\', '/');
                        try
                        {
                            var bytes = File.ReadAllBytes(file.FullName);
                            var description = engine.TryDescribe(bytes, file.Name);
                            if (description is null)
                            {
                                diagnostics.Add($"{relative}: PARSER REJECTED {engine.DescribeRejection(bytes) ?? "not a save"}");
                                rejected.Add(relative);
                                continue;
                            }
                            var romName = EmulatorSaveHeuristics.FindSiblingRom(file.Name, siblings);
                            var guess = SaveIdentityRules.Guess(description.GameName, description.Generation, file.Name, romName, Path.GetFileNameWithoutExtension(file.Name));
                            var id = IosFiles.ChildId(treeId, relative);
                            found.Add(new DetectedSave(id, file.Name, guess.Label, kind,
                                EmulatorSaveHeuristics.RequiresExtraCare(kind), file.LastWriteTimeUtc,
                                description.Generation, description.TrainerName, description.PlayTime, guess, romName,
                                EmulatorSaveHeuristics.FolderHint(relative), Language: description.Language,
                                IsCopy: SaveNoise.IsCopyPath(relative, kind == EmulatorKind.DraStic ? "backup" : null),
                                TrainerId: description.TrainerId, Dex: description.Dex));
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            diagnostics.Add($"{relative}: UNREADABLE {error.Message}");
                        }
                    }
                    if (depth >= MaxDepth) continue;
                    foreach (var child in directory.EnumerateDirectories())
                        if (!child.Name.StartsWith('.') && !PrunedDirectories.Contains(child.Name))
                            pending.Push((child.FullName, depth + 1));
                }
                return true;
            });
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            diagnostics.Add($"SCAN EXCEPTION {error}");
        }
        diagnostics.Add($"Scanner complete files={seen} saves={found.Count} rejected={rejected.Count}");
        return new EmulatorScanResult(EmulatorSaveHeuristics.Normalize(found), seen, rejected, diagnostics);
    }
}
