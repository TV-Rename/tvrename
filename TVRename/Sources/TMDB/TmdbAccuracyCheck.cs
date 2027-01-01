//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//




namespace TVRename.TMDB;

internal class TmdbAccuracyCheck(LocalCache localCache)
{
    internal readonly List<string> Issues = [];
    internal readonly List<CachedSeriesInfo> ShowsToUpdate = [];
    internal readonly List<CachedMovieInfo> MoviesToUpdate = [];
    private readonly LocalCache lc = localCache;

    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    public async Task ServerAccuracyCheckAsync(CachedMovieInfo si, CancellationToken token)
    {
        Logger.Info($"Accuracy Check for {si.Name} on TMDB");
        try
        {
            CachedMovieInfo newSi = await lc.DownloadMovieNowAsync(si, false, token);

            if (!Match(newSi, si))
            {
                Issues.Add(
                    $"{si.Name} ({si.Id()}) is not up to date: Local is {si.SrvLastUpdated.FromUnixTime().ToLocalTime()} ({si.SrvLastUpdated}) server is {newSi.SrvLastUpdated.FromUnixTime().ToLocalTime()} ({newSi.SrvLastUpdated})");
                si.Dirty = true;
                if (!MoviesToUpdate.Contains(si))
                {
                    MoviesToUpdate.Add(si);
                }
            }
        }
        catch (SourceConnectivityException)
        {
            Issues.Add($"Failed to compare {si.Name} as we could not download the CachedMovieInfo details.");
        }
        catch (OperationCanceledException)
        {
            Issues.Add($"Failed to compare {si.Name} as we cancelled the download the CachedMovieInfo details.");
        }
    }

    public async Task ServerAccuracyCheckAsync(CachedSeriesInfo si, CancellationToken token)
    {
        Logger.Info($"Accuracy Check for {si.Name} on TMDB");
        try
        {
            CachedSeriesInfo newSi = await lc.DownloadSeriesNowAsync(si, false, token);

            if (!Match(newSi, si)) //NB - we use a match method as we can't rely on update time
            {
                Issues.Add(
                    $"{si.Name} ({si.Id()}) is not up to date: Local is {si.SrvLastUpdated.FromUnixTime().ToLocalTime()} ({si.SrvLastUpdated}) server is {newSi.SrvLastUpdated.FromUnixTime().ToLocalTime()} ({newSi.SrvLastUpdated})");
                si.Dirty = true;
                if (!ShowsToUpdate.Contains(si))
                {
                    ShowsToUpdate.Add(si);
                }
            }
        }
        catch (SourceConnectivityException)
        {
            Issues.Add($"Failed to compare {si.Name} as we could not download the cachedSeries details.");
        }
        catch (OperationCanceledException)
        {
            Issues.Add($"Failed to compare {si.Name} as we cancelled the download the cachedSeries details.");
        }
    }

    private static bool Match(CachedMovieInfo newSi, CachedMovieInfo si) =>
        (newSi.CollectionName ?? string.Empty) == (si.CollectionName ?? string.Empty)
        && (newSi.TagLine ?? string.Empty) == (si.TagLine ?? string.Empty)
        && Match((CachedMediaInfo)newSi, si);

    private static bool Match(CachedMediaInfo newSi, CachedMediaInfo si)
    {
        if (newSi.Name != si.Name)
        {
            return false;
        }

        if (newSi.Overview != si.Overview)
        {
            return false;
        }

        if ((newSi.Country ?? string.Empty) != (si.Country ?? string.Empty))
        {
            return false;
        }

        if ((newSi.Network ?? string.Empty) != (si.Network ?? string.Empty))
        {
            return false;
        }

        if ((newSi.Runtime ?? string.Empty) != (si.Runtime ?? string.Empty))
        {
            return false;
        }
        if (newSi.Status != si.Status)
        {
            return false;
        }
        if (newSi.ContentRating != si.ContentRating)
        {
            return false;
        }

        return true;
    }
}
