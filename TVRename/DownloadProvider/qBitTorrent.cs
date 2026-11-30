//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;


using System.IO;
using System.Net;
using System.Net.Http;

using FileInfo = Alphaleonis.Win32.Filesystem.FileInfo;

namespace TVRename;

// ReSharper disable once InconsistentNaming
public class qBitTorrent : IDownloadProvider
{
    //See https://github.com/qbittorrent/qBittorrent/wiki/Web-API-Documentation for details
    // ReSharper disable once InconsistentNaming
    public enum qBitTorrentAPIVersion
    {
        v0, //Applies to qBittorrent up to v3.1.x
        v1, //Applies to qBittorrent v3.2.0-v4.0.4
        v2 //Applies to qBittorrent v4.1+
    }

    // ReSharper disable once InconsistentNaming
    private enum qBitTorrentAPIPath
    {
        settings,
        torrents,
        torrentDetails,
        addFile,
        addUrl,
        delete
    }

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public async Task<List<TorrentEntry>?> GetTorrentDownloadsAsync()
    {
        // get list of files being downloaded by qBitTorrentFinder

        if (string.IsNullOrEmpty(TVSettings.Instance.qBitTorrentHost) || string.IsNullOrEmpty(TVSettings.Instance.qBitTorrentPort))
        {
            return null;
        }

        string? settingsString = null;
        string? downloadsString = null;

        try
        {
            settingsString = await HttpHelper.ObtainAsync(GetApiUrl(qBitTorrentAPIPath.settings));
            downloadsString = await HttpHelper.ObtainAsync(GetApiUrl(qBitTorrentAPIPath.torrents));

            JToken settings = JToken.Parse(settingsString);
            JArray currentDownloads = JArray.Parse(downloadsString);

            if (!currentDownloads.HasValues && settings.HasValues)
            {
                Logger.Info($"No Downloads available from qBitTorrent: {currentDownloads}");
                return [];
            }

            if (!currentDownloads.HasValues || !settings.HasValues)
            {
                Logger.Warn($"Could not get currentDownloads or settings from qBitTorrent: {settingsString} {currentDownloads}");
                return null;
            }

            string savePath = (string?)settings["save_path"] ?? string.Empty;

            List<TorrentEntry> ret = [];
            foreach (JToken torrent in currentDownloads.Children())
            {
                await AddFilesFromTorrentAsync(ret, torrent, savePath.EnsureEndsWithSeparator());
            }
            return ret;
        }
        catch (WebException wex)
        {
            Logger.Warn(
                $"Could not connect to local instance {TVSettings.Instance.qBitTorrentHost}:{TVSettings.Instance.qBitTorrentPort}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections: {wex.LoggableDetails()}");
        }
        catch (HttpRequestException wex)
        {
            Logger.Warn(
                $"Could not connect to local instance {TVSettings.Instance.qBitTorrentHost}:{TVSettings.Instance.qBitTorrentPort}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections: {wex.LoggableDetails()}");
        }
        catch (JsonReaderException ex)
        {
            Logger.Warn(ex,
                $"Could not parse data recieved from {settingsString} {downloadsString}");
        }
        catch (NotSupportedException nex)
        {
            Logger.Warn(nex, $"Could not get data from {settingsString} {downloadsString}");
        }
        catch (AggregateException aex) when (aex.InnerException is HttpRequestException ex)
        {
            Logger.Warn(
                $"Could not connect to local instance {TVSettings.Instance.qBitTorrentHost}:{TVSettings.Instance.qBitTorrentPort}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections: {ex.LoggableDetails()}");
        }
        catch (Exception nex)
        {
            Logger.Error(nex, $"Could not get data from {settingsString} {downloadsString}");
        }

        return null;
    }

