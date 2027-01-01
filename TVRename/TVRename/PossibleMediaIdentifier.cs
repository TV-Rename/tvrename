//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using System.Text.RegularExpressions;
using TMDbLib.Objects.Exceptions;
using static TVRename.TVDoc;

namespace TVRename;

class PossibleMediaIdentifier
{
    protected static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    protected static async Task<int?> ValidateOnTVDBAsync(int? tvdbId, Locale locale, bool showMessageBox, MediaConfiguration.MediaType mediaType, CancellationToken token)
    {
        if (tvdbId.HasValue)
        {
            try
            {
                ISeriesSpecifier ss = new SearchSpecifier(tvdbId.Value, locale, TVDoc.ProviderType.TheTVDB, mediaType);

                if (mediaType == MediaConfiguration.MediaType.movie)
                {
                    CachedMovieInfo? series = await TheTVDB.LocalCache.Instance.GetMovieAndDownloadAsync(ss, locale, showMessageBox, new ThreadSafeCounter(), 1, token);
                    return series?.TvdbCode;
                }
                else
                {
                    CachedSeriesInfo? s = await TheTVDB.LocalCache.Instance.GetSeriesOrDownloadAsync(ss,false, token);
                    if (s != null)
                    {
                        return s.TvdbCode;
                    }
                }
            }
            catch (MediaNotFoundException)
            {
                //continue to try the next method
            }
        }
        return null;
    }


    protected static async Task<int?> ValidateOnTMDBAsync(int? tmdbId, Locale locale, MediaConfiguration.MediaType mediaType, CancellationToken token)
    {
        if (tmdbId.HasValue)
        {
            try
            {
                ISeriesSpecifier ss = new SearchSpecifier(tmdbId.Value, locale, TVDoc.ProviderType.TMDB, mediaType);

                if (mediaType == MediaConfiguration.MediaType.movie)
                {
                    CachedMovieInfo series = await TMDB.LocalCache.Instance.GetMovieAndDownloadAsync(ss, token);
                    return series.TmdbCode;
                }
                else
                {
                    CachedSeriesInfo? series = await TMDB.LocalCache.Instance.GetSeriesOrDownloadAsync(ss, token);
                    return series?.TmdbCode;
                }
            }
            catch (MediaNotFoundException)
            {
                //continue to try the next method
            }
        }

        return null;
    }

    protected static async Task<int?> ValidateOnTVMazeAsync(int? tvmazeId, Locale locale, CancellationToken token)
    {
        if (tvmazeId.HasValue)
        {
            try
            {
                ISeriesSpecifier ss = new SearchSpecifier(tvmazeId.Value, locale, TVDoc.ProviderType.TVmaze, MediaConfiguration.MediaType.tv);

                CachedSeriesInfo? series = await TVmaze.LocalCache.Instance.GetSeriesOrDownloadAsync(ss, token);
                return series?.TvMazeCode;
            }
            catch (MediaNotFoundException)
            {
                //continue to try the next method
            }
        }

        return null;
    }

    protected static string GuessShowName(PossibleNewTvShow ai, ShowLibrary library)
    {
        // see if we can guess a season number and show name, too
        // Assume is blah\blah\blah\show\season X
        string showName = ai.FolderName;

        foreach (string seasonWord in library.SeasonWords())
        {
            string seasonFinder = ".*" + seasonWord + "[ _\\.]+([0-9]+).*";
            if (Regex.Count(showName, seasonFinder, RegexOptions.IgnoreCase) == 0)
            {
                continue;
            }

            try
            {
                // remove season folder from end of the path
                showName = Regex.Replace(showName, "(.*)\\\\" + seasonFinder, "$1", RegexOptions.IgnoreCase);
                break;
            }
            catch (ArgumentException)
            {
                //Ignore this Exception
            }
        }

        // assume last folder element is the show name
        showName = showName[(showName.LastIndexOf(Path.DirectorySeparatorChar.ToString(),
            StringComparison.Ordinal) + 1)..];

        return showName;
    }
}
interface IPossibleTVShowIdentifier
{
    Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewTvShow show,bool showErrorMsgBox, CancellationToken token);
}
interface IPossibleMovieIdentifier
{
    Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewMovie movie, bool showErrorMsgBox, CancellationToken token);
}

