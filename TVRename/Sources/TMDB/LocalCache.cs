//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//


using Humanizer;
using Newtonsoft.Json;
using Polly.Timeout;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

using TMDbLib.Client;
using TMDbLib.Objects.Exceptions;
using TMDbLib.Objects.Find;
using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;
using TMDbLib.Objects.Trending;
using TMDbLib.Objects.TvShows;
using TVRename.Forms;
using static TVRename.TMDB.API;
using Cast = TMDbLib.Objects.Movies.Cast;

namespace TVRename.TMDB;

// ReSharper disable once InconsistentNaming
public class LocalCache : MediaCache, IMovieSource, ITVSource
{
    private const string KEY = "2dcfd2d08f80439d7ef5210f217b80b4";
    private static readonly TMDbClient Client = new(KEY);
    private UpdateTimeTracker latestUpdateTime = new();

    //We are using the singleton design pattern
    //http://msdn.microsoft.com/en-au/library/ff650316.aspx

    private static volatile LocalCache? InternalInstance;
    private static readonly Lock SyncRoot = new();

    public static LocalCache Instance
    {
        get
        {
            if (InternalInstance is null)
            {
                lock (SyncRoot)
                {
                    InternalInstance ??= new LocalCache();
                }
            }

            return InternalInstance;
        }
    }
    public async Task ForgetEverythingAsync(CancellationToken token)
    {
        Movies.Clear();
        Series.Clear();
        await SaveCacheAsync(token);
        //All cachedSeries will be forgotten and will be fully refreshed, so we'll only need updates after this point
        latestUpdateTime.Reset();
        LOGGER.Info($"Forget everything, so we assume we have TMDB updates until {latestUpdateTime}");
    }

    public override int PrimaryKey(ISeriesSpecifier ss) => ss.TmdbId ?? throw new SourceConsistencyException("Missing Primary Key", TVDoc.ProviderType.TMDB);

    public override string CacheSourceName() => "TMDB";

    public async Task SetupAsync(FileInfo? loadFrom, FileInfo cache, bool showIssues, CancellationToken token)
    {
        System.Diagnostics.Debug.Assert(cache != null);
        CacheFile = cache;

        //assume that the data is up to date (this will be overridden by the value in the XML if we have a prior install)
        //If we have no prior install then the app has no shows and is by definition up-to-date
        latestUpdateTime = new UpdateTimeTracker();

        LastErrorMessage = string.Empty;

        if (loadFrom is null)
        {
            LoadOk = true;
            return;
        }

        var movieLoadTask = await CachePersistor.LoadMovieCacheAsync(loadFrom, this, token);
        var tvLoadTask = await CachePersistor.LoadTvCacheAsync(loadFrom, this, token);

        LoadOk = movieLoadTask && tvLoadTask;
    }

    public async Task<bool> ConnectAsync(bool showErrorMsgBox, CancellationToken token) => true;

    public async Task SaveCacheAsync(CancellationToken token)
    {
        await CachePersistor.SaveCacheAsync(Series, Movies, CacheFile!, latestUpdateTime.LastSuccessfulServerUpdateTimecode(), token);
    }

    /// <exception cref="SourceConsistencyException">Condition.</exception>
    /// <exception cref="MediaNotFoundException">Condition.</exception>
    public override async Task<bool> EnsureUpdatedAsync(ISeriesSpecifier s, bool bannersToo, bool showErrorMsgBox, ThreadSafeCounter counter, int totalCount, CancellationToken token)
    {
        if (s.Provider != TVDoc.ProviderType.TMDB)
        {
            throw new SourceConsistencyException($"Asked to update {s.Name} from TMDB, but the Id is not for TMDB.", TVDoc.ProviderType.TMDB);
        }
        if ((!s.TmdbId.HasValue) || s.TmdbId is -1 or 0)
        {
            throw new MediaNotFoundException(s, $"Please edit {s.Name} to ensure it has a TMDB Id, or use another source for that show.", TVDoc.ProviderType.TMDB, TVDoc.ProviderType.TMDB, s.Media);
        }

        return s.Media == MediaConfiguration.MediaType.movie
            ? await EnsureMovieUpdatedAsync(s, counter, totalCount, token)
            : await EnsureSeriesUpdatedAsync(s, counter, totalCount, token);
    }

    private async Task<bool> EnsureSeriesUpdatedAsync(ISeriesSpecifier s, ThreadSafeCounter counter, int totalCount, CancellationToken token)
    {
        if (s.TmdbId.HasValue && Series.TryGetValue(s.TmdbId.Value, out CachedSeriesInfo? si) && !si.Dirty && !si.Placeholder)
        {
            return true;
        }

        Say($"Series {s.Name} from TMDB", counter.Increment(), totalCount);
        try
        {
            CachedSeriesInfo downloadedSi = await DownloadSeriesNowAsync(s, token);

            if (downloadedSi.TmdbCode != s.TmdbId && s.TmdbId == -1)
            {
                Series.TryRemove(-1, out _);
            }

            if (downloadedSi.TmdbCode != s.TmdbId && s.TmdbId == 0)
            {
                Series.TryRemove(0, out _);
            }

            this.AddSeriesToCache(downloadedSi);
        }
        catch (SourceConnectivityException ex)
        {
            LOGGER.Warn(ex.ErrorText());
            LastErrorMessage = ex.Message;
            return false;
        }
        catch (SourceConsistencyException sce)
        {
            LOGGER.Error(sce.ErrorText());
            LastErrorMessage = sce.Message;
            return false;
        }
        catch (OperationCanceledException tce)
        {
            LOGGER.Warn($"OperationCanceledException obtaining {s.Name} from TMDB");
            LastErrorMessage = tce.Message;
            return false;
        }
        finally
        {
            SayNothing();
        }

        return true;
    }

    private async Task<bool> EnsureMovieUpdatedAsync(ISeriesSpecifier id, ThreadSafeCounter counter, int totalCount, CancellationToken cancellationToken)
    {
        if (id.TmdbId.HasValue && Movies.TryGetValue(id.TmdbId.Value, out CachedMovieInfo? movie) && !movie.Dirty && !movie.Placeholder)
        {
            return true;
        }

        Say($"Movie: {id.Name} from TMDB", counter.Increment(), totalCount);
        try
        {
            CachedMovieInfo downloadedSi = await DownloadMovieNowAsync(id, cancellationToken);

            if (downloadedSi.TmdbCode != id.TmdbId && id.TmdbId == -1)
            {
                {
                    Movies.TryRemove(-1, out _);
                }
            }

            this.AddMovieToCache(downloadedSi);
            return true;
        }
        catch (SourceConnectivityException ex)
        {
            LOGGER.Warn(ex.ErrorText());
            LastErrorMessage = ex.Message;
            return false;
        }
        catch (SourceConsistencyException sce)
        {
            LOGGER.Error(sce.ErrorText());
            LastErrorMessage = sce.Message;
            return false;
        }
        catch (OperationCanceledException sce)
        {
            LOGGER.LogOperationCanceledException("Cancellation in EnsureMovieUpdatedAsync", sce);
            LastErrorMessage = sce.Message;
            return false;
        }
        finally
        {
            SayNothing();
        }
    }

