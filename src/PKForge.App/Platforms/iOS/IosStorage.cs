using Foundation;
using PKForge.Domain;
using UIKit;
using UniformTypeIdentifiers;

namespace PKForge.App;

/// <summary>
/// Files the player picked in the iOS Files picker. A picked file or folder is kept as a bookmark
/// (so access survives relaunches) in the id itself:
/// <c>iosbm:&lt;bookmark&gt;</c> for a file or folder, and
/// <c>iosbm:&lt;folder bookmark&gt;|&lt;path below it&gt;</c> for a file reached through a picked folder.
/// Every read and write runs inside the item's security scope and through a file coordinator, so
/// files kept by other apps (an emulator's Documents, iCloud Drive) are read and written safely.
/// </summary>
internal static class IosFiles
{
    private const string Prefix = "iosbm:";

    public static string IdOf(NSUrl url)
    {
        var bookmark = url.CreateBookmarkData((NSUrlBookmarkCreationOptions)0, null, null, out var error);
        if (bookmark is null || error is not null)
            throw new IOException($"iOS would not remember access to {url.LastPathComponent}: {error?.LocalizedDescription}");
        return Prefix + bookmark.GetBase64EncodedString(NSDataBase64EncodingOptions.None);
    }

    public static string ChildId(string folderId, string relativePath) =>
        Root(folderId) + "|" + relativePath.Replace('\\', '/').TrimStart('/');

    private static string Root(string id) => id.IndexOf('|') is var bar and >= 0 ? id[..bar] : id;

    private static string? Below(string id) => id.IndexOf('|') is var bar and >= 0 ? id[(bar + 1)..] : null;

    public static bool Owns(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);

    private static NSUrl ResolveRoot(string id)
    {
        if (!Owns(id)) throw new ArgumentException("This file was not picked on this iPhone.", nameof(id));
        var data = new NSData(Root(id)[Prefix.Length..], NSDataBase64DecodingOptions.None);
        var url = NSUrl.FromBookmarkData(data, (NSUrlBookmarkResolutionOptions)0, null, out _, out var error);
        if (url is null || error is not null)
            throw new IOException($"The file is no longer reachable. Pick it again. ({error?.LocalizedDescription})");
        return url;
    }

    /// <summary>Runs <paramref name="work"/> with the file system path of <paramref name="id"/>, inside its security scope.</summary>
    public static T WithPath<T>(string id, Func<string, T> work)
    {
        var root = ResolveRoot(id);
        var scoped = root.StartAccessingSecurityScopedResource();
        try
        {
            var path = root.Path ?? throw new IOException("The picked item has no path.");
            if (Below(id) is { } relative)
            {
                path = Path.GetFullPath(Path.Combine(path, relative));
                var rootPath = Path.GetFullPath(root.Path!).TrimEnd('/') + "/";
                if (!path.StartsWith(rootPath, StringComparison.Ordinal))
                    throw new UnauthorizedAccessException("That file is outside the linked folder.");
            }
            return work(path);
        }
        finally
        {
            if (scoped) root.StopAccessingSecurityScopedResource();
        }
    }

    public static byte[] Read(string id) => WithPath(id, path =>
    {
        byte[]? bytes = null;
        Exception? failure = null;
        using var coordinator = new NSFileCoordinator();
        coordinator.CoordinateRead(NSUrl.FromFilename(path), NSFileCoordinatorReadingOptions.WithoutChanges, out var error, url =>
        {
            try { bytes = File.ReadAllBytes(url.Path ?? path); }
            catch (Exception ex) { failure = ex; }
        });
        if (failure is not null) throw failure;
        if (error is not null) throw new IOException(error.LocalizedDescription);
        return bytes ?? throw new IOException("The file could not be read.");
    });

    public static void Write(string id, ReadOnlyMemory<byte> bytes) => WithPath(id, path =>
    {
        WriteAt(path, bytes);
        return true;
    });

