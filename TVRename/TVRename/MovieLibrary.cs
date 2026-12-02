//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

namespace TVRename;

public class MovieLibrary : ConcurrentDictionary<MovieConfiguration, int>
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    public IEnumerable<MovieConfiguration> Movies => this.Keys;

    public List<(int, string)> Collections => [.. Movies
        .Where(a => a.InCollection)
        .Select(c => (c.CachedMovie?.CollectionId, c.CachedMovie?.CollectionName))
        .Where(a => a.CollectionId.HasValue && a.CollectionName.HasValue())
        .Select(a => (a.CollectionId!.Value, a.CollectionName!))
        .Distinct()];

    public IEnumerable<string> GetGenres()
    {
        List<string> allGenres = [];
        foreach (MovieConfiguration si in Movies)
        {
            allGenres.AddRange(si.Genres);
        }

        List<string> distinctGenres = [.. allGenres.Distinct()];
        distinctGenres.Sort();
        return distinctGenres;
    }

    /// <exception cref="InvalidOperationException">Condition.</exception>
    public MovieConfiguration? GetMovie(int? id, TVDoc.ProviderType provider)
    {
        if (id is null or 0 or -1)
        {
            return null;
        }
        List<MovieConfiguration> matching = [.. Movies.Where(configuration => configuration.IdFor(provider) == id)];

        if (!matching.IsAny())
        {
            return null;
        }
        if (matching.Count == 1)
        {
            return matching.First();
        }
        throw new InvalidOperationException(
            $"Searched for {id} on {provider.PrettyPrint()} Movie Library has multiple: {matching.Select(x => x.ToString()).ToCsv()}");
    }

    public void AddMovie(MovieConfiguration newShow, bool showErrors)
    {
        if (this.Movies.Contains(newShow))
        {
            return;
        }

        List<MovieConfiguration> matchingShows = [.. Movies.Where(configuration => configuration.AnyIdsMatch(newShow))];
        if (matchingShows.IsAny())
        {
            foreach (MovieConfiguration existingshow in matchingShows)
            {
                //TODO Merge them in
                existingshow.AutomaticFolderRoot = newShow.AutomaticFolderRoot;

                if (showErrors)
                {
                    Logger.Error($"Trying to add {newShow}, but we already have {existingshow}");
                    Logger.Error(Environment.StackTrace);
                }
                else
                {
                    Logger.Warn($"Trying to add {newShow}, but we already have {existingshow}");
                }
            }
            return;
        }

        TryAdd(newShow, 0);
    }
    public void AddMovies(List<MovieConfiguration>? newMovie, bool showErrors)
    {
        if (newMovie is null)
        {
            return;
        }

        foreach (MovieConfiguration toAdd in newMovie)
        {
            AddMovie(toAdd, showErrors);
        }
    }

    public void LoadFromXml(XElement? xmlSettings)
    {
        if (xmlSettings != null)
        {
            foreach (MovieConfiguration si in xmlSettings.Descendants("MovieItem").Select(showSettings => new MovieConfiguration(showSettings)))
            {
                if (si.UseCustomShowName) // see if custom show name is actually the real show name
                {
                    CachedMovieInfo? ser = si.CachedMovie;
                    if (ser != null && si.CustomShowName == ser.Name)
                    {
                        // then, turn it off
                        si.CustomShowName = string.Empty;
                        si.UseCustomShowName = false;
                    }
                }

                AddMovie(si, false);
            }
        }
    }

    public List<MovieConfiguration> GetSortedMovies()
    {
        List<MovieConfiguration> returnList = [.. Movies];
        returnList.Sort(MediaConfiguration.CompareNames);
        return returnList;
    }

    public IEnumerable<string> GetNetworks()
    {
        return Movies
            .Select(si => si.CachedMovie)
            .Where(seriesInfo => !string.IsNullOrWhiteSpace(seriesInfo?.Network))
            .OfType<CachedMovieInfo>()
            .SelectMany(seriesInfo => seriesInfo.Networks)
            .Distinct()
            .OrderBy(s => s);
    }

    public IEnumerable<string> GetContentRatings()
    {
        return Movies.Select(si => si.CachedMovie)
            .Where(s => !string.IsNullOrWhiteSpace(s?.ContentRating))
            .Select(s => s?.ContentRating)
            .Distinct()
            .OfType<string>()
            .OrderBy(s => s);
    }

    public IEnumerable<string> GetYears()
    {
        return Movies.Select(si => si.CachedMovie?.Year)
            .Where(s => s.HasValue)
            .Select(s => s!.ToString())
            .OfType<string>()
            .Distinct()
            .OrderBy(s => s);
    }

    public IEnumerable<string> GetStatuses()
    {
        return Movies
            .Select(s => s.CachedMovie)
            .OfType<CachedMovieInfo>()
            .Select(s => s.Status)
            .ValidStrings()
            .Distinct()
            .OrderBy(s => s);
    }

    public MovieConfiguration? GetMovie(ISeriesSpecifier ai) => GetMovie(ai.Id(), ai.Provider)
                                                                ?? GetMovie(ai.TmdbId, TVDoc.ProviderType.TMDB)
                                                                ?? GetMovie(ai.TvdbId, TVDoc.ProviderType.TheTVDB)
                                                                ?? GetMovie(ai.TvMazeId, TVDoc.ProviderType.TVmaze);

    public void UpdateCollectionInformation()
    {
        foreach (MovieConfiguration mov in Movies.Where(mov => mov.InCollection))
        {
            mov.CollectionOrder = GetCollectionPosition(mov);
        }
    }

    private int? GetCollectionPosition(MovieConfiguration movieConfiguration)
    {
        return Movies
            .Where(m => m.InCollection)
            .Select(m => m.CachedMovie)
            .OfType<CachedMovieInfo>()
            .Where(c => c.CollectionName == movieConfiguration.CachedMovie?.CollectionName)
            .Count(c => c.FirstAired <= movieConfiguration.CachedMovie?.FirstAired);
    }

    public MovieConfiguration? GetMovieFromImdb(string imdbCode)
    {
        {
            return Movies.FirstOrDefault(m => m.ImdbCode == imdbCode);
        }
    }

    internal void AddAlias(MovieConfiguration mc, string hint)
    {
        if (this.Movies.Contains(mc))
        {
            mc.CheckAliasExists(hint);
        }

        List<MovieConfiguration> matchingShows = [.. Movies.Where(configuration => configuration.AnyIdsMatch(mc))];
        if (matchingShows.IsAny())
        {
            if (matchingShows.Count == 1)
            {
                matchingShows.First().CheckAliasExists(hint);
            }
            else
            {
                Logger.Warn($"Asked to add {hint} to {mc.Name}, butmultple shows match {matchingShows.Select(x => x.Name).ToCsv()}");
            }
        }
    }

    internal void Remove(MovieConfiguration si)
    {
        this.TryRemove(si, out _);
    }
}
