//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//
// "Doc" is short for "Document", from the "Document" and "View" model way of thinking of things.
// All the processing and work should be done in here, nothing in UI.cs
// Means we can run TVRename and do useful stuff, without showing any UI. (i.e. text mode / console app)

using Polly;
using Polly.Retry;
using TVRename.Forms;
using TVRename.Forms.Tools;

namespace TVRename;

// ReSharper disable once InconsistentNaming
public class TVDoc : IDisposable, IAsyncDisposable
{
    public enum ProviderType
    {
        libraryDefault,

        // ReSharper disable once InconsistentNaming
        // ReSharper disable once IdentifierTypo
        TVmaze,

        // ReSharper disable once InconsistentNaming
        TheTVDB,

        // ReSharper disable once InconsistentNaming
        TMDB
    }

    private readonly DownloadIdentifiersController downloadIdentifiers;
    public readonly ShowLibrary TvLibrary;
    public readonly MovieLibrary FilmLibrary;
    public readonly CommandLineArgs Args;
    internal readonly TVRenameStats CurrentStats;
    internal Settings.State? CurrentAppState;
    public readonly ItemList TheActionList;
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    internal readonly ActionEngine ActionManager;
    private readonly CacheUpdater cacheManager;
    private FindMissingEpisodes? localFinders;
    private FindMissingEpisodes? searchFinders;
    private FindMissingEpisodes? downloadFinders;

    private readonly List<MovieConfiguration> forceMoviesRefresh = [];
    private readonly List<ShowConfiguration> forceShowsRefresh = [];
    private readonly List<MovieConfiguration> forceMoviesScan = [];
    private readonly List<ShowConfiguration> forceShowsScan = [];

    public string? LoadErr;
    public FileInfo? ErrorFile;
    public readonly bool LoadOk;
    private bool mDirty;

    private bool LastScanComplete { get; set; }
    private TVSettings.ScanType lastScanType;

    public TVDoc(FileInfo? settingsFile, CommandLineArgs args)
    {
        Args = args;

        TvLibrary = [];
        FilmLibrary = [];
        cacheManager = new CacheUpdater();
        mDirty = false;
        TheActionList = [];

        downloadIdentifiers = new DownloadIdentifiersController();

        LoadOk = settingsFile is null || LoadXMLSettings(settingsFile);

        try
        {
            CurrentStats = TVRenameStats.Load() ?? new TVRenameStats();
        }
        catch (Exception)
        {
            CurrentStats = new TVRenameStats();
            // not worried if stats loading fails
        }

        ActionManager = new ActionEngine(CurrentStats);
    }


    internal async Task LoadState()
    {
        CurrentAppState = await Settings.State.LoadFromDefaultFileAsync();
    }

    public TVRenameStats Stats()
    {
        CurrentStats.NsNumberOfShows = TvLibrary.Shows.Count();
        CurrentStats.NsNumberOfMovies = FilmLibrary.Movies.Count();
        CurrentStats.NsNumberOfSeasons = 0;
        CurrentStats.NsNumberOfEpisodesExpected = 0;

        foreach (ShowConfiguration si in TvLibrary.Shows)
        {
            CurrentStats.NsNumberOfEpisodesExpected += si.EpisodeCount();

            CurrentStats.NsNumberOfSeasons += si.SeasonCount();
        }

        return CurrentStats;
    }

    internal bool AlreadyContains(MediaConfiguration show)
    {
        if (show is ShowConfiguration configuration)
        {
            UpdateIdsFromCache(configuration);
            return ContainsMedia(TvLibrary.Shows.Select(x => (MediaConfiguration)x), show);
        }

        return ContainsMedia(FilmLibrary.Movies.Select(x => (MediaConfiguration)x), show);
    }

    public static bool ContainsMedia(IEnumerable<MediaConfiguration> media, MediaConfiguration testMedia)
    {
        return media.Any(testMedium => testMedium.AnyIdsMatch(testMedia));
    }

    #region Denormalisations
    public void UpdateDenormalisations()
    {
        UpdateIdsFromCache();
        UpdateNamesFromCache();
        TvLibrary.UpdateEpisodeCaches();
        FilmLibrary.UpdateCollectionInformation();
    }

    private void UpdateNamesFromCache()
    {
        foreach (ShowConfiguration show in TvLibrary.Shows)
        {
            CachedSeriesInfo? cachedData = show.CachedShow;
            if (cachedData?.Name.HasValue() == true)
            {
                show.LastName = cachedData.Name;
            }
            if (cachedData?.Imdb.HasValue() == true)
            {
                show.ImdbCode = cachedData.Imdb;
            }
        }

        foreach (MovieConfiguration? show in FilmLibrary.Movies)
        {
            CachedMovieInfo? cachedData = show.CachedMovie;
            if (cachedData?.Name.HasValue() == true)
            {
                show.LastName = cachedData.Name;
            }
            if (cachedData?.Imdb.HasValue() == true)
            {
                show.ImdbCode = cachedData.Imdb;
            }
        }
    }

    private void UpdateIdsFromCache()
    {
        //OK, so we have a flurry of different Ids. There are 2 scenarios:
        // (1) Configuration has a cachedItem that has additional or different information to the main config. (This should be most)
        // (2) There is information in one of the caches that has information that could be useful (most should have been picked up in 1 above)
        // We do them backwards as we perceive the (1) updates are better quality

        CheckForUsefulTVIds(TVmaze.LocalCache.Instance, ProviderType.TheTVDB);
        CheckForUsefulTVIds(TVmaze.LocalCache.Instance, ProviderType.TMDB);

        CheckForUsefulTVIds(TMDB.LocalCache.Instance, ProviderType.TheTVDB);
        CheckForUsefulTVIds(TMDB.LocalCache.Instance, ProviderType.TVmaze);

        CheckForUsefulTVIds(TheTVDB.LocalCache.Instance, ProviderType.TVmaze);
        CheckForUsefulTVIds(TheTVDB.LocalCache.Instance, ProviderType.TMDB);

        //We don't bother checking a non-existent TVMaze movie cache

        CheckForUsefulMovieIds(TMDB.LocalCache.Instance, ProviderType.TheTVDB);
        CheckForUsefulMovieIds(TMDB.LocalCache.Instance, ProviderType.TVmaze);

        CheckForUsefulMovieIds(TheTVDB.LocalCache.Instance, ProviderType.TVmaze);
        CheckForUsefulMovieIds(TheTVDB.LocalCache.Instance, ProviderType.TMDB);

        TvLibrary.Shows.ForEach(UpdateIdsFromCache);

        foreach (MovieConfiguration? show in FilmLibrary.Movies)
        {
            CachedMovieInfo? cachedData = show.CachedMovie;
            if (cachedData is null)
            {
                continue;
            }

            show.TmdbCode = GetBestValue(show, cachedData, ProviderType.TMDB, MediaConfiguration.MediaType.movie, $"based on looking up {ProviderType.TMDB.PrettyPrint()} in cache keyed on {show.Provider.PrettyPrint()}");
            show.TvdbCode = GetBestValue(show, cachedData, ProviderType.TheTVDB, MediaConfiguration.MediaType.movie, $"based on looking up {ProviderType.TheTVDB.PrettyPrint()} in cache keyed on {show.Provider.PrettyPrint()}");
            show.TVmazeCode = GetBestValue(show, cachedData, ProviderType.TVmaze, MediaConfiguration.MediaType.movie, $"based on looking up {ProviderType.TVmaze.PrettyPrint()} in cache keyed on {show.Provider.PrettyPrint()}");
        }
    }

    private void UpdateIdsFromCache(ShowConfiguration? show)
    {
        CachedSeriesInfo? cachedData = show?.CachedShow;
        if (cachedData is null || show is null)
        {
            return;
        }

        show.TmdbCode = GetBestValue(show, cachedData, ProviderType.TMDB, MediaConfiguration.MediaType.tv,
            $"based on looking up {ProviderType.TMDB.PrettyPrint()} in cache keyed on {show.Provider.PrettyPrint()}");

        show.TvdbCode = GetBestValue(show, cachedData, ProviderType.TheTVDB, MediaConfiguration.MediaType.tv,
            $"based on looking up {ProviderType.TheTVDB.PrettyPrint()} in cache keyed on {show.Provider.PrettyPrint()}");

        show.TVmazeCode = GetBestValue(show, cachedData, ProviderType.TVmaze, MediaConfiguration.MediaType.tv,
            $"based on looking up {ProviderType.TVmaze.PrettyPrint()} in cache keyed on {show.Provider.PrettyPrint()}");
    }

    // ReSharper disable once InconsistentNaming
    private void CheckForUsefulTVIds(MediaCache cache, ProviderType provider)
    {
        foreach (CachedSeriesInfo cachedData in cache.CachedShowData.Values.Where(show => show.IdCode(provider) > 0))
        {
            ShowConfiguration? showConfiguration = TvLibrary.GetShowItem(cachedData.IdCode(provider), provider);
            if (showConfiguration is null)
            {
                continue;
            }

            string checkName = $"looked in the {cache.Provider().PrettyPrint()} cache based on {provider.PrettyPrint()} [{cachedData.IdCode(provider)}]";
            showConfiguration.TmdbCode = GetBestValue(showConfiguration, cachedData, ProviderType.TMDB, MediaConfiguration.MediaType.tv, checkName);
            showConfiguration.TvdbCode = GetBestValue(showConfiguration, cachedData, ProviderType.TheTVDB, MediaConfiguration.MediaType.tv, checkName);
            showConfiguration.TVmazeCode = GetBestValue(showConfiguration, cachedData, ProviderType.TVmaze, MediaConfiguration.MediaType.tv, checkName);
        }
    }

    private void CheckForUsefulMovieIds(MediaCache cache, ProviderType provider)
    {
        foreach (CachedMovieInfo cachedData in cache.CachedMovieData.Values.Where(show => show.IdCode(provider) > 0))
        {
            MovieConfiguration? showConfiguration = FilmLibrary.GetMovie(cachedData.IdCode(provider), provider);
            if (showConfiguration is null)
            {
                continue;
            }
            string checkName = $"looked in the {cache.Provider().PrettyPrint()} cache based on {provider.PrettyPrint()} [{cachedData.IdCode(provider)}]";
            showConfiguration.TmdbCode = GetBestValue(showConfiguration, cachedData, ProviderType.TMDB, MediaConfiguration.MediaType.movie, checkName);
            showConfiguration.TvdbCode = GetBestValue(showConfiguration, cachedData, ProviderType.TheTVDB, MediaConfiguration.MediaType.movie, checkName);
            showConfiguration.TVmazeCode = GetBestValue(showConfiguration, cachedData, ProviderType.TVmaze, MediaConfiguration.MediaType.movie, checkName);
        }
    }