    public override async Task<bool> GetUpdatesAsync(DownloadProgressStatus? p, IEnumerable<ISeriesSpecifier> ss, bool showErrorMsgBox, CancellationToken cts)
    {
        SayNoPct("Validating TMDB cache");
        this.MarkPlaceHoldersDirty(ss);

        try
        {
            SayNoPct($"Updates list from TMDB since {latestUpdateTime.LastSuccessfulServerUpdateDateTime()}");

            long updateFromEpochTime = latestUpdateTime.LastSuccessfulServerUpdateTimecode();
            if (updateFromEpochTime == 0)
            {
                this.MarkAllDirty();
                latestUpdateTime.RegisterServerUpdate(TimeHelpers.UnixUtcNow());
                SayNoPct($"Identified all TMDB Shows({Series.Values.Count(info => (info.Dirty ||info.Placeholder) && !info.IsSearchResultOnly)}) & Movies({Movies.Values.Count(info => (info.Dirty || info.Placeholder) && !info.IsSearchResultOnly)}) need updating");
                return true;
            }

            if (updateFromEpochTime < DateTime.UtcNow.AddMonths(-2).ToUnixTime())
            {
                //it's been a long time since we last updated, so just mark everything dirty and get the latest data
                this.MarkAllDirty();
                latestUpdateTime.RegisterServerUpdate(TimeHelpers.UnixUtcNow());
                SayNoPct($"Identified all TMDB Shows({Series.Values.Count(info => (info.Dirty || info.Placeholder) && !info.IsSearchResultOnly)}) & Movies({Movies.Values.Count(info => (info.Dirty || info.Placeholder) && !info.IsSearchResultOnly)}) need updating");
                return true;
            }

            latestUpdateTime.RegisterServerUpdate(TimeHelpers.UnixUtcNow());

            DateTime updatesSince = latestUpdateTime.LastSuccessfulServerUpdateDateTime();

            ChangesResult movieChanges = await Client.GetChangesMoviesAsync(latestUpdateTime, cts);
            if (movieChanges.Truncated)
            {
                //TMDB has too many changes to list, so ask about each movie we hold
                await MarkChangedAsync(Movies.Values.Where(info => info.TmdbId.HasValue && !info.IsSearchResultOnly && !info.Dirty).ToList(), "Movie",
                    (id, ct) => Client.HasMovieChangedSinceAsync(id, updatesSince, ct), cts);
            }
            else
            {
                List<int> movieUpdates = [.. movieChanges.Items.Select(item => item.Id).Distinct()];

                SayNoPct($"Processing {movieUpdates.Count} movie updates from TMDB. From between {latestUpdateTime.LastSuccessfulServerUpdateDateTime()} and {latestUpdateTime.ProposedServerUpdateDateTime()}");

                foreach (int id in movieUpdates)
                {
                    if (cts.IsCancellationRequested) { return false; }

                    if (HasMovie(id))
                    {
                        CachedMovieInfo? x = GetMovie(id);
                        if (x is not null)
                        {
                            LOGGER.Info(
                                $"Identified that Movie with TMDB Id {id} {x.Name} should be updated.");

                            x.Dirty = true;
                        }
                    }
                }
            }
            if (cts.IsCancellationRequested) { return false; }

            SayNoPct($"Identified {Movies.Values.Count(info => (info.Dirty || info.Placeholder) && !info.IsSearchResultOnly)} TMDB Movies need updating");

            ChangesResult showChanges = await Client.GetChangesShowsAsync(latestUpdateTime, cts);
            if (showChanges.Truncated)
            {
                await MarkChangedAsync(Series.Values.Where(info => info.TmdbId.HasValue && !info.IsSearchResultOnly && !info.Dirty).ToList(), "Show",
                    (id, ct) => Client.HasShowChangedSinceAsync(id, updatesSince, ct), cts);
            }
            else
            {
                List<int> showUpdates = [.. showChanges.Items.Select(item => item.Id).Distinct()];

                SayNoPct(
                    $"Processing {showUpdates.Count} show updates from TMDB. From between {latestUpdateTime.LastSuccessfulServerUpdateDateTime()} and {latestUpdateTime.ProposedServerUpdateDateTime()}");

                foreach (int id in showUpdates)
                {
                    if (cts.IsCancellationRequested) { return false; }

                    if (HasSeries(id))
                    {
                        CachedSeriesInfo? x = GetSeries(id);
                        if (x is not null)
                        {
                            LOGGER.Info($"Identified that Show with TMDB Id {id} {x.Name} should be updated.");
                            x.Dirty = true;
                        }
                    }
                }
            }
            SayNoPct($"Identified {Series.Values.Count(info => (info.Dirty || info.Placeholder) && !info.IsSearchResultOnly)} TMDB Shows need updating");


            return !cts.IsCancellationRequested;
        }
        catch (GeneralHttpException ex)
        {
            LOGGER.Warn(ex.ErrorText());
            LastErrorMessage = ex.Message;
            return false;
        }
        catch (SourceConnectivityException ex)
        {
            LOGGER.Warn(ex.ErrorText());
            LastErrorMessage = ex.Message;
            return false;
        }
        catch (SourceConsistencyException sce)
        {
            LOGGER.Error(sce.ErrorText());
            LastErrorMessage = sce.Message;
            return false;
        }
        catch (OperationCanceledException)
        {
            LastErrorMessage = "Request to get updates Cancelled";
            LOGGER.Warn(LastErrorMessage);
            return false;
        }
        catch (TooManyCallsException)
        {
            LastErrorMessage = "Too Many Calls Made - cancelled";
            LOGGER.Warn(LastErrorMessage);
            return false;
        }
        finally
        {
            SayNothing();
        }
    }

    /// <summary>
    /// Asks TMDB about each item individually (used when the list of all changes is too big to read) and marks those that have changed as dirty.
    /// If TMDB cannot answer for an item, it is marked dirty to be safe.
    /// </summary>
    private async Task MarkChangedAsync<T>(IReadOnlyCollection<T> items, string kind, Func<int, CancellationToken, Task<bool>> hasChangedAsync, CancellationToken cts)
        where T : CachedMediaInfo
    {
        SayNoPct($"Checking {items.Count} TMDB {kind}s individually for updates");
        using SemaphoreSlim throttle = new(TVSettings.Instance.ParallelDownloads);
        int done = 0;

        await Task.WhenAll(items.Select(async item =>
        {
            await throttle.WaitAsync(cts).ConfigureAwait(false);
            try
            {
                if (cts.IsCancellationRequested) { return; }

                bool changed;
                try
                {
                    changed = await hasChangedAsync(item.TmdbId!.Value, cts).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LOGGER.Warn(ex, $"Could not check {kind} with TMDB Id {item.TmdbId} {item.Name} for changes, so it will be updated.");
                    changed = true;
                }

                if (changed)
                {
                    LOGGER.Info($"Identified that {kind} with TMDB Id {item.TmdbId} {item.Name} should be updated.");
                    item.Dirty = true;
                }

                int count = Interlocked.Increment(ref done);
                if (count % 50 == 0)
                {
                    SayNoPct($"Checked {count}/{items.Count} TMDB {kind}s for updates");
                }
            }
            finally
            {
                throttle.Release();
            }
        }));
    }

    public void UpdatesDoneOk()
    {
        // call when all downloading and updating is done.  updates local Srv_Time with the tentative
        // new_srv_time value.
        latestUpdateTime.RecordSuccessfulUpdate();
    }



    /// <exception cref="SourceConsistencyException">Condition.</exception>
    public void AddOrUpdateEpisode(Episode e)
    {
        if (!Series.TryGetValue(e.SeriesId, out CachedSeriesInfo? ser))
        {
            throw new SourceConsistencyException(
                $"Can't find the cachedSeries to add the episode to (TMDB). EpId:{e.EpisodeId} SeriesId:{e.SeriesId} {e.Name}", TVDoc.ProviderType.TMDB);
        }

        ser.AddEpisode(e);
    }

    public void LatestUpdateTimeIs(string time)
    {
        latestUpdateTime.Load(time);
        LOGGER.Info($"Loaded file with updates until {latestUpdateTime.LastSuccessfulServerUpdateDateTime()}");
    }

    public override TVDoc.ProviderType Provider() => TVDoc.ProviderType.TMDB;

    /// <exception cref="MediaNotFoundException">Condition.</exception>
    /// <exception cref="SourceConnectivityException">Condition.</exception>
    public async Task<CachedMovieInfo> GetMovieAndDownloadAsync(ISeriesSpecifier id, CancellationToken cancellationToken)
        => id.TmdbId.HasValue && HasMovie(id.TmdbId)
            ? CachedMovieData[id.TmdbId.Value]
            : await DownloadMovieNowAsync(id, cancellationToken);

    public async Task<CachedSeriesInfo> GetSeriesOrDownloadAsync(ISeriesSpecifier id, CancellationToken cancellationToken)
        => id.TmdbId.HasValue && HasSeries(id.TmdbId)
            ? CachedShowData[id.TmdbId.Value]
            : await DownloadSeriesNowAsync(id, cancellationToken);

    internal async Task<CachedMovieInfo> DownloadMovieNowAsync(ISeriesSpecifier id, CancellationToken cancellationToken) => await DownloadMovieNowAsync(id, true, cancellationToken);

    /// <exception cref="MediaNotFoundException">Condition.</exception>
    /// <exception cref="SourceConnectivityException">Condition.</exception>
    internal async Task<CachedMovieInfo> DownloadMovieNowAsync(ISeriesSpecifier id, bool saveToCache, CancellationToken cancellationToken)
    {
        string errorMessage = $"Error obtaining TMDB Movie for {id} in {id.TargetLocale.LanguageToUse(TVDoc.ProviderType.TMDB).EnglishName}:";

        return await HandleWebErrorsForAsync(async (cancellationToken) => await DownloadMovieNowInternalAsync(id, saveToCache), errorMessage, cancellationToken);
    }

