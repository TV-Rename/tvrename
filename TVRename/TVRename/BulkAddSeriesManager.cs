//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using System.Text.RegularExpressions;
using TVRename.Forms;

namespace TVRename;

/// <summary>
/// Handles the logic behind the Bulk Add Function
/// Works in conjunction with a UI to show outcomes to the user
/// </summary>
public class BulkAddSeriesManager(TVDoc doc)
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    public FolderMonitorEntryList AddItems = [];
    private readonly TVDoc mDoc = doc;

    public static async Task GuessShowItemAsync(PossibleNewTvShow ai, ShowLibrary library, bool showErrorMsgBox, CancellationToken token)
    {
        IPossibleTVShowIdentifier[] identifiers =
            [
            new IdentifyFromFilenameCodes(), //Looks for a code in the filename or folder name (e.g. {tvdb=12345}, {tmdb=12345}, etc.)
            new IdentifyFromNFOFiles(), //Looks for a code in the NFO file
            new IdentifyBySearchName(library), //searches based on filename/foldername
            new IdentifyByTweakedSearchName(library) //Does some more advanced name processing to try and find a match
            ];

        foreach (var identifier in identifiers)
        {
            try
            {
                if (await identifier.IdentifyAsync(ai, showErrorMsgBox, token) is (TVDoc.ProviderType type, int code))
                {
                    ai.UpdateId(code, type);
                    Logger.Info($"BULK ADD AUTO ID: identified '{ai}' based on {identifier.GetType().Name} which we looked up to get {code}");

                    CachedSeriesInfo? cachedSeries = await TVDoc.UpdatePossibleShow(ai, showErrorMsgBox, token);
                    if (cachedSeries != null)
                    {
                        ai.UpdateId(code, type); //Update again as the name is now known
                        return;
                    }
                }
            }
            catch (MediaNotFoundException)
            {
                //not really an issue so we can continue
            }
            catch (MediaNotIdentifiedException)
            {
                //not really an issue so we can continue
            }
        }
        Logger.Warn($"Could not match the possible tv show: {ai}");
    }

    private async Task<(bool, DirectoryInfo[]?, string)> HasSeasonFoldersAsync(DirectoryInfo di)
    {
        try
        {
            var subDirs = await di.GetDirectoriesAsync();

            // keep in sync with ProcessAddItems, etc.
            foreach (string sw in mDoc.TvLibrary.SeasonWords())
            {
                foreach (DirectoryInfo subDir in subDirs)
                {
                    string regex = "^(?<prefix>.*)(?<folderName>" + sw + "\\s*)(?<number>\\d+)$";
                    var folderFormat = string.Empty;
                    try
                    {
                        Match m = Regex.Match(subDir.Name, regex, RegexOptions.IgnoreCase);
                        if (!m.Success)
                        {
                            continue;
                        }
                        //We have a match!
                        folderFormat = m.Groups["prefix"].Value + m.Groups["folderName"] + (m.Groups["number"].ToString().StartsWith('0') ? "{Season:2}" : "{Season}");

                        Logger.Info($"Assuming {di.FullName} contains a show because pattern '{folderFormat}' is found in subdirectory {subDir.FullName}");
                    }
                    catch (Exception e)
                    {
                        Logger.Error(e, $"Could not parse {regex} to tell whether {subDir.Name} is a subfolder - ignoring this regex.");
                        continue;
                    }
                    return (true, subDirs, folderFormat);
                }
            }

            return (false, subDirs, string.Empty);
        }
        catch (UnauthorizedAccessException)
        {
            // e.g. recycle bin, system volume information
            Logger.Warn($"Could not access {di.FullName} (or a subdir), may not be an issue as could be expected e.g. recycle bin, system volume information");
        }
        catch (System.IO.DirectoryNotFoundException)
        {
            // e.g. recycle bin, system volume information
            Logger.Warn($"Could not access {di.FullName} (or a subdir), it is no longer found");
        }
        catch (System.IO.IOException)
        {
            Logger.Warn($"Could not access {di.FullName} (or a subdir), got an IO Exception");
        }
        return (false, null, string.Empty);
    }

    public async Task<(bool finished, DirectoryInfo[]? subDirs)> CheckFolderForShowsAsync(DirectoryInfo di2, bool andGuess, bool fullLogging, bool showErrorMsgBox, CancellationToken token)
    {
        try
        {
            // ..and not already a folder for one of our shows
            string theFolder = di2.FullName.ToLower();
            foreach (ShowConfiguration si in mDoc.TvLibrary.GetSortedShows())
            {
                if (await RejectFolderIfIncludedInShowAsync(fullLogging, si, theFolder))
                {
                    return (true, null);
                }
            } // for each showitem

            //We don't have it already
            (bool hasSeasonFolders, DirectoryInfo[]? subDirectories, string folderFormat) = await HasSeasonFoldersAsync(di2);

            //This is an indication that something is wrong
            if (subDirectories is null)
            {
                return (false, null);
            }

            if (hasSeasonFolders && await AllSeasonFoldersInUseAsync(subDirectories))
            {
                return (true, null);
            }

            bool hasSubFolders = subDirectories.Length > 0;
            if (hasSubFolders && !hasSeasonFolders)
            {
                return (false, subDirectories);
            }

            if (TVSettings.Instance.BulkAddCompareNoVideoFolders && !hasSeasonFolders && !await di2.HasFilmFilesAsync())
            {
                return (false, subDirectories);
            }

            if (TVSettings.Instance.BulkAddCompareNoVideoFolders && hasSeasonFolders && !await di2.HasFilmFilesInSubAsync())
            {
                return (false, subDirectories);
            }

            if (TVSettings.Instance.BulkAddIgnoreRecycleBin && di2.IsRecycleBin())
            {
                return (false, subDirectories);
            }

            // ....its good!
            PossibleNewTvShow ai = new(di2, hasSeasonFolders, folderFormat);

            AddItems.Add(ai);
            Logger.Info($"Adding {theFolder} as a new folder");
            if (andGuess)
            {
                await GuessShowItemAsync(ai, mDoc.TvLibrary, showErrorMsgBox, token);
            }
            return (hasSeasonFolders, subDirectories);
        }
        catch (UnauthorizedAccessException)
        {
            Logger.Info($"Can't access {di2.FullName}, so ignoring it");
            return (true, null);
        }
    }

    private static async Task<bool> RejectFolderIfIncludedInShowAsync(bool fullLogging, ShowConfiguration si, string theFolder)
    {
        if (si.AutoAddNewSeasons() && !string.IsNullOrEmpty(si.AutoAddFolderBase) &&
            theFolder.IsSubfolderOf(si.AutoAddFolderBase))
        {
            // we're looking at a folder that is a subfolder of an existing show
            if (fullLogging)
            {
                Logger.Info($"Rejecting {theFolder} as it's already part of {si.ShowName}.");
            }

            return true;
        }

        if (si.UsesManualFolders())
        {
            Dictionary<int, List<string>> afl = await si.AllExistngFolderLocationsAsync();
            foreach (KeyValuePair<int, List<string>> kvp in afl)
            {
                foreach (string folder in kvp.Value)
                {
                    if (!string.Equals(theFolder, folder, StringComparison.CurrentCultureIgnoreCase))
                    {
                        continue;
                    }

                    if (fullLogging)
                    {
                        Logger.Info($"Rejecting {theFolder} as it's already part of {si.ShowName}:{folder}.");
                    }

                    return true;
                }
            }
        }

        return false;
    }

    private async Task<bool> AllSeasonFoldersInUseAsync(DirectoryInfo[] subDirectories)
    {
        HashSet<string> manualFolders = mDoc.TvLibrary.Shows
            .SelectMany(si => si.ManualFolderLocations.Values.SelectMany(folders => folders))
            .Select(folder => folder.TrimSlash())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!subDirectories.Any(subDir => manualFolders.Contains(subDir.FullName)))
        {
            return false;
        }

        //Any empty season folders don't matter
        return !await subDirectories
            .Where(subDir => SeasonNumber(subDir).HasValue && !manualFolders.Contains(subDir.FullName))
            .AnyAsync(subDir => subDir.HasFilmFilesAsync());
    }

    private async Task CheckFolderForShowsAsync(IProgress<ScanProgressReport>? handler, DirectoryInfo di, bool fullLogging, bool showErrorMsgBox, CancellationToken token)
    {
        if (!di.Exists)
        {
            return;
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        // is it on the ''Bulk Add TV Shows' ignore list?
        if (TVSettings.Instance.IgnoreFolders.Contains(di.FullName.ToLower()))
        {
            if (fullLogging)
            {
                Logger.Info($"Rejecting {di.FullName} as it's on the ignore list.");
            }

            return;
        }

        (bool finished, DirectoryInfo[]? subDirs) = await CheckFolderForShowsAsync(di, false, fullLogging, showErrorMsgBox, token);

        if (finished)
        {
            return; // done.
        }

        if (subDirs is null)
        {
            return; //indication we could not access the sub-directory
        }

        // recursively check a folder for new shows

        ThreadSafeCounter c = new();
        int total = subDirs.Length;
        foreach (DirectoryInfo di2 in subDirs)
        {
            handler?.Report(new ScanProgressReport
            {
                ProgressPercentage = (int)((100 * c.Increment()) / total),
                UpdateText = di2.Name
            });

            await CheckFolderForShowsAsync(handler, di2, fullLogging, showErrorMsgBox, token); // not a season folder.. recurse!
        } // for each directory
    }

    public async Task AddAllToMyShowsAsync(UI ui, CancellationTokenSource cts)
    {
        List<ShowConfiguration> shows = await AddToLibraryAsync([.. AddItems.Where(ai => ai.CodeKnown)]);

        await mDoc.TvAddedOrEditedAsync(true, false, false, ui, shows, cts);
        AddItems.Clear();
    }

    private async Task<List<ShowConfiguration>> AddToLibraryAsync(List<PossibleNewTvShow> ais)
    {
        List<ShowConfiguration> touchedShows = [];
        foreach (PossibleNewTvShow ai in ais)
        {
            // see if there is a matching show item
            ShowConfiguration? found = mDoc.TvLibrary.GetShowItem(ai) ?? await mDoc.AddShowItem(ai);

            if (found is null)
            {
                Logger.Warn($"Could not add {ai} as no ids could be found.");
                continue;
            }

            List<FileInfo> currentEpisodes = await EpisodesOnDiskAsync(found);

            if (currentEpisodes.Count == 0)
            {
                //New show, or there is nothing left in the old folder
                UseAsBaseFolder(found, ai);
            }
            else if (!await AddSeasonFoldersAsync(found, ai, SeasonsIn(currentEpisodes, found)))
            {
                Logger.Warn($"Nothing to add to {found.ShowName} from {ai.FolderName}.");
                continue;
            }

            touchedShows.Add(found);
            mDoc.Stats().AutoAddedShows++;
        }

        return touchedShows;
    }

    private static void UseAsBaseFolder(ShowConfiguration show, PossibleNewTvShow ai)
    {
        show.AutoAddFolderBase = ai.FolderName;

        if (ai.HasSeasonFoldersGuess)
        {
            show.AutoAddType = ai.SeasonFolderFormat == TVSettings.Instance.SeasonFolderFormat
                ? ShowConfiguration.AutomaticFolderType.libraryDefaultFolderFormat
                : ShowConfiguration.AutomaticFolderType.customFolderFormat;

            show.AutoAddCustomFolderFormat = ai.SeasonFolderFormat;
        }
        else
        {
            show.AutoAddType = ShowConfiguration.AutomaticFolderType.baseOnly;
        }
    }

    private async Task<bool> AddSeasonFoldersAsync(ShowConfiguration show, PossibleNewTvShow ai, HashSet<int> currentSeasons)
    {
        Dictionary<int, List<string>> newFolders = [];

        foreach ((int season, string folder) in await SeasonFoldersAsync(show, ai))
        {
            if (show.ManualFolderLocations.TryGetValue(season, out List<string>? current) && current.Contains(folder))
            {
                continue;
            }

            if (!currentSeasons.Add(season))
            {
                //With a season in 2 folders each scan moves episodes from one to the other
                Logger.Warn($"Not adding {folder} to {show.ShowName} as it already has episodes for season {season}.");
                continue;
            }

            Logger.Info($"Adding {folder} to {show.ShowName} as an additional folder for season {season}.");
            newFolders[season] = [folder];
        }

        if (newFolders.Count == 0)
        {
            return false;
        }

        await show.AddManualFoldersAsync(newFolders);
        return true;
    }

    private async Task<List<(int season, string folder)>> SeasonFoldersAsync(ShowConfiguration show, PossibleNewTvShow ai)
    {
        DirectoryInfo di = new(ai.FolderName);

        if (!ai.HasSeasonFoldersGuess)
        {
            return [.. SeasonsIn(await di.GetFilesAsync(), show).Select(season => (season, ai.FolderName))];
        }

        List<(int season, string folder)> folders = [];
        foreach (DirectoryInfo subDir in await di.GetDirectoriesAsync())
        {
            if (SeasonNumber(subDir) is int season && await subDir.HasFilmFilesAsync())
            {
                folders.Add((season, subDir.FullName));
            }
        }

        return folders;
    }

    private int? SeasonNumber(DirectoryInfo folder)
    {
        if (folder.Name.Equals(TVSettings.Instance.SpecialsFolderName, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        foreach (string sw in mDoc.TvLibrary.SeasonWords())
        {
            Match m = Regex.Match(folder.Name, $@"(?<![^\W_]){Regex.Escape(sw)}\s*(?<number>\d+)$", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups["number"].Value, out int season))
            {
                return season;
            }
        }

        return null;
    }

    private static async Task<List<FileInfo>> EpisodesOnDiskAsync(ShowConfiguration show)
    {
        DirFilesCache dfc = new();
        List<FileInfo> files = [];

        foreach (string folder in show.ManualFolderLocations.Values.SelectMany(folders => folders))
        {
            files.AddRange(await dfc.GetFilesAsync(folder));
        }

        if (show.AutoAddNewSeasons() && show.AutoAddFolderBase.HasValue())
        {
            files.AddRange(await dfc.GetFilesAsync(show.AutoAddFolderBase));

            //One at a time, so a folder we can't read doesn't hide the others
            foreach (DirectoryInfo subDir in await new DirectoryInfo(show.AutoAddFolderBase).GetDirectoriesAsync())
            {
                files.AddRange(await dfc.GetFilesIncludeSubDirs(subDir.FullName));
            }
        }

        return [.. files.Where(file => file.IsMovieFile())];
    }

    private HashSet<int> SeasonsIn(IEnumerable<FileInfo> files, ShowConfiguration show) =>
        [.. files.Where(file => file.IsMovieFile())
            .Select(file => new Utility.FileMatcher().Match(file, show).FoundSeason ?? SeasonNumber(file.Directory))
            .OfType<int>()];

    public async Task CheckFoldersAsync(IProgress<ScanProgressReport>? handler, bool detailedLogging, bool showErrorMsgBox, CancellationToken token)
    {
        // Check the  folder list, and build up a new "AddItems" list.
        // guessing what the shows actually are isn't done here.  That is done by
        // calls to "GuessShowItem"
        Logger.Info("*********************************************************************");
        Logger.Info("*Starting to find folders that contain files, but are not in library*");

        AddItems = [];

        int c = TVSettings.Instance.LibraryFolders.Count;

        int c2 = 0;
        foreach (string folder in TVSettings.Instance.LibraryFolders.ToList())
        {
            handler?.Report(new ScanProgressReport
            {
                ProgressPercentage = (int)((100 * c2++) / c),
                UpdateText = folder
            });

            DirectoryInfo di = new(folder);
            if (TVSettings.Instance.MovieLibraryFolders.Contains(folder))
            {
                Logger.Warn($"Not loading {folder} as it is both a movie folder and a tv folder");
                continue;
            }

            await CheckFolderForShowsAsync(handler, di, detailedLogging, showErrorMsgBox, token);

            if (token.IsCancellationRequested)
            {
                break;
            }
        }
        handler?.Report(new ScanProgressReport
        {
            ProgressPercentage = 100,
            UpdateText = "Complete"
        });
    }
}