    private static async Task AddFilesFromTorrentAsync(List<TorrentEntry> ret, JToken torrent, string savePath)
    {
        string torrentDetailsString = string.Empty;
        try
        {
            (string? hashCode, string? torrentName, bool completed) = ExtractTorrentDetails(torrent);

            string url = GetApiUrl(qBitTorrentAPIPath.torrentDetails) + hashCode;
            torrentDetailsString = await HttpHelper.ObtainAsync(url);
            JArray torrentDetails = JArray.Parse(torrentDetailsString);

            if (!torrentDetails.Children().IsAny())
            {
                string proposedFilename = TVSettings.Instance.FilenameFriendly(savePath + torrentName) +
                                          TVSettings.Instance.VideoExtensionsArray.FirstOrDefault();

                ret.Add(new TorrentEntry(torrentName, proposedFilename, 0, false, hashCode));
                return;
            }

            foreach (JToken file in torrentDetails.Children())
            {
                (string? downloadedFilename, bool isOnHold, int percentComplete) = ExtractTorrentFileDetails(file);

                if (Acceptable(downloadedFilename) && !isOnHold)
                {
                    ret.Add(new TorrentEntry(torrentName, savePath + downloadedFilename, percentComplete, completed, hashCode));
                }
            }
        }
        catch (JsonReaderException ex)
        {
            Logger.Warn(ex,
                $"Could not parse data recieved from {torrentDetailsString}");
        }
    }

    private static bool Acceptable(string? downloadedFilename)
    {
        if (downloadedFilename is null)
        {
            return true;
        }
        if (downloadedFilename.Contains(".!qB\\.unwanted\\"))
        {
            return false;
        }
        return true;
    }

    private static (string? downloadedFilename, bool isOnHold, int percentComplete) ExtractTorrentFileDetails(JToken file)
    {
        string? downloadedFilename = file["name"]?.ToString();
        string? prioritystring = (string?)file["priority"];
        bool b = int.TryParse(prioritystring, out int priority);
        bool isOnHold = !b || priority == 0;
        float? progress = (float?)file["progress"];
        int percentComplete = (int)(100 * (progress ?? 0));

        return (downloadedFilename, isOnHold, percentComplete);
    }

    private static (string? hashCode, string? torrentName, bool completed) ExtractTorrentDetails(JToken torrent)
    {
        string? hashCode = (string?)torrent["hash"];
        string? torrentName = (string?)torrent["name"];
        string? state = (string?)torrent["state"];

        bool completed = state.In("uploading", "pausedUP", "queuedUP", "stalledUP", "checkingUP", "forcedUP");

        return (hashCode, torrentName, completed);
    }

    private static string GetApiUrl(qBitTorrentAPIPath path)
    {
        string url = $"{TVSettings.Instance.qBitTorrentProtocol}://{TVSettings.Instance.qBitTorrentHost}:{TVSettings.Instance.qBitTorrentPort}/";

        switch (TVSettings.Instance.qBitTorrentAPIVersion)
        {
            case qBitTorrentAPIVersion.v1:
                {
                    return path switch
                    {
                        qBitTorrentAPIPath.settings => url + "query/preferences",
                        qBitTorrentAPIPath.torrents => url + "query/torrents?filter=all",
                        qBitTorrentAPIPath.torrentDetails => url + "query/propertiesFiles/",
                        qBitTorrentAPIPath.addFile => url + "command/upload",
                        qBitTorrentAPIPath.addUrl => url + "command/download",
                        qBitTorrentAPIPath.delete => url + "command/delete",
                        _ => throw new ArgumentOutOfRangeException(nameof(path), path, null)
                    };
                }

            case qBitTorrentAPIVersion.v2:
                {
                    return path switch
                    {
                        qBitTorrentAPIPath.settings => url + "api/v2/app/preferences",
                        qBitTorrentAPIPath.torrents => url + "api/v2/torrents/info?filter=all",
                        qBitTorrentAPIPath.torrentDetails => url + "api/v2/torrents/files?hash=",
                        qBitTorrentAPIPath.addFile => url + "api/v2/torrents/add",
                        qBitTorrentAPIPath.addUrl => url + "api/v2/torrents/add",
                        qBitTorrentAPIPath.delete => url + "api/v2/torrents/delete",
                        _ => throw new ArgumentOutOfRangeException(nameof(path), path, null)
                    };
                }

            case qBitTorrentAPIVersion.v0:
                throw new NotSupportedException("Only qBitTorrent API v1 and v2 are supported");
            default:
                throw new NotSupportedException($"TVSettings.Instance.qBitTorrentAPIVersion = {TVSettings.Instance.qBitTorrentAPIVersion} is not supported by {System.Reflection.MethodBase.GetCurrentMethod()}");
        }
    }

