//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using CloudFlareUtilities;
using Humanizer;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Polly;
using Polly.Retry;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;


namespace TVRename;

public static class HttpHelper
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    // HttpClient is intended to be instantiated once per application, rather than per-use.
    private static readonly HttpClient Client = new();

    /// <exception cref="System.IO.DirectoryNotFoundException">The specified path is invalid, (for example, it is on an unmapped drive).</exception>
    /// <exception cref="UnauthorizedAccessException"><paramref name="path" /> specified a directory.  
    ///  -or-  
    ///  The caller does not have the required permission.</exception>
    /// <exception cref="System.IO.FileNotFoundException">The file specified in <paramref name="path" /> was not found.</exception>
    /// <exception cref="System.IO.IOException">An I/O error occurred while opening the file.</exception>
    internal static MultipartFormDataContent AddFile(this MultipartFormDataContent @this,
        string name,
        string path,
        string contentType = "application/octet-stream")
    {
        System.IO.FileStream stream = System.IO.File.OpenRead(path);
        string fileName = System.IO.Path.GetFileName(path);
        StreamContent content = new(stream)
        {
            Headers = { ContentType = new MediaTypeHeaderValue(contentType) }
        };
        @this.Add(content, name, fileName);

        return @this;
    }

    public static async Task<string> GetUrlAsync(string url, bool useCloudflareProtection)
    {
        if (!url.IsWebLink())
        {
            //lets try this
            url = "https://" + url;
        }
        if (useCloudflareProtection)
        {
            try
            {
                // Create a HttpClient that uses the handler to bypass CloudFlare's JavaScript challange.
                using ClearanceHandler httpMessageHandler = new();
                using HttpClient client = new(httpMessageHandler);

                // Use the HttpClient as usual. Any JS challenge will be solved automatically for you.
                return await TaskObtainStringFromUrl(url, client);
            }
            catch (AggregateException ex) when (ex.InnerException is CloudFlareClearanceException)
            {
                // After all retries, clearance still failed.
            }
            catch (AggregateException ex) when (ex.InnerException is OperationCanceledException)
            {
                // Looks like we ran into a timeout. Too many clearance attempts?
                // Maybe you should increase client.Timeout as each attempt will take about five seconds.
            }
        }
        else
        {
            Client.DefaultRequestHeaders.UserAgent.Clear();
            Client.DefaultRequestHeaders.UserAgent.ParseAdd(TVSettings.USER_AGENT);
            return await TaskObtainStringFromUrl(url, Client);
        }

        return string.Empty;
    }

    public static Task<byte[]> GetUrlBytesAsync(string url, bool useCloudflareProtection)
    {
        if (useCloudflareProtection)
        {
            try
            {
                // Create a HttpClient that uses the handler to bypass CloudFlare's JavaScript challange.
                using ClearanceHandler httpMessageHandler = new();
                HttpClient cloudflareclient = new(httpMessageHandler);

                // Use the HttpClient as usual. Any JS challenge will be solved automatically for you.
                return cloudflareclient.GetByteArrayAsync(url);
            }
            catch (AggregateException ex) when (ex.InnerException is CloudFlareClearanceException)
            {
                // After all retries, clearance still failed.
            }
            catch (AggregateException ex) when (ex.InnerException is OperationCanceledException)
            {
                // Looks like we ran into a timeout. Too many clearance attempts?
                // Maybe you should increase client.Timeout as each attempt will take about five seconds.
            }
        }
        else
        {
            Client.DefaultRequestHeaders.UserAgent.Clear();
            Client.DefaultRequestHeaders.UserAgent.ParseAdd(TVSettings.USER_AGENT);
            return Client.GetByteArrayAsync(url);
        }

        return Task.FromResult(Array.Empty<byte>());
    }

    private static async Task<string> HttpRequestAsync(string method, string url, string json, string contentType, string? token, CancellationToken cancellationToken)
    {
        return await HttpRequestAsync(method, url, json, contentType, token, string.Empty, cancellationToken).ConfigureAwait(false);
    }

    /// <exception cref="HttpRequestException">The request failed due to an underlying issue such as network connectivity, DNS failure, server certificate validation or timeout.</exception>
    /// <exception cref="OperationCanceledException">.NET Core and .NET 5.0 and later only: The request failed due to timeout.</exception>
    public static async Task<string> HttpRequestAsync(string method, string url, string? postContent,
        string? contentType, string? token, string? lang, CancellationToken cancellationToken)
    {
        using HttpClient newClient = new();
        Uri newClientBaseAddress = new(url);
        newClient.BaseAddress = newClientBaseAddress;
        if (!contentType.IsNullOrWhitespace())
        {
            newClient.DefaultRequestHeaders.Accept
                .Add(new MediaTypeWithQualityHeaderValue(contentType));
        }

        if (!token.IsNullOrWhitespace())
        {
            newClient.DefaultRequestHeaders.Add("Authorization", "Bearer " + token);
            newClient.DefaultRequestHeaders.Add("x-api-key", token);
        }
        if (lang.HasValue())
        {
            newClient.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue(lang));
        }

        Logger.Trace($"Obtaining {url}");

        if (method == "POST" && postContent != null)
        {
            using StringContent content = new(postContent, Encoding.UTF8, "application/json");

            //POST the object to the specified URI
            HttpResponseMessage response = await newClient.PostAsync(newClientBaseAddress, content, cancellationToken).ConfigureAwait(false);

            //Read back the answer from server
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }

        return await TaskObtainStringFromUrl(url, newClient);
    }

    private static async Task<string> TaskObtainStringFromUrl(string url, HttpClient client) => await ObtainStringFromUrlFuncAsync(url, client)();

    private static Func<Task<string>> ObtainStringFromUrlFuncAsync(string url, HttpClient client)
    {
        try
        {
            return async () => await client.GetStringAsync(url);
        }
        catch (HttpRequestException hre)
        {
            Logger.Fatal(hre, $"Could not obtain {url}");
        }
        catch (AggregateException ex) when (ex.InnerException is HttpRequestException hre)
        {
            Logger.Fatal(hre, $"Could not obtain {url}");
        }

        return () => Task.FromResult(string.Empty);
    }

    public static async Task<string> ObtainAsync(string url) => await GetUrlAsync(url, false);

    public static void LogWebException(this Logger l, string message, WebException wex)
    {
        if (wex.IsUnimportant())
        {
            l.Warn(message + " " + wex.LoggableDetails());
        }
        else
        {
            l.Error(message + " " + wex.LoggableDetails());
        }
    }

    public static void LogIoException(this Logger l, string message, System.IO.IOException wex)
    {
        l.Warn(message + " " + wex.LoggableDetails());
    }
    public static void LogOperationCanceledException(this Logger l, string message, OperationCanceledException wex)
    {
        l.Warn(message + " " + wex.LoggableDetails());
    }
    public static void LogHttpRequestException(this Logger l, string message, HttpRequestException wex)
    {
        if (wex.IsUnimportant())
        {
            l.Warn(message + " " + wex.LoggableDetails());
        }
        else
        {
            l.Error(message + " " + wex.LoggableDetails());
        }
    }

    private static bool IsUnimportant(this WebException ex)
    {
        return ex.Status switch
        {
            WebExceptionStatus.Timeout => true,
            WebExceptionStatus.NameResolutionFailure => true,
            WebExceptionStatus.ConnectFailure => true,
            WebExceptionStatus.ProtocolError => true,
            WebExceptionStatus.TrustFailure => true,
            WebExceptionStatus.RequestCanceled => true,
            WebExceptionStatus.PipelineFailure => true,
            WebExceptionStatus.ConnectionClosed => true,
            WebExceptionStatus.ReceiveFailure => true,
            WebExceptionStatus.SendFailure => true,
            WebExceptionStatus.SecureChannelFailure => true,
            _ => false
        };
    }

    private static bool IsUnimportant(this HttpRequestException ex)
    {
        if (ex.InnerException is WebException wex)
        {
            return wex.IsUnimportant();
        }
        return true;
    }

    public static bool Is404(this WebException ex)
    {
        if (ex.Status != WebExceptionStatus.ProtocolError)
        {
            return false;
        }

        if (ex.Response is not HttpWebResponse resp)
        {
            return false;
        }

        return resp.StatusCode == HttpStatusCode.NotFound;
    }

    public static bool Is404(this HttpRequestException ex) => ex.StatusCode is HttpStatusCode.NotFound;

    /// <exception cref="HttpRequestException">The request failed due to an underlying issue such as network connectivity, DNS failure, server certificate validation or timeout.</exception>
    /// <exception cref="OperationCanceledException">.NET Core and .NET 5.0 and later only: The request failed due to timeout.</exception>
    public static async Task<byte[]> DownloadAsync(string url, CancellationToken token)
    {
        using HttpClient wc = new();
        return await wc.GetByteArrayAsync(url, token);
    }

    public static string LoggableDetails(this System.IO.IOException ex)
    {
        StringBuilder s = new();
        s.Append($"IOException obtained. {ex.ErrorText()}");
        if (ex.InnerException != null)
        {
            s.Append($". Further details: {ex.InnerException.ErrorText()}");
        }
        return s.ToString();
    }
    public static string LoggableDetails(this OperationCanceledException ex)
    {
        return ex.InnerException != null
            ? $"OperationCanceledException obtained. {ex.ErrorText()}. Further details: {ex.InnerException.Message}"
            : $"OperationCanceledException obtained. {ex.ErrorText()}";
    }

    public static string LoggableDetails(this WebException ex)
    {
        StringBuilder s = new();
        s.Append($"WebException {ex.Status} obtained. {ex.ErrorText()}");
        if (ex.Response == null)
        {
            s.Append(" with no response");
        }
        else
        {
            s.Append($" from {ex.Response.ResponseUri.OriginalString}");
            if (ex.Response is HttpWebResponse webResponse)
            {
                s.Append($" {webResponse.StatusCode}");
            }
        }
        if (ex.InnerException != null)
        {
            s.Append($". Further details: {ex.InnerException.ErrorText()}");
        }
        return s.ToString();
    }

    public static string LoggableDetails(this HttpRequestException ex)
    {
        StringBuilder s = new();
        s.Append($"HttpRequestException obtained. {ex.ErrorText()}");
        {
            s.Append($" from {ex.TargetSite}");
        }
        if (ex.InnerException != null)
        {
            if (ex.InnerException is WebException wex)
            {
                s.Append(wex.LoggableDetails());
            }
            else
            {
                s.Append($". Further details: {ex.InnerException.ErrorText()}");
            }
        }
        return s.ToString();
    }

    /// <exception cref="JsonReaderException">Response is not valid JSON.</exception>
    /// <exception cref="OperationCanceledException">.NET Core and .NET 5.0 and later only: The request failed due to timeout.</exception>
    /// <exception cref="HttpRequestException">The request failed due to an underlying issue such as network connectivity, DNS failure, server certificate validation or timeout.</exception>
    public static async Task<JObject> JsonHttpGetRequestAsync(string url, string? authToken, CancellationToken cancellationToken) =>
        JObject.Parse(await HttpRequestAsync("GET", url, null, "application/json", authToken, string.Empty, cancellationToken));

    /// <exception cref="OperationCanceledException">.NET Core and .NET 5.0 and later only: The request failed due to timeout.</exception>
    /// <exception cref="HttpRequestException">The request failed due to an underlying issue such as network connectivity, DNS failure, server certificate validation or timeout.</exception>
    public static async Task<JArray> JsonListHttpGetRequestAsync(string url, string? authToken, CancellationToken cancellationToken) =>
        JArray.Parse(await HttpRequestAsync("GET", url, null, "application/json", authToken, string.Empty, cancellationToken));

    /// <exception cref="JsonReaderException">Response is not valid JSON.</exception>
    /// <exception cref="OperationCanceledException">.NET Core and .NET 5.0 and later only: The request failed due to timeout.</exception>
    /// <exception cref="HttpRequestException">The request failed due to an underlying issue such as network connectivity, DNS failure, server certificate validation or timeout.</exception>
    public static async Task<JObject> JsonHttpPostRequestAsync(string url, JObject request, bool retry, CancellationToken cancellationToken)
    {
        string? response = null;

        async Task OperationAsync(CancellationToken token)
        {
            response = await HttpRequestAsync("POST", url, request.ToString(), "application/json", string.Empty, token).ConfigureAwait(false);
        }

        if (retry)
        {
            await RetryOnExceptionAsync(3, 2.Seconds(), url, _ => true, OperationAsync, null, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await OperationAsync(cancellationToken);
        }

        try
        {
            return JObject.Parse(response ?? string.Empty);
        }
        catch (JsonReaderException jrex)
        {
            Logger.Error(jrex, $"Could not parse {response}");
            throw new SourceConnectivityException(jrex);
        }
    }

    public static string GetHttpParameters(Dictionary<string, string?>? parameters)
    {
        if (parameters is null)
        {
            return string.Empty;
        }

        StringBuilder sb = new();
        sb.Append('?');

        foreach (KeyValuePair<string, string?> item in parameters)
        {
            sb.Append($"{item.Key}={WebUtility.UrlEncode(item.Value)}&");
        }
        string finalUrl = sb.ToString();
        return finalUrl.Remove(finalUrl.LastIndexOf('&'));
    }

    /// <exception cref="ArgumentOutOfRangeException">Condition.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="operation"/> is <see langword="null"/></exception>
    /// <exception cref="Exception">If we still get an Exception after all retries.</exception>
    public static async Task RetryOnExceptionAsync(int times, TimeSpan delay, string url, Func<Exception, bool> retryableException, Func<CancellationToken, Task> operation, System.Action? updateOperation, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(times);

        ArgumentNullException.ThrowIfNull(operation);

        var pipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder().Handle<Exception>(retryableException),
                MaxRetryAttempts = times,
                Delay = delay,
                BackoffType = DelayBackoffType.Linear,
                UseJitter = true,
                OnRetry = args =>
                {
                    Logger.Warn($"Exception caught on attempt {args.AttemptNumber} of {times} to get {url} - will retry after delay {delay}: {args.Outcome.Exception?.ErrorText()}");

                    try
                    {
                        updateOperation?.Invoke();
                    }
                    catch (Exception refreshException)
                    {
                        Logger.Error(refreshException, $"Could not complete the update operation: {refreshException.ErrorText()}");
                    }

                    return ValueTask.CompletedTask;
                }
            })
            .Build();

        try
        {
            await pipeline.ExecuteAsync(async (token) =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    Logger.Warn($"Operation cancelled while attempting to get {url}");
                    cancellationToken.ThrowIfCancellationRequested();
                };

                await operation(cancellationToken).ConfigureAwait(false);
                return;
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Unhanded Exception caught after {times} to get {url} - cancelling: {ex.ErrorText()}");
            throw;
        }
    }

    /// <exception cref="ArgumentOutOfRangeException">Condition.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="operation"/> is <see langword="null"/></exception>
    public static async Task RetryOnExceptionAsync<TException>(int times, TimeSpan delay, string url, Func<Task> operation) where TException : Exception
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(times);

        ArgumentNullException.ThrowIfNull(operation);

        int attempts = 0;
        do
        {
            try
            {
                attempts++;
                await operation().ConfigureAwait(false);
                break;
            }
            catch (TException ex)
            {
                if (attempts == times)
                {
                    Logger.Warn($"Exception caught on attempt {attempts} of {times} to get {url} - cancelling: {ex.ErrorText()}");
                    throw;
                }

                Logger.Warn($"Exception caught on attempt {attempts} of {times} to get {url} - will retry after delay {delay}: {ex.ErrorText()}");

                await Task.Delay(delay).ConfigureAwait(false);
            }
        } while (true);
    }

    /// <exception cref="Exception">If we still get an Exception after all retries.</exception>
    public static async Task<JObject> HttpGetRequestWithRetryAsync(string fullUrl, int times, int secondsGap, CancellationToken cancellationToken)
    {
        JObject? response = null;
        await RetryOnExceptionAsync(times, secondsGap.Seconds(), fullUrl,
            RetryableWebException()
            , async cancellationToken => { response = await JsonHttpGetRequestAsync(fullUrl, null, cancellationToken); }
            , null
            , cancellationToken);

        return response!;
    }

    private static Func<Exception, bool> RetryableWebException()
    {
        return exception => exception.IsRetryable();
    }

    private static bool IsRetryable(this Exception e) => e is TaskCanceledException
                                                  || (e is WebException wex && !wex.Is404())
                                                  || e is System.IO.IOException
                                                  || (e is HttpRequestException hre && !hre.Is404())
                                                  || (e is AggregateException ae && ae.InnerException != null && ae.InnerException.IsRetryable());

    /// <exception cref="Exception">If we still get an Exception after all retries.</exception>
    /// <exception cref="OperationCanceledException">.NET Core and .NET 5.0 and later only: The request failed due to timeout.</exception>
    /// <exception cref="HttpRequestException">The request failed due to an underlying issue such as network connectivity, DNS failure, server certificate validation or timeout.</exception>
    public static async Task<JArray> HttpGetArrayRequestWithRetryAsync(string fullUrl, int times, int secondsGap, CancellationToken cancellationToken)
    {
        JArray? response = null;
        await RetryOnExceptionAsync(times, secondsGap.Seconds(), fullUrl,
            RetryableWebException()
            , async cancellationToken => { response = await JsonListHttpGetRequestAsync(fullUrl, null, cancellationToken); }
            , null
            , cancellationToken);

        return response!;
    }
}