class IdentifyFinalBoss : IdentifyFromNFOFiles, IPossibleMovieIdentifier
{
    public new async Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewMovie movie,bool showErrorMsgBox, CancellationToken token)
    {
        Locale localeToUse = new(TVSettings.Instance.PreferredTVDBLanguage);
        //Tweak the hints and do another Search on TMDB
        int? tvdbId = FindShowCode(movie, "tvdbid", "tvdb").ToInt();
        if (tvdbId.HasValue)
        {
            CachedMovieInfo? s2 = await TMDB.LocalCache.Instance.LookupMovieByTvdbAsync(tvdbId.Value, localeToUse, token);
            if (s2 != null && s2.TmdbCode.HasValue)
            {
                return (TVDoc.ProviderType.TMDB, s2.TmdbCode.Value);
            }
            else
            {
                //Find movie on TVDB based on Id
                CachedMovieInfo? s3 = await
                    TheTVDB.LocalCache.Instance.GetMovieAndDownloadAsync(movie, localeToUse, showErrorMsgBox, new ThreadSafeCounter(), 1, token);

                if (s3 != null && s3.TvdbCode.HasValue)
                {
                    return (TVDoc.ProviderType.TheTVDB, s3.TvdbCode.Value);
                }
            }
        }
        throw new MediaNotIdentifiedException();
    }
}

class IdentifyByTweakedSearchName(ShowLibrary library) : PossibleMediaIdentifier, IPossibleTVShowIdentifier
{
    public async Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewTvShow show, bool showErrorMsgBox, CancellationToken token)
    {
        Language languageToUse = TVSettings.Instance.DefaultProvider == TVDoc.ProviderType.TMDB
            ? TVSettings.Instance.TMDBLanguage
            : TVSettings.Instance.PreferredTVDBLanguage;

        Locale localeToUse = new(languageToUse);

        string showName = GuessShowName(show, library);

        //Try removing any year
        string showNameNoYear = showName.RemoveBracketedYear();

        //Remove anything we can from hint to make it cleaner and hence more likely to match
        string refinedHint = FinderHelper.RemoveSeriesEpisodeIndicators(showNameNoYear, library.SeasonWords());

        if (string.IsNullOrWhiteSpace(refinedHint))
        {
            Logger.Info($"Ignoring {showName} as it refines to nothing.");
        }

        var ser = await TheTVDB.LocalCache.Instance.SearchSeriesAsync(refinedHint, showErrorMsgBox, localeToUse, token);

        show.RefinedHint = refinedHint;
        if (ser != null && ser.TvdbId.HasValue)
        {
            return (TVDoc.ProviderType.TheTVDB, ser.TvdbId.Value);
        }
        throw new MediaNotIdentifiedException();
    }
}

