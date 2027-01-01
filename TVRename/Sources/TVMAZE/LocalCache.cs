//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using TVRename.Forms;

// Talk to the TVmaze web API, and get tv cachedSeries info

// Hierarchy is:
//   TVmaze -> Series (class CachedSeriesInfo) -> Seasons (class Season) -> Episodes (class Episode)

namespace TVRename.TVmaze;

// ReSharper disable once InconsistentNaming
public class LocalCache : MediaCache, ITVSource
{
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

    public override int PrimaryKey(ISeriesSpecifier ss) => ss.TvMazeId ?? throw new SourceConsistencyException("Missing Primary Key", TVDoc.ProviderType.TVmaze);

    public override string CacheSourceName() => "TVMaze";
    public async Task SetupAsync(FileInfo? loadFrom, FileInfo cache, bool showIssues, CancellationToken ct)
    {
        System.Diagnostics.Debug.Assert(cache != null);
        CacheFile = cache;

        LastErrorMessage = string.Empty;

        LoadOk = loadFrom is null || (await CachePersistor.LoadTvCacheAsync(loadFrom, this, ct));
    }

    public async Task<bool> ConnectAsync(bool showErrorMsgBox, CancellationToken token) => true;

    public async Task SaveCacheAsync(CancellationToken token)
    {
        await CachePersistor.SaveCacheAsync(Series, Movies, CacheFile!, 0, token);
    }

    public async Task<CachedSeriesInfo?> GetSeriesOrDownloadAsync(ISeriesSpecifier id, CancellationToken token)
    => HasSeries(id.TvMazeId)
        ? Series[id.TvMazeId.Value]
        : await DownloadSeriesNowAsync(id, token);

    private async Task<CachedSeriesInfo> DownloadSeriesNowAsync(ISeriesSpecifier s, CancellationToken token)
    {
        try
        {
            CachedSeriesInfo downloadedSi = await API.GetSeriesDetailsAsync(s, token);

            if (downloadedSi.TvMazeCode != s.TvMazeId && s.TvMazeId == -1)
            {
                Series.TryRemove(-1, out _);
            }

            this.AddSeriesToCache(downloadedSi);

            return downloadedSi;
        }
        catch (SourceConnectivityException conex)
        {
            LOGGER.Warn(conex.ErrorText());
            LastErrorMessage = conex.Message;
        }
        catch (OperationCanceledException conex)
        {
            LOGGER.Warn(conex.ErrorText());
            LastErrorMessage = conex.Message;
        }
        catch (SourceConsistencyException sce)
        {
            LOGGER.Error(sce.ErrorText());
            LastErrorMessage = sce.Message;
        }
        throw new MediaNotFoundException(s,$"Could not find {s.Name} ({s.TvMazeId}) on TVmaze",TVDoc.ProviderType.TVmaze,TVDoc.ProviderType.TVmaze,MediaConfiguration.MediaType.tv);
    }