    /// <exception cref="MediaNotFoundException">Condition.</exception>
    private async Task<CachedMovieInfo> DownloadMovieNowInternalAsync(ISeriesSpecifier seriesSpecifier, bool addToCache)
    {
        if (!seriesSpecifier.TmdbId.HasValue)
        {
            throw new MediaNotFoundException(seriesSpecifier, "We have no TMDBId for this movie",
            TVDoc.ProviderType.TMDB, TVDoc.ProviderType.TMDB, MediaConfiguration.MediaType.movie);
        }

        string imageLanguage = $"{seriesSpecifier.LanguageToUse().Abbreviation},null";
        Movie downloadedMovie = await Client.GetMovieAsync(seriesSpecifier.TmdbId.Value, seriesSpecifier.LanguageToUse().Abbreviation,
                imageLanguage,
                MovieMethods.ExternalIds | MovieMethods.Images | MovieMethods.AlternativeTitles |
                MovieMethods.ReleaseDates | MovieMethods.Changes | MovieMethods.Videos | MovieMethods.Credits)
            ?? throw new MediaNotFoundException(seriesSpecifier, "TMDB no longer has this movie",
            TVDoc.ProviderType.TMDB, TVDoc.ProviderType.TMDB, MediaConfiguration.MediaType.movie);

        CachedMovieInfo m = GenerateCachedMovieInfo(seriesSpecifier, downloadedMovie);

        if (addToCache)
        {
            this.AddMovieToCache(m);
        }

        return m;
    }

    private static CachedMovieInfo GenerateCachedMovieInfo(ISeriesSpecifier id, Movie downloadedMovie)
    {
        DateTime? downloadedMovieReleaseDate = TVSettings.Instance.UseGlobalReleaseDate
            ? GetEarliestReleaseDateDetail(downloadedMovie)
              ?? downloadedMovie.ReleaseDate
            : GetReleaseDateDetail(downloadedMovie, id.RegionToUse().Abbreviation)
              ?? GetReleaseDateDetail(downloadedMovie, TVSettings.Instance.TMDBRegion.Abbreviation)
              ?? downloadedMovie.ReleaseDate;

        CachedMovieInfo m = new(id.TargetLocale, TVDoc.ProviderType.TMDB)
        {
            Imdb = downloadedMovie.ExternalIds?.ImdbId,
            TmdbCode = downloadedMovie.Id,
            Name = downloadedMovie.Title ?? string.Empty,
            Runtime = downloadedMovie.Runtime?.ToString(),
            FirstAired = downloadedMovieReleaseDate,
            Genres = downloadedMovie.Genres?.Select(genre => genre.Name ?? string.Empty).ToSafeList() ?? [],
            Overview = downloadedMovie.Overview,
            Network = downloadedMovie.ProductionCompanies?.Select(y => y.Name ?? string.Empty).ToPsv(),
            Status = downloadedMovie.Status,
            ShowLanguage = downloadedMovie.OriginalLanguage,
            SiteRating = (float)downloadedMovie.VoteAverage,
            SiteRatingVotes = downloadedMovie.VoteCount,
            PosterUrl = PosterImageUrl(downloadedMovie.PosterPath),
            SrvLastUpdated = TimeHelpers.UtcNow().Date.ToUnixTime(),
            CollectionName = downloadedMovie.BelongsToCollection?.Name,
            CollectionId = downloadedMovie.BelongsToCollection?.Id,
            TagLine = downloadedMovie.Tagline,
            Popularity = downloadedMovie.Popularity,
            TwitterId = downloadedMovie.ExternalIds?.TwitterId,
            InstagramId = downloadedMovie.ExternalIds?.InstagramId,
            FacebookId = downloadedMovie.ExternalIds?.InstagramId,
            FanartUrl = OriginalImageUrl(downloadedMovie.BackdropPath),
            ContentRating = GetCertification(downloadedMovie, id.RegionToUse().Abbreviation) ??
                            GetCertification(downloadedMovie, TVSettings.Instance.TMDBRegion.Abbreviation) ??
                            GetCertification(downloadedMovie, Regions.Instance.FallbackRegion.Abbreviation) ?? string.Empty,
            OfficialUrl = downloadedMovie.Homepage,
            TrailerUrl = GetYouTubeUrl(downloadedMovie),
            WebUrl = $"https://www.themoviedb.org/movie/{downloadedMovie.Id}",
            Dirty = false,
            Country = downloadedMovie.ProductionCountries?.FirstOrDefault()?.Name,
            Placeholder = false
        };

        if (downloadedMovie.AlternativeTitles?.Titles != null)
        {
            foreach (string? s in downloadedMovie.AlternativeTitles.Titles
                         .Where(t => t.Iso_3166_1 == id.RegionToUse().Abbreviation).Select(title => title.Title))
            {
                m.AddAlias(s);
            }
        }

        if (downloadedMovie.Credits != null)
        {
            if (downloadedMovie.Credits.Cast != null)
            {
                foreach (Cast? s in downloadedMovie.Credits.Cast)
                {
                    if (s is not null && !s.Name.IsNullOrWhitespace())
                    {
                        m.AddActor(new Actor(s.Id, OriginalImageUrl(s.ProfilePath), s.Name, s.Character,
                            s.Order));
                    }
                }
            }
            if (downloadedMovie.Credits.Crew != null)
            {
                foreach (TMDbLib.Objects.General.Crew? s in downloadedMovie.Credits.Crew)
                {
                    if (s is not null && !s.Name.IsNullOrWhitespace())
                    {
                        m.AddCrew(new Crew(s.Id, OriginalImageUrl(s.ProfilePath), s.Name, s.Job, s.Department, s.CreditId));
                    }
                }
            }
        }

        AddMovieImages(downloadedMovie, m);
        return m;
    }

    private static void AddMovieImages(Movie downloadedMovie, CachedMovieInfo m)
    {
        int imageId = 1; //TODO See https://www.themoviedb.org/talk/60ba61a4cb9f4b006f30f82b for  why we need this
        if (downloadedMovie.Images?.Backdrops != null && downloadedMovie.Images.Backdrops.Count != 0)
        {
            foreach (ImageData? image in downloadedMovie.Images.Backdrops)
            {
                if (image is null)
                {
                    continue;
                }
                MovieImage newBanner = new()
                {
                    MovieId = downloadedMovie.Id,
                    MovieSource = TVDoc.ProviderType.TMDB,
                    Id = imageId++,
                    ImageUrl = OriginalImageUrl(image.FilePath),
                    ImageStyle = MediaImage.ImageType.background,
                    Rating = image.VoteAverage,
                    RatingCount = image.VoteCount,
                    LanguageCode = image.Iso_639_1
                };

                m.AddOrUpdateImage(newBanner);
            }
        }

        if (downloadedMovie.Images?.Posters != null && downloadedMovie.Images.Posters.Count != 0)
        {
            foreach (ImageData? image in downloadedMovie.Images.Posters)
            {
                if (image is null)
                {
                    continue;
                }
                MovieImage newBanner = new()
                {
                    MovieId = downloadedMovie.Id,
                    MovieSource = TVDoc.ProviderType.TMDB,
                    Id = imageId++,
                    ImageUrl = PosterImageUrl(image.FilePath),
                    ImageStyle = MediaImage.ImageType.poster,
                    Rating = image.VoteAverage,
                    RatingCount = image.VoteCount,
                    LanguageCode = image.Iso_639_1
                };

                m.AddOrUpdateImage(newBanner);
            }
        }
    }

    private static DateTime? GetReleaseDateDetail(Movie downloadedMovie, string? country)
    {
        return downloadedMovie.ReleaseDates?.Results?
            .Where(rel => rel.Iso_3166_1?.Equals(country, StringComparison.OrdinalIgnoreCase) ?? false)
            .SelectMany(rel => rel.ReleaseDates ?? [])
            .MinOrNull(d => d.ReleaseDate);
    }

    private static DateTime? GetEarliestReleaseDateDetail(Movie downloadedMovie)
    {
        return downloadedMovie.ReleaseDates?.Results?
            .SelectMany(rel => rel.ReleaseDates ?? [])?
            .MinOrNull(d => d.ReleaseDate);
    }