class IdentifyByTweakedName() : PossibleMediaIdentifier, IPossibleMovieIdentifier
{
    public async Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewMovie movie, bool showErrorMsgBox, CancellationToken token)
    {
        //Tweak the hints and do another Search on TMDB
        var ser = await ParseHintsAsync(movie, showErrorMsgBox, token);
        if (ser != null && ser.TmdbCode.HasValue)
        {
            return (TVDoc.ProviderType.TMDB, ser.TmdbCode.Value);
        }
        throw new MediaNotIdentifiedException();
    }

    public static async Task<CachedMovieInfo?> ParseHintsAsync(PossibleNewMovie movie, bool showErrorMsgBox, CancellationToken token)
    {
        try
        {
            Match mat = Regex.Match(movie.RefinedHint.Trim(), @"\s(\d{4})$");
            if (mat.Success)
            {
                int newPossibleYear = mat.Groups[1].Value.ToInt(0);

                //Try removing any year
                string showNameNoYear = movie.RefinedHint.RemoveYearFromEnd();

                //Remove anything we can from hint to make it cleaner and hence more likely to match
                string refinedHint = showNameNoYear;

                if (string.IsNullOrWhiteSpace(refinedHint))
                {
                    Logger.Info($"Ignoring {movie.RefinedHint} as it refines to nothing.");
                    return null;
                }

                if (movie.RefinedHint.Equals(refinedHint, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                movie.RefinedHint = refinedHint;
                movie.PossibleYear ??= newPossibleYear;

                return await GetMovieAsync(movie, new Locale(), showErrorMsgBox, token);
            }
        }
        catch (RegexMatchTimeoutException ex)
        {
            Logger.Warn(ex, $"Could not parse hints for new movie");
        }
        return null;
    }

    public static async Task<CachedMovieInfo?> GetMovieAsync(PossibleNewMovie show, Locale preferredLocale, bool showErrorMsgBox, CancellationToken token) => await TMDB.LocalCache.Instance.SearchMovieAsync(show.RefinedHint, show.PossibleYear, preferredLocale, showErrorMsgBox, false, token);
}

[Serializable]
internal class MediaNotIdentifiedException : Exception
{
    public MediaNotIdentifiedException()
    {
    }

    public MediaNotIdentifiedException(string? message) : base(message)
    {
    }

    public MediaNotIdentifiedException(string? message, Exception? innerException) : base(message, innerException)
    {
    }
}

class IdentifyByMovieRefinedHint() : PossibleMediaIdentifier, IPossibleMovieIdentifier
{
    public async Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewMovie movie, bool showErrorMsgBox, CancellationToken token)
    {
        Locale localeToUse = new(TVSettings.Instance.TMDBLanguage);
        //Do a Search on TMDB
        CachedMovieInfo? ser = await TMDB.LocalCache.Instance.SearchMovieAsync(movie.RefinedHint, movie.PossibleYear, localeToUse, showErrorMsgBox,false, token);
        if (ser != null && ser.TmdbCode.HasValue)
        {
            return (TVDoc.ProviderType.TMDB, ser.TmdbCode.Value);
        }
        throw new MediaNotIdentifiedException();
    }
}

class IdentifyBySearchName(ShowLibrary library) : PossibleMediaIdentifier, IPossibleTVShowIdentifier
{
    public async Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewTvShow show, bool showErrorMsgBox, CancellationToken token)
    {
        Locale localeToUse = new(TVSettings.Instance.PreferredTVDBLanguage);

        string showName = GuessShowName(show, library);

        CachedSeriesInfo? ser = await TheTVDB.LocalCache.Instance.SearchSeriesAsync(showName, showErrorMsgBox, localeToUse, token);
        if (ser != null && ser.TvdbId.HasValue)
        {
            return (TVDoc.ProviderType.TheTVDB, ser.TvdbId.Value);
        }

        throw new MediaNotIdentifiedException();
    }
}

