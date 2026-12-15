//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using TVRename.Forms.ShowPreferences;
using TVRename.Forms.Tools;

namespace TVRename.Forms;

public partial class RecommendationView : Form
{
    private Recomendations recs;
    private readonly TVDoc mDoc;
    private readonly UI mainUi;
    private readonly MediaConfiguration.MediaType media;
    private readonly IEnumerable<ShowConfiguration> tvShows;
    private readonly IEnumerable<MovieConfiguration> movies;
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    private readonly List<ShowConfiguration> addedShows;
    private readonly List<MovieConfiguration> addedMovies;
    private int trendingWeight = 100;
    private int topWeight = 100;
    private int relatedWeight = 100;
    private int similarWeight = 100;

    private Task? scanTask;
    private readonly CancellationTokenSource scanCancellationTokenSource = new();

    private RecommendationView(TVDoc doc, UI main)
    {
        InitializeComponent();
        this.UpdateColorControls();
        recs = new Recomendations();
        tvShows = [];
        movies = [];
        addedShows = [];
        addedMovies = [];

        chrRecommendationPreview.RequestHandler = new BrowserRequestHandler();
        mDoc = doc;
        mainUi = main;

        olvScore.MakeGroupies([0.1, 0.25, 0.5, 0.75], ["0-10%", "10-25%", "25-50%", "50-75%", "75%+"]);

        olvRating.GroupKeyGetter = rowObject => (int)Math.Floor(((RecommendationRow)rowObject).StarScore);
        olvRating.GroupKeyToTitleConverter = key => $"{(int)key}/10 Rating";
    }

    /// <exception cref="ArgumentOutOfRangeException">MediaType.</exception>
    public RecommendationView(TVDoc doc, UI main, MediaConfiguration.MediaType type) : this(doc, main)
    {
        media = type;
        switch (type)
        {
            case MediaConfiguration.MediaType.tv:
                tvShows = doc.TvLibrary.Shows;
                break;

            case MediaConfiguration.MediaType.movie:
                movies = doc.FilmLibrary.Movies;
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }

        StartScanAsync();
    }

    // ReSharper disable once UnusedMember.Global
    public RecommendationView(TVDoc doc, UI main, IEnumerable<MovieConfiguration> m) : this(doc, main)
    {
        media = MediaConfiguration.MediaType.movie;
        movies = m;

        StartScanAsync();
    }

    // ReSharper disable once UnusedMember.Global
    public RecommendationView(TVDoc doc, UI main, IEnumerable<ShowConfiguration> s) : this(doc, main)
    {
        media = MediaConfiguration.MediaType.tv;
        tvShows = s;

        StartScanAsync();
    }

    // ReSharper disable once InconsistentNaming
    private void UpdateUI()
    {
        ClearGrid();
        PopulateGrid();
    }

    private void PopulateGrid()
    {
        List<RecommendationResult> recommendationRows = chkRemoveExisting.Checked
            ? media == MediaConfiguration.MediaType.movie
                ? [.. recs.Values.Where(x => mDoc.FilmLibrary.Movies.All(configuration => configuration.TmdbCode != x.Key))]
                : [.. recs.Values.Where(x => mDoc.TvLibrary.Shows.All(configuration => configuration.TmdbCode != x.Key))]
            : [.. recs.Values];

        int maxRelated = recommendationRows.MaxOrDefault(x => x.Related.Count, 0);
        int maxSimilar = recommendationRows.MaxOrDefault(x => x.Similar.Count, 0);

        lvRecommendations.SetObjects(recommendationRows.Select(x => new RecommendationRow(x, media, trendingWeight, topWeight, relatedWeight, similarWeight, maxRelated, maxSimilar)), true);
    }

    private void ClearGrid()
    {
        lvRecommendations.BeginUpdate();
        lvRecommendations.Items.Clear();
        lvRecommendations.EndUpdate();
    }

    private void chkAirDateTest_CheckedChanged(object sender, EventArgs e)
    {
        UpdateUI();
    }

    private async Task AddTvToLibraryAsync(int id, CachedSeriesInfo cache)
    {
        string name = TVSettings.Instance.DefaultTVShowFolder(cache);

        ShowConfiguration newShow = new(id, TVDoc.ProviderType.TMDB);

        if (newShow.ConfigurationProvider == TVSettings.Instance.DefaultProvider)
        {
            newShow.ConfigurationProvider = TVDoc.ProviderType.libraryDefault;
        }

        if (mDoc.AlreadyContains(newShow))
        {
            Logger.Info($"Not adding {id}:{name} as it already exists in the library");
            return;
        }

        QuickLocateForm f = new(name, MediaConfiguration.MediaType.tv);

        if (f.ShowDialog(this) != DialogResult.OK)
        {
            Logger.Info($"Not adding {id}:{name} as user cancelled addition");
            return;
        }

        newShow.AutoAddFolderBase = f.DirectoryFullPath;
        //TOD need to mark dirty?? newShow.CachedData.
        await mDoc.AddAsync(newShow.AsList(), true);
        addedShows.Add(newShow);
    }