    public static void WriteAt(string path, ReadOnlyMemory<byte> bytes)
    {
        Exception? failure = null;
        using var coordinator = new NSFileCoordinator();
        coordinator.CoordinateWrite(NSUrl.FromFilename(path), NSFileCoordinatorWritingOptions.ForReplacing, out var error, url =>
        {
            try
            {
                var target = url.Path ?? path;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                output.Write(bytes.Span);
                output.Flush(flushToDisk: true);
            }
            catch (Exception ex) { failure = ex; }
        });
        if (failure is not null) throw failure;
        if (error is not null) throw new IOException(error.LocalizedDescription);
    }

    public static string NameOf(string id) =>
        Below(id) is { } relative ? Path.GetFileName(relative) : ResolveRoot(id).LastPathComponent ?? "file";

    /// <summary>Shows the Files picker; the picked items' urls, or none when cancelled.</summary>
    public static Task<NSUrl[]> PickAsync(UTType[] types, bool many, CancellationToken cancellationToken)
    {
        var done = new TaskCompletionSource<NSUrl[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                var presenter = Platform.GetCurrentUIViewController()
                    ?? throw new InvalidOperationException("No screen is showing to open the Files picker from.");
                // asCopy: false opens the file in place, so edits are written back to it.
                var picker = new UIDocumentPickerViewController(types, false) { AllowsMultipleSelection = many };
                picker.DidPickDocumentAtUrls += (_, e) => done.TrySetResult(e.Urls ?? []);
                picker.WasCancelled += (_, _) => done.TrySetResult([]);
                cancellationToken.Register(() =>
                {
                    MainThread.BeginInvokeOnMainThread(() => picker.DismissViewController(true, null));
                    done.TrySetCanceled(cancellationToken);
                });
                presenter.PresentViewController(picker, true, null);
            }
            catch (Exception error) { done.TrySetException(error); }
        });
        return done.Task;
    }

    /// <summary>A bookmark id for a freshly picked url, made while its scope is open.</summary>
    public static string Remember(NSUrl url)
    {
        var scoped = url.StartAccessingSecurityScopedResource();
        try { return IdOf(url); }
        finally { if (scoped) url.StopAccessingSecurityScopedResource(); }
    }
}

/// <summary>Opens saves from the iOS Files app, in place.</summary>
public sealed class IosDocumentPicker : IDocumentPicker
{
    public async ValueTask<PickedDocument?> PickSaveAsync(CancellationToken cancellationToken = default)
    {
        var urls = await IosFiles.PickAsync([UTTypes.Item], many: false, cancellationToken);
        return urls.Length == 0 ? null : new PickedDocument(IosFiles.Remember(urls[0]), urls[0].LastPathComponent ?? "Pokémon save");
    }

    public async ValueTask<IReadOnlyList<PickedDocument>> PickManyAsync(CancellationToken cancellationToken = default)
    {
        var urls = await IosFiles.PickAsync([UTTypes.Item], many: true, cancellationToken);
        return [.. urls.Select(url => new PickedDocument(IosFiles.Remember(url), url.LastPathComponent ?? "file"))];
    }
}

/// <summary>Reads and writes a picked save in place.</summary>
public sealed class IosSaveFileAccess : ISaveFileAccess
{
    public ValueTask<ReadOnlyMemory<byte>> ReadAsync(string documentId, CancellationToken cancellationToken = default) =>
        new(Task.Run<ReadOnlyMemory<byte>>(() => IosFiles.Read(documentId), cancellationToken));