    private int GetBestValue(MediaConfiguration show, CachedMediaInfo cachedData, ProviderType provider, MediaConfiguration.MediaType type, string basedOnInformation)
    {
        int? currentValue = show.IdFor(provider);
        int? valueFromCache = cachedData.IdCode(provider);

        if (!currentValue.HasValue && valueFromCache.HasValue)
        {
            Logger.Warn($"Updatng media:{type.PrettyPrint()} {show.ShowName} {provider.PrettyPrint()} Id to {valueFromCache}, {basedOnInformation}.");
            return valueFromCache.Value;
        }

        if (currentValue.HasValue && valueFromCache.HasValue && currentValue.Value != valueFromCache.Value)
        {
            if (valueFromCache.Value is -1 or 0)
            {
                return currentValue.Value;
            }
            if (currentValue.Value is -1 or 0)
            {
                return valueFromCache.Value;
            }

            string baseMessage = $"Media:{type.PrettyPrint()}: {show.ShowName} ({show}) has inconsistent {provider.PrettyPrint()} Id: {currentValue} {valueFromCache}, updating to {valueFromCache}, {basedOnInformation} (Cached Value is {cachedData})." + Environment.NewLine
                + $"    Config: {show}" + Environment.NewLine
                + $"    Cache:  {cachedData}";

            bool startsWith = valueFromCache.Value.ToString().StartsWith(currentValue.Value.ToString(), StringComparison.Ordinal);
            switch (show.Media)
            {
                case MediaConfiguration.MediaType.tv:
                    string message = baseMessage + Environment.NewLine +
                                                     $"    TVDB:   {TheTVDB.LocalCache.Instance.GetSeries(show.TvdbId)}" + Environment.NewLine +
                                                     $"    TMDB:   {TMDB.LocalCache.Instance.GetSeries(show.TmdbId)}" + Environment.NewLine +
                                                     $"    TVMaze: {TVmaze.LocalCache.Instance.GetSeries(show.TvMazeId)}";
                    if (startsWith)
                    {
                        Logger.Warn(message);
                    }
                    else
                    {
                        Logger.Error(message);
                    }
                    FullyRefresh((ShowConfiguration)show);
                    break;
                case MediaConfiguration.MediaType.movie:
                    string mainMessage = baseMessage + Environment.NewLine +
                                                     $"    TVDB:   {TheTVDB.LocalCache.Instance.GetMovie(show.TvdbId)}" + Environment.NewLine +
                                                     $"    TMDB:   {TMDB.LocalCache.Instance.GetMovie(show.TmdbId)}";
                    if (startsWith)
                    {
                        Logger.Warn(mainMessage);
                    }
                    else
                    {
                        Logger.Error(mainMessage);
                    }
                    FullyRefresh((MovieConfiguration)show);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(show),
                        $"GetBestValue: show has invalid Media {show.Media}");
            }
            return valueFromCache.Value;
        }