    private async Task AddMovieToLibraryAsync(int id, string? name)
    {
        // need to add a new showitem
        MovieConfiguration found = new(id, TVDoc.ProviderType.TMDB);

        if (found.ConfigurationProvider == TVSettings.Instance.DefaultMovieProvider)
        {
            found.ConfigurationProvider = TVDoc.ProviderType.libraryDefault;
        }

        if (mDoc.AlreadyContains(found))
        {
            Logger.Info($"Not adding {id}:{name} as it already exists in the library");
            return;
        }

        QuickLocateForm f = new(name, MediaConfiguration.MediaType.movie);

        if (f.ShowDialog(this) != DialogResult.OK)
        {
            Logger.Info($"Not adding {id}:{name} as the user cancelled addition");
            return;
        }

        if (f.FolderNameChanged)
        {
            found.UseAutomaticFolders = false;
            found.UseManualLocations = true;
            found.ManualLocations.Add(f.DirectoryFullPath);
        }
        else if (f.RootDirectory.HasValue())
        {
            found.AutomaticFolderRoot = f.RootDirectory;
            found.UseAutomaticFolders = true;
        }

        await mDoc.AddAsync(found.AsList(), true);
        addedMovies.Add(found);
    }

    private void rightClickMenu_ItemClicked(object sender, ToolStripItemClickedEventArgs e)
    {
        rightClickMenu.Close();
    }

    private async void BtnRefresh_Click_1(object sender, EventArgs e)
    {
        StartScanAsync();
    }

    private void StartScanAsync()
    {
        scanTask = ScanAsync();
    }

    private async Task ScanAsync()
    {

        var progressHandler = new Progress<ProgressReport>(scanReport =>
        {
            // This body executes safely on the main thread
            pbProgress.SetProgress(scanReport.ProgressPercentage);
            lblStatus.Text = scanReport.UpdateText.ToUiVersion();
        });

        btnRefresh.Visible = false;
        pbProgress.Visible = true;
        lblStatus.Visible = true;

        try
        {
            string languageCode = TVSettings.Instance.TMDBLanguage.Abbreviation;
            recs = media switch
            {
                MediaConfiguration.MediaType.tv => await TMDB.LocalCache.Instance
                    .GetTVRecommendationsAsync(progressHandler, tvShows, languageCode, scanCancellationTokenSource.Token)
                    ,
                MediaConfiguration.MediaType.movie => await TMDB.LocalCache.Instance
                    .GetMovieRecommendationsAsync(progressHandler, movies, languageCode, scanCancellationTokenSource.Token)
                    ,
                _ => throw new NotSupportedException($"media = {media} is not supported by {System.Reflection.MethodBase.GetCurrentMethod()}")
            };
        }
        catch (SourceConnectivityException ex)
        {
            Logger.Warn(ex.ErrorText());
        }
        catch (OperationCanceledException ex)
        {
            Logger.LogOperationCanceledException("Error obtaining recommendations:", ex);
        }
        catch (Exception ex)
        {
            Logger.Fatal(ex, "UNHANDLED error obtinaing recommendations");
        }

        btnRefresh.Visible = true;
        pbProgress.Visible = false;
        lblStatus.Visible = false;
        if (lvRecommendations.IsDisposed)
        {
            return;
        }
        ClearGrid();
        PopulateGrid();
    }

    private async void lvRecommendations_CellRightClick(object sender, BrightIdeasSoftware.CellRightClickEventArgs e)
    {
        if (e.Model is null)
        {
            return;
        }

        RecommendationRow lastSelected = (RecommendationRow)e.Model;

        rightClickMenu.Items.Clear();

        switch (media)
        {
            case MediaConfiguration.MediaType.movie:
                rightClickMenu.Add("Add Movie to Library", async (_, _) => await AddMovieToLibraryAsync(lastSelected.Key, lastSelected.Name));
                break;
            case MediaConfiguration.MediaType.tv:
                if (lastSelected.Series != null)
                {
                    rightClickMenu.Add("Add TV show to Library",
                        async (_, _) => await AddTvToLibraryAsync(lastSelected.Key, lastSelected.Series));
                }
                break;
        }
    }

    private async void lvRecommendations_ItemSelectionChanged(object sender, ListViewItemSelectionChangedEventArgs e)
    {
        if ((e.Item as BrightIdeasSoftware.OLVListItem)?.RowObject is not RecommendationRow rr)
        {
            return;
        }
        if (rr.Movie != null)
        {
            chrRecommendationPreview.SetHtmlBody(await rr.Movie.GetMovieHtmlOverviewAsync(rr));
        }
        else if (rr.Series != null)
        {
            chrRecommendationPreview.SetHtmlBody(await rr.Series.GetShowHtmlOverviewAsync(rr));
        }
    }
    private async void this_FormClosing(object sender, FormClosingEventArgs e)
    {
        await scanCancellationTokenSource.CancelAsync();
        if (scanTask is not null) await scanTask;

        await mDoc.MoviesAddedOrEditedAsync(true, false, false, mainUi, addedMovies, new CancellationTokenSource());
        await mDoc.TvAddedOrEditedAsync(true, false, false, mainUi, addedShows, new CancellationTokenSource());
    }

    private void btnPreferences_Click(object sender, EventArgs e)
    {
        RecommendationViewPreferences prefs = new(trendingWeight, topWeight, relatedWeight, similarWeight);
        if (prefs.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        trendingWeight = prefs.TrendingWeight;
        topWeight = prefs.TopWeight;
        relatedWeight = prefs.RelatedWeight;
        similarWeight = prefs.SimilarWeight;

        PopulateGrid();
    }

    internal async Task StartScan()
    {
        await ScanAsync();
    }
}
