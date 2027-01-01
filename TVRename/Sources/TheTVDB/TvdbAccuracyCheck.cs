//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using Newtonsoft.Json.Linq;

using TVRename.Forms;

namespace TVRename.TheTVDB;

internal class TvdbAccuracyCheck
{
    internal readonly SafeList<string> Issues;
    internal readonly SafeList<CachedSeriesInfo> ShowsToUpdate;
    internal readonly SafeList<CachedMovieInfo> MoviesToUpdate;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public TvdbAccuracyCheck()
    {
        Issues = [];
        ShowsToUpdate = [];
        MoviesToUpdate = [];
    }

    public async Task ServerAccuracyCheckAsync(CachedMovieInfo si, IProgress<DownloadProgressReport>? p, CancellationToken token)
    {
        Logger.Info($"Checking Accuracy of {si.Name}({si.Id()}) on TVDB");

        p?.Report(new DownloadProgressReport
        {
            Provider = TVDoc.ProviderType.TheTVDB,
            Message = si.Name ?? "Unknown Movie",
            UpdateType = DownloadProgressReport.Type.EpisodeDownload
        });


        try
        {
            CachedMovieInfo newSi = await API.DownloadMovieInfoAsync(si, si.TargetLocale, token);

            if (Match(newSi, si))
            {
                return;
            }

            Issues.Add(
                $"{si.Name} ({si.Id()}) is not up to date: Local is {si.SrvLastUpdated.FromUnixTime().ToLocalTime()} ({si.SrvLastUpdated}) server is {newSi.SrvLastUpdated.FromUnixTime().ToLocalTime()} ({newSi.SrvLastUpdated})");
            si.Dirty = true;
            if (!MoviesToUpdate.Contains(si))
            {
                MoviesToUpdate.Add(si);
            }
        }
        catch (SourceConnectivityException)
        {
            Issues.Add($"Failed to compare {si.Name} as we could not download the cachedSeries details.");
        }
        catch (SourceConsistencyException ex)
        {
            Logger.Error($"Failed to compare {si.Name} as we could not download the cachedSeries details.", ex);
        }
        catch (MediaNotFoundException)
        {
            Issues.Add($"Failed to compare {si.Name} as it no longer exists on TVDB {si.TvdbId}.");
        }
        catch (OperationCanceledException oce)
        {
            Logger.LogOperationCanceledException($"Operation was cancelled (ServerAccuracyCheckAsync)", oce);
        }
    }

    public async Task ServerAccuracyCheckAsync(CachedSeriesInfo si, IProgress<DownloadProgressReport>? p, CancellationToken token)
    {
        Logger.Info($"Checking Accuracy of {si.Name}({si.Id()}) on TVDB");

        p?.Report(new DownloadProgressReport
        {
            Provider = TVDoc.ProviderType.TheTVDB,
            Message = $"{si.Name}({si.Id()})",
            UpdateType = DownloadProgressReport.Type.EpisodeDownload
        });

        try
        {
            CachedSeriesInfo newSi = await API.DownloadSeriesInfoAsync(si, si.TargetLocale, token);
            TvShowAccuracyCheck(si, newSi);

            await API.ReloadEpisodesAsync(newSi, si.ActualLocale ?? new Locale(), newSi, si.SeasonOrder, token);
            foreach (Episode newEpisode in newSi.Episodes)
            {
                EpisodeAccuracyCheck(si, newEpisode);
            }

            //Look for episodes that are local, but not on server
            FindOrphanEpisodes(si, newSi.Episodes.Select(episode => episode.EpisodeId));
        }
        catch (SourceConnectivityException)
        {
            Issues.Add($"Failed to compare {si.Name} as we could not download the cachedSeries details.");
        }
        catch (SourceConsistencyException ex)
        {
            Logger.Error($"Failed to compare {si.Name} as we could not download the cachedSeries details.", ex);
        }
        catch (MediaNotFoundException)
        {
            Issues.Add($"Failed to compare {si.Name} as it no longer exists on TVDB {si.TvdbId}.");
        }
        catch (OperationCanceledException oce)
        {
            Logger.LogOperationCanceledException($"Operation was cancelled (ServerAccuracyCheckAsync)", oce);
        }

        void TvShowAccuracyCheck(CachedSeriesInfo testSi, CachedSeriesInfo newSi)
        {
            if (newSi.SrvLastUpdated == testSi.SrvLastUpdated)
            {
                return;
            }

            Issues.Add(
                $"{testSi.Name} ({testSi.Id()}) is not up to date: Local is {testSi.SrvLastUpdated.FromUnixTime().ToLocalTime()} ({testSi.SrvLastUpdated}) server is {newSi.SrvLastUpdated.FromUnixTime().ToLocalTime()} ({newSi.SrvLastUpdated})");

            EnsureUpdated(testSi);
        }

        void FindOrphanEpisodes(CachedSeriesInfo testSi, IEnumerable<int> serverEpIds)
        {
            foreach (Episode localEp in testSi.Episodes)
            {
                int localEpId = localEp.EpisodeId;
                if (!serverEpIds.Contains(localEpId))
                {
                    Issues.Add($"{testSi.Name} {localEpId} should be removed: Server is missing.");
                    localEp.Dirty = true;
                    EnsureUpdated(testSi);
                }
            }
        }
    }

    private void EnsureUpdated(CachedSeriesInfo si)
    {
        si.Dirty = true;
        if (!ShowsToUpdate.Contains(si))
        {
            ShowsToUpdate.Add(si);
        }
    }