        if (currentValue.HasValue)
        {
            return currentValue.Value;
        }
        return 0;
    }

    private void FullyRefresh(ShowConfiguration show)
    {
        forceShowsRefresh.Add(show);
        if (show.TvdbId.HasValue)
        {
            TheTVDB.LocalCache.Instance.ForgetShow(show.TvdbId.Value);
        }
        if (show.TmdbId.HasValue)
        {
            TMDB.LocalCache.Instance.ForgetShow(show.TmdbId.Value);
        }
        if (show.TvMazeId.HasValue)
        {
            TVmaze.LocalCache.Instance.ForgetShow(show.TvMazeId.Value);
        }
    }

    private void FullyRefresh(MovieConfiguration show)
    {
        forceMoviesRefresh.Add(show);
        if (show.TvdbId.HasValue)
        {
            TheTVDB.LocalCache.Instance.ForgetMovie(show.TvdbId.Value);
        }
        if (show.TmdbId.HasValue)
        {
            TMDB.LocalCache.Instance.ForgetMovie(show.TmdbId.Value);
        }
    }

    #endregion Denormalisations
    public void SetDirty() => mDirty = true;

    public bool Dirty() => mDirty;

    public async Task SaveSettingsIfNeededAsync(CancellationToken token)
    {
        if (Dirty() && TVSettings.Instance.AutoSaveOnExit)
        {
            await WriteXMLSettingsAsync(token);
        }
    }

    private async Task DoActionsAsync(ItemList theList, CancellationTokenSource token)
    {
        try
        {
            theList.Actions.ForEach(a => a.ResetOutcome());

            await ActionManager.DoActionsAsync(theList, token);

            List<Action> doneActions = [.. TheActionList.Actions.Where(a => a.Outcome is { Done: true, Error: false })];
            List<Item> subsequentItems = [.. doneActions.Select(a => a.Becomes()).OfType<Item>()];

            // remove items from master list, unless it had an error
            TheActionList.Replace(doneActions, subsequentItems);
        }
        catch (Exception e)
        {
            Logger.Fatal(e, "FAILED TO DO ACTIONS");
        }
    }

    private async Task<bool> DoDownloadsFgAsync(bool unattended, bool tvrMinimised, UI owner, CancellationTokenSource cts)
    {
        List<ISeriesSpecifier> idsToDownload = [.. TvLibrary.Shows, .. FilmLibrary.Movies];
        return await DoDownloadsFGNow(unattended, tvrMinimised, owner, idsToDownload, cts);
    }

    // ReSharper disable once InconsistentNaming
    private async Task<bool> DoDownloadsFGNow(bool unattended, bool tvrMinimised, UI owner, List<ISeriesSpecifier> passedShows, CancellationTokenSource cts)
    {
        bool showProgress = !Args.Hide && Environment.UserInteractive && !tvrMinimised;
        bool showMsgBox = !unattended && Args is { Unattended: false, Hide: false } && Environment.UserInteractive;

        ForceRefreshIdentifiedMedia();
        bool returnValue = await cacheManager.DoDownloadsFgAsync(showProgress, showMsgBox, passedShows, owner, cts);
        UpdateDenormalisations();
        return returnValue;
    }

    // ReSharper disable once InconsistentNaming
    public async Task DoDownloadsBG(DownloadProgressStatus? p, CancellationTokenSource cts)
    {
        ForceRefreshIdentifiedMedia();
        List<ISeriesSpecifier> idsToDownload = [.. TvLibrary.Shows, .. FilmLibrary.Movies];
        cacheManager.StartBackgroundDownloadAsync(false, idsToDownload, false, p, cts.Token);
        await cacheManager.DownloadThreadAsync();
    }

    private void ForceRefreshIdentifiedMedia()
    {
        forceMoviesRefresh.ForEach(ForgetMovie);
        forceMoviesRefresh.Clear();

        forceShowsRefresh.ForEach(ForgetShow);
        forceShowsRefresh.Clear();
    }

    private static void ForgetMovie(MovieConfiguration si)
    {
        if (si is null) return;

        switch (si.Provider)
        {
            case ProviderType.TheTVDB:
                TheTVDB.LocalCache.Instance.ForgetMovie(si);
                break;
            case ProviderType.TMDB:
                TMDB.LocalCache.Instance.ForgetMovie(si);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(si),
                    $"ForgetMovie: si has invalid Provider {si.Provider}");
        }
    }

    private static void ForgetShow(ISeriesSpecifier? si)
    {
        if (si is null)
        {
            return;
        }
        switch (si.Provider)
        {
            case ProviderType.TVmaze:
                TVmaze.LocalCache.Instance.ForgetShow(si);
                break;
            case ProviderType.TheTVDB:
                TheTVDB.LocalCache.Instance.ForgetShow(si);
                break;
            case ProviderType.TMDB:
                TMDB.LocalCache.Instance.ForgetShow(si);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(si),
                    $"ForgetShow: si has invalid Provider {si.Provider}");
        }
    }

    public bool DownloadsHappening() => cacheManager.DownloadIsHappening();

    public void SetSearcher(SearchEngine? s)
    {
        if (s == null) return;

        TVSettings.Instance.TheSearchers.SetSearchEngine(s.Value);
        SetDirty();
    }

    public void SetMovieSearcher(SearchEngine? s)
    {
        if (s == null) return;

        TVSettings.Instance.TheMovieSearchers.SetSearchEngine(s.Value);
        SetDirty();
    }

    public void SetDefaultScanType(TVSettings.ScanType s)
    {
        if (s == TVSettings.Instance.UIScanType)
        {
            return;
        }
        TVSettings.Instance.UIScanType = s;
        SetDirty();
    }

    public static Searchers GetSearchers() => TVSettings.Instance.TheSearchers;

    public static Searchers GetMovieSearchers() => TVSettings.Instance.TheMovieSearchers;

    public void TidyCaches()
    {
        TheTVDB.LocalCache.Instance.Tidy(TvLibrary.Shows);
        TheTVDB.LocalCache.Instance.Tidy(FilmLibrary.Movies);
        TVmaze.LocalCache.Instance.Tidy(TvLibrary.Shows);
        TMDB.LocalCache.Instance.Tidy(FilmLibrary.Movies);
        TMDB.LocalCache.Instance.Tidy(TvLibrary.Shows);
    }

    public async Task ClosingAsync()
    {
        await cacheManager.DownloadThreadAsync();
        Stats().Save();
    }

    public static void SearchForEpisode(ProcessedEpisode? ep)
    {
        if (ep is null)
        {
            return;
        }

        TVSettings.Instance.BTSearchURL(ep).OpenUrlInBrowser();
    }

    public static void SearchForEpisode(SearchEngine s, ProcessedEpisode? epi)
    {
        if (epi is null)
        {
            return;
        }

        CustomEpisodeName.NameForNoExt(epi, s.Url, TargetType.URL).OpenUrlInBrowser();
    }

    public static void SearchForMovie(MovieConfiguration? ep)
    {
        if (ep is null)
        {
            return;
        }

        TVSettings.Instance.BTMovieSearchURL(ep).OpenUrlInBrowser();
    }

    public static void SearchForMovie(SearchEngine s, MovieConfiguration? epi)
    {
        if (epi is null)
        {
            return;
        }

        CustomMovieName.NameFor(epi, s.Url, TargetType.URL).OpenUrlInBrowser();
    }

    // ReSharper disable once InconsistentNaming
    public async Task WriteXMLSettingsAsync(CancellationToken token)
    {

        var pipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().Handle<Exception>(),
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromSeconds(2),
                BackoffType = DelayBackoffType.Linear,
                UseJitter = true,
                OnRetry = args =>
                {
                    Logger.Warn(args.Outcome.Exception, $"Retry {args.AttemptNumber}/3 to save {PathManager.TVDocSettingsFile.FullName}.");
                    return ValueTask.CompletedTask;
                }
            })
            .AddTimeout(TimeSpan.FromSeconds(20))
            .Build();

        try
        {
            await pipeline.ExecuteAsync(async (token) => await WriteXmlSettingsInternalAsync(token), token);
        }
        catch (Exception e)
        {
            if (Environment.UserInteractive){
                if (e is OperationCanceledException || e is TaskCanceledException)
                {
                    Logger.Warn($"Timeout saving {PathManager.TVDocSettingsFile.FullName}. {e.Message}");
                }
                else
                {

                    Logger.Error($"Complete failure to save {PathManager.TVDocSettingsFile.FullName}. {e.Message}");
                }
            DialogResult dr = ThemeableMessageBox.Show($"Could not save {PathManager.TVDocSettingsFile.Name} due to {e.Message}. Settings and configuration will be lost. Retry? ", "TV Rename",
                MessageBoxButtons.YesNo, MessageBoxIcon.Error);
                if (dr != DialogResult.No)
                {
                    await WriteXMLSettingsAsync(token);
                }
            }
        }
    }
    private async Task WriteXmlSettingsInternalAsync(CancellationToken token)
    {
        DirectoryInfo di = PathManager.TVDocSettingsFile.Directory;
        if (!di.Exists)
        {
            di.Create();
        }
        // backup old settings before writing new ones
        FileHelper.Rotate(PathManager.TVDocSettingsFile.FullName);
        Logger.Info($"Saving Settings to {PathManager.TVDocSettingsFile.FullName}");

        var settingsXML = GenerateSettingsXML();

        await XmlHelper.SaveXmlFileAsync(settingsXML, PathManager.TVDocSettingsFile.FullName, token);

        mDirty = false;
        Stats().Save();
    }

    XDocument GenerateSettingsXML()
    {
        return new XDocument(
           new XDeclaration("1.0", "utf-8", "yes"), // XML Declaration
           new XElement("TVRename",                     // Root Element
               new XAttribute("Version", "2.1"),      // Attribute
               TVSettings.Instance.GenerateXElement(), // <Settings>
                GenerateShowsXmlElement("MyShows"),
                GenerateMoviesXmlElement("MyMovies"),
                XmlHelper.GenerateStringsXMLElement(TVSettings.Instance.LibraryFolders, "MonitorFolders", "Folder"),
                XmlHelper.GenerateStringsXMLElement(TVSettings.Instance.MovieLibraryFolders, "MovieLibraryFolders", "Folder"),
                XmlHelper.GenerateStringsXMLElement(TVSettings.Instance.IgnoreFolders, "IgnoreFolders", "Folder"),
                XmlHelper.GenerateStringsXMLElement(TVSettings.Instance.DownloadFolders, "FinderSearchFolders", "Folder"),
                XmlHelper.GenerateStringsXMLElement(TVSettings.Instance.IgnoredAutoAddHints.Distinct(), "IgnoredAutoAddHints", "Hint"),
                XmlHelper.GenerateStringsXMLElement(TVSettings.Instance.Ignore.Select(i => i.FileAndPath), "IgnoreItems", "Ignore"),
                XmlHelper.GenerateIntsXMLElement(TVSettings.Instance.PreviouslySeenEpisodes, "PreviouslySeenEpisodes", "Episode"),
                XmlHelper.GenerateIntsXMLElement(TVSettings.Instance.PreviouslySeenMovies, "PreviouslySeenMovies", "Movie")
               )
           );
    }

    private XElement GenerateShowsXmlElement(string elementName) => XmlHelper.GenerateXmlElementsFromCollection(elementName, TvLibrary.Shows, si => si.GenerateXElement());

    private XElement GenerateMoviesXmlElement(string elementName) => XmlHelper.GenerateXmlElementsFromCollection(elementName, FilmLibrary.Movies, si => si.GenerateXElement());

    // ReSharper disable once InconsistentNaming
    private bool LoadXMLSettings(FileInfo? from)
    {
        Logger.Info($"Loading Settings from {from?.FullName}");
        if (from is null)
        {
            return true;
        }

        try
        {
            if (!from.Exists)
            {
                return true; // that's ok
            }

            XElement x = XElement.Load(from.FullName);

            if (x.Name.LocalName != "TVRename")
            {
                LoadErr = from.Name + " : Not a TVRename settings file";
                ErrorFile = from;
                return false;
            }

            if (x.Attribute("Version")?.Value != "2.1")
            {
                LoadErr = from.Name + " : Incompatible version";
                ErrorFile = from;
                return false;
            }

            TVSettings.Instance.Load(x.Descendants("Settings").First());
            TvLibrary.LoadFromXml(x.Descendants("MyShows").First());
            FilmLibrary.LoadFromXml(x.Descendants("MyMovies").FirstOrDefault());
            TVSettings.Instance.IgnoreFolders =
                x.Descendants("IgnoreFolders").FirstOrDefault()?.ReadStringsFromXml("Folder").ToSafeList() ?? [];
            TVSettings.Instance.DownloadFolders =
                x.Descendants("FinderSearchFolders").FirstOrDefault()?.ReadStringsFromXml("Folder").ToSafeList() ?? [];
            TVSettings.Instance.IgnoredAutoAddHints =
                x.Descendants("IgnoredAutoAddHints").FirstOrDefault()?.ReadStringsFromXml("Hint").ToSafeList() ?? [];
            TVSettings.Instance.Ignore =
                x.Descendants("IgnoreItems").FirstOrDefault()?.ReadIiFromXml("Ignore").ToSafeList() ?? [];
            TVSettings.Instance.PreviouslySeenEpisodes = new PreviouslySeenEpisodes(x.Descendants("PreviouslySeenEpisodes").FirstOrDefault());
            TVSettings.Instance.PreviouslySeenMovies = new PreviouslySeenMovies(x.Descendants("PreviouslySeenMovies").FirstOrDefault());

            //MonitorFolders are a little more complex as there is a parameter named the same which we need to ignore
            IEnumerable<XElement> mfs = x.Descendants("MonitorFolders");
            foreach (XElement mf in mfs.Where(mf => mf.Descendants("Folder").IsAny()))
            {
                TVSettings.Instance.LibraryFolders = mf.ReadStringsFromXml("Folder").ToSafeList();
            }

            TVSettings.Instance.MovieLibraryFolders =
                x.Descendants("MovieLibraryFolders").FirstOrDefault()?.ReadStringsFromXml("Folder").ToSafeList() ?? [];
        }
        catch (Exception e)
        {
            Logger.Warn(e, "Problem on Startup loading File");
            LoadErr = from.Name + " : " + e.Message;
            ErrorFile = from;
            return false;
        }

        return true;
    }

    private async Task OutputActionFilesAsync()
    {
        if (!LastScanComplete)
        {
            return;
        }

        // ReSharper disable once InconsistentNaming
        List<ActionListExporter> ALExporters =
        [
            new MissingXML(TheActionList),
            new MissingCSV(TheActionList),
            new MissingMovieXml(TheActionList),
            new MissingMovieCsv(TheActionList),
            new CopyMoveXml(TheActionList),
            new RenamingXml(TheActionList)
        ];

        await Task.WhenAll(ALExporters
            .Where(ue => ue.Active() && ue.ApplicableFor(lastScanType))
            .Select(e => e.RunAsync()));
    }
    public async Task RunExportersAsync()
    {
        await OutputActionFilesAsync();
        await ExportShowInfoAsync();
        await ExportMovieInfoAsync();
        await WriteUpcomingAsync();
        await WriteRecentAsync();
    }

    public async Task RunExportersAsync(ShowFilter tvFilter, MovieFilter movieFilter)
    {
        await ExportShowInfoAsync(tvFilter);
        await ExportMovieInfoAsync(movieFilter);
    }

    private async Task ExportMovieInfoAsync(MovieFilter filter)
        => await ExportMovieInfoAsync([.. FilmLibrary.GetSortedMovies().Where(filter.Filter)]);
    private async Task ExportShowInfoAsync(ShowFilter filter)
        => await ExportShowInfoAsync([.. TvLibrary.GetSortedShows().Where(filter.Filter)]);

    public async Task ExportMovieInfoAsync() => await ExportMovieInfoAsync(FilmLibrary.GetSortedMovies());

    public static async Task ExportMovieInfoAsync(List<MovieConfiguration> movieConfigurations)
    {
        await new MoviesTxt(movieConfigurations).RunAsync();
        await new MoviesHtml(movieConfigurations).RunAsync();
    }

    public async Task ExportShowInfoAsync() => await ExportShowInfoAsync(TvLibrary.GetSortedShows());

    public static async Task ExportShowInfoAsync(List<ShowConfiguration> sortedShowItems)
    {
        await new ShowsTXT(sortedShowItems).RunAsync();
        await new ShowsHtml(sortedShowItems).RunAsync();
    }

    public async Task WriteUpcomingAsync()
    {
        List<UpcomingExporter> lup = [new UpcomingRSS(this), new UpcomingXML(this), new UpcomingiCAL(this), new UpcomingTXT(this)];

        await Task.WhenAll(lup.Select(e => e.RunAsync()));
    }

    public async Task WriteRecentAsync()
    {
        List<RecentExporter> reps = [new RecentASXExporter(this), new RecentM3UExporter(this), new RecentWPLExporter(this), new RecentXSPFExporter(this)];

        await Task.WhenAll(reps.Select(e => e.RunAsync()));
    }

    internal async Task AddAsync(List<ShowConfiguration>? newShow, bool showErrors)
    {
        if (newShow is null)
        {
            return;
        }

        foreach (ShowConfiguration show in newShow)
        {
            UpdateIdsFromCache(show);
            TvLibrary.AddShow(show, showErrors);
            if (TvLibrary.Shows.Contains(show)) //It might not as it may be a duplicate
            {
                forceShowsRefresh.Add(show);
                forceShowsScan.Add(show);
            }
        }
        SetDirty();
        await ExportShowInfoAsync();
    }

    public async Task AddAsync(List<MovieConfiguration>? newMovie, bool showErrors)
    {
        forceMoviesRefresh.AddNullableRange(newMovie);
        forceMoviesScan.AddNullableRange(newMovie);
        FilmLibrary.AddMovies(newMovie, showErrors);
        SetDirty();
        await ExportMovieInfoAsync();
    }

    internal async Task TvAddedOrEditedAsync(bool download, bool unattended, bool hidden, UI? owner, ShowConfiguration show, CancellationTokenSource cts) =>
        await TvAddedOrEditedAsync(download, unattended, hidden, owner, show.AsList(), cts);

    internal async Task TvAddedOrEditedAsync(bool download, bool unattended, bool hidden, UI? owner, List<ShowConfiguration> shows, CancellationTokenSource cts)
    {
        SetDirty();
        forceShowsRefresh.AddRange(shows);
        forceShowsScan.AddRange(shows);

        await UpdateMediaAsync(download, unattended, hidden, owner, cts);
        await SaveSettingsIfNeededAsync(cts.Token);
    }

    internal async Task UpdateMediaAsync(bool download, bool unattended, bool hidden, UI? owner, CancellationTokenSource cts)
    {
        if (download && owner != null)
        {
            if (!await DoDownloadsFgAsync(unattended, hidden, owner, cts))
            {
                return;
            }
            await RunExportersAsync();
        }
        UpdateDenormalisations();
    }

    internal async Task MoviesAddedOrEditedAsync(bool download, bool unattended, bool hidden, UI? owner, MovieConfiguration movie, CancellationTokenSource cts) =>
        await MoviesAddedOrEditedAsync(download, unattended, hidden, owner, movie.AsList(), cts);

    internal async Task MoviesAddedOrEditedAsync(bool download, bool unattended, bool hidden, UI? owner, List<MovieConfiguration> movies, CancellationTokenSource cts)
    {
        SetDirty();
        forceMoviesRefresh.AddRange(movies);
        forceMoviesScan.AddRange(movies);

        await UpdateMediaAsync(download, unattended, hidden, owner, cts);
        await SaveSettingsIfNeededAsync(cts.Token);
    }

    public IEnumerable<MediaNotFoundException> ShowProblems => cacheManager.Problems.Where(x => x.SourceType == MediaConfiguration.MediaType.tv);
    public IEnumerable<MediaNotFoundException> MovieProblems => cacheManager.Problems.Where(x => x.SourceType == MediaConfiguration.MediaType.movie);

    public bool HasActiveLocalFinders => localFinders?.Active() ?? false;

    public bool HasActiveDownloadFinders => downloadFinders?.Active() ?? false;

    public bool HasActiveSearchFinders => searchFinders?.Active() ?? false;

    public async Task ScanAsync(ScanSettings settings, ScanProgress? scanProgressDlg, CancellationTokenSource cts)
    {
        var scanToken = PreventAutoScan(settings.Type.PrettyPrint() + " Scan");

        try
        {
            Logger.Info("*******************************");
            Logger.Info(settings.GenerateScanMessage());

            await UpdateMediaToScanAsync(settings);
            if (settings.Type != TVSettings.ScanType.Incremental)
            {
                TheActionList.Clear();
            }

            if (settings.Type != TVSettings.ScanType.FastSingleShow && settings.AnyMediaToUpdate)
            {
                if (!await DoDownloadsFgAsync(settings.Unattended, settings.Hidden, settings.Owner, cts))
                {
                    Logger.Warn("Scan stopped as updates failed");
                    return;
                }
            }

            while (!Args.Hide && Environment.UserInteractive && (scanProgressDlg is null || !scanProgressDlg.Ready))
            {
                await Task.Delay(10); // wait for thread to create the dialog
            }

            SetProgressDelegate noProgress = NoProgress;

            if (!settings.Unattended && settings.Type != TVSettings.ScanType.SingleShow && settings.Type != TVSettings.ScanType.FastSingleShow && settings.Type != TVSettings.ScanType.Incremental)
            {
                var x = new FindNewItemsInDownloadFolders(this, settings).CheckAsync(scanProgressDlg is null ? noProgress : scanProgressDlg.AddNewProg, 0, 50);
                var y = new FindNewShowsInLibrary(this, settings).CheckAsync(scanProgressDlg is null ? noProgress : scanProgressDlg.AddNewProg, 50, 100);

                await Task.WhenAll(x, y);

                await UpdateMediaToScanAsync(settings);
            }

            //If still null then return
            if (!settings.AnyMediaToUpdate)
            {
                Logger.Warn("No Shows/Movies Provided to Scan");
                return;
            }

            await new CheckShows(this, settings).CheckAsync(scanProgressDlg is null ? noProgress : scanProgressDlg.MediaLibProg);

            await new RemoveDangerFromDownloadDirectory(this, settings).CheckAsync(scanProgressDlg is null ? noProgress : scanProgressDlg.DownloadFolderProg);

            if (settings.Type != TVSettings.ScanType.FastSingleShow && settings.Type != TVSettings.ScanType.Incremental)
            {
                await new UnArchiveDownloadDirectory(this, settings).CheckAsync(scanProgressDlg is null ? noProgress : scanProgressDlg.DownloadFolderProg);
                await new CleanDownloadDirectory(this, settings).CheckAsync(scanProgressDlg is null ? noProgress : scanProgressDlg.DownloadFolderProg);
            }

            if (HasActiveLocalFinders)
            {
                await localFinders!.CheckAsync(scanProgressDlg is null ? noProgress : scanProgressDlg.LocalSearchProg);
            }
            if (HasActiveDownloadFinders)
            {
                await downloadFinders!.CheckAsync(scanProgressDlg is null ? noProgress : scanProgressDlg.DownloadingProg);
            }
            if (HasActiveSearchFinders)
            {
                await searchFinders!.CheckAsync(scanProgressDlg is null ? noProgress : scanProgressDlg.ToBeDownloadedProg);
            }

            if (settings.Type != TVSettings.ScanType.FastSingleShow && settings.Type != TVSettings.ScanType.Incremental)
            {
                await new CleanUpTorrents(this, settings).CheckAsync(scanProgressDlg is null ? noProgress : scanProgressDlg.ToBeDownloadedProg);
            }

            if (settings.Token.IsCancellationRequested)
            {
                TheActionList.Clear();
                LastScanComplete = false;
                return;
            }

            if (TVSettings.Instance.GroupMissingEpisodesIntoSeasons)
            {
                GroupMissingSeasons();
            }

            // sort Action list by type
            TheActionList.Sort(new DefaultActionItemSorter()); // was new ActionSorter()

            Stats().FindAndOrganisesDone++;

            RemoveDuplicateDownloads(settings.Unattended, settings.Owner);

            downloadIdentifiers.Reset();
            if (settings.Type != TVSettings.ScanType.FastSingleShow)
            {
                forceMoviesScan.Clear();
                forceShowsScan.Clear();
            }

            lastScanType = settings.Type;
            LastScanComplete = true;

            await OutputActionFilesAsync(); //Save missing shows to XML (and others)
        }
        catch (TVRenameOperationInterruptedException)
        {
            Logger.Warn("Scan cancelled by user");
            TheActionList.Clear();
            LastScanComplete = false;
        }
        catch (OperationCanceledException ex)
        {
            Logger.Info(ex, "Scan was cancelled by user");
            TheActionList.Clear();
            LastScanComplete = false;
            throw;  // Re-throw so UI knows it was cancelled
        }
        catch (Exception e)
        {
            Logger.Fatal(e, "Unhandled Exception in ScanWorker");
            LastScanComplete = false;
        }
        finally
        {
            scanProgressDlg?.Done();
            AllowAutoScan(scanToken);
        }
    }
    private void GroupMissingSeasons()
    {
        List<IGrouping<(ShowConfiguration? Series, int? SeasonNumberAsInt), ShowItemMissing>> oldActions
            = [.. TheActionList.MissingEpisodes.GroupBy(e => (e.Series, e.SeasonNumberAsInt))];

        foreach (IGrouping<(ShowConfiguration? Series, int? SeasonNumberAsInt), ShowItemMissing> season in oldActions)
        {
            ShowConfiguration? configuration = season.Key.Series;
            int? seasonNum = season.Key.SeasonNumberAsInt;

            if (configuration != null && seasonNum != null)
            {
                if (configuration.AllEpisodesForSeason(seasonNum.Value).Count == season.Count() && season.Count() > 1)
                {
                    TheActionList.Replace(season, new ShowSeasonMissing(configuration, seasonNum.Value, season.First().TargetFolder, [.. season]));
                }
            }
        }
    }

    private async Task UpdateMediaToScanAsync(ScanSettings settings)
    {
        //Get the default set of shows defined by the specified type
        List<ShowConfiguration> shows = [.. await GetShowListAsync(settings.Type, settings.Media, settings.Shows)];
        //Get the default set of shows defined by the specified type
        List<MovieConfiguration> movies = [.. GetMovieList(settings.Type, settings.Media, settings.Movies)];

        if (settings.Type != TVSettings.ScanType.FastSingleShow)
        {
            settings.UpdateShowsAndMovies([.. shows.Union(forceShowsScan.Where(m => TvLibrary.Shows.Contains(m)))], [.. movies.Union(forceMoviesScan.Where(m => FilmLibrary.Movies.Contains(m)))]);
        }
    }

    public class ScanSettings(List<ShowConfiguration> shows, List<MovieConfiguration> movies, bool unattended, bool hidden, TVSettings.ScanType st, MediaConfiguration.MediaType media, UI owner, CancellationToken tok)
    {
        public readonly bool Unattended = unattended;
        public readonly bool Hidden = hidden;
        public readonly TVSettings.ScanType Type = st;
        public List<ShowConfiguration> Shows = shows;
        public List<MovieConfiguration> Movies = movies;
        public readonly CancellationToken Token = tok;
        public readonly UI Owner = owner;
        public readonly MediaConfiguration.MediaType Media = media;

        public bool AnyMediaToUpdate => Shows.IsAny() || Movies.IsAny();

        public void UpdateShowsAndMovies(List<ShowConfiguration> shows, List<MovieConfiguration> movies)
        {
            Shows = shows;
            Movies = movies;
        }

        public string GenerateScanMessage()
        {
            string desc = Unattended ? "unattended " : string.Empty;
            string shows = Shows.IsAny() ? Shows.Count.ToString() : "all";
            string movies = Movies.IsAny() ? Movies.Count.ToString() : "all";

            return $"Starting {desc}{Type.PrettyPrint()} {Media.PrettyPrint()} Scan for {shows} shows and {movies} movies...";
        }
    }

    private async Task<IEnumerable<ShowConfiguration>> GetShowListAsync(TVSettings.ScanType st, MediaConfiguration.MediaType mt, IEnumerable<ShowConfiguration>? passedShows)
    {
        if (mt == MediaConfiguration.MediaType.movie)
        {
            return [];
        }
        return st switch
        {
            TVSettings.ScanType.Full => TvLibrary.GetSortedShows(),
            TVSettings.ScanType.Quick => await GetQuickShowsToScanAsync(true, true),
            TVSettings.ScanType.Recent => TvLibrary.GetRecentShows(),
            TVSettings.ScanType.SingleShow => passedShows ?? [],
            TVSettings.ScanType.Incremental => passedShows ?? [],
            TVSettings.ScanType.FastSingleShow => passedShows ?? [],
            _ => passedShows ?? []
        };
    }

    private List<MovieConfiguration> GetMovieList(TVSettings.ScanType st, MediaConfiguration.MediaType mt, List<MovieConfiguration>? passedShows)
    {
        if (mt == MediaConfiguration.MediaType.tv)
        {
            return [];
        }
        return st switch
        {
            TVSettings.ScanType.Full => FilmLibrary.GetSortedMovies(),
            TVSettings.ScanType.Quick => GetQuickMoviesToScan(true),
            TVSettings.ScanType.Recent => TVSettings.Instance.IncludeMoviesQuickRecent ? FilmLibrary.GetSortedMovies() : passedShows ?? [],
            TVSettings.ScanType.SingleShow => passedShows ?? [],
            TVSettings.ScanType.FastSingleShow => passedShows ?? [],
            TVSettings.ScanType.Incremental => passedShows ?? [],
            _ => passedShows ?? []
        };
    }

    private async Task<List<ShowConfiguration>> GetQuickShowsToScanAsync(bool doRecentMissing, bool doFilesInDownloadDir)
    {
        List<ShowConfiguration> showsToScan = [];
        if (doFilesInDownloadDir)
        {
            showsToScan = await GetShowsThatHaveDownloadsAsync();
        }

        if (doRecentMissing)
        {
            IEnumerable<ProcessedEpisode> lpe = await GetMissingEps();
            foreach (ProcessedEpisode pe in lpe.Where(pe => !showsToScan.Contains(pe.Show)))
            {
                showsToScan.Add(pe.Show);
            }
        }
        return showsToScan;
    }

    private List<MovieConfiguration> GetQuickMoviesToScan(bool doFilesInDownloadDir)
    {
        List<MovieConfiguration> showsToScan = [];
        if (doFilesInDownloadDir)
        {
            showsToScan = GetMoviesThatHaveDownloads();
        }

        return showsToScan;
    }

    public void RemoveIgnored()
    {
        ItemList toRemove = [];
        int numberIgnored = 0;
        int numberPreviouslySeen = 0;
        int numberPreviouslySeenMovies = 0;
        foreach (Item item in TheActionList)
        {
            if (TVSettings.Instance.Ignore.Any(ii => ii.SameFileAs(item.Ignore)))
            {
                toRemove.Add(item);
                numberIgnored++;
            }

            if (TVSettings.Instance.IgnorePreviouslySeen)
            {
                if (TVSettings.Instance.PreviouslySeenEpisodes.Includes(item) && item is ItemMissing)
                {
                    toRemove.Add(item);
                    numberPreviouslySeen++;
                }
            }

            // TODO Ensure Ignore PreviouslySeen Movies works
            if (TVSettings.Instance.IgnorePreviouslySeenMovies)
            {
                if (TVSettings.Instance.PreviouslySeenMovies.Includes(item) && item is ItemMissing)
                {
                    toRemove.Add(item);
                    numberPreviouslySeenMovies++;
                }
            }
        }

        Logger.Info($"Removing {toRemove.Count} items from the missing items because they are either in the ignore list ({numberIgnored}) or you have ignore previously seen episodes enables ({numberPreviouslySeen}) or you have ignore previously seen movies enables ({numberPreviouslySeenMovies})");

        foreach (Item action in toRemove)
        {
            TheActionList.Remove(action);
        }
    }

    public async Task ForceUpdateImagesAsync(MovieConfiguration si, IProgress<TaskProgress>? progress, ThreadSafeCounter c, CancellationToken token)
    {
        downloadIdentifiers.Reset();

        Logger.Info("Force Update Images: " + si.ShowName);
        progress?.Report(new TaskProgress(c.Increment(), "Force Update Movie Images: " + si.ShowName));

        // process each folder for each movie...
        IEnumerable<FileInfo> movieFiles = await si.MovieFilesAsync();

        foreach (FileInfo? file in movieFiles)
        {
            if (token.IsCancellationRequested)
            {
                Logger.Warn("ForceUpdateImagesAsync cancelled");
                return;
            }

            TheActionList.Add(await
                downloadIdentifiers.ForceUpdateMovieAsync(DownloadIdentifier.DownloadType.downloadImage, si, file));

            SetDirty();
        }
    }

    public async Task ForceUpdateImagesAsync(ShowConfiguration si, IProgress<TaskProgress>? progress, ThreadSafeCounter c, CancellationToken token)
    {
        Logger.Info("Force Update Images: " + si.ShowName);
        progress?.Report(new TaskProgress(c.Increment(), "Force Update TV Images: " + si.ShowName));

        Dictionary<int, List<string>> allFolders = await si.AllExistngFolderLocationsAsync();

        if (!string.IsNullOrEmpty(si.AutoAddFolderBase) && allFolders.IsAny())
        {
            TheActionList.Add(await
                downloadIdentifiers.ForceUpdateShowAsync(DownloadIdentifier.DownloadType.downloadImage, si));

            si.BannersLastUpdatedOnDisk = TimeHelpers.LocalNow();
            SetDirty();
        }

        // process each folder for each season...
        foreach (int snum in si.GetSeasonKeys())
        {
            if (token.IsCancellationRequested)
            {
                Logger.Warn("ForceUpdateImagesAsync cancelled");
                return;
            }

            if (si.IgnoreSeasons.Contains(snum) || !allFolders.TryGetValue(snum, out List<string>? folders))
            {
                continue; // ignore/skip this season
            }

            if (snum == 0 && si.CountSpecials)
            {
                continue; // don't process the specials season, as they're merged into the seasons themselves
            }

            if (snum == 0 && TVSettings.Instance.IgnoreAllSpecials)
            {
                continue;
            }

            // SafeList<string> folders =all the folders for this particular season

            foreach (string folder in folders)
            {
                //Image cachedSeries checks here
                TheActionList.Add(
                    downloadIdentifiers.ForceUpdateSeason(DownloadIdentifier.DownloadType.downloadImage, si, folder,
                        snum));
            }
        } // for each season of this show
    }

    private void RemoveDuplicateDownloads(bool unattended, UI owner)
    {
        bool cancelAllFuture = false;
        foreach (IGrouping<ItemMissing?, ActionTDownload> epGroup in TheActionList.DownloadTorrents
                     .GroupBy(item => item.UndoItemMissing)
                     .Where(items => items.Count() > 1)
                     .Where(items => items.Key != null)
                     .OrderBy(grouping => grouping.Key?.Show.ShowName))
        {
            List<ActionTDownload> actions = [.. epGroup];

            if (cancelAllFuture)
            {
                TheActionList.Replace(actions, actions.First().UndoItemMissing);
                continue;
            }

            TVSettings.DuplicateActionOutcome duplicateActionOutcome = WhatAction(unattended);
            switch (duplicateActionOutcome)
            {
                case TVSettings.DuplicateActionOutcome.IgnoreAll:
                    TheActionList.Replace(actions, actions.First().UndoItemMissing);
                    break;

                case TVSettings.DuplicateActionOutcome.ChooseFirst:
                    TheActionList.Replace(actions, actions.First());
                    break;

                case TVSettings.DuplicateActionOutcome.Ask:

                    if (epGroup.Key is not null)
                    {
                        (DialogResult dr, ActionTDownload? userChosenAction) = owner.AskAbout(epGroup.Key, actions);
                        if (dr == DialogResult.OK)
                        {
                            TheActionList.Replace(actions, userChosenAction);
                        }
                        else if (dr == DialogResult.Abort)
                        {
                            //Cancel all future
                            cancelAllFuture = true;
                            TheActionList.Replace(actions, actions.First().UndoItemMissing);
                        }
                        else
                        {
                            TheActionList.Replace(actions, actions.First().UndoItemMissing);
                        }
                    }
                    break;

                case TVSettings.DuplicateActionOutcome.DoAll:
                    //Don't need to do anything as it's the default behaviour
                    break;

                case TVSettings.DuplicateActionOutcome.MostSeeders:
                    ActionTDownload bestAction = actions.OrderByDescending(download => download.Seeders).First();
                    TheActionList.Replace(actions, bestAction);
                    break;

                case TVSettings.DuplicateActionOutcome.Largest:
                    ActionTDownload largestAction = actions.OrderByDescending(download => download.sizeBytes).First();
                    TheActionList.Replace(actions, largestAction);
                    break;

                default:
                    throw new NotSupportedException($"duplicateActionOutcome = {duplicateActionOutcome} is not supported by {System.Reflection.MethodBase.GetCurrentMethod()}");
            }
        }
    }

    private static TVSettings.DuplicateActionOutcome WhatAction(bool unattended)
    {
        return unattended
            ? TVSettings.Instance.UnattendedMultiActionOutcome
            : TVSettings.Instance.UserMultiActionOutcome;
    }

    private static void NoProgress(int pct, string message, string lastUpdated)
    {
        //Nothing to do - Method is called if we have no UI
    }

    private async Task<List<ProcessedEpisode>> GetMissingEps()
    {
        int dd = TVSettings.Instance.WTWRecentDays;
        DirFilesCache dfc = new();
        return await GetMissingEpsAsync(dfc, await TvLibrary.GetRecentAndFutureEpsAsync(dd));
    }

    private async static Task<List<ProcessedEpisode>> GetMissingEpsAsync(DirFilesCache dfc, List<ProcessedEpisode> lpe)
    {
        List<ProcessedEpisode> missing = [];

        foreach (ProcessedEpisode pe in lpe)
        {
            List<FileInfo> fl = await dfc.FindEpOnDiskAsync(pe);
            bool foundOnDisk = fl.Any(file => file.Name.StartsWith(TVSettings.Instance.FilenameFriendly(TVSettings.Instance.NamingStyle.NameFor(pe)), StringComparison.OrdinalIgnoreCase));

            if (!foundOnDisk && pe.HasAired() && pe.Show.DoMissingCheck)
            {
                missing.Add(pe);
            }
        }

        return missing;
    }

    private async Task<List<ShowConfiguration>> GetShowsThatHaveDownloadsAsync()
    {
        //for each directory in settings directory
        //for each file in directory
        //for each saved show (order by recent)
        //does show match selected file?
        //if so add cachedSeries to list of cachedSeries scanned

        List<ShowConfiguration> showsToScan = [];

        foreach (string dirPath in TVSettings.Instance.DownloadFolders)
        {
            if (!Directory.Exists(dirPath))
            {
                continue;
            }

            try
            {
                FileInfo[] x = await (new DirectoryInfo(dirPath)).GetFilesAsync( "*", System.IO.SearchOption.AllDirectories);
                Logger.Info($"Processing {x.Length} files for shows that need to be scanned");

                foreach (FileInfo fi in x)
                {
                    Logger.Info($"Checking to see whether {fi.FullName} is a file for a show that needs to be scanned");

                    if (!fi.Exists)
                    {
                        continue;
                    }

                    if (fi.IgnoreFile())
                    {
                        continue;
                    }

                    foreach (ShowConfiguration si in TvLibrary.Shows
                                 .Where(si => !showsToScan.Contains(si))
                                 .Where(si => si.NameMatch(fi, TVSettings.Instance.UseFullPathNameToMatchSearchFolders)))
                    {
                        showsToScan.Add(si);
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                Logger.Warn($"Could not access files in {dirPath} {ex.ErrorText()}");
            }
            catch (System.IO.DirectoryNotFoundException ex)
            {
                Logger.Warn($"Could not access files in {dirPath} {ex.ErrorText()}");
            }
            catch (System.IO.IOException ex)
            {
                Logger.Warn($"Could not access files in {dirPath} {ex.ErrorText()}");
            }
            catch (NotSupportedException ex)
            {
                Logger.Error($"Please update 'Download Folders' {dirPath} is not supported {ex.ErrorText()}");
            }
            try
            {
                string[] directories = Directory.GetDirectories(dirPath, "*", System.IO.SearchOption.AllDirectories);
                Logger.Info($"Processing {directories.Length} directories for shows that need to be scanned");

                foreach (string subDirPath in directories)
                {
                    Logger.Info($"Checking to see whether {subDirPath} has any shows that need scanning");

                    if (!Directory.Exists(subDirPath))
                    {
                        continue;
                    }

                    DirectoryInfo di = new(subDirPath);

                    foreach (ShowConfiguration si in TvLibrary.Shows
                                 .Where(si => !showsToScan.Contains(si))
                                 .Where(si => si.NameMatch(di, TVSettings.Instance.UseFullPathNameToMatchSearchFolders)))
                    {
                        showsToScan.Add(si);
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                Logger.Warn($"Could not access sub-directories in {dirPath} {ex.ErrorText()}");
            }
            catch (System.IO.DirectoryNotFoundException ex)
            {
                Logger.Warn($"Could not access sub-directories in {dirPath} {ex.ErrorText()}");
            }
            catch (System.IO.IOException ex)
            {
                Logger.Warn($"Could not access sub-directories in {dirPath} {ex.ErrorText()}");
            }
            catch (NotSupportedException ex)
            {
                Logger.Error($"Please update 'Download Folders' {dirPath} is not supported {ex.ErrorText()}");
            }
        }
        return showsToScan;
    }

    private List<MovieConfiguration> GetMoviesThatHaveDownloads()
    {
        //for each directory in settings directory
        //for each file in directory
        //for each saved show (order by recent)
        //does show match selected file?
        //if so add cachedSeries to list of cachedSeries scanned

        List<MovieConfiguration> showsToScan = [];

        foreach (string dirPath in TVSettings.Instance.DownloadFolders)
        {
            if (!Directory.Exists(dirPath))
            {
                continue;
            }

            try
            {
                string[] x = Directory.GetFiles(dirPath, "*", System.IO.SearchOption.AllDirectories);
                Logger.Info($"Processing {x.Length} files for shows that need to be scanned");

                foreach (string filePath in x)
                {
                    Logger.Info($"Checking to see whether {filePath} is a file that for a show that need scanning");

                    if (!File.Exists(filePath))
                    {
                        continue;
                    }

                    FileInfo fi = new(filePath);

                    if (fi.IgnoreFile())
                    {
                        continue;
                    }

                    foreach (MovieConfiguration si in FilmLibrary.Movies
                                 .Where(si => !showsToScan.Contains(si))
                                 .Where(si => si.NameMatch(fi, TVSettings.Instance.UseFullPathNameToMatchSearchFolders))
                                 .ToList())
                    {
                        showsToScan.Add(si);
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                Logger.Warn($"Could not access files in {dirPath} {ex.ErrorText()}");
            }
            catch (System.IO.DirectoryNotFoundException ex)
            {
                Logger.Warn($"Could not access files in {dirPath} {ex.ErrorText()}");
            }
            catch (System.IO.IOException ex)
            {
                Logger.Warn($"Could not access files in {dirPath} {ex.ErrorText()}");
            }
            catch (NotSupportedException ex)
            {
                Logger.Error($"Please update 'Download Folders' {dirPath} is not supported {ex.ErrorText()}");
            }
            try
            {
                string[] directories = Directory.GetDirectories(dirPath, "*", System.IO.SearchOption.AllDirectories);
                Logger.Info($"Processing {directories.Length} directories for shows that need to be scanned");

                foreach (string subDirPath in directories)
                {
                    Logger.Info($"Checking to see whether {subDirPath} has any shows that need scanning");

                    if (!Directory.Exists(subDirPath))
                    {
                        continue;
                    }

                    DirectoryInfo di = new(subDirPath);

                    foreach (MovieConfiguration si in FilmLibrary.Movies
                                 .Where(si => !showsToScan.Contains(si))
                                 .Where(si => si.NameMatch(di, TVSettings.Instance.UseFullPathNameToMatchSearchFolders)))
                    {
                        showsToScan.Add(si);
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                Logger.Warn($"Could not access sub-directories in {dirPath} {ex.ErrorText()}");
            }
            catch (System.IO.DirectoryNotFoundException ex)
            {
                Logger.Warn($"Could not access sub-directories in {dirPath} {ex.ErrorText()}");
            }
            catch (System.IO.IOException ex)
            {
                Logger.Warn($"Could not access sub-directories in {dirPath} {ex.ErrorText()}");
            }
            catch (NotSupportedException ex)
            {
                Logger.Error($"Please update 'Download Folders' {dirPath} is not supported {ex.ErrorText()}");
            }
        }
        return showsToScan;
    }

    internal async Task ForceRefreshShowsAsync(IEnumerable<ShowConfiguration>? sis, bool unattended, bool tvrMinimised,
        UI owner, CancellationTokenSource cts) =>
        await ForceRefreshShowsAsync(sis, unattended, tvrMinimised, owner, true, cts);

    private async Task ForceRefreshShowsAsync(IEnumerable<ShowConfiguration>? sis, bool unattended, bool tvrMinimised, UI owner, bool doDownloads, CancellationTokenSource cts)
    {
        if (sis == null)
        {
            return;
        }

        var token = PreventAutoScan($"Force Refresh ({sis.Select(s => s.Name)?.ToCsv()})");
        List<ShowConfiguration> showConfigurations = [.. sis];
        showConfigurations.ForEach(ForgetShow);

        if (doDownloads)
        {
            await DoDownloadsFgAsync(unattended, tvrMinimised, owner, showConfigurations, cts);
        }
        AllowAutoScan(token);
    }

    // ReSharper disable once InconsistentNaming
    public static ITVSource GetTVCache(ProviderType p)
    {
        return p switch
        {
            ProviderType.TVmaze => TVmaze.LocalCache.Instance,
            ProviderType.TheTVDB => TheTVDB.LocalCache.Instance,
            ProviderType.TMDB => TMDB.LocalCache.Instance,
            _ => throw new ArgumentOutOfRangeException(nameof(p), p, null)
        };
    }

    public static IMovieSource GetMovieCache(ProviderType p)
    {
        return p switch
        {
            ProviderType.TheTVDB => TheTVDB.LocalCache.Instance,
            ProviderType.TMDB => TMDB.LocalCache.Instance,
            _ => throw new ArgumentOutOfRangeException(nameof(p), p, null)
        };
    }

    public static MediaCache GetMediaCache(ProviderType p)
    {
        return p switch
        {
            ProviderType.TVmaze => TVmaze.LocalCache.Instance,
            ProviderType.TheTVDB => TheTVDB.LocalCache.Instance,
            ProviderType.TMDB => TMDB.LocalCache.Instance,
            _ => throw new ArgumentOutOfRangeException(nameof(p), p, null)
        };
    }

    internal async Task ForceRefreshMoviesAsync(IEnumerable<MovieConfiguration>? sis, bool unattended, bool tvrMinimised,
        UI owner, CancellationTokenSource cts) =>
        await ForceRefreshMoviesAsync(sis, unattended, tvrMinimised, owner, true, cts);

    private async Task ForceRefreshMoviesAsync(IEnumerable<MovieConfiguration>? sis, bool unattended, bool tvrMinimised, UI owner, bool doDownloads, CancellationTokenSource cts)
    {
        if (sis == null)
        {
            return;
        }

        var token = PreventAutoScan($"Force Refresh ({sis.Select(s => s.Name)?.ToCsv()})");

        List<MovieConfiguration> movieConfigurations = [.. sis];
        movieConfigurations.ForEach(ForgetMovie);

        if (doDownloads)
        {
            await DoDownloadsFgAsync(unattended, tvrMinimised, owner, movieConfigurations, cts);
        }
        AllowAutoScan(token);
    }

    private async Task<bool> DoDownloadsFgAsync(bool unattended, bool tvrMinimised, UI owner, IEnumerable<MediaConfiguration> passedShows, CancellationTokenSource cts)
        => await DoDownloadsFGNow(unattended, tvrMinimised, owner, [.. passedShows], cts);

    // ReSharper disable once InconsistentNaming
    internal async Task TVDBServerAccuracyCheck(bool unattended, bool hidden, UI owner, DownloadProgressStatus? updateAction, CancellationTokenSource cts)
    {
        var token = PreventAutoScan("TVDB Accuracy Check");
        await DoDownloadsFgAsync(unattended, hidden, owner, cts);

        IEnumerable<CachedSeriesInfo> seriesToUpdate = await TheTVDB.LocalCache.Instance.ServerTvAccuracyCheckAsync(updateAction, cts.Token);
        IEnumerable<ShowConfiguration> showsToUpdate = seriesToUpdate.Select(info => TvLibrary.GetShowItem(info.TvdbCode, ProviderType.TheTVDB)).OfType<ShowConfiguration>();
        await ForceRefreshShowsAsync(showsToUpdate, unattended, hidden, owner, cts);

        IEnumerable<CachedMovieInfo> moviesToUpdate = await TheTVDB.LocalCache.Instance.ServerMovieAccuracyCheckAsync(updateAction, cts.Token);
        IEnumerable<MovieConfiguration> filmsToUpdate = moviesToUpdate.Select(mov => FilmLibrary.GetMovie(mov.TvdbCode, ProviderType.TheTVDB)).OfType<MovieConfiguration>();
        await ForceRefreshMoviesAsync(filmsToUpdate, unattended, hidden, owner, cts);

        await DoDownloadsBG(updateAction, cts);
        AllowAutoScan(token);
    }

    // ReSharper disable once UnusedMember.Local
#pragma warning disable IDE0051
    private void ReviewAliases()
    {
        foreach (MovieConfiguration? mov in FilmLibrary.Movies)
        {
            foreach (string? al in mov.AliasNames)
            {
                Logger.Warn($"::{mov.ShowName},{al}");
            }
        }

        foreach (MovieConfiguration? mov in FilmLibrary.Movies)
        {
            IEnumerable<string>? enumerable = mov.CachedMovie?.GetAliases();
            if (enumerable is null)
            {
                continue;
            }

            foreach (string? al in enumerable)
            {
                Logger.Warn($"::{mov.ShowName},{al}");
            }
        }
    }
#pragma warning restore IDE0051

    // ReSharper disable once InconsistentNaming
    internal async Task TMDBServerAccuracyCheckAsync(bool unattended, bool hidden, UI owner, DownloadProgressStatus? updateAction, CancellationTokenSource cts)
    {
        var token = PreventAutoScan("TMDB Accuracy Check");
        await DoDownloadsFgAsync(unattended, hidden, owner, cts);

        IEnumerable<CachedMovieInfo> moviesToUpdate = await TMDB.LocalCache.Instance.ServerMovieAccuracyCheckAsync(cts.Token);
        IEnumerable<MovieConfiguration> filmsToUpdate = moviesToUpdate.Select(mov => FilmLibrary.GetMovie(mov.TmdbCode, ProviderType.TMDB)).OfType<MovieConfiguration>();
        await ForceRefreshMoviesAsync(filmsToUpdate, unattended, hidden, owner, cts);

        IEnumerable<CachedSeriesInfo> seriesToUpdate = await TMDB.LocalCache.Instance.ServerTvAccuracyCheckAsync(cts.Token);
        IEnumerable<ShowConfiguration> showsToUpdate = seriesToUpdate.Select(mov => TvLibrary.GetShowItem(mov.TmdbCode, ProviderType.TMDB)).OfType<ShowConfiguration>();
        await ForceRefreshShowsAsync(showsToUpdate, unattended, hidden, owner, cts);

        await DoDownloadsBG(updateAction, cts);
        AllowAutoScan(token);
    }

    private async Task ReleaseUnmanagedResources()
    {
        await cacheManager.DownloadThreadAsync();
    }


    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await ReleaseUnmanagedResources();
        await Dispose(true);
        GC.SuppressFinalize(this);
    }
    private async Task Dispose(bool disposing)
    {
        if (disposing)
        {
            cacheManager.Dispose();
        }
        Dispose();
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    #region Region scanBlocking
    private readonly ConcurrentDictionary<string, ScanBlocker> scanBlockers = [];
    public bool CurrentlyBusy => !scanBlockers.IsEmpty; // This is set to true when scanning and indicates to other objects not to commence a scan of their own

    internal bool CurrentlyFreeExceptFor(ScanBlocker token)
    {
        return scanBlockers.IsEmpty || (scanBlockers.Count ==1 && scanBlockers.ContainsKey(token.Reason));
    }

    public class ScanBlocker(string reason, DateTime since)
    {
        internal string Description => $"'{Reason}' since {Since:t}";
        public string Reason { get; } = reason;
        public DateTime Since { get; } = since;
    }

    public bool AutoScanCanRun() => !CurrentlyBusy;

    // What TV Rename is busy doing (such as a scan)
    public string? BusyWith => "[" + scanBlockers.Values.Select(b => b.Description).ToCsv() + "]";

    public ScanBlocker PreventAutoScan(string reason)
    {
        ScanBlocker newToken = new(reason, TimeHelpers.LocalNow());

        if (CurrentlyBusy)
        {
            Logger.Warn($"TV Rename is already busy doing {BusyWith}");
        }
        Logger.Info($"TV Rename is about to be busy doing {reason} since {TimeHelpers.LocalNow()}");

        scanBlockers.TryAdd(newToken.Reason, newToken);
        return newToken;
    }

    public void AllowAutoScan(ScanBlocker b)
    {
        Logger.Info($"TV Rename free again (Completed '{b.Reason}') (busy since {b.Since})");
        scanBlockers.Remove(b.Reason, out _);
        if (CurrentlyBusy)
        {
            Logger.Warn($"TV Rename is continuing to be busy doing {BusyWith}");
        }
    }
    # endregion

    public void ClearCacheUpdateProblems() => cacheManager.ClearProblems();

    public async Task UpdateMissingActionAsync(ItemMissing mi, string fileName)
    {
        // make new Item for copying/moving to specified location
        FileInfo from = new(fileName);
        FileInfo to = FinderHelper.GenerateTargetName(mi, from);

        // if we're copying/moving a file across, we might also want to make a thumbnail or NFO for it
        DownloadIdentifiersController di = new();

        switch (mi)
        {
            case ShowItemMissing sim:
                TheActionList.Add(
                    new ActionCopyMoveRename(
                        TVSettings.Instance.LeaveOriginals
                            ? ActionCopyMoveRename.Op.copy
                            : ActionCopyMoveRename.Op.move, from, to
                        , sim.MissingEpisode, true, mi, this));
                TheActionList.Add(di.ProcessEpisode(sim.Episode, to));

                break;

            case MovieItemMissing mim:
                TheActionList.Add(
                    new ActionCopyMoveRename(
                        TVSettings.Instance.LeaveOriginals
                            ? ActionCopyMoveRename.Op.copy
                            : ActionCopyMoveRename.Op.move, from, to
                        , mim.MovieConfig, true, mi, this));
                TheActionList.Add(await di.ProcessMovieAsync(mim.MovieConfig, to));

                break;
        }

        // and remove old Missing item
        TheActionList.Remove(mi);

        //If keep together is active then we may want to copy over related files too
        if (TVSettings.Instance.KeepTogether)
        {
            FileFinder.KeepTogether(TheActionList, false, true, this);
        }
        if (TVSettings.Instance.CopySubsFolders)
        {
            FileFinder.CopySubsFolders(TheActionList, this);
        }
    }

    public void IgnoreSeasonForItem(ShowConfiguration? sc, int? snum, string? folder)
    {
        if (sc is null || snum is null)
        {
            return;
        }

        sc.IgnoreSeason(snum.Value);

        // remove all other episodes of this season from the Action list
        ItemList remove = [];
        foreach (Item action in TheActionList)
        {
            bool seasonMatches = (action is ShowSeasonMissing ssm && ssm.SeasonNumberAsInt == snum) ||
                                 (action.Episode?.AppropriateSeasonNumber == snum);

            if (action.TargetFolder == folder && seasonMatches) //ie if they are for the same cachedSeries
            {
                remove.Add(action);
            }
        }

        foreach (Item action in remove)
        {
            TheActionList.Remove(action);
        }

        if (remove.IsAny())
        {
            SetDirty();
        }
    }

    public void RevertAction(Item item)
    {
        ItemMissing? m2 = item.UndoItemMissing;

        if (m2 is null)
        {
            return;
        }

        TheActionList.Add(m2);
        TheActionList.Remove(item);

        //We can remove any CopyMoveActions that are closely related too
        if (item is not ActionCopyMoveRename i2)
        {
            return;
        }

        List<Item> toRemove = [];

        foreach (Item a in TheActionList)
        {
            switch (a)
            {
                case ItemMissing:
                    continue;

                case ActionCopyMoveRename i1:
                    {
                        if (i1.From.RemoveExtension(true).StartsWith(i2.From.RemoveExtension(true), StringComparison.Ordinal))
                        {
                            toRemove.Add(i1);
                        }

                        break;
                    }

                case { } ad:
                    {
                        if (ad.Episode?.AppropriateEpNum == i2.Episode?.AppropriateEpNum &&
                            ad.Episode?.AppropriateSeasonNumber == i2.Episode?.AppropriateSeasonNumber)
                        {
                            toRemove.Add(a);
                        }

                        break;
                    }
            }
        }

        //Remove all similar items
        TheActionList.Remove(toRemove);
    }

    public void RevertSeasonAction(Item item)
    {
        if (item is ShowSeasonMissing ssm)
        {
            TheActionList.Replace(ssm.AsList(), ssm.OriginalItems);
        }
    }
    public async Task MovieFolderScanAsync(UI ui, string downloadFolder, CancellationTokenSource cts)
    {
        if (!Directory.Exists(downloadFolder))
        {
            Logger.Warn($"Stopping 'Move Movies From' as '{downloadFolder}' does not exist");
            return;
        }
        if (TVSettings.Instance.LibraryFolders.Contains(downloadFolder) || TVSettings.Instance.MovieLibraryFolders.Contains(downloadFolder))
        {
            string msg = $"Stopping 'Move Movies From' from '{downloadFolder}' as it is already a library folder. Either remove the folder from the library in Preferences or use 'Bulk Add' to add TV Shows into the library that are already copied to the library folders.";
            Logger.Warn(msg);
            if (Environment.UserInteractive) ThemeableMessageBox.Show(msg, "Can't scan folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        TheActionList.Clear();

        try
        {
            IEnumerable<string> x = [.. Directory.GetFiles(downloadFolder, "*", System.IO.SearchOption.AllDirectories).OrderBy(s => s)];
            Logger.Info($"Processing {x.Count()} files for movies in '{downloadFolder}' that need to be analysed.");

            foreach (string filePath in x)
            {
                if (!File.Exists(filePath))
                {
                    Logger.Info($"   {filePath} does not exist");
                    continue;
                }

                FileInfo fi = new(filePath);

                if (fi.IgnoreFile())
                {
                    continue;
                }

                Logger.Info($"Checking to see whether {filePath} is a file for a movie that needs to be added or updated");

                List<MovieConfiguration> existingMatchingShows = GetMatchingMovies(fi);

                if (!existingMatchingShows.IsAny())
                {
                    await BonusAutoAddAsync(fi, ui, cts.Token);
                }
                else
                {
                    //ask user about which show
                    LinkMovie askUser = new(existingMatchingShows, fi);

                    //if user cancelled then move on
                    if (!UiHelpers.ShowDialogAndOk(askUser, ui))
                    {
                        Logger.Info($"User chose to ignore {filePath}");
                        continue;
                    }

                    if (askUser.ChosenShow == null)
                    {
                        //if user selected a new show then
                        await BonusAutoAddAsync(fi, ui, cts.Token);
                    }
                    else
                    {
                        //if user selected a show
                        await MergeMovieFileIntoMovieConfigAsync(fi, askUser.ChosenShow, ui);
                    }
                }
            }

            //If keep together is active then we may want to copy over related files too
            if (TVSettings.Instance.KeepTogether)
            {
                FileFinder.KeepTogether(TheActionList, false, true, this);
            }
            if (TVSettings.Instance.CopySubsFolders)
            {
                FileFinder.CopySubsFolders(TheActionList, this);
            }
            await MoviesAddedOrEditedAsync(true, false, false, ui, [], cts);
        }
        catch (UnauthorizedAccessException ex)
        {
            Logger.Warn($"Could not access files in {downloadFolder} {ex.ErrorText()}");
        }
        catch (System.IO.DirectoryNotFoundException ex)
        {
            Logger.Warn($"Could not access files in {downloadFolder} {ex.ErrorText()}");
        }
        catch (System.IO.IOException ex)
        {
            Logger.Warn($"Could not access files in {downloadFolder} {ex.ErrorText()}");
        }
        catch (NotSupportedException ex)
        {
            Logger.Error($"Please update 'Download Folders' {downloadFolder} is not supported {ex.ErrorText()}");
        }
    }

    private List<MovieConfiguration> GetMatchingMovies(FileSystemInfo fi)
    {
        List<MovieConfiguration> matchingMovies = [.. FilmLibrary.GetSortedMovies().Where(mi => mi.NameMatch(fi, TVSettings.Instance.UseFullPathNameToMatchSearchFolders))];
        return FinderHelper.RemoveShortShows(matchingMovies);
    }

    private async Task MergeMovieFileIntoMovieConfigAsync(FileInfo fi, MovieConfiguration chosenShow, IDialogParent owner)
    {
        bool fileCanBeDeleted = true;

        foreach (DirectoryInfo folder in (await chosenShow.LocationsAsync()).Select(folderName => new DirectoryInfo(folderName)))
        {
            if (await HasMissingFilesAync(chosenShow, folder))
            {
                await LinkFileToShowAsync(fi, chosenShow, folder);
                fileCanBeDeleted = false;
            }
            else
            {
                FileInfo incumbent = GetExistingFile(chosenShow, folder);
                if (string.Compare(incumbent.FullName, fi.FullName, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    fileCanBeDeleted = false;
                }
                else
                {
                    bool? deleteFile = await AskForBetterAsync(fi, incumbent, chosenShow, owner);
                    if (deleteFile is false)
                    {
                        fileCanBeDeleted = false;
                    }
                }
            }
        }

        if (fileCanBeDeleted)
        {
            Logger.Info(
                $"Removing {fi.FullName} as it matches {chosenShow.ShowName} and all existing versions are better quality");

            TheActionList.Add(new ActionDeleteFile(fi, chosenShow, TVSettings.Instance.Tidyup));
        }
    }

    private static FileInfo GetExistingFile(MovieConfiguration chosenShow, DirectoryInfo folder)
    {
        List<FileInfo> videoFiles = folder.GetFiles().Where(fiTemp => fiTemp.IsMovieFile()).ToList() ?? throw new System.IO.FileNotFoundException();

        if (videoFiles.Count != 1)
        {
            Logger.Warn($"{chosenShow.ShowName} has multiple files in {folder.FullName},just considering the first file {videoFiles.First().Name} ");
        }

        return videoFiles.First();
    }

    private async Task LinkFileToShowAsync(FileInfo fi, MovieConfiguration chosenShow, DirectoryInfo folder)
    {
        string newBase = TVSettings.Instance.FilenameFriendly(chosenShow.ProposedFilename);
        string newName = fi.Name.Replace(fi.MovieFileNameBase(), newBase);
        FileInfo newFile = FileHelper.FileInFolder(folder, newName);

        TheActionList.Add(new ActionCopyMoveRename(fi, newFile, chosenShow, this));

        // if we're copying/moving a file across, we might also want to make a thumbnail or NFO for it
        TheActionList.AddNullableRange(await new DownloadIdentifiersController().ProcessMovieAsync(chosenShow, fi));
    }

    /// <summary>Asks user about whether to replace a file.</summary>
    /// <returns>false if the newFile is needed.</returns>
    private async Task<bool?> AskForBetterAsync(FileInfo newFile, FileInfo existingFile, MovieConfiguration chosenShow, IDialogParent owner)
    {
        FileHelper.VideoComparison result = await FileHelper.BetterQualityFileAsync(existingFile, newFile);

        switch (result)
        {
            case FileHelper.VideoComparison.secondFileBetter:
                ScanHelper.UpgradeFile(newFile, chosenShow, existingFile, this, TheActionList);
                return false;

            case FileHelper.VideoComparison.cantTell:
            case FileHelper.VideoComparison.similar:
                {
                    return await ScanHelper.AskUserAboutFileReplacementAsync(newFile, existingFile, chosenShow, owner, this, TheActionList);
                }
            //the other cases of the files being the same or the existing file being better are not enough to save the file
            case FileHelper.VideoComparison.firstFileBetter:
            case FileHelper.VideoComparison.same:
                return null;

            default:
                throw new NotSupportedException($"result = {result} is not supported by {System.Reflection.MethodBase.GetCurrentMethod()}");
        }
    }

    private async Task<bool> HasMissingFilesAync(MovieConfiguration si, DirectoryInfo folder)
    {
        if (!folder.Exists)
        {
            return true;
        }

        FileInfo[] files = folder.GetFiles();
        FileInfo[] movieFiles = [.. files.Where(f => f.IsMovieFile())];

        if (movieFiles.Length == 0)
        {
            return true;
        }

        List<string> bases = [.. movieFiles.Select(fi => fi.MovieFileNameBase()).Distinct()];
        string newBase = TVSettings.Instance.FilenameFriendly(si.ProposedFilename);

        if (bases.Count == 1)
        {
            string baseString = bases[0];

            if (baseString.Equals(newBase, StringComparison.CurrentCultureIgnoreCase))
            {
                //All Seems OK
                return false;
            }

            //The bases do not match
            foreach (FileInfo fi in files)
            {
                if (fi.Name.StartsWith(baseString, StringComparison.CurrentCultureIgnoreCase))
                {
                    string newName = fi.Name.Replace(baseString, newBase);
                    FileInfo newFile = FileHelper.FileInFolder(folder, newName); // rename updates the filename

                    if (newFile.IsMovieFile())
                    {
                        //This is the code that will iterate over the DownloadIdentifiers and ask each to ensure that
                        //it has all the required files for that show
                        TheActionList.Add(await downloadIdentifiers.ProcessMovieAsync(si, newFile));
                        return false;
                    }

                    if (newFile.FullName != fi.FullName)
                    {
                        //Check that the file does not already exist
                        //if (FileHelper.FileExistsCaseSensitive(newFile.FullName))
                        if (FileHelper.FileExistsCaseSensitive(files, newFile))
                        {
                            Logger.Warn(
                                $"Identified that {fi.FullName} should be renamed to {newName}, but it already exists.");

                            return false;
                        }
                        else
                        {
                            Logger.Info($"Identified that {fi.FullName} should be renamed to {newName}.");
                            TheActionList.Add(new ActionCopyMoveRename(ActionCopyMoveRename.Op.rename, fi,
                                newFile, si, false, null, this));

                            return false;
                        }
                    }
                    else
                    {
                        if (fi.IsMovieFile())
                        {
                            return true;
                        }
                    }
                }
            } // foreach file in folder

            return true;
        }
        else
        {
            Logger.Warn($"{si.ShowName} in {folder.FullName} has multiple bases: {bases.ToCsv()}");
            return false;
        }
    }

    private async Task BonusAutoAddAsync(FileInfo fi, IDialogParent owner, CancellationToken token)
    {
        //do an auto add
        MovieConfiguration? selectedShow = await AutoAddMovieFileAsync(fi, owner, token);

        if (selectedShow != null && ContainsMedia(FilmLibrary.Movies, selectedShow))
        {
            //if user selects existing movie then do a compare for that new file for the show
            await MergeMovieFileIntoMovieConfigAsync(fi, selectedShow, owner);
        }
        //if new show then add and link file to it
        else if (selectedShow != null && (await selectedShow.LocationsAsync()).IsAny())
        {
            await LinkFileToShowAsync(fi, selectedShow, new DirectoryInfo((await selectedShow.LocationsAsync()).First()));
            await AddAsync(selectedShow.AsList(), true);
        }
        else
        {
            Logger.Warn($"User elected to do nothing with {fi.FullName}");
        }
    }

    private async Task<MovieConfiguration?> AutoAddMovieFileAsync(FileInfo file, IDialogParent owner, CancellationToken token)
    {
        string hint = file.RemoveExtension(TVSettings.Instance.UseFullPathNameToMatchSearchFolders) + ".";

        //If the hint contains certain terms then we'll ignore it
        if (TVSettings.Instance.IgnoredAutoAddHints.Contains(file.RemoveExtension()))
        {
            Logger.Info(
                $"Ignoring {hint} as it is in the list of ignored terms the user has selected to ignore from prior Auto Adds.");

            return null;
        }
        //remove any search folders  from the hint. They are probably useless at helping specify the show's name
        hint = FinderHelper.RemoveDownloadFolders(hint);

        //Remove any (nnnn) in the hint - probably a year
        string refinedHint = hint.RemoveBracketedYear();

        //Remove anything we can from hint to make it cleaner and hence more likely to match
        refinedHint = FinderHelper.RemoveSeriesEpisodeIndicators(refinedHint, TvLibrary.SeasonWords());

        if (string.IsNullOrWhiteSpace(refinedHint))
        {
            Logger.Info($"Ignoring {hint} as it refines to nothing.");
            return null;
        }

        //If there are no LibraryFolders then we cant use the simplified UI
        if (TVSettings.Instance.LibraryFolders.Count + TVSettings.Instance.MovieLibraryFolders.Count == 0)
        {
            if (Environment.UserInteractive){
                ThemeableMessageBox.Show(
                    "Please add some monitor (library) folders under 'Bulk Add TV Shows' to use the 'Auto Add' functionality (Alternatively you can add them or turn it off in settings).",
                    "Can't Auto Add Movie", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return null;
        }

        //popup dialog
        using AutoAddMedia askForMatch = new(file, true);

        await askForMatch.SetHint(refinedHint, token);

        Logger.Info($"Auto Adding New Show/Movie by asking about for '{refinedHint}'");
        owner.ShowChildDialog(askForMatch);
        DialogResult dr = askForMatch.DialogResult;

        switch (dr)
        {
            case DialogResult.OK when askForMatch.MovieConfiguration.Code > 0:
                return askForMatch.MovieConfiguration;

            //If added, add show to collection
            case DialogResult.OK when askForMatch.ShowConfiguration.Code > 0:
                Logger.Warn($"User requested movie {file.FullName} be added as a TV Show - Ignoring for now");
                break;
            case DialogResult.OK:
                Logger.Warn($"User did not select a movie for {file.FullName}");
                break;
            case DialogResult.Abort:
                Logger.Info("Skippng Auto Add Process");
                break;
            case DialogResult.Ignore:
                Logger.Info($"Permenantly Ignoring 'Auto Add' for: {hint}");
                TVSettings.Instance.IgnoredAutoAddHints.Add(file.RemoveExtension());
                break;
            default:
                Logger.Info($"Cancelled Auto adding new show/movie {hint}");
                break;
        }

        return null;
    }

    public static async Task ReconnectAsync(CancellationToken token)
    {
        await TheTVDB.LocalCache.Instance.ReConnectAsync(false, token);
        await TMDB.LocalCache.Instance.ReConnectAsync(false, token);
        await TVmaze.LocalCache.Instance.ReConnectAsync(false, token);
    }

    public void SetScanSettings(ScanSettings settings)
    {
        localFinders = new FindMissingEpisodesLocally(this, settings);
        downloadFinders = new FindMissingEpisodesDownloading(this, settings);
        searchFinders = new FindMissingEpisodesSearch(this, settings);
    }


    private Task? saveCachesTask;
    public async Task StartSavingCachesAsync(AsyncShutdownManager? shutdownManager,CancellationToken token)
    {
        if (saveCachesTask is null || saveCachesTask.IsCompleted)
        {
            saveCachesTask = SaveCachesAsync(token);

            // Track the cache save task with the shutdown manager to ensure it completes during shutdown
            shutdownManager?.TrackTask(saveCachesTask);
        }
        else
        {
            Logger.Info("Caches already being saved, skipping for now...");
        }
        await saveCachesTask;
    }

    private static async Task SaveCachesAsync(CancellationToken token)
    {
        Logger.Info("Attempting to save caches");
        try
        {
            var a = TheTVDB.LocalCache.Instance.SaveCacheAsync(token);
            var b = TMDB.LocalCache.Instance.SaveCacheAsync(token);
            var c = TVmaze.LocalCache.Instance.SaveCacheAsync(token);

            await Task.WhenAll(a, b, c);
            Logger.Info("Caches saved successfully");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error while saving caches during shutdown");
        }
    }

    public async Task DoAllActionsAsync(CancellationTokenSource token)
    {
        var scanToken = PreventAutoScan("Do all actions");
        await DoActionsAsync(TheActionList, token);
        AllowAutoScan(scanToken);
    }

    public async Task DoSelectedActionsAsync(ItemList shows, CancellationTokenSource token)
    {
        var scanToken = PreventAutoScan($"Do selected actions ({shows.Count})");
        await DoActionsAsync(shows, token);
        AllowAutoScan(scanToken);
    }


    public async Task ForceRefreshBeforeRescanAsync(List<ShowConfiguration> shows, List<MovieConfiguration> movies, bool unattended, bool tvrMinimised, UI owner, CancellationTokenSource cts)
    {
        RemoveActionsFromShows(shows);
        RemoveActionsFromMovies(movies);

        var x = ForceRefreshShowsAsync(shows, unattended, tvrMinimised, owner, false, cts);
        var y = ForceRefreshMoviesAsync(movies, unattended, tvrMinimised, owner, false, cts);

        await Task.WhenAll(x, y);
    }

    private void RemoveActionsFromShows(IReadOnlyCollection<ShowConfiguration> shows)
    {
        List<Item> selectedActions = [.. TheActionList.Where(a => shows.Any(s => a.Series == s))];
        TheActionList.Remove(selectedActions);
    }

    private void RemoveActionsFromMovies(IReadOnlyCollection<MovieConfiguration> movie)
    {
        List<Item> selectedActions = [.. TheActionList.Where(a => movie.Any(s => a.Movie == s))];
        TheActionList.Remove(selectedActions);
    }

    public async Task UpdateShowImagesScanAsync(IReadOnlyCollection<ShowConfiguration> sis, CancellationTokenSource cts)
        => await UpdateImagesScanAsync(sis, [], null, cts);
    public async Task UpdateMovieImagesScanAsync(IReadOnlyCollection<MovieConfiguration> sis, CancellationTokenSource cts)
        => await UpdateImagesScanAsync([], sis, null,cts);

    public async Task UpdateImagesScanAsync(IReadOnlyCollection<ShowConfiguration> sis, IReadOnlyCollection<MovieConfiguration> mis, TaskCompletionProgress? progress, CancellationTokenSource cancellationToken)
    {
        TheActionList.Clear();
        progress?.SetMaxProgress(sis.Count + mis.Count);
        ThreadSafeCounter c = new();

        try
        {
            //update images for the showitem
            await Parallel.ForEachAsync(sis,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = TVSettings.Instance.ParallelDownloads,
                    CancellationToken = cancellationToken.Token
                },
                async (si, token) =>
                {
                    await ForceUpdateImagesAsync(si, progress, c, cancellationToken.Token);
                });

            await Parallel.ForEachAsync(mis,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = TVSettings.Instance.ParallelDownloads,
                    CancellationToken = cancellationToken.Token
                },
                async (si, token) =>
                {
                    await ForceUpdateImagesAsync(si, progress, c, cancellationToken.Token);
                });

            RemoveIgnored();
        }
        catch (OperationCanceledException)
        {
            Logger.Warn($"Update Images Scan Cancelled");
            TheActionList.Clear();
        }
    }

    internal void AddAlias(MediaConfiguration configuration, string hint)
    {
        SetDirty();
        if (configuration is ShowConfiguration sc)
        {
            TvLibrary.AddAlias(sc, hint);
        }
        else if (configuration is MovieConfiguration mc)
        {
            FilmLibrary.AddAlias(mc, hint);
        }
        else
        {
            Logger.Error($"Asked to add {hint} as alias to {configuration}, but can't work out type for it");
        }
    }

    internal async Task<ShowConfiguration?> AddShowItem(PossibleNewTvShow ai)
    {
        ShowConfiguration? found = null;
        // need to add a new showitem
        int? newId = ai.ProviderCode;
        if (newId.HasValue)
        {
            found = new ShowConfiguration(newId.Value, ai.Provider);
            await AddAsync(found.AsList(), true);

            found.AutoAddFolderBase = ai.FolderName;

            if (ai.HasSeasonFoldersGuess)
            {
                found.AutoAddType = ai.SeasonFolderFormat == TVSettings.Instance.SeasonFolderFormat
                    ? ShowConfiguration.AutomaticFolderType.libraryDefaultFolderFormat
                    : ShowConfiguration.AutomaticFolderType.customFolderFormat;

                found.AutoAddCustomFolderFormat = ai.SeasonFolderFormat;
            }
            else
            {
                found.AutoAddType = ShowConfiguration.AutomaticFolderType.baseOnly;
            }
        }
        return found;
    }

    internal static async Task<CachedSeriesInfo?> UpdatePossibleShow(PossibleNewTvShow ai, bool showErrorMsgBox, CancellationToken token)
    {
        ProviderType type = ai.Provider;
        int? code = ai.ProviderCode;
        await GetTypeInstance(type).EnsureUpdatedAsync(ai, false, showErrorMsgBox, new ThreadSafeCounter(), 1, token);
        return  GetTypeInstance(type).GetSeries(code);
    }

    private static ITVSource GetTypeInstance(TVDoc.ProviderType type) => type switch
    {
        TVDoc.ProviderType.TheTVDB => TheTVDB.LocalCache.Instance,
        TVDoc.ProviderType.TMDB => TMDB.LocalCache.Instance,
        TVDoc.ProviderType.TVmaze => TVmaze.LocalCache.Instance,
        _ => TheTVDB.LocalCache.Instance
    };


    private Task<bool>? saveLayoutTask;
    public async Task<bool> StartSavingLayoutAsync(XDocument layoutXML,AsyncShutdownManager? shutdownManager, CancellationToken token)
    {
        if (saveLayoutTask is null || saveLayoutTask.IsCompleted)
        {
            saveLayoutTask = SaveLayoutXmlInternalAsync(layoutXML, token);

            // Track the cache save task with the shutdown manager to ensure it completes during shutdown
            shutdownManager?.TrackTask(saveLayoutTask);
        }
        else
        {
            Logger.Info("Layout is already being saved, skipping for now...");
        }
        return await saveLayoutTask;
    }
    private static async Task<bool> SaveLayoutXmlInternalAsync(XDocument layoutXML, CancellationToken token)
    {
        var pipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().Handle<Exception>(),
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromSeconds(2),
                BackoffType = DelayBackoffType.Linear,
                OnRetry = args =>
                {
                    Logger.Warn(args.Outcome.Exception, $"Retry {args.AttemptNumber}/3 to save {PathManager.UILayoutFile.FullName}.");
                    return ValueTask.CompletedTask;
                }
            })
            .AddTimeout(TimeSpan.FromSeconds(20))
            .Build();

        try
        {
            await pipeline.ExecuteAsync(async (token) => await XmlHelper.SaveXmlFileAsync(layoutXML, PathManager.UILayoutFile.FullName, token), token);
        }
        catch (Exception e)
        {
            if (Environment.UserInteractive)
            {
                if (e is OperationCanceledException || e is TaskCanceledException)
                {
                    Logger.Warn($"Timeout saving {PathManager.UILayoutFile.FullName}. {e.Message}");
                }
                else
                {
                    Logger.Error($"Complete failure to save {PathManager.UILayoutFile.FullName}. {e.Message}");
                }
                DialogResult dr = ThemeableMessageBox.Show($"Could not save {PathManager.UILayoutFile.FullName} due to {e.Message}. Layout will be lost. Retry? ", "TV Rename",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Error);
                if (dr != DialogResult.No)
                {
                    await SaveLayoutXmlInternalAsync(layoutXML, token);
                }
            }
        }

        return true;
    }

    internal async Task<bool> SaveLayoutXmlAsync(XDocument layoutXML, CancellationToken token) => await StartSavingLayoutAsync(layoutXML, shutdownManager: null, token: token);
}
