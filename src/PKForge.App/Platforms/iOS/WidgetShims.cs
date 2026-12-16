using System.Text.Json;
using PKForge.Domain;
using SkiaSharp;

namespace PKForge.App
{
    /// <summary>The last save opened in PKForge (the Android build keeps it for its widgets and shortcuts).</summary>
    public sealed record LastSave(string DocumentId, string Name);

    /// <summary>
    /// The iPhone build's stand-in for the Android widget files: the same choices, eggs and last save,
    /// kept in the app's own folder so the screens that read them behave as on Android.
    /// </summary>
    public static class HomeWidgetStore
    {
        private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
        internal static readonly object FileLock = new();

        public static string Folder => Path.Combine(FileSystem.AppDataDirectory, "home-widgets");
        private static string PathOf(string name) => Path.Combine(Folder, name);

        private static T? Read<T>(string name) where T : class
        {
            lock (FileLock)
            {
                try
                {
                    var path = PathOf(name);
                    return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
                {
                    Services.AppLog.Warn("widgets", $"{name} unreadable: {ex.Message}");
                    return null;
                }
            }
        }

        private static void Write<T>(string name, T value)
        {
            lock (FileLock)
            {
                Directory.CreateDirectory(Folder);
                var temporary = PathOf(name) + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(value, Json));
                File.Move(temporary, PathOf(name), true);
            }
        }

        public static HomeWidgetSettings Settings
        {
            get
            {
                lock (FileLock)
                {
                    try
                    {
                        var path = PathOf("settings.json");
                        return File.Exists(path) ? HomeWidgetSettings.FromJson(File.ReadAllText(path)) : new();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Services.AppLog.Warn("widgets", $"settings.json unreadable: {ex.Message}");
                        return new();
                    }
                }
            }
        }

        public static void Save(HomeWidgetSettings settings)
        {
            lock (FileLock)
            {
                Directory.CreateDirectory(Folder);
                var temporary = PathOf("settings.json") + ".tmp";
                File.WriteAllText(temporary, settings.ToJson());
                File.Move(temporary, PathOf("settings.json"), true);
            }
        }

        public static Dictionary<string, EggWidgetSnapshot> Eggs => Read<Dictionary<string, EggWidgetSnapshot>>("eggs.json") ?? [];

        public static void Save(EggWidgetSnapshot snapshot)
        {
            var all = Eggs;
            all[snapshot.DocumentId] = snapshot;
            Write("eggs.json", all.Values.OrderByDescending(s => s.WrittenAt).Take(12).ToDictionary(s => s.DocumentId));
        }

        public static LastSave? Last => Read<LastSave>("last-save.json");
        public static void Save(LastSave last) => Write("last-save.json", last);

        public static WalkerDayCount? WalkerDay => Read<WalkerDayCount>("walker-day.json");
        public static void Save(WalkerDayCount count) => Write("walker-day.json", count);

        /// <summary>No pedometer is read on iPhone: no steps are counted today.</summary>
        public static long Today => 0;

        public static EggWidgetSnapshot? EggSnapshot(HomeWidgetSettings settings)
        {
            var id = settings.EggSave ?? Last?.DocumentId;
            return id is not null && Eggs.TryGetValue(id, out var snapshot) ? snapshot : null;
        }

        public static string SpriteFile(int species, int form, bool shiny, string kind) =>
            PathOf($"{kind}-{species}-{form}-{(shiny ? "s" : "n")}.png");

        public static SKBitmap? LoadSprite(string path)
        {
            lock (FileLock)
                return File.Exists(path) ? SKBitmap.Decode(path) : null;
        }
    }

    /// <summary>
    /// iPhone has no PKForge home-screen widgets yet: nothing is ever placed, and what the app tells
    /// the widgets is only remembered (the partner, the last save).
    /// </summary>
    public static class HomeWidgets
    {
        public static bool HasAny(HomeWidgetKind kind) => false;

        public static void Refresh(HomeWidgetKind kind) { }

        public static void Refresh(WidgetSlot slot) { }

        public static HomeWidgetSizeHint? PlacedLayout(WidgetSlot slot) => null;

        public static bool RequestPin(WidgetSlot slot, HomeWidgetSizeHint? layout) => false;

        public static Task CaptureOpenSaveAsync()
        {
            try
            {
                var services = IPlatformApplication.Current?.Services;
                if (services?.GetService<ISaveSessionService>() is { Current: { } current })
                    HomeWidgetStore.Save(new LastSave(current.Document.DocumentId, current.Document.DisplayName));
            }
            catch (Exception ex) { Services.AppLog.Warn("widgets", $"Last save not remembered: {ex.Message}"); }
            return Task.CompletedTask;
        }

        public static Task SetPartnerAsync(PartnerChoice? partner)
        {
            HomeWidgetStore.Save(HomeWidgetStore.Settings with { Partner = partner });
            return Task.CompletedTask;
        }

        public static PartnerChoice? PartnerFrom(byte[] data, string? format, string origin, Guid? bankId, string? documentId)
        {
            var engine = IPlatformApplication.Current?.Services.GetService<ISaveEngine>();
            if (engine?.TryDescribeEntity(data, origin, format) is not { } info) return null;
            return new PartnerChoice(info.Nickname, info.Species, info.Form, info.Shiny, info.Level, origin, bankId, documentId,
                info.Format ?? format, Convert.ToBase64String(data));
        }
    }

    /// <summary>No Poképark widget on iPhone.</summary>
    public static class PokeparkWidgetPublisher
    {
        public static bool HasActiveWidgets() => false;

        public static bool HasActive(Type provider) => false;

        public static Task RefreshAsync(TimeSpan spriteWait, bool always = false) => Task.CompletedTask;
    }
}

namespace PKForge.App.Views
{
    /// <summary>The widgets the menu offers, in tab order.</summary>
    public enum HomeWidgetTab { Pokepark, Walker, Partner, Egg }

    /// <summary>The iPhone build's widgets menu: it says the widgets are an Android feature for now.</summary>
    public static class WidgetMenu
    {
        public static Task ShowAsync(Grid host, HomeWidgetTab start) =>
            DialogueBox.ShowSequenceAsync(host, "Home-screen widgets are not available on iPhone yet.");

        public static Task<bool> OfferOnceAsync(Grid host, HomeWidgetKind kind, string line) => Task.FromResult(false);
    }
}
