using PKForge.App.Services;
using PKForge.App.Theme;
using PKForge.App.ViewModels;
using PKForge.App.Views;
using PKForge.Domain;
using PKForge.Engine;
using PKForge.Infrastructure;
using SkiaSharp.Views.Maui.Controls.Hosting;
#if WINDOWS
using Microsoft.Maui.LifecycleEvents;
#endif

namespace PKForge.App;

public static class MauiProgram
{
    /// <summary>The preference holding which bank this PC has open.</summary>
    private const string BankShelfKey = "bank.active";

    public static MauiApp CreateMauiApp()
    {
        // First thing: every crash from here on leaves a report the player can share.
        Services.AppLog.Install();
        // Before anything writes app data: a new install starts with Pokémon History on.
        try { PokemonHistorySetting.SettleDefault(); }
        catch (Exception error) { Services.AppLog.Warn("history", $"Could not settle Pokémon History's default: {error.Message}"); }
        Services.PerfTrace.SinceProcessStart("start.maui-program");
        var buildWatch = System.Diagnostics.Stopwatch.StartNew();
        var builder = MauiApp.CreateBuilder();
        App.Trace("CreateMauiApp enter");
#if ANDROID
        Views.CapsuleSkin.Register();
#endif
        // The artist's egg frames, read from the package the first time a painter asks for one.
        PKForge.Chrome.EggSprite.Load = frame =>
        {
            try
            {
                using var stream = FileSystem.OpenAppPackageFileAsync($"ui/egg/egg-{frame}.png").GetAwaiter().GetResult();
                using var bitmap = SkiaSharp.SKBitmap.Decode(stream);
                return bitmap is null ? null : SkiaSharp.SKImage.FromBitmap(bitmap);
            }
            catch (Exception) { return null; } // a missing frame draws nothing, as before
        };
        builder.UseMauiApp<App>().UseSkiaSharp()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("MPLUSRounded1c-Regular.ttf", "Rounded");
                fonts.AddFont("MPLUSRounded1c-Bold.ttf", "RoundedBold");
                fonts.AddFont("MPLUSRounded1c-ExtraBold.ttf", "RoundedBlack");
                // The DS-menu voice: NDS12, a recreation of the Nintendo DS system font.
                // Best displayed at font-size 16 or multiples (it is a pixel font).
                fonts.AddFont("NDS12.ttf", "PixelUI");
            });
        // Pokémon History reaches every save session the engine opens, and only while it is on.
        builder.Services.AddSingleton<ISaveEngine>(sp => new SaveEngine
        {
            History = Services.PokemonHistorySetting.Active,
            Trail = Services.IdentityTrails.Shared,
            // A Pokémon that has been in HOME arrives in a Switch game with HOME's own data for it.
            HomeRecords = tracker => sp.GetService<HomeStore>()?.Record(tracker),
        });
        builder.Services.AddSingleton<IGameDataService, GameDataService>();
        builder.Services.AddSingleton<TrainerProfileStore>();
        builder.Services.AddSingleton<IGenerationOwnershipSettings>(sp => sp.GetRequiredService<TrainerProfileStore>());
        builder.Services.AddSingleton<ILegalizerService, LegalizerService>();
        builder.Services.AddSingleton<IEventDatabaseService, EventDatabaseService>();
        builder.Services.AddSingleton<IEncounterLookup, EncounterLookupService>();
        builder.Services.AddSingleton<IBackupService>(_ =>
            new FileBackupService(Path.Combine(FileSystem.AppDataDirectory, "backups")));
        // The player's banks: the active one is "the Bank" to everything that asks for it.
        builder.Services.AddSingleton(services =>
        {
            var shelf = new BankShelf(FileSystem.AppDataDirectory, FileBankService.DefaultBoxes,
                Preferences.Default.Get(BankShelfKey, BankShelf.MainId), id => Preferences.Default.Set(BankShelfKey, id));
            // One-time index migration, off the UI thread: legacy entries get their exact format
            // (only when provable) and sprite traits recorded, then the index is marked so no
            // entry is read again on later launches. Concurrent bank edits are never undone.
            // Each bank has its own, run when it is first opened.
            void Migrate(IBankService? bank) => _ = Task.Run(() =>
            {
                try { if (bank is not null) PKForge.Engine.EntityBytes.MigrateBank(bank); }
                catch (Exception) { /* a failed migration leaves the index as it was; retried next launch */ }
            });
            Migrate(shelf.Main);
            if (shelf.Active.Id != BankShelf.MainId) Migrate(shelf.Open(shelf.Active.Id));
            shelf.Switched += () => Migrate(shelf.Open(shelf.Active.Id));
            return shelf;
        });
        builder.Services.AddSingleton<IBankService>(sp => sp.GetRequiredService<BankShelf>());
        builder.Services.AddSingleton<InjectedGiftHistory>(_ =>
            new InjectedGiftHistory(Path.Combine(FileSystem.AppDataDirectory, "injected-gifts.json")));
        // The Item Bank's root is injected, so every data root can later move to one chosen folder.
        builder.Services.AddSingleton(_ =>
            new ItemBankStore(Path.Combine(FileSystem.AppDataDirectory, "item-bank")));
        builder.Services.AddSingleton(_ =>
            new NationalDexStore(Path.Combine(FileSystem.AppDataDirectory, NationalDexStore.Folder)));
        builder.Services.AddSingleton<Services.NationalDexService>();
        builder.Services.AddSingleton(_ =>
            new AchievementStore(Path.Combine(FileSystem.AppDataDirectory, AchievementStore.Folder)));
        builder.Services.AddSingleton<Services.AchievementFactsBuilder>();
        builder.Services.AddSingleton<Services.AchievementService>();
        builder.Services.AddSingleton<ICustomGameArtStore>(_ =>
            new FileCustomGameArtStore(Path.Combine(FileSystem.AppDataDirectory, CustomGameArt.Folder)));
        builder.Services.AddSingleton<ISaveIdentityStore>(_ =>
            new JsonSaveIdentityStore(Path.Combine(FileSystem.AppDataDirectory, "save-identities.json")));
        builder.Services.AddSingleton<ISaveSessionService>(sp => new SaveSessionService(
            sp.GetRequiredService<ISaveFileAccess>(), sp.GetRequiredService<ISaveEngine>(),
            sp.GetRequiredService<ISaveIdentityStore>(),
            (document, session) =>
            {
                sp.GetRequiredService<Services.NationalDexService>().ObserveOpen(document, session);
                sp.GetRequiredService<Services.AchievementService>().ObserveOpen(document, session);
            }));
        builder.Services.AddSingleton<Services.ProtectionStore>();
        builder.Services.AddSingleton<Services.PkforgeFolder>();
        // The saves PKForge has written on this device: the achievements never read their money as the game's own.
        builder.Services.AddSingleton(_ => new SaveWriteLog(Path.Combine(FileSystem.AppDataDirectory, "save-writes.json")));
        builder.Services.AddSingleton<ISafeSaveWriter, SafeSaveWriter>();
        builder.Services.AddSingleton<ILegalityService, LegalityService>();
        builder.Services.AddSingleton<ILegalityAssistService>(LegalityAssistService.Shared);
        builder.Services.AddSingleton<IStatPreviewService, StatPreviewService>();
        builder.Services.AddSingleton<IMonInfoService, MonInfoService>();
        builder.Services.AddSingleton<IMonSummaryService, MonSummaryService>();
        builder.Services.AddSingleton<IEvolutionService, EvolutionService>();
        builder.Services.AddSingleton<ISpriteService, SpriteService>();
        builder.Services.AddSingleton<PokeparkService>();
        builder.Services.AddSingleton<PokeparkJournalState>();
        builder.Services.AddSingleton<PokeparkSpriteService>();
        builder.Services.AddSingleton<PokeparkNarrativeMemory>();
        builder.Services.AddSingleton<PokeparkSocialService>();
        builder.Services.AddSingleton<PokeparkCareStore>();
        builder.Services.AddSingleton<PokeparkTreasureStore>();
        builder.Services.AddSingleton<PokeparkDaycareService>();
        builder.Services.AddSingleton<PokewalkerStrolls>();
        builder.Services.AddSingleton<PokeparkWildsStore>();
        builder.Services.AddSingleton<PokeparkWeatherService>();
        builder.Services.AddSingleton<CryService>();
        builder.Services.AddSingleton<IParkOfflineStateStore, PokeparkOfflinePreferencesStore>();
        builder.Services.AddSingleton<ParkOfflineJournalService>();
        builder.Services.AddTransient<PokeparkPage>();
        builder.Services.AddSingleton<ThemeService>();
        builder.Services.AddSingleton<GamepadRouter>();
        builder.Services.AddSingleton<SecondScreenState>();
        builder.Services.AddSingleton<SpritePackDownloader>();
        builder.Services.AddSingleton<AppUpdateService>();
        builder.Services.AddSingleton<TransferService>();
        // Pokémon HOME, read only: PKForge's own copy of it and the links to the games.
        builder.Services.AddSingleton(_ => new HomeStore(Path.Combine(FileSystem.AppDataDirectory, "home")));
        builder.Services.AddSingleton<HomeTrackerService>();
        // Cobblemon Transporter 2: the named Cobblemon saves and Transporter folders on Home, and
        // each Cobblemon Pokémon's own data, kept so it goes back to Minecraft exactly as it came.
        builder.Services.AddSingleton(_ => new PKForge.Engine.Cobblemon.CobblemonSaveStore(Path.Combine(FileSystem.AppDataDirectory, "cobblemon-saves.json")));
        builder.Services.AddSingleton(_ => new PKForge.Engine.Cobblemon.CobblemonPlayerNames(Path.Combine(FileSystem.AppDataDirectory, "cobblemon", "players.json")));
        PKForge.Engine.Cobblemon.CobblemonOriginals.Store = new PKForge.Engine.Cobblemon.FileCobblemonOriginals(Path.Combine(FileSystem.AppDataDirectory, "cobblemon", "originals"));
        // Forms a format cannot hold (a Rock Star Pikachu in Scarlet's format), kept to come back in a game that has them.
        PKForge.Engine.CarriedForms.Store = new PKForge.Engine.FileCarriedForms(Path.Combine(FileSystem.AppDataDirectory, "carried-forms.json"));
        builder.Services.AddSingleton<Services.MusicPlayer>();
        builder.Services.AddSingleton<IMusicPlayer>(sp => sp.GetRequiredService<Services.MusicPlayer>());