    /// <summary>
    /// 
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="webCall"></param>
    /// <param name="errorMessage"></param>
    /// <returns></returns>
    /// <exception cref="SourceConnectivityException"></exception>
    private async Task<T> HandleWebErrorsForAsync<T>(Func<CancellationToken, ValueTask<T>> webCall, string errorMessage, CancellationToken cancellationToken)
    {
        try
        {
            return await webCall.WithRetryAsync(3, 10.Seconds(), errorMessage, cancellationToken);
        }
        catch (JsonReaderException ioex)
        {
            LOGGER.Error($"Error {errorMessage}:", ioex);

            SayNothing();
            LastErrorMessage = ioex.Message;
            throw new SourceConnectivityException(errorMessage, ioex);
        }
        catch (System.IO.IOException ioex)
        {
            LOGGER.LogIoException($"Error {errorMessage}:", ioex);

            SayNothing();
            LastErrorMessage = ioex.LoggableDetails();
            throw new SourceConnectivityException(errorMessage, ioex);
        }
        catch (WebException ex)
        {
            LOGGER.LogWebException($"Error {errorMessage}:", ex);

            SayNothing();
            LastErrorMessage = ex.LoggableDetails();
            throw new SourceConnectivityException(errorMessage, ex);
        }
        catch (GeneralHttpException ex)
        {
            LOGGER.Warn($"Error {errorMessage}:", ex);
            SayNothing();
            LastErrorMessage = ex.Message + ex.InnerException?.Message;
            throw new SourceConnectivityException(errorMessage, ex);
        }
        catch (AggregateException ex) when (ex.InnerException is WebException wex)
        {
            LOGGER.LogWebException($"Error {errorMessage}:", wex);

            SayNothing();
            LastErrorMessage = wex.LoggableDetails();
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(errorMessage, wex);
        }
        catch (HttpRequestException ex)
        {
            LOGGER.LogHttpRequestException($"Error {errorMessage}:", ex);

            SayNothing();
            LastErrorMessage = ex.LoggableDetails();
            throw new SourceConnectivityException(errorMessage, ex);
        }
        catch (AggregateException ex) when (ex.InnerException is HttpRequestException wex)
        {
            LOGGER.LogHttpRequestException($"Error {errorMessage}:", wex);

            SayNothing();
            LastErrorMessage = wex.LoggableDetails();
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(errorMessage, wex);
        }
        catch (TimeoutRejectedException ex)
        {
            LOGGER.Warn($"Error {errorMessage}: {ex.Message}");

            SayNothing();
            LastErrorMessage = ex.Message;
            throw new SourceConnectivityException(errorMessage, ex);
        }
        catch (OperationCanceledException ex)
        {
            LOGGER.LogOperationCanceledException($"Error {errorMessage}:", ex);

            SayNothing();
            LastErrorMessage = ex.LoggableDetails();
            throw new SourceConnectivityException(errorMessage, ex);
        }
        catch (AggregateException ex) when (ex.InnerException is OperationCanceledException wex)
        {
            LOGGER.LogOperationCanceledException($"Error {errorMessage}:", wex);

            SayNothing();
            LastErrorMessage = wex.LoggableDetails();
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(errorMessage, wex);
        }
    }

    internal async Task<CachedSeriesInfo> DownloadSeriesNowAsync(ISeriesSpecifier ss, CancellationToken token) => await DownloadSeriesNowAsync(ss, true, token);

    /// <exception cref="MediaNotFoundException">Condition.</exception>
    /// <exception cref="SourceConnectivityException">Condition.</exception>
    internal async Task<CachedSeriesInfo> DownloadSeriesNowAsync(ISeriesSpecifier ss, bool saveToCache, CancellationToken token)
    {
        string errorMessage = $"Error obtaining TMDB Show for {ss} in {ss.TargetLocale.LanguageToUse(TVDoc.ProviderType.TMDB).EnglishName}:";
        return await HandleWebErrorsForAsync(async (cancellationToken) => await DownloadSeriesNowInternalAsync(ss, saveToCache), errorMessage, token);
    }

    /// <exception cref="MediaNotFoundException">Condition.</exception>
    private async Task<CachedSeriesInfo> DownloadSeriesNowInternalAsync(ISeriesSpecifier seriesSpecifier, bool save)
    {
        int id = seriesSpecifier.TmdbId.HasValue && seriesSpecifier.TmdbId > 0
            ? seriesSpecifier.TmdbId.Value
            : await GetSeriesIdFromOtherCodesAsync(seriesSpecifier) ?? 0;

        string imageLanguage = $"{seriesSpecifier.LanguageToUse().Abbreviation},null";

        TvShow downloadedSeries = await Client.GetTvShowAsync(id,
                                          TvShowMethods.ExternalIds | TvShowMethods.Images |
                                          TvShowMethods.AlternativeTitles |
                                          TvShowMethods.ContentRatings | TvShowMethods.Changes | TvShowMethods.Videos |
                                          TvShowMethods.Credits, seriesSpecifier.LanguageToUse().Abbreviation,
                                          imageLanguage)
                                  ?? throw new MediaNotFoundException(seriesSpecifier, "TMDB no longer has this tv show",
                                      TVDoc.ProviderType.TMDB, TVDoc.ProviderType.TMDB, MediaConfiguration.MediaType.tv);

        CachedSeriesInfo m = await GenerateTvShowAsync(seriesSpecifier, downloadedSeries);
        // The download already has the network logos, so the Guide and Information pages need not ask again
        ShowNetworkLogos[downloadedSeries.Id] = NetworkLogosByName(downloadedSeries);

        if (save)
        {
            this.AddSeriesToCache(m);
        }

        return m;
    }

    private static async Task<CachedSeriesInfo> GenerateTvShowAsync(ISeriesSpecifier ss, TvShow downloadedSeries)
    {
        ArgumentNullException.ThrowIfNull(ss);
        ArgumentNullException.ThrowIfNull(downloadedSeries);

        CachedSeriesInfo m = new(ss.TargetLocale, TVDoc.ProviderType.TMDB)
        {
            Imdb = downloadedSeries.ExternalIds?.ImdbId,
            TmdbCode = downloadedSeries.Id,
            TvdbCode = downloadedSeries.ExternalIds?.TvdbId ?? ss.TvdbId,
            TvMazeCode = null,
            Name = downloadedSeries.Name ?? "No name provided",
            Runtime = DecodeAverage(downloadedSeries.EpisodeRunTime),
            FirstAired = downloadedSeries.FirstAirDate,
            Genres = downloadedSeries.Genres?.Select(genre => genre.Name ?? string.Empty).ToSafeList() ?? [],
            Overview = downloadedSeries.Overview,
            Network = downloadedSeries.Networks?.Select(n => n.Name ?? string.Empty)?.ToPsv() ?? string.Empty,
            Status = MapStatus(downloadedSeries.Status),
            ShowLanguage = downloadedSeries.OriginalLanguage,
            SiteRating = (float)downloadedSeries.VoteAverage,
            SiteRatingVotes = downloadedSeries.VoteCount,
            PosterUrl = PosterImageUrl(downloadedSeries.PosterPath),
            SrvLastUpdated = TimeHelpers.UtcNow().Date.ToUnixTime(),
            TagLine = downloadedSeries.Tagline,
            TwitterId = downloadedSeries.ExternalIds?.TwitterId,
            InstagramId = downloadedSeries.ExternalIds?.InstagramId,
            FacebookId = downloadedSeries.ExternalIds?.FacebookId,
            FanartUrl = OriginalImageUrl(downloadedSeries.BackdropPath),
            ContentRating =
                GetCertification(downloadedSeries, ss.TargetLocale.RegionToUse(TVDoc.ProviderType.TMDB).Abbreviation) ??
                GetCertification(downloadedSeries, TVSettings.Instance.TMDBRegion.Abbreviation) ??
                GetCertification(downloadedSeries, Regions.Instance.FallbackRegion.Abbreviation) ?? string.Empty,
            OfficialUrl = downloadedSeries.Homepage,
            SeriesType = downloadedSeries.Type,
            SeasonOrderType = ss.SeasonOrder,
            TrailerUrl = GetYouTubeUrl(downloadedSeries),
            WebUrl = $"https://www.themoviedb.org/tv/{downloadedSeries.Id}",
            Popularity = downloadedSeries.Popularity,
            Country = downloadedSeries.OriginCountry?.FirstOrDefault(),
            Dirty = false,
            Placeholder = false
        };

        foreach (string? s in downloadedSeries.AlternativeTitles?.Results?.Select(title => title.Title) ?? [])
        {
            m.AddAlias(s);
        }

        foreach (TMDbLib.Objects.TvShows.Cast? s in downloadedSeries.Credits?.Cast ?? [])
        {
            m.AddActor(new Actor(s.Id, OriginalImageUrl(s.ProfilePath), s.Name ?? "No Name", s.Character, s.Order));
        }

        foreach (TMDbLib.Objects.General.Crew? s in downloadedSeries.Credits?.Crew ?? [])
        {
            m.AddCrew(new Crew(s.Id, OriginalImageUrl(s.ProfilePath), s.Name ?? "No Name", s.Job, s.Department, s.CreditId));
        }

        AddShowImages(downloadedSeries, m);
        await AddSeasonsAsync(ss, downloadedSeries, m);
        return m;
    }