    public ValueTask WriteAtomicallyAsync(string documentId, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
        new(Task.Run(() => IosFiles.Write(documentId, bytes), cancellationToken));
}

/// <summary>Picks a folder in the iOS Files app (an emulator's Documents, a folder in iCloud Drive).</summary>
public sealed class IosFolderPicker : IFolderPicker
{
    public async ValueTask<PickedFolder?> PickFolderAsync(CancellationToken cancellationToken = default)
    {
        var urls = await IosFiles.PickAsync([UTTypes.Folder], many: false, cancellationToken);
        return urls.Length == 0 ? null : new PickedFolder(IosFiles.Remember(urls[0]), urls[0].LastPathComponent ?? "folder");
    }
}

/// <summary>Files inside a picked folder, flat (<see cref="IFolderFileAccess"/>) or as a tree (<see cref="IFolderTreeAccess"/>).</summary>
public sealed class IosFolderFileAccess : IFolderFileAccess, IFolderTreeAccess
{
    public ValueTask<IReadOnlyList<PickedDocument>> ListFilesAsync(string treeId, CancellationToken cancellationToken = default) =>
        new(Task.Run<IReadOnlyList<PickedDocument>>(() => IosFiles.WithPath(treeId, root =>
            (IReadOnlyList<PickedDocument>)[.. new DirectoryInfo(root).EnumerateFiles()
                .Where(file => !file.Name.StartsWith('.'))
                .Select(file => new PickedDocument(IosFiles.ChildId(treeId, file.Name), file.Name))]), cancellationToken));

    public ValueTask<ReadOnlyMemory<byte>> ReadFileAsync(string documentId, CancellationToken cancellationToken = default) =>
        new(Task.Run<ReadOnlyMemory<byte>>(() => IosFiles.Read(documentId), cancellationToken));

    public ValueTask WriteFileAsync(string treeId, string fileName, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
        new(Task.Run(() => IosFiles.Write(IosFiles.ChildId(treeId, Path.GetFileName(fileName)), bytes), cancellationToken));

    public ValueTask<string> WriteBesideAsync(string documentId, string fileName, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
        new(Task.Run(() =>
        {
            // Only a file reached through a linked folder has a folder PKForge may write in.
            var bar = documentId.IndexOf('|');
            if (bar < 0) throw new NotSupportedException("This file was not found through a linked folder.");
            var relative = documentId[(bar + 1)..];
            var parent = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
            return IosFiles.WithPath(documentId[..bar], root =>
            {
                var folder = Path.Combine(root, parent);
                var stem = Path.GetFileNameWithoutExtension(fileName);
                var extension = Path.GetExtension(fileName);
                var name = fileName;
                for (var n = 1; File.Exists(Path.Combine(folder, name)); n++) name = $"{stem} ({n}){extension}";
                IosFiles.WriteAt(Path.Combine(folder, name), bytes);
                return name;
            });
        }, cancellationToken));

    public ValueTask<IReadOnlyList<FolderEntry>> ListTreeAsync(string treeId, CancellationToken cancellationToken = default) =>
        new(Task.Run<IReadOnlyList<FolderEntry>>(() => IosFiles.WithPath(treeId, root =>
        {
            var found = new List<FolderEntry>();
            foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(root, file.FullName).Replace('\\', '/');
                if (relative.Split('/').Any(part => part.StartsWith('.'))) continue;
                found.Add(new FolderEntry(relative, file.Length, file.LastWriteTimeUtc));
            }
            return (IReadOnlyList<FolderEntry>)found;
        }), cancellationToken));

    public ValueTask<byte[]> ReadAsync(string treeId, string path, CancellationToken cancellationToken = default) =>
        new(Task.Run(() => IosFiles.Read(IosFiles.ChildId(treeId, path)), cancellationToken));

    public ValueTask WriteAsync(string treeId, string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
        new(Task.Run(() => IosFiles.Write(IosFiles.ChildId(treeId, path), bytes), cancellationToken));

    public ValueTask<bool> DeleteAsync(string treeId, string path, CancellationToken cancellationToken = default) =>
        new(Task.Run(() => IosFiles.WithPath(IosFiles.ChildId(treeId, path), full =>
        {
            if (!File.Exists(full)) return false;
            File.Delete(full);
            return true;
        }), cancellationToken));
}