    public async Task StartUrlDownloadAsync(string torrentUrl)
    {
        if (string.IsNullOrEmpty(TVSettings.Instance.qBitTorrentHost) || string.IsNullOrEmpty(TVSettings.Instance.qBitTorrentPort))
        {
            Logger.Warn($"Could not download {torrentUrl} via qBitTorrent as settings are not entered for host and port");
            return;
        }

        await DownloadUrlAsync(torrentUrl, GetApiUrl(qBitTorrentAPIPath.addUrl));
    }

    public async Task StartTorrentDownloadAsync(FileInfo torrentFile)
    {
        await StartTorrentAsync(torrentFile.FullName);
    }

    public DownloadingFinder.DownloadApp Application => DownloadingFinder.DownloadApp.qBitTorrent;

    private static async Task StartTorrentAsync(string torrentFileName)
    {
        if (string.IsNullOrEmpty(TVSettings.Instance.qBitTorrentHost) || string.IsNullOrEmpty(TVSettings.Instance.qBitTorrentPort))
        {
            Logger.Warn($"Could not download {torrentFileName} via qBitTorrent as settings are not entered for host and port");
            return;
        }

        await AddFileAsync(torrentFileName, GetApiUrl(qBitTorrentAPIPath.addFile));
    }

    private static async Task AddFileAsync(string torrentName, string url)
    {
        try
        {
            using HttpClient client = new();
            using MultipartFormDataContent m = [];
            m.AddFile("torrents", torrentName, "application/x-bittorrent");
            HttpResponseMessage response = await client.PostAsync(url, m);
            if (!response.IsSuccessStatusCode)
            {
                Logger.Warn(
                    $"Tried to download {torrentName} from file to qBitTorrent via {url}. Got following response {response.StatusCode}");
            }
            else
            {
                Logger.Info(
                    $"Started download of {torrentName} via file to qBitTorrent using {url}. Got following response {response.StatusCode}");
            }
        }
        catch (WebException wex)
        {
            Logger.Warn(
                $"Could not connect to {wex.Response?.ResponseUri} to download {torrentName}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections : {wex.ErrorText()}");
        }
        catch (HttpRequestException wex)
        {
            Logger.Warn(
                $"Could not connect to {wex.Source} to download {torrentName}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections : {wex.ErrorText()}");
        }
        catch (AggregateException ex) when (ex.InnerException is WebException wex)
        {
            Logger.Warn(
                $"Could not connect to {wex.Response?.ResponseUri} to download {torrentName}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections : {wex.ErrorText()}");
        }
        catch (OperationCanceledException)
        {
            Logger.Warn(
                $"Could not connect to {url} to download {torrentName}, Task was cancelled.");
        }
        catch (DirectoryNotFoundException ex)
        {
            Logger.Warn(ex,
                $"Could not connect to {url} to download {torrentName}, Could not find directory.");
        }
        catch (UnauthorizedAccessException ex)
        {
            Logger.Warn(ex,
                $"Could not connect to {url} to download {torrentName}, Could not access directory.");
        }
        catch (FileNotFoundException ex)
        {
            Logger.Warn(ex,
                $"Could not connect to {url} to download {torrentName}, Could not find file.");
        }
        catch (IOException ex)
        {
            Logger.Warn(ex,
                $"Could not connect to {url} to download {torrentName}, Could not load file contents.");
        }
    }