    private static string? DecodeAverage(List<int>? times) =>
        times != null && times.Count != 0
            ? times.Average().ToString("F0", System.Globalization.CultureInfo.CurrentCulture)
            : null;

    /// <exception cref="GeneralHttpException">Condition.</exception>
    private static async Task AddSeasonsAsync(ISeriesSpecifier ss, TvShow downloadedSeries, CachedSeriesInfo m)
    {
        ArgumentNullException.ThrowIfNull(downloadedSeries);

        if (downloadedSeries.Seasons is null)
        {
            LOGGER.Warn($"TMDB returned no season data for {downloadedSeries.Name}");
            return;
        }

        foreach (SearchTvSeason searchSeason in downloadedSeries.Seasons)
        {
            int snum = searchSeason.SeasonNumber;
            TvSeason? downloadedSeason = await Client.GetTvSeasonAsync(downloadedSeries.Id, snum, TvSeasonMethods.Images,
                ss.LanguageToUse().Abbreviation);

            string seasonUrl = m.WebUrl.HasValue()
                ? m.WebUrl + $"/season/{snum}"
                : string.Empty;

            if (downloadedSeason is null)
            {
                LOGGER.Warn($"TMDB returned no season data for {downloadedSeries.Name} season {snum}");
                continue;
            }
            Season newSeason = new(downloadedSeason.Id ?? 0, snum, downloadedSeason.Name, downloadedSeason.Overview,
                seasonUrl, downloadedSeason.PosterPath, downloadedSeries.Id);

            m.AddSeason(newSeason);

            foreach (TvSeasonEpisode? downloadedEpisode in downloadedSeason.Episodes ?? [])
            {
                if (downloadedEpisode is null)
                {
                    LOGGER.Warn($"TMDB returned a null episode for {downloadedSeries.Name} season {snum}");
                    continue;
                }

                Episode newEpisode = new(downloadedSeries.Id, m)
                {
                    Name = downloadedEpisode.Name ?? "No Episode Name Provided",
                    Overview = downloadedEpisode.Overview,
                    FirstAired = downloadedEpisode.AirDate,
                    AiredEpNum = (int)downloadedEpisode.EpisodeNumber,
                    AiredSeasonNumber = downloadedEpisode.SeasonNumber,
                    ProductionCode = downloadedEpisode.ProductionCode,
                    EpisodeId = downloadedEpisode.Id,
                    LinkUrl = $"https://www.themoviedb.org/tv/{downloadedSeries.Id}/season/{searchSeason.SeasonNumber}/episode/{downloadedEpisode.EpisodeNumber}",
                    SiteRatingCount = downloadedEpisode.VoteCount,
                    EpisodeRating =
                        downloadedEpisode.VoteAverage.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    SeasonId = newSeason.SeasonId,
                    Filename = OriginalImageUrl(downloadedEpisode.StillPath),
                    EpisodeDirector = downloadedEpisode.Crew?
                        .Where(x => x.Department == "Directing" && x.Job == "Director").Select(crew => crew.Name)
                        .ToPsv(),
                    EpisodeGuestStars = downloadedEpisode?.GuestStars?.Select(c => c.Name).ToPsv(),
                    Writer = downloadedEpisode?.Crew?
                        .Where(x => x.Department == "Writing").Select(crew => crew.Name)
                        .ToPsv(),
                    SrvLastUpdated = TimeHelpers.UtcNow().Date.ToUnixTime()
                };

                m.AddEpisode(newEpisode);
            }

            if (downloadedSeason?.Images?.Posters != null && downloadedSeason.Images.Posters.Count != 0)
            {
                int imageId = snum * 1000;
                foreach (ImageData? image in downloadedSeason.Images.Posters)
                {
                    ShowImage newBanner = new()
                    {
                        Id = imageId++,
                        ImageUrl = OriginalImageUrl(image.FilePath),
                        ImageStyle = MediaImage.ImageType.poster,
                        Subject = MediaImage.ImageSubject.season,
                        SeasonNumber = snum,
                        Rating = image.VoteAverage,
                        RatingCount = image.VoteCount,
                        SeasonId = downloadedSeason.Id ?? 0,
                        LanguageCode = image.Iso_639_1,
                        SeriesSource = TVDoc.ProviderType.TMDB,
                    };

                    m.AddOrUpdateImage(newBanner);
                }
            }
        }
    }

    private static void AddShowImages(TvShow downloadedSeries, CachedSeriesInfo m)
    {
        int imageId = 1; //TODO See https://www.themoviedb.org/talk/60ba61a4cb9f4b006f30f82b for  why we need this

        if ((downloadedSeries.Images?.Backdrops?.Count ?? 0) != 0)
        {
            foreach (ImageData? image in downloadedSeries.Images!.Backdrops!)
            {
                ShowImage newBanner = new()
                {
                    SeriesSource = TVDoc.ProviderType.TMDB,
                    Id = imageId++,
                    ImageUrl = OriginalImageUrl(image.FilePath),
                    ImageStyle = MediaImage.ImageType.background,
                    Subject = MediaImage.ImageSubject.show,
                    Rating = image.VoteAverage,
                    RatingCount = image.VoteCount,
                    LanguageCode = image.Iso_639_1
                };

                m.AddOrUpdateImage(newBanner);
            }
        }

        if ((downloadedSeries.Images?.Posters?.Count ?? 0) != 0)
        {
            foreach (ImageData? image in downloadedSeries.Images!.Posters!)
            {
                ShowImage newBanner = new()
                {
                    SeriesSource = TVDoc.ProviderType.TMDB,
                    Id = imageId++,
                    ImageUrl = PosterImageUrl(image.FilePath),
                    ImageStyle = MediaImage.ImageType.poster,
                    Subject = MediaImage.ImageSubject.show,
                    Rating = image.VoteAverage,
                    RatingCount = image.VoteCount,
                    LanguageCode = image.Iso_639_1
                };

                m.AddOrUpdateImage(newBanner);
            }
        }
    }

    private static string MapStatus(string? s)
    {
        if (s is null)
        {
            return string.Empty;
        }
        if (s == "Returning Series")
        {
            return "Continuing";
        }

        return s;
    }

    /// <exception cref="GeneralHttpException">Condition.</exception>
    private static async Task<int?> GetSeriesIdFromOtherCodesAsync(ISeriesSpecifier ss)
    {
        if (ss.ImdbCode.HasValue())
        {
            FindContainer? x = await Client.FindAsync(FindExternalSource.Imdb, ss.ImdbCode);

            if (ss.Media == MediaConfiguration.MediaType.tv)
            {
                foreach (SearchTv? show in x?.TvResults ?? [])
                {
                    return show.Id;
                }
            }
            else if (ss.Media == MediaConfiguration.MediaType.movie)
            {
                foreach (SearchMovie? show in x?.MovieResults ?? [])
                {
                    return show.Id;
                }
            }
        }

        if (ss.TvdbId.HasValue && ss.TvdbId > 0)
        {
            FindContainer? x = await Client.FindAsync(FindExternalSource.TvDb, ss.TvdbId.Value.ToString());

            if (ss.Media == MediaConfiguration.MediaType.tv)
            {
                foreach (SearchTv? show in x?.TvResults ?? [])
                {
                    return show.Id;
                }
            }
            else if (ss.Media == MediaConfiguration.MediaType.movie)
            {
                foreach (SearchMovie? show in x?.MovieResults ?? [])
                {
                    return show.Id;
                }
            }
        }

        return null;
    }

    private static string GetYouTubeUrl(Movie downloadedMovie)
        => GetYouTubeUrl(downloadedMovie.Videos);

    private static string GetYouTubeUrl(TvShow downloadedShow)
        => GetYouTubeUrl(downloadedShow.Videos);

    private static string GetYouTubeUrl(ResultContainer<Video>? downloadedVideos)
    {
        string? yid = downloadedVideos?.Results?.Where(video => video.Type == "Trailer" && video.Site == "YouTube")
            .OrderByDescending(v => v.Size).Select(video => video.Key).FirstOrDefault();

        return yid.HasValue() ? $"https://www.youtube.com/watch?v={yid}" : string.Empty;
    }

    private static string? GetCertification(Movie downloadedMovie, string country)
    {
        return downloadedMovie.ReleaseDates?.Results?
            .Where(rel => rel.Iso_3166_1 == country)
            .Select(rel => rel.ReleaseDates?.First().Certification)
            .FirstOrDefault();
    }