#if ANDROID
        builder.Services.AddSingleton<AndroidSafFileAccess>();
        builder.Services.AddSingleton<ISaveFileAccess>(sp => CobblemonAccess(sp, sp.GetRequiredService<AndroidSafFileAccess>()));
        builder.Services.AddSingleton<IDocumentPicker, AndroidDocumentPicker>();
        builder.Services.AddSingleton<ISecondaryDisplayHost, AndroidSecondaryDisplayHost>();
        builder.Services.AddSingleton<IFolderPicker, AndroidFolderPicker>();
        builder.Services.AddSingleton<IFolderFileAccess, AndroidFolderFileAccess>();
        builder.Services.AddSingleton<IEmulatorDetectionService, AndroidEmulatorScanner>();
#elif WINDOWS
        // Save documents and linked folders are plain paths; the scanner walks the file system.
        builder.Services.AddSingleton<Platforms.Windows.WindowsFileAccess>();
        // Cloud saves (another PC's saves in Google Drive) open and save through Drive; the rest as before.
        builder.Services.AddSingleton<ISaveFileAccess>(sp => new CloudSaveFileAccess(
            CobblemonAccess(sp, sp.GetRequiredService<Platforms.Windows.WindowsFileAccess>()),
            () => sp.GetService<DriveMirror>()?.CloudSaves));
        // Google Drive (Windows only for now): the sign-in kept encrypted for this Windows user.
        builder.Services.AddSingleton(_ => new GoogleDriveService(
            new Platforms.Windows.WindowsGoogleTokenStore(Path.Combine(FileSystem.AppDataDirectory, "google", "account.bin"))));
        builder.Services.AddSingleton<DriveMirror>();
        builder.Services.AddSingleton<IDocumentPicker, Platforms.Windows.WindowsDocumentPicker>();
        builder.Services.AddSingleton<ISecondaryDisplayHost, Platforms.Windows.WindowsSecondaryDisplayHost>();
        builder.Services.AddSingleton<IFolderPicker, Platforms.Windows.WindowsFolderPicker>();
        builder.Services.AddSingleton<IFolderFileAccess, Platforms.Windows.WindowsFolderFileAccess>();
        builder.Services.AddSingleton<IEmulatorDetectionService, Platforms.Windows.WindowsEmulatorScanner>();
        Platforms.Windows.WindowsScaler.Register();
        builder.ConfigureLifecycleEvents(events => events.AddWindows(windows => windows
            .OnWindowCreated(Platforms.Windows.WindowsShell.OnWindowCreated)));