    private static async Task DownloadUrlAsync(string torrentUrl, string url)
    {
        try
        {
            using HttpClient client = new();
            Dictionary<string, string> values = new() { { "urls", torrentUrl } };
            using FormUrlEncodedContent content = new(values);
            HttpResponseMessage response = await client.PostAsync(url, content);
            if (!response.IsSuccessStatusCode)
            {
                string message =
                    $"Tried to download {torrentUrl} from qBitTorrent via {url}. Got following response {response.StatusCode}";

                Logger.Warn(message);
                throw new WebException(message);
            }
            else
            {
                Logger.Info(
                    $"Started download of {torrentUrl} via qBitTorrent using {url}. Got following response {response.StatusCode}");
            }
        }
        catch (WebException wex)
        {
            Logger.Warn(
                $"Could not connect to {wex.Response?.ResponseUri} to download {torrentUrl}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections : {wex.LoggableDetails()}");

            throw;
        }
        catch (HttpRequestException wex)
        {
            Logger.Warn(
                $"Could not connect to {url} to download {torrentUrl}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections : {wex.LoggableDetails()}");

            throw;
        }
        catch (AggregateException ex) when (ex.InnerException is HttpRequestException wex)
        {
            Logger.Warn(
                $"Could not connect to {url} to download {torrentUrl}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections : {wex.LoggableDetails()}");

            throw wex;
        }
    }

    /// <exception cref="WebException">Condition.</exception>
    /// <exception cref="HttpRequestException">Condition.</exception>
    /// <exception cref="OperationCanceledException">.NET Core and .NET 5.0 and later only: The request failed due to timeout.</exception>
    public async Task RemoveCompletedDownloadAsync(TorrentEntry name)
    {
        if (string.IsNullOrEmpty(TVSettings.Instance.qBitTorrentHost) || string.IsNullOrEmpty(TVSettings.Instance.qBitTorrentPort))
        {
            Logger.Warn($"Could not remove {name.DownloadingTo} via qBitTorrent as settings are not entered for host and port");
            return;
        }

        if (name.Key is null)
        {
            Logger.Warn($"Could not remove {name.DownloadingTo} via qBitTorrent as the key was not set");
            return;
        }

        string url = GetApiUrl(qBitTorrentAPIPath.delete);

        //Annoyingly V1 uses POST, but V2 is a GET...
        if (TVSettings.Instance.qBitTorrentAPIVersion == qBitTorrentAPIVersion.v1)
        {
            string parametersString = HttpHelper.GetHttpParameters(new Dictionary<string, string?> { { "hashes", name.Key } });
            await HttpHelper.HttpRequestAsync("POST", url, parametersString.RemoveCharactersFrom("?"), "application/x-www-form-urlencoded", null, null, CancellationToken.None);
        }
        else
        {
            try
            {
                using HttpClient client = new();
                Dictionary<string, string> values = new() { { "hashes", name.Key }, { "deleteFiles", "false" } };
                using FormUrlEncodedContent content = new(values);
                HttpResponseMessage response = await client.PostAsync(url, content);

                if (!response.IsSuccessStatusCode)
                {
                    string message =
                        $"Tried to remove {name.DownloadingTo} from qBitTorrent via {url}. Got following response {response.StatusCode}";

                    Logger.Warn(message);
                }
                else
                {
                    Logger.Info($"Removed {name.DownloadingTo} via qBitTorrent using {url}. Got following response {response.StatusCode}");
                }
            }
            catch (WebException wex)
            {
                Logger.Warn($"Could not connect to {wex.Response?.ResponseUri} to remove {name.TorrentFile}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections : {wex.LoggableDetails()}");
                throw;
            }
            catch (AggregateException ex) when (ex.InnerException is HttpRequestException wex)
            {
                Logger.Warn($"Could not connect to {url} to remove {name.TorrentFile}, Please check qBitTorrent Settings and ensure qBitTorrent is running with no password required for local connections : {wex.LoggableDetails()}");
                throw wex;
            }
        }
    }

    public string Name() => "qBitTorrent";
}