    private static string? GetCertification(TvShow downloadedShow, string country)
    {
        return downloadedShow.ContentRatings?.Results?
            .Where(rel => rel.Iso_3166_1 == country)
            .Select(rel => rel.Rating)
            .FirstOrDefault();
    }

    /// <exception cref="SourceConnectivityException">Condition.</exception>
    /// <exception cref="GeneralHttpException">Condition.</exception>
    public override async Task SearchAsync(string text, bool showErrorMsgBox, MediaConfiguration.MediaType type,
        Locale locale, CancellationToken token)
    {
        if (text.IsNumeric())
        {
            if (int.TryParse(text, out int tmdbTextAsInt))
            {
                SearchSpecifier ss = new(null, null, tmdbTextAsInt, locale, text,
                    TVDoc.ProviderType.TMDB, null, type);
                try
                {
                    switch (type)
                    {
                        case MediaConfiguration.MediaType.tv:
                            await DownloadSeriesNowAsync(ss, token);
                            break;

                        case MediaConfiguration.MediaType.movie:
                            await DownloadMovieNowAsync(ss, token);
                            break;
                    }
                }
                catch (MediaNotFoundException)
                {
                    //not really an issue so we can continue
                }
            }
        }

        await HandleWebErrorsForAsync(async (cancellationToken) => await SearchInternalAsync(text, type, locale), "Error searching on TMDB:", token);
    }

    /// <exception cref="GeneralHttpException">Condition.</exception>
    /// <exception cref="AggregateException"></exception>
    private async Task<bool> SearchInternalAsync(string s, MediaConfiguration.MediaType mediaType, Locale locale1)
    {
        if (mediaType == MediaConfiguration.MediaType.movie)
        {
            SearchContainer<SearchMovie>? results = await Client
                .SearchMovieAsync(s, locale1.LanguageToUse(TVDoc.ProviderType.TMDB).Abbreviation);

            if (results == null || results?.Results == null)
            {
                LOGGER.Warn($"TMDB returned no results for movie {s}");
                return false;
            }

            LOGGER.Info(
                $"Got {results.Results.Count:N0} of {results?.TotalResults:N0} results searching for {s}");

            foreach (SearchMovie result in results!.Results)
            {
                CachedMovieInfo filedResult = File(result);
                LOGGER.Info($"   Movie: {filedResult.Name}:{filedResult.Id()}   {filedResult.Popularity}");
            }
        }
        else
        {
            SearchContainer<SearchTv>? results = await Client.SearchTvShowAsync(s);

            if (results == null || results?.Results == null)
            {
                LOGGER.Warn($"TMDB returned no results for tv show {s}");
                return false;
            }

            LOGGER.Info(
                $"Got {results.Results.Count:N0} of {results.TotalResults:N0} results searching for {s}");

            foreach (SearchTv result in results.Results)
            {
                CachedSeriesInfo filedResult = File(result);
                LOGGER.Info($"   TV Show: {filedResult.Name}:{filedResult.Id()}   {filedResult.Popularity}");
            }
        }

        return true;
    }

    private CachedSeriesInfo File(SearchTv result)
    {
        CachedSeriesInfo m = new(new Locale(), TVDoc.ProviderType.TMDB)
        {
            TmdbCode = result.Id,
            Name = result.Name ?? "No Name Provided",
            FirstAired = result.FirstAirDate,
            Overview = result.Overview,
            ShowLanguage = result.OriginalLanguage,
            SiteRating = (float)result.VoteAverage,
            SiteRatingVotes = result.VoteCount,
            PosterUrl = PosterImageUrl(result.PosterPath),
            SeasonOrderType = ProcessedSeason.SeasonType.aired,
            Popularity = result.Popularity,
            IsSearchResultOnly = true,
            Dirty = false,
            SrvLastUpdated = TimeHelpers.UtcNow().Date.ToUnixTime(),
            FanartUrl = OriginalImageUrl(result.BackdropPath),
            Country = result.OriginCountry?.FirstOrDefault(),
            Placeholder = false
        };

        this.AddSeriesToCache(m);
        return m;
    }

    private CachedMovieInfo File(SearchMovie result)
    {
        CachedMovieInfo m = new(new Locale(), TVDoc.ProviderType.TMDB)
        {
            TmdbCode = result.Id,
            Name = result.Title ?? "No Title Provided",
            FirstAired = result.ReleaseDate,
            Overview = result.Overview,
            ShowLanguage = result.OriginalLanguage,
            SiteRating = (float)result.VoteAverage,
            SiteRatingVotes = result.VoteCount,
            PosterUrl = PosterImageUrl(result.PosterPath),
            Popularity = result.Popularity,
            FanartUrl = OriginalImageUrl(result.BackdropPath),
            IsSearchResultOnly = true,
            Dirty = false,
            Placeholder = false
        };
        this.AddMovieToCache(m);
        return m;
    }

    // ReSharper disable once StringLiteralTypo
    private static string? PosterImageUrl(string? source) => ImageUrl(source, "w600_and_h900_bestv2");

    private static string? OriginalImageUrl(string? source) => ImageUrl(source, "original");

    private static string? ImageUrl(string? source, string type)
    {
        if (source.HasValue())
        {
            return "https://image.tmdb.org/t/p/" + type + source;
        }

        return null;
    }

    // Network logos by the network's name as TVR has it ("ABC (US)" and "ABC (AU)" are kept apart), found once a session.
    // The browser keeps the pictures in its own cache
    private static readonly ConcurrentDictionary<string, string> NetworkLogos = new();

    // Each TMDB show's networks by TMDB's names (empty where it has no logo), so a show is only asked about once a session
    private static readonly ConcurrentDictionary<int, Dictionary<string, string>> ShowNetworkLogos = new();

    // The logo for one of a show's networks, or null if TMDB has none, can't be reached or we are offline.
    // onlyNetwork: it is the only network TVR has for the show
    internal static async Task<string?> GetNetworkLogoAsync(int? tmdbId, string network, bool onlyNetwork, CancellationToken token)
    {
        if (tmdbId is > 0 && !ShowNetworkLogos.ContainsKey(tmdbId.Value) && !TVSettings.Instance.OfflineMode)
        {
            Dictionary<string, string>? logos = await DownloadNetworkLogosAsync(tmdbId.Value, token);
            if (logos is not null)
            {
                ShowNetworkLogos.TryAdd(tmdbId.Value, logos);
            }
        }

        // Only a name TMDB matched is shared; a guess (a renamed network, or a show TMDB doesn't know) is not passed on
        string? logo = KnownNetworkLogo(network, tmdbId, onlyNetwork);
        if (logo.HasValue() && tmdbId is > 0 && logo == KnownNetworkLogo(network, tmdbId, false))
        {
            NetworkLogos.TryAdd(network, logo);
        }
        return logo;
    }

    // Only what has already been found under this exact name, so it never waits for TMDB
    internal static string? KnownNetworkLogo(string? network) =>
        network.HasValue() && NetworkLogos.TryGetValue(network, out string? logo) ? logo : null;

    // A show TMDB knows goes by its own networks, so two that TVmaze both calls "ABC" stay apart.
    // A show it doesn't know can borrow a logo found under a similar name ("ABC" for "ABC (US)") if only one is known
    internal static string? KnownNetworkLogo(string? network, int? tmdbId, bool onlyNetwork)
    {
        if (!network.HasValue())
        {
            return null;
        }

        // A lookup that failed leaves the show's list empty; it can still use what other shows found under this name
        if (tmdbId is > 0 && ShowNetworkLogos.TryGetValue(tmdbId.Value, out Dictionary<string, string>? own) && own.Count > 0)
        {
            return MatchNetwork(own, network, onlyNetwork);
        }

        string? logo = KnownNetworkLogo(network);
        if (logo.HasValue() || tmdbId is > 0)
        {
            return logo;
        }

        List<string> similar = [.. LooseMatches(NetworkLogos, network).Distinct()];
        return similar.Count == 1 ? similar[0] : null;
    }

    // The exact name first, then a loose match; only within one show's own networks, so it can't pick up another country's.
    // When TVR and TMDB each have just the one network it is the same one, even if renamed since (TheTVDB still says "ReelzChannel")
    private static string? MatchNetwork(Dictionary<string, string> logos, string network, bool onlyNetwork)
    {
        string? logo = logos.TryGetValue(network, out string? exact) ? exact : LooseMatches(logos, network).FirstOrDefault(url => url.HasValue());
        if (!logo.HasValue() && onlyNetwork && logos.Count == 1)
        {
            logo = logos.Values.First();
        }
        return logo.HasValue() ? logo : null;
    }