    private void EpisodeAccuracyCheck(CachedSeriesInfo si, Episode t)
    {
        long serverUpdateTime = t.SrvLastUpdated;
        int epId = t.EpisodeId;

        try
        {
            Episode ep = si.GetEpisode(epId);

            if (serverUpdateTime == ep.SrvLastUpdated)
            {
                return;
            }

            ep.Dirty = true;
            EnsureUpdated(si);
            string diff = serverUpdateTime > ep.SrvLastUpdated ? "not up to date" : "in the future";
            Issues.Add(
                $"{si.Name}({si.TvdbId}), S{ep.AiredSeasonNumber}E{ep.AiredEpNum} ({ep.EpisodeId}) is {diff}: Local is {ep.SrvLastUpdated.FromUnixTime().ToLocalTime()} ({ep.SrvLastUpdated}) server is {serverUpdateTime.FromUnixTime().ToLocalTime()} ({serverUpdateTime})");
        }
        catch (EpisodeNotFoundException)
        {
            Issues.Add(
                $"{si.Name}({si.TvdbId}), episode with Id {epId} is not found: Local is missing; server was updated on {serverUpdateTime.FromUnixTime().ToLocalTime()} ({serverUpdateTime})");

            EnsureUpdated(si);
        }
    }

    private static bool Match(CachedMovieInfo newSi, CachedMovieInfo si)
    {
        if (newSi.CollectionName != si.CollectionName && newSi.CollectionName.HasValue() && si.CollectionName.HasValue())
        {
            return false;
        }

        if (newSi.Overview != si.Overview)
        {
            return false;
        }

        if (newSi.FirstAired.HasValue && si.FirstAired.HasValue && !newSi.FirstAired.Value.EqualsUpToSeconds(si.FirstAired.Value))
        {
            return false;
        }

        if (newSi.SrvLastUpdated != si.SrvLastUpdated)
        {
            return false;
        }
        //TODO - Check More fields
        return true;
    }

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    public static async Task InvestigateUpdatesSinceAsync(int targetId, long baseTime, CancellationToken token)
    {
        for (int page = 0; page < 10000; page++)
        {
            Logger.Info($" BETA Update Checker: {page}");
            JObject currentDownload = await TvdbWebApi.GetUpdatesAsync(baseTime, page, token)
                                      ?? throw new SourceConsistencyException("Could not get updates from TVDB", TVDoc.ProviderType.TheTVDB);
            JToken? jToken = currentDownload["data"];

            if (jToken?.Children().IsAny() != true)
            {
                Logger.Info($" BETA Update Checker: FINISHED");
                return;
            }

            foreach (JToken seriesResponse in jToken)
            {
                int id = seriesResponse.GetMandatoryInt("recordId", TVDoc.ProviderType.TheTVDB);
                long time = seriesResponse.GetMandatoryLong("timeStamp", TVDoc.ProviderType.TheTVDB);
                string? entityType = (string?)seriesResponse["entityType"];
                //string method = (string)seriesResponse["method"];

                switch (entityType)
                {
                    case "series":
                    case "translatedseries":
                    case "seriespeople":
                        {
                            if (id != targetId)
                            {
                                continue;
                            }

                            Logger.Warn($"SERIES: {time.FromUnixTime().ToLocalTime()}:{seriesResponse}");
                            continue;
                        }
                    case "movies":
                    case "translatedmovies":
                    case "movie-genres":
                        {
                            if (id != targetId)
                            {
                                continue;
                            }

                            Logger.Warn($"MOVIE: {time.FromUnixTime().ToLocalTime()}:{seriesResponse}");
                            continue;
                        }
                    case "episodes":
                    case "translatedepisodes":
                        {
                            Episode? targetEpisode = LocalCache.Instance.CachedShowData.Values
                                .Where(s => s.Id() == targetId)
                                .SelectMany(s => s.Episodes)
                                .FirstOrDefault(e => e.EpisodeId == id);

                            if (targetEpisode is null)
                            {
                                continue;
                            }

                            Logger.Warn($"EPISODE: S{targetEpisode.AiredSeasonNumber:D2}E{targetEpisode.AiredEpNum:D2}: {time.FromUnixTime().ToLocalTime()}:{seriesResponse}");
                            continue;
                        }
                    case "seasons":
                    case "translatedseasons":
                        {
                            Season? targetSeason = LocalCache.Instance.CachedShowData.Values
                                .Where(s => s.Id() == targetId)
                                .SelectMany(s => s.Seasons)
                                .FirstOrDefault(e => e.SeasonId == id);

                            if (targetSeason is null)
                            {
                                continue;
                            }

                            Logger.Warn($"SEASON: S{targetSeason.SeasonNumber:D2}:{targetSeason.SeasonName}: {time.FromUnixTime().ToLocalTime()}:{seriesResponse}");
                            continue;
                        }
                    case "artwork":
                    case "artworktypes":
                    case "people":
                    case "characters":
                    case "award-nominees":
                    case "award_categories":
                    case "companies":
                    case "awards":
                    case "company_types":
                    case "movie_status":
                    case "content_ratings":
                    case "countries":
                    case "entity_types":
                    case "genres":
                    case "languages":
                    case "peopletypes":
                    case "seasontypes":
                    case "sourcetypes":
                    case "translatedpeople":
                    case "translatedcharacters":
                    case "lists":
                    case "translatedlists":
                    case "translatedcompanies":
                    case "tags":
                    case "tag-options":
                    case "award-categories":

                        continue;

                    default:
                        Logger.Error($"Found update record for '{entityType}' = {id}");
                        return;
                }
            }
        }
    }
}
