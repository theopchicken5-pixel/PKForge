using Foundation;
using PKForge.App.ViewModels;
using PKForge.Domain;

namespace PKForge.App;

/// <summary>
/// Saves other apps send to PKForge: Delta's "Export Save File" with PKForge picked in the share
/// sheet, or "Open in PKForge" from the Files app. iOS copies a shared file into PKForge's Inbox;
/// it is moved to "On My iPhone › PKForge › Delta Saves", where Delta's "Import Save File" can
/// pick the edited save up again. A file opened in place stays where it is.
/// </summary>
internal static class IncomingSaves
{
    public const string FolderName = "Delta Saves";

    public static bool Open(NSUrl url)
    {
        if (!url.IsFileUrl) return false;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var document = Keep(url);
                // At a cold start the app may not be built yet: wait for its services.
                for (var i = 0; i < 50 && IPlatformApplication.Current?.Services is null; i++) await Task.Delay(100);
                if (IPlatformApplication.Current?.Services.GetService<SavePickerViewModel>() is { } picker)
                    await picker.AcceptIncomingAsync(document);
            }
            catch (Exception error)
            {
                Services.AppLog.Error("open", "An incoming save could not be opened", error);
            }
        });
        return true;
    }

    private static PickedDocument Keep(NSUrl url)
    {
        var path = url.Path ?? throw new IOException("The shared file has no path.");
        var name = url.LastPathComponent ?? Path.GetFileName(path);
        if (path.Contains("/Inbox/", StringComparison.Ordinal))
        {
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var folder = Path.Combine(documents, FolderName);
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, name);
            // A newer export of the same game replaces the older copy.
            File.Move(path, target, overwrite: true);
            url = NSUrl.FromFilename(target);
        }
        return new PickedDocument(IosFiles.Remember(url), name);
    }
}