class IdentifyFromNFOFiles : PossibleMediaIdentifier, IPossibleTVShowIdentifier, IPossibleMovieIdentifier
{
    public async Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewTvShow show, bool showErrorMsgBox, CancellationToken token)
    {
        List<string> possibleFilenames = ["series.xml", "tvshow.nfo"];
        foreach (string fileName in possibleFilenames)
        {
            try
            {
                IEnumerable<FileInfo> files = show.FindFiles(fileName);
                if (files.IsAny())
                {
                    foreach (int? x in files.Select(FindTvdbShowCode).OfType<int>().Where(x => x != -1))
                    {
                        return (TVDoc.ProviderType.TheTVDB, x.Value);
                    }
                }
            }
            catch (System.IO.DirectoryNotFoundException e)
            {
                Logger.Warn($"Could not look in {fileName} for any ShowCodes {e.ErrorText()}");
            }
            catch (UnauthorizedAccessException e)
            {
                Logger.Warn($"Could not look in {fileName} for any ShowCodes {e.ErrorText()}");
            }
            catch (NotSupportedException e)
            {
                Logger.Warn($"Could not look in {fileName} for any ShowCodes {e.ErrorText()}");
            }
            catch (System.IO.IOException e)
            {
                Logger.Warn($"Could not look in {fileName} for any ShowCodes {e.ErrorText()}");
            }
        }
        throw new MediaNotIdentifiedException();
    }
    public async Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewMovie movie, bool showErrorMsgBox, CancellationToken token)
    {
        Locale preferredLocale = new();

        try{
            int? tvdbId = FindShowCode(movie ,"tvdbid", "tvdb").ToInt();
            if (tvdbId.HasValue)
            {
                CachedMovieInfo? s3 = await TheTVDB.LocalCache.Instance.GetMovieAndDownloadAsync(movie, preferredLocale, showErrorMsgBox, new ThreadSafeCounter(), 1, token);

                if (s3 != null && s3.TvdbCode.HasValue)
                {
                    return (TVDoc.ProviderType.TheTVDB, s3.TvdbCode.Value);
                }
            }
        }
        catch (MediaNotFoundException ex)
        {
            //not really an issue so we can continue
            Logger.Warn($"Could not match the possible movie (MediaNotFoundException: {ex.Message}): {movie}");
        }
        catch (SourceConnectivityException ex)
        {
            Logger.Warn($"Could not match the possible movie (SourceConnectivityException: {ex.Message}): {movie}");
        }
        catch (SourceConsistencyException ex)
        {
            Logger.Error(ex, $"Could not match the possible movie: {movie}");
        }
        catch (OperationCanceledException oce)
        {
            Logger.LogOperationCanceledException($"Cancelled Download of: {movie}", oce);
        }
        catch (GeneralHttpException ex)
        {
            Logger.Error(ex, $"Could not match the possible movie: {movie}");
        }
        catch (AggregateException ex)
        {
            Logger.Error(ex, $"Could not match the possible movie: {movie}");
        }

        try{
        //Lookup based on TMDB ID Being Present
        int? tmdbId = FindShowCode(movie, "tmdbid", "tmdb").ToInt();
        int? tmdbCode = await ValidateOnTMDBAsync(tmdbId, preferredLocale, MediaConfiguration.MediaType.movie, token);
            if (tmdbCode.HasValue)
            {
                return (TVDoc.ProviderType.TMDB, tmdbCode.Value);
            }
        }
        catch (MediaNotFoundException ex)
        {
            //not really an issue so we can continue
            Logger.Warn($"Could not match the possible movie (MediaNotFoundException: {ex.Message}): {movie}");
        }
        catch (SourceConnectivityException ex)
        {
            Logger.Warn($"Could not match the possible movie (SourceConnectivityException: {ex.Message}): {movie}");
        }
        catch (OperationCanceledException oce)
        {
            Logger.LogOperationCanceledException($"Cancelled Download of: {movie}", oce);
        }
        catch (SourceConsistencyException ex)
        {
            Logger.Error(ex, $"Could not match the possible movie: {movie}");
        }
        catch (GeneralHttpException ex)
        {
            Logger.Error(ex, $"Could not match the possible movie: {movie}");
        }
        catch (AggregateException ex)
        {
            Logger.Error(ex, $"Could not match the possible movie: {movie}");
        }

        try
        {
            string? imdbToTest = null;
            string? imdbId = FindShowCode(movie, "imdbid", "imdb");
            if (imdbId.HasValue())
            {
                imdbToTest = imdbId;
            }
            else
            {
                string? id = FindShowCode(movie, "id", "id");
                if (id?.StartsWith("tt", StringComparison.OrdinalIgnoreCase) ?? false)
                {
                    imdbToTest = id;
                }
            }

            if (imdbToTest.HasValue())
            {
                CachedMovieInfo? s = await TMDB.LocalCache.Instance.LookupMovieByImdbAsync(imdbToTest, preferredLocale, token);
                if (s != null && s.TmdbCode.HasValue)
                {
                    return (TVDoc.ProviderType.TMDB, s.TmdbCode.Value);
                }
            }
        }
        catch (MediaNotFoundException ex)
        {
            //not really an issue so we can continue
            Logger.Warn($"Could not match the possible movie (MediaNotFoundException: {ex.Message}): {movie}");
        }
        catch (SourceConnectivityException ex)
        {
            Logger.Warn($"Could not match the possible movie (SourceConnectivityException: {ex.Message}): {movie}");
        }
        catch (SourceConsistencyException ex)
        {
            Logger.Error(ex, $"Could not match the possible movie: {movie}");
        }
        catch (OperationCanceledException oce)
        {
            Logger.LogOperationCanceledException($"Cancelled Download of: {movie}", oce);
        }
        catch (GeneralHttpException ex)
        {
            Logger.Error(ex, $"Could not match the possible movie: {movie}");
        }
        catch (AggregateException ex)
        {
            Logger.Error(ex, $"Could not match the possible movie: {movie}");
        }

        throw new MediaNotIdentifiedException();
    }

    protected static string? FindShowCode(PossibleNewMovie movie, string simpleIdCode, string uniqueIdCode)
    {
        List<string> possibleFilenames = [$"{movie.movieStub}.nfo", $"{movie.movieStub}.xml"];
        foreach (string fileName in possibleFilenames)
        {
            try
            {
                IEnumerable<FileInfo> files = [.. movie.Directory.EnumerateFiles(fileName)];
                if (files.IsAny())
                {
                    foreach (string x in files.Select(info => FindShowCode(info, simpleIdCode, uniqueIdCode)).ValidStrings())
                    {
                        return x;
                    }
                }
            }
            catch (System.IO.DirectoryNotFoundException e)
            {
                Logger.Warn($"Could not look in {fileName} for any ShowCodes {e.ErrorText()}");
            }
            catch (UnauthorizedAccessException e)
            {
                Logger.Warn($"Could not look in {fileName} for any ShowCodes {e.ErrorText()}");
            }
            catch (NotSupportedException e)
            {
                Logger.Warn($"Could not look in {fileName} for any ShowCodes {e.ErrorText()}");
            }
            catch (System.IO.IOException e)
            {
                Logger.Warn($"Could not look in {fileName} for any ShowCodes {e.ErrorText()}");
            }
        }

        //Can't find it
        return null;
    }

    private static string? FindShowCode(FileInfo file, string simpleIdCode, string? uniqueIdCode)
    {
        try
        {
            using System.IO.StreamReader? streamReader = file.OpenText();
            using XmlReader reader = XmlReader.Create(streamReader);
            while (reader.Read())
            {
                if (reader.Name == simpleIdCode && reader.IsStartElement())
                {
                    string s = reader.ReadElementContentAsString();
                    if (s.HasValue())
                    {
                        return s;
                    }
                }

                if (reader.Name == "uniqueid" && reader.IsStartElement() &&
                    reader.GetAttribute("type") == uniqueIdCode)
                {
                    string s = reader.ReadElementContentAsString();
                    if (s.HasValue())
                    {
                        return s;
                    }
                }
            }
        }
        catch (XmlException xe)
        {
            Logger.Warn($"Could not parse {file.FullName} to try and see whether there is any Ids inside, got {xe.ErrorText()}");
        }
        catch (System.IO.IOException xe)
        {
            Logger.Warn($"Could not parse {file.FullName} to try and see whether there is any Ids inside, got {xe.ErrorText()}");
        }
        catch (UnauthorizedAccessException xe)
        {
            Logger.Warn($"Could not parse {file.FullName} to try and see whether there is any Ids inside, got {xe.ErrorText()}");
        }
        catch (OperationCanceledException xe)
        {
            Logger.Warn($"Could not parse {file.FullName} to try and see whether there is any Ids inside, got {xe.ErrorText()}");
        }
        catch (Exception e)
        {
            Logger.Error($"Could not parse {file.FullName} to try and see whether there is any Ids inside. Got a {e.ErrorText()}");
        }

        return null;
    }

    private static int? FindTvdbShowCode(FileInfo file)
    {
        var s = FindShowCode(file, "tvdbid", "tvdb");
        bool success = int.TryParse(s, out int x);
        if (success && x != -1)
        {
            return x;
        }
        return null;
    }
}


