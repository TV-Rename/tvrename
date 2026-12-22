//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//



using System.Net.Http;

using TMDbLib.Client;
using TMDbLib.Objects.Changes;
using TMDbLib.Objects.General;

namespace TVRename.TMDB;

// ReSharper disable once InconsistentNaming
internal static class API
{
    //As a safety measure we check that no more than 26 fortnights are made
    private const int MAX_NUMBER_OF_CALLS = 26;

    //TMDB refuses to return any page beyond 1000 (HTTP 400), so a list of changes with that many pages cannot be read in full
    private const int MAX_PAGES = 1000;
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    /// <summary>
    /// The changes returned by TMDB. If Truncated is true then TMDB has too many changes to list (more than <see cref="MAX_PAGES"/> pages),
    /// Items is empty and callers must check each item they hold individually.
    /// </summary>
    public sealed record ChangesResult(IReadOnlyList<ChangesListItem> Items, bool Truncated);

    public static async Task<ChangesResult> GetChangesMoviesAsync(this TMDbClient client, UpdateTimeTracker latestUpdateTime, CancellationToken cts)
        => await GetChangesAsync(client.GetMoviesChangesAsync, latestUpdateTime, cts).ConfigureAwait(false);

    public static async Task<ChangesResult> GetChangesShowsAsync(this TMDbClient client, UpdateTimeTracker latestUpdateTime, CancellationToken cts)
        => await GetChangesAsync(client.GetTvChangesAsync, latestUpdateTime, cts).ConfigureAwait(false);

    /// <summary>Has the movie changed on TMDB since the given time? Throws if TMDB cannot be asked.</summary>
    public static async Task<bool> HasMovieChangedSinceAsync(this TMDbClient client, int id, DateTime since, CancellationToken cts)
        => await HasChangedSinceAsync((start, end, ct) => client.GetMovieChangesAsync(id, start, end, ct), since, cts).ConfigureAwait(false);

    /// <summary>Has the show changed on TMDB since the given time? Throws if TMDB cannot be asked.</summary>
    public static async Task<bool> HasShowChangedSinceAsync(this TMDbClient client, int id, DateTime since, CancellationToken cts)
        => await HasChangedSinceAsync((start, end, ct) => client.GetTvShowChangesAsync(id, start, end, ct), since, cts).ConfigureAwait(false);

    private static async Task<bool> HasChangedSinceAsync(Func<DateTime?, DateTime?, CancellationToken, Task<IList<Change>?>> changeMethodAsync, DateTime since, CancellationToken cts)
    {
        //TMDB only allows up to 14 days per query
        //TMDB filters by whole days, so also compare the time of each change (with an hour of leeway) to avoid refreshing for changes we already have
        DateTime sinceUtc = since.ToUniversalTime().AddHours(-1);
        DateTime now = TimeHelpers.LocalNow();
        for (DateTime start = since; start <= now; start = start.AddDays(14))
        {
            cts.ThrowIfCancellationRequested();
            IList<Change>? changes = await changeMethodAsync(start, start.AddDays(14), cts).ConfigureAwait(false);
            if (changes?.Any(c => c.Items is null || c.Items.Count == 0 || c.Items.Any(i => AsUtc(i.Time) >= sinceUtc)) == true)
            {
                return true;
            }
        }

        return false;
    }

    private static DateTime AsUtc(DateTime time) => time.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : time.ToUniversalTime();

    private static async Task<ChangesResult> GetChangesAsync(Func<int, DateTime?, DateTime?, CancellationToken, Task<SearchContainer<ChangesListItem>?>> changeMethodAsync, UpdateTimeTracker latestUpdateTime, CancellationToken cts)
    {
        //We need to ask for updates in blocks of 14 days
        //We'll keep asking until we get to a date within 14 days of today
        //(up to a maximum of 52 - if you are this far behind then you may need multiple refreshes)
        try
        {
            List<ChangesListItem> updatesResponses = [];
            int numberOfCallsMade = 0;

            for (DateTime time = latestUpdateTime.LastSuccessfulServerUpdateDateTime();
                 time <= TimeHelpers.LocalNow();
                 time = time.AddDays(14)
                )
            {
                int maxPage = 1;
                for (int currentPage = 1; currentPage <= maxPage; currentPage++)
                {
                    if (cts.IsCancellationRequested)
                    {
                        throw new OperationCanceledException("Manual Cancellation");
                    }
                    SearchContainer<ChangesListItem>? response = await changeMethodAsync(currentPage, time, null, cts).ConfigureAwait(false);

                    if (response?.Results is null)
                    {
                        throw new SourceConnectivityException("TMDB returned a null response");
                    }

                    updatesResponses.AddRange(response.Results);

                    maxPage = response.TotalPages;

                    if (maxPage > MAX_PAGES)
                    {
                        Logger.Warn($"TMDB has {response.TotalResults} changes ({maxPage} pages) since {time.ToLocalTime()}, which is more than the {MAX_PAGES} pages it will return. Will check each item individually instead.");
                        return new ChangesResult([], true);
                    }

                    Logger.Info($"Obtained {response.Results.Count} responses from TMDB lastupdated query #{numberOfCallsMade} {time.ToLocalTime()} [Page {response.Page}] ({currentPage}/{maxPage})");

                    if (maxPage > 999)
                    {
                        throw new TooManyCallsException();
                    }
                }

                if (numberOfCallsMade++ > MAX_NUMBER_OF_CALLS)
                {
                    throw new TooManyCallsException();
                }
            }
            return new ChangesResult(updatesResponses, false);
        }
        catch (AggregateException aex) when (aex.InnerException is HttpRequestException ex)
        {
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(ex);
        }
        catch (OperationCanceledException ex)
        {
            throw new SourceConnectivityException(ex);
        }
        catch (AggregateException aex) when (aex.InnerException is OperationCanceledException ex)
        {
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(ex);
        }
        catch (HttpRequestException ex)
        {
            throw new SourceConnectivityException(ex);
        }
        catch (Exception e)
        {
            throw new SourceConnectivityException(e);
        }
    }

    public class TooManyCallsException : Exception
    {
    }

    public static string WebsiteShowUrl(ShowConfiguration si) => si.TmdbCode.HasValue ? WebsiteShowUrl(si.TmdbCode.Value) : string.Empty;
    public static string WebsiteShowUrl(int seriesId) => $"https://www.themoviedb.org/tv/{seriesId}";
    public static string WebsiteMovieUrl(int seriesId) => $"https://www.themoviedb.org/movie/{seriesId}";
}
