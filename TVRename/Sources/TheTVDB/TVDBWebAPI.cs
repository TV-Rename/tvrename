//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using Humanizer;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using System.IO;
using System.Net;
using System.Net.Http;


namespace TVRename.TheTVDB;

public static class TvdbWebApi
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    #region Login
    // ReSharper disable once InconsistentNaming
    private static readonly TokenProvider TokenProvider = new();
    private static async Task LoginAsync(bool forceReconnect, CancellationToken token)
    {
        if (forceReconnect)
        {
            TokenProvider.Reset();
        }
        await TokenProvider.EnsureValidAsync(token);
    }

    // ReSharper disable once InconsistentNaming
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    public static async Task<bool> TVDBLoginAsync(CancellationToken token)
    {
        const string ERROR_MESSAGE = "Failed to obtain token from TVDB";
        try
        {
            await LoginAsync(false, token);
            return true;
        }
        catch (WebException ex)
        {
            Logger.LogWebException(ERROR_MESSAGE, ex);
            throw new SourceConnectivityException(ERROR_MESSAGE, ex);
        }
        catch (HttpRequestException wex)
        {
            Logger.LogHttpRequestException(ERROR_MESSAGE, wex);
            throw new SourceConnectivityException(ERROR_MESSAGE, wex);
        }
        catch (AggregateException ex) when (ex.InnerException is HttpRequestException wex)
        {
            Logger.LogHttpRequestException(ERROR_MESSAGE, wex);
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(ERROR_MESSAGE, wex);
        }
        catch (IOException ex)
        {
            Logger.LogIoException(ERROR_MESSAGE, ex);
            throw new SourceConnectivityException(ERROR_MESSAGE, ex);
        }
    }

    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    public static async Task<bool> ReConnectAsync(CancellationToken token)
    {
        const string ERROR_MESSAGE = "Failed to renew token from TVDB";
        try
        {
            await LoginAsync(true, token);
            return true;
        }
        catch (WebException ex)
        {
            Logger.LogWebException(ERROR_MESSAGE, ex);
            throw new SourceConnectivityException(ERROR_MESSAGE, ex);
        }
        catch (HttpRequestException wex)
        {
            Logger.LogHttpRequestException(ERROR_MESSAGE, wex);
            throw new SourceConnectivityException(ERROR_MESSAGE, wex);
        }
        catch (AggregateException ex) when (ex.InnerException is HttpRequestException wex)
        {
            Logger.LogHttpRequestException(ERROR_MESSAGE, wex);
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(ERROR_MESSAGE, wex);
        }
        catch (IOException ex)
        {
            Logger.LogIoException(ERROR_MESSAGE, ex);
            throw new SourceConnectivityException(ERROR_MESSAGE, ex);
        }
    }
    #endregion

    #region DB access

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    /// <exception cref="MediaNotFoundException">If the show/movie is not found</exception>
    // ReSharper disable once UnusedMember.Local
    private static async Task<JObject> GetUrlWithErrorHandlingAsync(ISeriesSpecifier? code, string uri, Language language, CancellationToken token)
    {
        return await HandleWebErrorsWithNotFoundForAsync(
            async () =>
            {
                Logger.Trace($"   Downloading {uri} in {language.EnglishName} ({language.TVDBCode()}");
                string message = $"Error obtaining {uri} in {language.EnglishName} ({language.TVDBCode()})";
                return await JsonHttpGetRequestAsync(uri, null, TokenProvider, language.TVDBCode(), true, token)
                       ?? throw new SourceConsistencyException(message, TVDoc.ProviderType.TheTVDB);
            },
            $"Error obtaining {code?.Media.PrettyPrint()} with id={code} Looking for {uri} (in {language}), but got an error:",
            code,
            $"{code?.Media.PrettyPrint()} with TVDB Id {code} is no longer found on TVDB. ({uri}) Please Update",
            token
        );
    }

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    private static async Task<JObject> GetUrlAsync(string uri, Language language, CancellationToken token)
    {
        return await HandleWebErrorsForAsync(
            async () =>
            {
                Logger.Trace($"   Downloading {uri} in {language.EnglishName} ({language.TVDBCode()}");
                string message = $"Error obtaining {uri} in {language.EnglishName} ({language.TVDBCode()})";

                return await JsonHttpGetRequestAsync(uri, null, TokenProvider, language.TVDBCode(), true, token)
                       ?? throw new SourceConsistencyException(message, TVDoc.ProviderType.TheTVDB);
            },
            $"Error obtaining {uri} (in {language}), but got an error:"
        );
    }

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="WebException">Regular WebExceptions</exception>
    private static async Task<JObject> GetUrlAsync(string uri, Language language, string errorMessage, CancellationToken token)
    => await JsonHttpGetRequestAsync(uri, null, TokenProvider, language.TVDBCode(), true, token)
       ?? throw new SourceConsistencyException(errorMessage, TVDoc.ProviderType.TheTVDB);
    private static async Task<JObject?> JsonHttpGetRequestAsync(string url, Dictionary<string, string?>? parameters, TokenProvider? authToken, bool retry, CancellationToken token) =>
        await JsonHttpGetRequestAsync(url, parameters, authToken, string.Empty, retry, token);
    private static async Task<JObject?> JsonHttpGetRequestAsync(string url, Dictionary<string, string?>? parameters, TokenProvider? authToken, string lang, bool retry, CancellationToken token)
    {
        string fullUrl = url + HttpHelper.GetHttpParameters(parameters);

        string? response = null;

        async Task Operation(CancellationToken cancellationToken)
        {
            response = await HttpRequestAsync("GET", fullUrl, "application/json", authToken, lang, cancellationToken);
        }

        if (retry)
        {
            await HttpHelper.RetryOnExceptionAsync(3, 2.Seconds(), fullUrl, _ => true, Operation, async () => { authToken?.EnsureValidAsync(token); }, token).ConfigureAwait(false);
        }
        else
        {
            await Operation(token);
        }

        try
        {
            return response.HasValue() ? JObject.Parse(response) : null;
        }
        catch (JsonReaderException)
        {
            const string ERROR_ON_END = @"{""Error"":""Not authorized""}";
            if (response.HasValue() && response.EndsWith(ERROR_ON_END, StringComparison.Ordinal) && response.Length > ERROR_ON_END.Length)
            {
                return JObject.Parse(response.TrimEnd(ERROR_ON_END));
            }
            throw;
        }
    }
    private static async Task<string> HttpRequestAsync(string method, string url, string contentType, TokenProvider? authToken, string lang, CancellationToken token)
        => await HttpHelper.HttpRequestAsync(method, url, null, contentType, await AuthToken(authToken, token), lang, token);

    private static async Task<string?> AuthToken(TokenProvider? authToken, CancellationToken token)
    {
        if (authToken is null) return string.Empty;

        return await authToken.GetTokenAsync(token);
    }

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    private static async Task<T> HandleWebErrorsForAsync<T>(Func<Task<T>> webCall, string errorMessage)
    {
        try
        {
            return await webCall();
        }
        catch (IOException ioex)
        {
            Logger.LogIoException($"Error {errorMessage}:", ioex);
            throw new SourceConnectivityException(errorMessage + " - " + ioex.LoggableDetails(), ioex);
        }
        catch (WebException ex)
        {
            Logger.LogWebException($"Error {errorMessage}:", ex);
            throw new SourceConnectivityException(errorMessage + " - " + ex.LoggableDetails(), ex);
        }
        catch (AggregateException ex) when (ex.InnerException is WebException wex)
        {
            Logger.LogWebException($"Error {errorMessage}:", wex);
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(errorMessage + " - " + wex.LoggableDetails(), wex);
        }
        catch (HttpRequestException ex)
        {
            Logger.LogHttpRequestException($"Error {errorMessage}:", ex);
            throw new SourceConnectivityException(errorMessage + " - " + ex.LoggableDetails(), ex);
        }
        catch (AggregateException ex) when (ex.InnerException is HttpRequestException wex)
        {
            Logger.LogHttpRequestException($"Error {errorMessage}:", wex);
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(errorMessage + " - " + wex.LoggableDetails(), wex);
        }
        catch (OperationCanceledException ex)
        {
            Logger.LogOperationCanceledException($"Error {errorMessage}:", ex);
            throw new SourceConnectivityException(errorMessage + " - " + ex.LoggableDetails(), ex);
        }
        catch (AggregateException ex) when (ex.InnerException is OperationCanceledException wex)
        {
            Logger.LogOperationCanceledException($"Error {errorMessage}:", wex);
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(errorMessage + "- " + wex.LoggableDetails(), wex);
        }
    }

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    /// <exception cref="MediaNotFoundException">If the show/movie is not found</exception>
    private static async Task<T> HandleWebErrorsWithNotFoundForAsync<T>(Func<Task<T>> webCall, string errorMessage, ISeriesSpecifier? code, string? notFoundMessage, CancellationToken cancellationToken)
    {
        try
        {
            return await webCall();
        }
        catch (IOException ioex)
        {
            Logger.LogIoException($"Error {errorMessage}:", ioex);
            throw new SourceConnectivityException(errorMessage + " - " + ioex.LoggableDetails(), ioex);
        }
        catch (OperationCanceledException ex)
        {
            Logger.LogOperationCanceledException($"Error {errorMessage}:", ex);
            throw new SourceConnectivityException(errorMessage + " - " + ex.LoggableDetails(), ex);
        }
        catch (AggregateException ex) when (ex.InnerException is OperationCanceledException wex)
        {
            Logger.LogOperationCanceledException($"Error {errorMessage}:", wex);
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(errorMessage + "- " + wex.LoggableDetails(), wex);
        }
        catch (WebException ex)
        {
            await ProcessWebException(ex, errorMessage, code, notFoundMessage, cancellationToken);
        }
        catch (AggregateException ex) when (ex.InnerException is WebException wex)
        {
            await ProcessWebException(wex, errorMessage, code, notFoundMessage, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            await ProcessHttpRequestException(ex, errorMessage, code, notFoundMessage, cancellationToken);
        }
        catch (AggregateException ex) when (ex.InnerException is HttpRequestException wex)
        {
            await ProcessHttpRequestException(wex, errorMessage, code, notFoundMessage, cancellationToken);
        }

        throw new SourceConnectivityException("Failed to execute");//should never happen - just to appease compiler

        static async Task ProcessWebException(WebException ex, string errorMessage, ISeriesSpecifier? code, string? notFoundMessage, CancellationToken token)
        {
            if (ex.Is404() && code != null)
            {
                await RaiseNotFoundIfNeeded(notFoundMessage ?? errorMessage, code, token);
            }
            Logger.LogWebException($"Error {errorMessage}:", ex);
            throw new SourceConnectivityException(errorMessage + " - " + ex.LoggableDetails(), ex);
        }
        static async Task ProcessHttpRequestException(HttpRequestException ex, string errorMessage, ISeriesSpecifier? code, string? notFoundMessage, CancellationToken cancellationToken)
        {
            if (ex.Is404() && code != null)
            {
                await RaiseNotFoundIfNeeded(notFoundMessage ?? errorMessage, code, cancellationToken);
            }
            Logger.LogHttpRequestException($"Error {errorMessage}:", ex);
            throw new SourceConnectivityException(errorMessage + " - " + ex.LoggableDetails(), ex);
        }
        static async Task RaiseNotFoundIfNeeded(string message, ISeriesSpecifier code, CancellationToken token)
        {
            if (await TvdbIsUp(token))
            {
                Logger.Warn(message);
                throw new MediaNotFoundException(code, message, TVDoc.ProviderType.TheTVDB, TVDoc.ProviderType.TheTVDB, code.Media);
            }
        }
    }
    private static async Task<bool> TvdbIsUp(CancellationToken token)
    {
        JObject? jsonResponse;
        try
        {
            //Deliberately send no authToken, so that it should fail if it's up
            jsonResponse = await JsonHttpGetRequestAsync(TokenProvider.TVDB_API_URL, null, null, false, token);
        }
        catch (WebException ex)
        {
            //we expect an Unauthorised response - so we know the site is up
            if (ex is { Status: WebExceptionStatus.ProtocolError, Response: HttpWebResponse resp })
            {
                return resp.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => true,
                    HttpStatusCode.Forbidden => true,
                    HttpStatusCode.NotFound => false,
                    HttpStatusCode.OK => true,
                    _ => false
                };
            }

            return false;
        }
        catch (HttpRequestException hex)
        {
            //we expect an Unauthorised response - so we know the site is up

            return hex.StatusCode switch
            {
                HttpStatusCode.Unauthorized => true,
                HttpStatusCode.Forbidden => true,
                HttpStatusCode.NotFound => false,
                HttpStatusCode.OK => true,
                _ => false
            };
        }
        catch (AggregateException aex) when (aex.InnerException is HttpRequestException ex)
        {
            //we expect an Unauthorised response - so we know the site is up

            return ex.StatusCode switch
            {
                HttpStatusCode.Unauthorized => true,
                HttpStatusCode.Forbidden => true,
                HttpStatusCode.NotFound => false,
                HttpStatusCode.OK => true,
                _ => false
            };
        }
        return jsonResponse?.HasValues ?? false;
    }
    #endregion

    #region Simple Queries
    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    internal static async Task<JObject> DownloadMovieTranslationsAsync(ISeriesSpecifier code, Language language, CancellationToken token)
    {
        string uri = $"{TokenProvider.TVDB_API_URL}/movies/{code.TvdbId}/translations/{language.TVDBCode()}";
        string errorMessage = $"obtaining translations for {code} in {language.EnglishName}";

        return await HandleWebErrorsForAsync(async () => await GetUrlAsync(uri, language, errorMessage, token), errorMessage);
    }
    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    internal static async Task<JObject> DownloadSeriesTranslationsAsync(ISeriesSpecifier code, Language language, CancellationToken token)
    {
        string uri = $"{TokenProvider.TVDB_API_URL}/series/{code.TvdbId}/translations/{language.TVDBCode()}";
        string errorMessage = $"obtaining translations for {code.TvdbId} in {language.EnglishName}";

        return await HandleWebErrorsForAsync(async () => await GetUrlAsync(uri, language, errorMessage, token), errorMessage);
    }

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    internal static async Task<JObject?> DownloadEpisodeAsync(string showName, int episodeId, Language language, CancellationToken token)
    {
        string errorMessage = $"Error obtaining {showName} episode[{episodeId}]:";
        string uri = $"{TokenProvider.TVDB_API_URL}/episodes/{episodeId}";
        string requestLangCode = language.Abbreviation;

        return await HandleWebErrorsForAsync(
            async () => await JsonHttpGetRequestAsync(uri, null, TokenProvider, requestLangCode, true, token),
            errorMessage);
    }
    // ReSharper disable once UnusedMember.Local

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    internal static async Task<JObject> ImageTypesAsync(CancellationToken token)
    {
        string uri = $"{TokenProvider.TVDB_API_URL}/artwork/types";
        return await GetUrlAsync(uri, Languages.Instance.FallbackLanguage, token);
    }
    // ReSharper disable once UnusedMember.Local
    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    internal static async Task<JObject> GetSeasonAsync(ISeriesSpecifier code, Language language, int seasonId, CancellationToken token)
    {
        string errorMessage = $"Error obtaining season {seasonId} in {language.EnglishName} episodes for [{code}]:";
        string uri = $"{TokenProvider.TVDB_API_URL}/seasons/{seasonId}/extended";

        return await HandleWebErrorsForAsync(async () => await GetUrlAsync(uri, language, errorMessage, token), errorMessage);
    }

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    internal static async Task<JObject> GetSeriesEpisodesOfTypeAsync(ISeriesSpecifier code, Language language, ProcessedSeason.SeasonType type, CancellationToken token)
    {
        string uri = $"{TokenProvider.TVDB_API_URL}/series/{code.TvdbId}/episodes/{type.PrettyPrint()}";
        string errorMessage = $"Error obtaining {type.PrettyPrint()} episodes for [{code}] in {language.EnglishName}:";

        return await HandleWebErrorsForAsync(async () => await GetUrlAsync(uri, language, errorMessage, token), errorMessage);
    }

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    internal static async Task<JObject> GetSeasonEpisodesAsync(ISeriesSpecifier code, Language language, int seasonId, CancellationToken token)
    {
        string errorMessage = $"Error obtaining episodes for [{code}] in {language.TVDBCode()} for season [{seasonId}]:";
        string uri = $"{TokenProvider.TVDB_API_URL}/seasons/{seasonId}/extended";

        return await HandleWebErrorsForAsync(async () => await GetUrlAsync(uri, language, errorMessage, token), errorMessage);
    }
    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    internal static async Task<JObject> GetEpisodeTranslationsAsync(ISeriesSpecifier code, Language language, int episodeId, CancellationToken token)
    {
        string errorMessage = $"Error obtaining episode [{episodeId}] for [{code}] in {language.EnglishName}:";
        string uri = $"{TokenProvider.TVDB_API_URL}/episodes/{episodeId}/translations/{language.TVDBCode()}";

        return await HandleWebErrorsForAsync(async () => await GetUrlAsync(uri, language, errorMessage, token), errorMessage);
    }
    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    /// <exception cref="MediaNotFoundException">If the show/movie is not found</exception>
    internal static async Task<JObject> DownloadMovieAsync(ISeriesSpecifier code, Language language, CancellationToken token)
    {
        string errorMessage = $"Error obtaining movie {code} in {language.EnglishName}:";
        string notFoundMessage = $"Movie with Id {code} is no longer available from TVDB (got a 404), please update.";
        string uri = $"{TokenProvider.TVDB_API_URL}/movies/{code.TvdbId}/extended";

        return await HandleWebErrorsWithNotFoundForAsync(async () => await GetUrlAsync(uri, language, errorMessage, token), errorMessage, code, notFoundMessage, token);
    }
    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    /// <exception cref="MediaNotFoundException">If the show/movie is not found</exception>
    internal static async Task<JObject> DownloadSeriesAsync(ISeriesSpecifier code, Language language, CancellationToken token)
    {
        string errorMessage = $"Error obtaining TV series {code} in {language.EnglishName}:";
        string notFoundMessage = $"Show with Id {code} is no longer available from TVDB (got a 404), please update.";
        string uri = $"{TokenProvider.TVDB_API_URL}/series/{code.TvdbId}/extended";

        return await HandleWebErrorsWithNotFoundForAsync(async () => await GetUrlAsync(uri, language, errorMessage, token), errorMessage, code, notFoundMessage, token);
    }

    /// <exception cref="SourceConsistencyException">If there is a problem with what is returned</exception>
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    internal static async Task<JObject?> GetUpdatesAsync(long updateFromEpochTime, int pageNumber, CancellationToken token)
    {
        string errorMessage = $"Error obtaining lastupdated query since (local) {updateFromEpochTime}:{pageNumber}";
        string url = $"{TokenProvider.TVDB_API_URL}/updates";
        Dictionary<string, string?> parameters = new() { { "since", updateFromEpochTime.ToString() }, { "page", pageNumber.ToString() } };

        return await HandleWebErrorsForAsync(
            async () => await JsonHttpGetRequestAsync(url, parameters, TokenProvider, TVSettings.Instance.PreferredTVDBLanguage.Abbreviation, true, token)
            , errorMessage);
    }
    #endregion

    #region Custom Search Query
    /// <exception cref="SourceConnectivityException">If there is a problem connecting</exception>
    internal static async Task<JObject?> SearchResponseAsync(string text, MediaConfiguration.MediaType type, Language language, CancellationToken token)
    {
        //This is separate from the main queries as we want to handle 404s differently

        string errorMessage = $"Error obtaining results for search term '{text}':";
        string notFoundMessage = $"Could not find any search results for {text} in {language.TVDBCode()}";
        string uri = $"{TokenProvider.TVDB_API_URL}/search";

        try
        {
            return await JsonHttpGetRequestAsync(uri, GenerateParmeters(text, type), TokenProvider, language.TVDBCode(), true, token);
        }
        catch (WebException ex)
        {
            if (ex.Is404())
            {
                Logger.Info(notFoundMessage);
            }
            else
            {
                Logger.LogWebException(errorMessage, ex);
                throw new SourceConnectivityException(errorMessage + "-" + ex.LoggableDetails(), ex);
            }
        }
        catch (HttpRequestException wex)
        {
            if (wex.Is404())
            {
                Logger.Info(notFoundMessage);
            }
            else
            {
                Logger.LogHttpRequestException(errorMessage, wex);
                throw new SourceConnectivityException(errorMessage + "-" + wex.LoggableDetails(), wex);
            }
        }
        catch (AggregateException ex) when (ex.InnerException is HttpRequestException wex)
        {
            if (wex.Is404())
            {
                Logger.Info(notFoundMessage);
            }
            else
            {
                Logger.LogHttpRequestException(errorMessage, wex);
                throw new SourceConnectivityException(errorMessage + "-" + wex.LoggableDetails(), ex);
            }
        }
        catch (IOException ioex)
        {
            Logger.LogIoException($"Error {errorMessage}:", ioex);
            throw new SourceConnectivityException(errorMessage + " - " + ioex.LoggableDetails(), ioex);
        }
        catch (OperationCanceledException ex)
        {
            Logger.LogOperationCanceledException($"Error {errorMessage}:", ex);
            throw new SourceConnectivityException(errorMessage + " - " + ex.LoggableDetails(), ex);
        }
        catch (AggregateException ex) when (ex.InnerException is OperationCanceledException wex)
        {
            Logger.LogOperationCanceledException($"Error {errorMessage}:", wex);
            // ReSharper disable once ThrowFromCatchWithNoInnerException
            throw new SourceConnectivityException(errorMessage + "- " + wex.LoggableDetails(), wex);
        }
        return null;

        static Dictionary<string, string?> GenerateParmeters(string text, MediaConfiguration.MediaType media)
        {
            return media switch
            {
                MediaConfiguration.MediaType.tv => new Dictionary<string, string?> { { "q", text }, { "type", "series" } },
                MediaConfiguration.MediaType.movie => new Dictionary<string, string?> { { "q", text }, { "type", "movie" } },
                MediaConfiguration.MediaType.both => new Dictionary<string, string?> { { "q", text } },
                _ => throw new ArgumentOutOfRangeException(nameof(media), media, null)
            };
        }
    }
    #endregion
}