    /// <exception cref="SourceConsistencyException">Condition.</exception>
    /// <exception cref="MediaNotFoundException">Condition.</exception>
    public override async Task<bool> EnsureUpdatedAsync(ISeriesSpecifier s, bool bannersToo, bool showErrorMsgBox, ThreadSafeCounter counter, int totalCount, CancellationToken token)
    {
        if (s.Provider != TVDoc.ProviderType.TVmaze)
        {
            throw new SourceConsistencyException(
                $"Asked to update {s.Name} from TV Maze, but the Id is not for TV maze.",
                TVDoc.ProviderType.TVmaze);
        }

        if (!s.TvMazeId.HasValue)
        {
            throw new SourceConsistencyException(
                $"Asked to update {s.Name} from TV Maze, it has no id specified.",
                TVDoc.ProviderType.TVmaze);
        }

        {
            if (Series.TryGetValue(s.TvMazeId.Value, out CachedSeriesInfo? si) && !si.Dirty)
            {
                return true;
            }
        }

        Say($"{s.Name} from TVmaze", counter.Increment() , totalCount);
        try
        {
            CachedSeriesInfo downloadedSi = await API.GetSeriesDetailsAsync(s, token);

            if (downloadedSi.TvMazeCode != s.TvMazeId && s.TvMazeId == -1)
            {
                Series.TryRemove(-1, out _);
            }

            this.AddSeriesToCache(downloadedSi);

            return true;
        }
        catch (SourceConnectivityException conex)
        {
            LOGGER.Warn(conex.ErrorText());
            LastErrorMessage = conex.Message;
            return false;
        }
        catch (OperationCanceledException conex)
        {
            LOGGER.Warn(conex.ErrorText());
            LastErrorMessage = conex.Message;
            return false;
        }
        catch (SourceConsistencyException sce)
        {
            LOGGER.Error(sce.ErrorText());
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
        SayNoPct("Validating TVmaze cache");
        foreach (ISeriesSpecifier downloadShow in ss.Where(downloadShow => !HasSeries(downloadShow.TvMazeId)))
        {
            this.AddPlaceholderSeries(downloadShow);
        }

        try
        {
            SayNoPct("Updates list from TVmaze");
            IEnumerable<KeyValuePair<string, long>> updateTimes = await API.GetUpdatesAsync(cts);

            SayNoPct("Processing updates from TVmaze");
            foreach (KeyValuePair<string, long> showUpdateTime in updateTimes)
            {
                if (!cts.IsCancellationRequested)
                {
                    int showId = int.Parse(showUpdateTime.Key);

                    if (showId > 0 && HasSeries(showId))
                    {
                        CachedSeriesInfo? x = GetSeries(showId);
                        if (x is not null)
                        {
                            if (x.SrvLastUpdated < showUpdateTime.Value)
                            {
                                LOGGER.Info(
                                    $"Identified that show with TVMaze Id {showId} {x.Name} should be updated as update time is now {showUpdateTime.Value} and cache has {x.SrvLastUpdated}. ie {showUpdateTime.Value.FromUnixTime().ToLocalTime()} to {x.SrvLastUpdated.FromUnixTime().ToLocalTime()}.");

                                x.Dirty = true;
                            }
                        }
                    }
                }
                else
                {
                    SayNothing();
                    return true;
                }
            }

            this.MarkPlaceholdersDirty();

            SayNothing();
            return true;
        }
        catch (SourceConnectivityException conex)
        {
            LastErrorMessage = conex.Message;
            LOGGER.Warn(conex.ErrorText());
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
        catch (OverflowException ex)
        {
            LastErrorMessage = $"Error with the format of the TV Maze updates json: {ex.ErrorText()}";
            LOGGER.Warn(LastErrorMessage);
            return false;
        }
    }

    public void UpdatesDoneOk()
    {
        //No Need to do anything as we always refresh from scratch
    }

    /// <exception cref="SourceConsistencyException">Condition.</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    public async Task<CachedSeriesInfo?> SearchSeriesAsync(string showName, bool showErrorMsgBox, Locale preferredLocale, CancellationToken token)
    {
        await SearchAsync(showName, showErrorMsgBox, MediaConfiguration.MediaType.tv, preferredLocale, token);

        if (string.IsNullOrEmpty(showName))
        {
            return null;
        }

        showName = showName.ToLower();

        List<CachedSeriesInfo> matchingShows = [.. this.GetSeriesDictMatching(showName).Values];

        return matchingShows.Count switch
        {
            0 => null,
            1 => matchingShows.First(),
            _ => null
        };
    }

    /// <exception cref="SourceConsistencyException">Condition.</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    public override async Task SearchAsync(string text, bool showErrorMsgBox, MediaConfiguration.MediaType type,
        Locale preferredLocale, CancellationToken token)
    {
        if (type == MediaConfiguration.MediaType.tv)
        {
            if (text.IsNumeric())
            {
                if (int.TryParse(text, out int textAsInt))
                {
                    SearchSpecifier ss = new(textAsInt, preferredLocale,
                        TVDoc.ProviderType.TVmaze, type);
                    try
                    {
                        await EnsureUpdatedAsync(ss, false, showErrorMsgBox, new ThreadSafeCounter(), 1,token);
                    }
                    catch (MediaNotFoundException)
                    {
                        //not really an issue so we can continue
                    }
                }
            }

            List<CachedSeriesInfo> results = [.. await API.ShowSearchAsync(text, token)];
            LOGGER.Info($"Got {results.Count:N0} results searching for {text} on TVMaze");

            foreach (CachedSeriesInfo result in results)
            {
                LOGGER.Info($"   Movie: {result.Name}:{result.TvMazeCode}   {result.Popularity}");
                this.AddSeriesToCache(result);
            }
        }
    }

    /// <exception cref="SourceConsistencyException">Condition.</exception>
    public void AddOrUpdateEpisode(Episode e)
    {
        {
            if (!Series.TryGetValue(e.SeriesId, out CachedSeriesInfo? ser))
            {
                throw new SourceConsistencyException(
                    $"Can't find the cachedSeries to add the episode to (TVMaze). EpId:{e.EpisodeId} SeriesId:{e.SeriesId} {e.Name}",
                    TVDoc.ProviderType.TVmaze);
            }

            ser.AddEpisode(e);
        }
    }

    public async Task ForgetEverythingAsync(CancellationToken token)
    {
        {
            Series.Clear();
        }

        await SaveCacheAsync(token);
        LOGGER.Info("Forgot all TVMaze shows");
    }

    public void LatestUpdateTimeIs(string time)
    {
        //No Need to do anything as we always refresh from scratch
    }

    public override TVDoc.ProviderType Provider() => TVDoc.ProviderType.TVmaze;
    TVDoc.ProviderType ITVSource.SourceProvider() => TVDoc.ProviderType.TVmaze;

    public override async Task ReConnectAsync(bool b, CancellationToken token)
    {
        //nothing to be done here
    }
}