#endif
        builder.Services.AddSingleton<IWatchedRootStore, PreferencesWatchedRootStore>();
        builder.Services.AddSingleton<BoxBrowserViewModel>();
        builder.Services.AddSingleton<IBoxPager>(sp => sp.GetRequiredService<BoxBrowserViewModel>());
        builder.Services.AddTransient<BoxBrowserPage>();
        builder.Services.AddTransient<BackupHistoryViewModel>();
        builder.Services.AddTransient<BackupHistoryPage>();
        builder.Services.AddTransient<SaveLibraryViewModel>();
        builder.Services.AddTransient<SaveLibraryPage>();
        builder.Services.AddSingleton<SavePickerViewModel>();
        builder.Services.AddTransient<HomePage>();
        builder.Services.AddTransient<SecondScreenBoxPage>();
        builder.Services.AddTransient<BankPage>();
        App.Trace("builder.Build()");
        var app = builder.Build();
        Services.PerfTrace.Log("start.maui-build", buildWatch);
        return app;
    }

    /// <summary>The platform's save access, with Home's Cobblemon entries opened as documents too.</summary>
    private static ISaveFileAccess CobblemonAccess(IServiceProvider services, ISaveFileAccess platform) =>
        new Services.CobblemonWorldWrites(new PKForge.Engine.Cobblemon.CobblemonFileAccess(platform,
            services.GetRequiredService<PKForge.Engine.Cobblemon.CobblemonSaveStore>(),
            services.GetService<IFolderFileAccess>(),
            services.GetRequiredService<PKForge.Engine.Cobblemon.CobblemonPlayerNames>()), services);
}