    // "ABC (US)" matches "ABC" and "Apple TV" matches "Apple TV+", but "ABC (US)" never matches "ABC (AU)"
    private static IEnumerable<string> LooseMatches(IEnumerable<KeyValuePair<string, string>> logos, string network)
    {
        string key = NetworkKey(network);
        string country = NetworkCountry(network);
        return key.HasValue()
            ? logos.Where(kvp => NetworkKey(kvp.Key) == key && SameCountry(NetworkCountry(kvp.Key), country)).Select(kvp => kvp.Value)
            : [];
    }

    private static bool SameCountry(string a, string b) => a.Length == 0 || b.Length == 0 || a == b;

    private static string NetworkKey(string name) =>
        new([.. Regex.Replace(name, @"\([^)]*\)", string.Empty, RegexOptions.None, TimeSpan.FromSeconds(1)).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    // What is in brackets, such as "us" for "ABC (US)"
    private static string NetworkCountry(string name) =>
        Regex.Match(name, @"\(([^)]*)\)", RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value.Trim().ToLowerInvariant();

    private static Dictionary<string, string> NetworkLogosByName(TvShow? show) =>
        (show?.Networks ?? [])
            .Where(network => network.Name.HasValue())
            .DistinctBy(network => network.Name)
            .ToDictionary(network => network.Name ?? string.Empty, network => ImageUrl(network.LogoPath, "w154") ?? string.Empty);

    // By TMDB's network name; a failed lookup counts as none for the session, a cancelled one is asked again next time
    private static async Task<Dictionary<string, string>?> DownloadNetworkLogosAsync(int tmdbId, CancellationToken token)
    {
        try
        {
            TvShow? show = await Client.GetTvShowAsync(tmdbId, cancellationToken: token);
            return NetworkLogosByName(show);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is APIException or HttpRequestException or JsonException or OperationCanceledException or UnauthorizedAccessException)
        {
            LOGGER.Debug(ex, $"Could not get the network logos for TMDB show {tmdbId}");
            return [];
        }
    }

    /// <exception cref="GeneralHttpException">Condition.</exception>
    /// <exception cref="SourceConnectivityException">Condition.</exception>
    /// <exception cref="AggregateException"></exception>
    /// <exception cref="MediaNotFoundException">Condition.</exception>
    public async Task<CachedMovieInfo?> LookupMovieByImdbAsync(string imdbToTest, Locale locale, CancellationToken cancellationToken)
    {
        FindContainer? results = await Client.FindAsync(FindExternalSource.Imdb, imdbToTest, cancellationToken);

        if (results?.MovieResults == null)
        {
            return null;
        }

        LOGGER.Info($"Got {results?.MovieResults?.Count:N0} results searching for {imdbToTest}");
        foreach (SearchMovie result in results!.MovieResults ?? [])
        {
            SearchSpecifier ss = new(result.Id, locale, TVDoc.ProviderType.TMDB, MediaConfiguration.MediaType.movie);
            await DownloadMovieNowAsync(ss, cancellationToken);
        }

        if (results.MovieResults!.Count == 0)
        {
            return null;
        }

        if (results.MovieResults!.Count == 1)
        {
            {
                return Movies[results.MovieResults.First().Id];
            }
        }
        return null;
    }

    internal async Task<CachedSeriesInfo?> LookupTVShowByImdbAsync(string imdbToTest, Locale locale, CancellationToken token)
    {
        FindContainer? results = await Client.FindAsync(FindExternalSource.Imdb, imdbToTest, token);

        if (results?.TvResults == null)
        {
            return null;
        }

        LOGGER.Info($"Got {results?.TvResults?.Count:N0} results searching for {imdbToTest}");
        foreach (SearchTv result in results!.TvResults ?? [])
        {
            SearchSpecifier ss = new(result.Id, locale, TVDoc.ProviderType.TMDB, MediaConfiguration.MediaType.tv);
            await DownloadSeriesNowAsync(ss, token);
        }

        if (results.TvResults!.Count == 0)
        {
            return null;
        }

        if (results.TvResults!.Count == 1)
        {
            {
                return Series[results.TvResults.First().Id];
            }
        }
        return null;
    }

    private static async Task<int?> LookupTmdbIdByImdbAsync(string imdbToTest)
    {
        FindContainer? results = await Client.FindAsync(FindExternalSource.Imdb, imdbToTest);

        if (results?.TvResults == null)
        {
            return null;
        }

        if (results.TvResults.Count == 0)
        {
            return null;
        }

        LOGGER.Info($"Got {results.TvResults.Count:N0} results searching for {imdbToTest}");

        if (results.TvResults.Count == 1)
        {
            return results.TvResults.First().Id;
        }

        return null;
    }

    public async Task<Dictionary<int, CachedMovieInfo>> GetMovieIdsFromCollectionAsync(int collectionId, string languageCode)
    {
        Dictionary<int, CachedMovieInfo> returnValue = [];
        TMDbLib.Objects.Collections.Collection? collection = await Client.GetCollectionAsync(collectionId, languageCode, languageCode);
        if (collection == null)
        {
            return returnValue;
        }

        foreach (SearchMovie? m in collection.Parts ?? [])
        {
            int id = m.Id;
            CachedMovieInfo info = File(m);
            returnValue.Add(id, info);
        }

        return returnValue;
    }

    /// <exception cref="SourceConnectivityException">Condition.</exception>
    /// <exception cref="GeneralHttpException">Condition.</exception>
    public async Task<CachedMovieInfo?> LookupMovieByTvdbAsync(int tvdbId, Locale locale, CancellationToken cancellationToken)
    {
        try
        {
            FindContainer? results = await Client.FindAsync(FindExternalSource.TvDb, tvdbId.ToString(), cancellationToken);
            LOGGER.Info($"Got {results?.MovieResults?.Count:N0} results searching for {tvdbId}");
            foreach (SearchMovie result in results?.MovieResults ?? [])
            {
                SearchSpecifier ss = new(result.Id, locale, TVDoc.ProviderType.TMDB, MediaConfiguration.MediaType.movie);
                try
                {
                    await DownloadMovieNowAsync(ss, cancellationToken);
                }
                catch (MediaNotFoundException ex)
                {
                    // Don't worry as others can be loaded
                    LOGGER.Error(ex);
                }
            }

            int numMovies = results?.MovieResults?.Count ?? 0;
            if (numMovies == 0)
            {
                return null;
            }

            if (numMovies == 1)
            {
                {
                    return Movies[results!.MovieResults!.First().Id];
                }
            }
        }
        catch (AggregateException ex)
        {
            LOGGER.Error(ex);
            return null;
        }

        return null;
    }

    internal async Task<IEnumerable<CachedSeriesInfo>> ServerTvAccuracyCheckAsync(CancellationToken token)
    {
        TmdbAccuracyCheck check = new(this);

        SayNoPct($"TMDB Accuracy Check (TV) running for {FullShows().Count} shows.");

        try
        {
            await Parallel.ForEachAsync(
                FullShows(),
                new ParallelOptions { MaxDegreeOfParallelism = TVSettings.Instance.ParallelDownloads, CancellationToken = token },
                async (si, token) =>
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }
                Thread.CurrentThread.Name ??= $"TMDB Consistency Check: {si.Name}"; // Can only set it once
                await check.ServerAccuracyCheckAsync(si, token);
            });
        }
        catch (OperationCanceledException ex)
        {
            LOGGER.Warn(ex);
        }
        catch (AggregateException ex)
        {
            LOGGER.Error(ex);
        }

        foreach (string issue in check.Issues)
        {
            LOGGER.Warn(issue);
        }

        SayNothing();
        return check.ShowsToUpdate;
    }
    internal async Task<IEnumerable<CachedMovieInfo>> ServerMovieAccuracyCheckAsync(CancellationToken token)
    {
        TmdbAccuracyCheck check = new(this);

        SayNoPct($"TMDB Accuracy Check (Movies) running {FullMovies().Count} shows.");

        try
        {
            await Parallel.ForEachAsync(
                FullMovies(),
                new ParallelOptions { MaxDegreeOfParallelism = TVSettings.Instance.ParallelDownloads, CancellationToken = token },
                async (si, token) =>
                {
                    Thread.CurrentThread.Name ??= $"TMDB Consistency Check: {si.Name}"; // Can only set it once
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                    await check.ServerAccuracyCheckAsync(si, token);
                });
        }
        catch (OperationCanceledException ex)
        {
            LOGGER.Warn(ex);
        }
        catch (AggregateException ex)
        {
            LOGGER.Error(ex);
        }

        foreach (string issue in check.Issues)
        {
            LOGGER.Warn(issue);
        }

        SayNothing();
        return check.MoviesToUpdate;
    }

    /// <exception cref="SourceConnectivityException">Condition.</exception>
    /// <exception cref="GeneralHttpException">Condition.</exception>
    public async Task<Recomendations> GetTVRecommendationsAsync(IProgress<ProgressReport> sender, IEnumerable<ShowConfiguration> shows, string languageCode, CancellationToken token)
    {
        int total = shows.Count();
        ThreadSafeCounter current = new();

        try
        {
            Recomendations returnValue = await GetTrendingAsync(languageCode, token).ConfigureAwait(false);

            // Configure throttling to avoid getting blocked by the host server
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = 12, // Limit to 12 concurrent downloads at a time
                CancellationToken = token
            };

            await Parallel.ForEachAsync(shows, options, async (arg, cancellationToken) =>
            {
                string errorMessage = $"Error obtaining TMDB Recommendations for {arg.Name}:";
                try
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    await AddRecommendationsFromASync(arg, returnValue, languageCode, cancellationToken);

                    sender.Report(new ProgressReport()
                    {
                        ProgressPercentage = 100 * current.Increment() / total,
                        UpdateText = arg.CachedShow?.Name ?? string.Empty
                    });
                }
                catch (AggregateException aex) when (aex.InnerException is HttpRequestException ex)
                {
                    LOGGER.LogHttpRequestException(errorMessage, ex);
                    SayNothing();
                    LastErrorMessage = ex.LoggableDetails();
                    // ReSharper disable once ThrowFromCatchWithNoInnerException
                    throw new SourceConnectivityException(errorMessage, ex);
                }
                catch (OperationCanceledException ex)
                {
                    SayNothing();
                    LastErrorMessage = ex.Message;
                }
                catch (Exception e)
                {
                    LOGGER.Error(e, errorMessage);
                    SayNothing();
                    LastErrorMessage = e.Message;
                    throw new SourceConnectivityException(errorMessage, e);
                }
            }).ConfigureAwait(false);

            return returnValue;
        }
        catch (OperationCanceledException ex)
        {
            SayNothing();
            LastErrorMessage = ex.Message;
            throw new SourceConnectivityException("TMDB Recommendations task was cancelled.");
        }
    }

    /// <exception cref="GeneralHttpException">Condition.</exception>
    private async Task<Recomendations> GetTrendingAsync(string languageCode, CancellationToken token)
    {
        Task<SearchContainer<SearchTv>?> topRated = Client.GetTvShowTopRatedAsync(language: languageCode, cancellationToken: token);
        Task<SearchContainer<SearchTv>?> trending = Client.GetTrendingTvAsync(TimeWindow.Week, cancellationToken: token);
        Recomendations returnValue = new();

        await topRated.ConfigureAwait(false);
        foreach (SearchTv? top in (await topRated)?.Results ?? [])
        {
            File(top);
            returnValue.AddTopRated(top.Id);
        }

        await trending.ConfigureAwait(false);
        foreach (SearchTv? top in (await trending)?.Results ?? [])
        {
            File(top);
            returnValue.AddTrending(top.Id);
        }

        return returnValue;
    }

    /// <exception cref="GeneralHttpException">Condition.</exception>
    private async Task AddRecommendationsFromASync(ShowConfiguration arg, Recomendations returnValue, string languageCode, CancellationToken token)
    {
        if (arg.TmdbCode == 0 || arg.TmdbCode is null)
        {
            string? imdb = arg.CachedShow?.Imdb;
            if (!imdb.HasValue())
            {
                return;
            }

            int? tmdbCode = await LookupTmdbIdByImdbAsync(imdb);
            if (!tmdbCode.HasValue)
            {
                return;
            }

            arg.TmdbCode = tmdbCode.Value;
        }

        Task<SearchContainer<SearchTv>?> related = Client.GetTvShowRecommendationsAsync(arg.TmdbCode.Value, languageCode, 0, token);
        Task<SearchContainer<SearchTv>?> similar = Client.GetTvShowSimilarAsync(arg.TmdbCode.Value, languageCode, 0, token);

        await Task.WhenAll(related, similar);
        SearchContainer<SearchTv>? relatedResult = await related;
        SearchContainer<SearchTv>? similarR = await similar;

        if (relatedResult != null)
        {
            foreach (SearchTv? s in relatedResult.Results ?? [])
            {
                File(s);
                returnValue.AddRelated(s.Id, arg);
            }
        }

        if (similarR != null)
        {
            foreach (SearchTv? s in similarR.Results ?? [])
            {
                File(s);
                returnValue.AddSimilar(s.Id, arg);
            }
        }
    }

    /// <exception cref="SourceConnectivityException">Condition.</exception>
    /// <exception cref="GeneralHttpException">Condition.</exception>
    public async Task<Recomendations> GetMovieRecommendationsAsync(IProgress<ProgressReport> sender, IEnumerable<MovieConfiguration> movies, string languageCode, CancellationToken token)
    {
        int total = movies.Count();
        ThreadSafeCounter current = new();
        Recomendations returnValue = new();

        Task<SearchContainer<SearchMovie>?> topRated = Client.GetMovieTopRatedListAsync(languageCode,0,null,token);
        Task<SearchContainer<SearchMovie>?> trending = Client.GetTrendingMoviesAsync(TimeWindow.Week,0,null,token);

        var topR = await topRated.ConfigureAwait(false);
        var trend = await trending.ConfigureAwait(false);

        if (topR?.Results is not null)
        {
            foreach (SearchMovie? top in topR.Results)
            {
                File(top);
                returnValue.AddTopRated(top.Id);
            }
        }

        if (trend?.Results is not null)
        {
            foreach (SearchMovie? top in trend.Results)
            {
                File(top);
                returnValue.AddTrending(top.Id);
            }
        }

        // Configure throttling to avoid getting blocked by the host server
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = 12, // Limit to 12 concurrent downloads at a time
            CancellationToken = token
        };


        await Parallel.ForEachAsync(movies, options, async (movie, cancellationToken) =>
        {
            string errorMessage = $"Error obtaining TMDB Recommendations for {movie.Name}:";
            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                await HandleWebErrorsForAsync(async (cancellationToken) => await GetMovieRecommendationsAsync(languageCode, movie, returnValue, cancellationToken), errorMessage, cancellationToken);

                sender.Report(new ProgressReport()
                {
                    ProgressPercentage = 100 * current.Increment() / total,
                    UpdateText = movie.CachedMovie?.Name ?? string.Empty
                });
            }
            catch (AggregateException aex) when (aex.InnerException is HttpRequestException ex)
            {
                LOGGER.LogHttpRequestException(errorMessage, ex);
                SayNothing();
                LastErrorMessage = ex.LoggableDetails();
                // ReSharper disable once ThrowFromCatchWithNoInnerException
                throw new SourceConnectivityException(errorMessage, ex);
            }
            catch (OperationCanceledException ex)
            {
                SayNothing();
                LastErrorMessage = ex.Message;
            }
            catch (Exception e)
            {
                LOGGER.Error(e, errorMessage);
                SayNothing();
                LastErrorMessage = e.Message;
                throw new SourceConnectivityException(errorMessage, e);
            }
        }).ConfigureAwait(false);


        return returnValue;
    }

    /// <exception cref="GeneralHttpException">Condition.</exception>
    private async Task<bool> GetMovieRecommendationsAsync(string languageCode, MovieConfiguration movie, Recomendations returnValue, CancellationToken token)
    {
        int? tmdbCode = movie.TmdbCode;
        if (!tmdbCode.HasValue)
        {
            return false;
        }
        Task<SearchContainer<SearchMovie>?> related = Client.GetMovieRecommendationsAsync(tmdbCode.Value, languageCode, 0, token);
        Task<SearchContainer<SearchMovie>?> similar = Client.GetMovieSimilarAsync(tmdbCode.Value, languageCode, 0, token);

        await Task.WhenAll(related, similar);


        SearchContainer<SearchMovie>? relatedResponse = await related;
        if (relatedResponse != null)
        {
            foreach (SearchMovie? relatedMovie in relatedResponse.Results ?? [])
            {
                File(relatedMovie);
                returnValue.AddRelated(relatedMovie.Id, movie);
            }
        }

        SearchContainer<SearchMovie>? similarResponse = await similar;
        if (similarResponse != null)
        {
            foreach (SearchMovie? similarMovie in similarResponse.Results ?? [])
            {
                File(similarMovie);
                returnValue.AddSimilar(similarMovie.Id, movie);
            }
        }

        return true;
    }

    public override async Task ReConnectAsync(bool showErrorMsgBox, CancellationToken token)
    {
        //nothing to be done here
    }

    public TVDoc.ProviderType SourceProvider() => TVDoc.ProviderType.TMDB;
}