class IdentifyFromFilenameCodes : PossibleMediaIdentifier, IPossibleTVShowIdentifier, IPossibleMovieIdentifier
{
    public async Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewTvShow show, bool showErrorMsgBox, CancellationToken token)
    {
        Locale preferredLocale = new();
        (string codeType, int code)? x = FileHelper.ExtractIdsFrom(show.FolderName);
        if (x.HasValue) //todo - add check for one folder per show
        {
            (string? codeType, int code) = x.Value;
            switch (codeType.ToUpper())
            {
                case "TVDB":
                    int? tvDBCode = await ValidateOnTVDBAsync(code, preferredLocale, showErrorMsgBox, MediaConfiguration.MediaType.tv, token);

                    if (tvDBCode != null)
                    {
                        return (TVDoc.ProviderType.TheTVDB, tvDBCode.Value);
                    }
                    break;
                case "TMDB":
                    int? tmdbCodeA = await ValidateOnTMDBAsync(code, preferredLocale, MediaConfiguration.MediaType.tv, token);
                    if (tmdbCodeA.HasValue)
                    {
                        return (TVDoc.ProviderType.TMDB, tmdbCodeA.Value);
                    }
                    break;
                case "IMDB":
                    CachedSeriesInfo? s = await TMDB.LocalCache.Instance.LookupTVShowByImdbAsync($"tt{code:D7}" , preferredLocale, token);
                    if (s != null && s.TmdbCode.HasValue)
                    {
                        return (TVDoc.ProviderType.TMDB, s.TmdbCode.Value);
                    }
                    break;
                case "TVMAZE":
                    int? tvMazeId = await ValidateOnTVMazeAsync(code, preferredLocale, token);
                    if (tvMazeId != null)
                    {
                        return (TVDoc.ProviderType.TVmaze, tvMazeId.Value);
                    }
                    break;
                default:
                    //nothing to do, as this is not valid for a tv show
                    Logger.Error($"BULK ADD AUTO ID: could not identify {show.Name} ({show.FolderName}) based on {codeType} = {code} as this is not a valid code type for a tv show");
                    break;
            }
            ;
        }
        throw new MediaNotIdentifiedException();
    }

    private static (string codeType, int code)? GetCodeFromNames(PossibleNewMovie movie)
    {
        string filename = GetFilename(movie);
        string foldername = GetFolderName(movie);
        var x = FileHelper.ExtractIdsFrom(filename);
        if (x.HasValue)
        {
            return x;
        }
        var y = FileHelper.ExtractIdsFrom(foldername);
        if (y.HasValue)
        {
            return y;
        }
        return null;
    }
    private static string GetFilename(PossibleNewMovie movie) => movie.movieFile.Name;
    private static string GetFolderName(PossibleNewMovie movie) => movie.movieFile.Directory.Name;
    public async Task<(ProviderType type, int code)> IdentifyAsync(PossibleNewMovie movie, bool showErrorMsgBox, CancellationToken token)
    {
        Locale preferredLocale = new();
        (string codeType, int code)? x = GetCodeFromNames(movie);
        if (x.HasValue)
        {
            (string? codeType, int code) = x.Value;
            switch (codeType.ToUpper())
            {
                case "TVDB":
                    int? tvDBCode = await ValidateOnTVDBAsync(code, preferredLocale, showErrorMsgBox, MediaConfiguration.MediaType.movie, token);
                    if (tvDBCode != null)
                    {
                        return (TVDoc.ProviderType.TheTVDB, tvDBCode.Value);
                    }
                    break;
                case "TMDB":
                    int? tmdbCodeA = await ValidateOnTMDBAsync(code, preferredLocale, MediaConfiguration.MediaType.movie, token);
                    if (tmdbCodeA.HasValue)
                    {
                        return (TVDoc.ProviderType.TMDB, tmdbCodeA.Value);
                    }
                    break;
                case "IMDB":
                    CachedMovieInfo? s = await TMDB.LocalCache.Instance.LookupMovieByImdbAsync($"tt{code:D7}", preferredLocale, token);
                    if (s != null && s.TmdbCode.HasValue)
                    {
                        return (TVDoc.ProviderType.TMDB, s.TmdbCode.Value);
                    }
                    break;
                case "TVMAZE":
                    //nothing to do, as this is not valid for a movie
                    break;
                default:
                    //nothing to do, as this is not valid for a movie
                    Logger.Error($"BULK ADD AUTO ID: could not identify {movie.Name} ({movie.movieFile.FullName}) based on {codeType} = {code} as this is not a valid code type for a movie");
                    break;
            }
            ;
        }

        throw new MediaNotIdentifiedException();
    }
}
