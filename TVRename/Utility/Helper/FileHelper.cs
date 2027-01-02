//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//
using MediaInfo.Analysis;
using Microsoft.WindowsAPICodePack.COMNative.Shell.PropertySystem;
using Microsoft.WindowsAPICodePack.PortableDevices.EventSystem;
using Microsoft.WindowsAPICodePack.Shell.PropertySystem;


using System.Globalization;
using System.Security;

using System.Text.RegularExpressions;

using Directory = Alphaleonis.Win32.Filesystem.Directory;
using DirectoryInfo = Alphaleonis.Win32.Filesystem.DirectoryInfo;
using File = Alphaleonis.Win32.Filesystem.File;
using FileAccess = System.IO.FileAccess;
using FileInfo = Alphaleonis.Win32.Filesystem.FileInfo;
using Path = Alphaleonis.Win32.Filesystem.Path;

namespace TVRename;

public static class FileHelper
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();


    public static async Task<DirectoryInfo[]> GetDirectoriesAsync(this DirectoryInfo di)
    {
        return await Task.Run(() =>
        {
            try
            {
                return di.GetDirectories();
            }
            catch (NotSupportedException)
            {
                Logger.Warn($"Could not get directories for {di.FullName}");
            }
            catch (UnauthorizedAccessException)
            {
                Logger.Warn($"Could not access directories for {di.FullName}");
            }
            catch (System.IO.DirectoryNotFoundException)
            {
                Logger.Warn($"Could not find directories for {di.FullName}");
            }
            catch (System.IO.IOException)
            {
                Logger.Warn($"Could not access directories for {di.FullName}");
            }
            return [];
        });
    }


    public static async Task<FileInfo[]> GetFilesAsync(string folder, string searchPattern, System.IO.SearchOption option)
    {
        var di = new DirectoryInfo(folder);
        return await di.GetFilesAsync(searchPattern,option);
    }

    internal static async Task<FileInfo[]> GetFilesAsync(string folder)
    {
        var di = new DirectoryInfo(folder);
        return await di.GetFilesAsync();
    }

    public static async Task<FileInfo[]> GetFilesAsync(this DirectoryInfo di) => await GetFilesAsync(di, "*", System.IO.SearchOption.TopDirectoryOnly);

    public static async Task<FileInfo[]> GetFilesAsync(this DirectoryInfo di, string searchPattern, System.IO.SearchOption option)
    {
        return await Task.Run(() =>
        {
            try
            {
                return di.GetFiles(searchPattern,option);
            }
            catch (NotSupportedException)
            {
                Logger.Warn($"Could not get files for {di.FullName}");
            }
            catch (UnauthorizedAccessException)
            {
                Logger.Warn($"Could not access files for {di.FullName}");
            }
            catch (System.IO.DirectoryNotFoundException)
            {
                Logger.Warn($"Could not find files for {di.FullName}");
            }
            catch (System.IO.IOException)
            {
                Logger.Warn($"Could not access files for {di.FullName}");
            }
            return [];
        });
    }

    public static void DeleteOrRecycleFile(this FileInfo? file, TVSettings.TidySettings? Tidyup)
    {
        if (file is null)
        {
            return;
        }

        if (Tidyup is null || Tidyup.DeleteEmptyIsRecycle)
        {
            Logger.Info($"Recycling {file.FullName}");
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file.FullName,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        else
        {
            Logger.Info($"Deleting {file.FullName}");
            file.Delete(true);
        }
    }

    public static async Task<bool> HasFilmFilesAsync(this DirectoryInfo directory)
    {
        return (await directory.GetFilesAsync("*", System.IO.SearchOption.TopDirectoryOnly)).Any(file => file.IsMovieFile());
    }
    public static async Task<bool> HasFilmFilesInSubAsync(this DirectoryInfo directory)
    {
        return (await directory.GetFilesAsync("*", System.IO.SearchOption.AllDirectories)).Any(file => file.IsMovieFile());
    }

    private static bool CanDelete(FileInfo fi, TVSettings.TidySettings settings)
    {
        bool extensionOkToRemove = settings.EmptyIgnoreExtensions &&
                                   settings.EmptyIgnoreExtensionsArray.Contains(fi.Extension);

        bool fileOkToRemove = settings.EmptyIgnoreWordsArray
            .Any(word => fi.Name.Contains(word, StringComparison.OrdinalIgnoreCase));

        return extensionOkToRemove || fileOkToRemove;
    }

    public static async Task<int?> GetFrameWidthAsync(this FileInfo movieFile)
    {
        try
        {
            var result = await analyzer.AnalyzeAsync(movieFile.FullName).WaitAsync(TimeSpan.FromSeconds(10));
            return result.Success ? result.BestVideoStream?.Width : null;
        }
        catch (Exception e)
        {
            Logger.Warn(e, $"Could not get frame width for {movieFile.FullName}");
            return null;
        }
    }

    static readonly IMediaInfoAnalyzer analyzer = MediaInfoAnalyzerBuilder
            .Create()
            .WithValidation()
            .WithCaching()
            .WithTimeout(TimeSpan.FromSeconds(10))
            .WithConcurrencyLimit(3)
            .Build();

    public static async Task<(int? height, int? width, TimeSpan? legth)> GetMovieDetailsAsync(this FileInfo movieFile)
    {
        try
        {
            var result = await analyzer.AnalyzeAsync(movieFile.FullName).WaitAsync(TimeSpan.FromSeconds(10));

            return result.Success
                ? (result.BestVideoStream?.Height, result.BestVideoStream?.Width, result.General.Duration)
                : (null, null, null);
        }
        catch (Exception e)
        {
            Logger.Warn(e, $"Could not get movie details for {movieFile.FullName}");
            return (null, null, null);
        }
    }

    public enum VideoComparison
    {
        firstFileBetter,
        secondFileBetter,
        similar,
        cantTell,
        same
    }

    public static async Task<VideoComparison> BetterQualityFileAsync(FileInfo incumbantFile, FileInfo newFile)
    {
        if (!newFile.IsMovieFile())
        {
            return VideoComparison.firstFileBetter;
        }

        if (!incumbantFile.IsMovieFile())
        {
            return VideoComparison.secondFileBetter;
        }

        (int? _, int? newFileFrameWidth, TimeSpan? newFileLength) = await newFile.GetMovieDetailsAsync();
        (int? _, int? encumbantFrameWidth, TimeSpan? encumbantLength) = await incumbantFile.GetMovieDetailsAsync();

        if (encumbantLength == newFileLength && encumbantFrameWidth == newFileFrameWidth &&
            newFile.Length == incumbantFile.Length)
        {
            return VideoComparison.same;
        }

        if (!encumbantLength.HasValue
            || !newFileLength.HasValue
            || !encumbantFrameWidth.HasValue
            || !newFileFrameWidth.HasValue)
        {
            return VideoComparison.cantTell;
        }

        bool newFileContainsTerm =
            TVSettings.Instance.PriorityReplaceTermsArray.Any(term => newFile.Name.Contains(term, StringComparison.OrdinalIgnoreCase));

        bool incumbantFileContainsTerm =
            TVSettings.Instance.PriorityReplaceTermsArray.Any(term => incumbantFile.Name.Contains(term, StringComparison.OrdinalIgnoreCase));

        float percentMargin = TVSettings.Instance.replaceMargin;
        float marginMultiplier = (percentMargin + 100) / 100;

        bool incumbantFileIsMuchLonger = encumbantLength.Value > newFileLength.Value * marginMultiplier;
        bool newFileIsMuchLonger = encumbantLength.Value * marginMultiplier < newFileLength.Value;

        bool newFileIsBetterQuality = encumbantFrameWidth.Value * marginMultiplier < newFileFrameWidth.Value;
        bool incumbantFileIsBetterQuality = encumbantFrameWidth.Value > newFileFrameWidth.Value * marginMultiplier;

        if (incumbantFileIsBetterQuality && !newFileIsMuchLonger)
        {
            return VideoComparison.firstFileBetter;  //existing file is better quality
        }

        if (incumbantFileIsMuchLonger && !newFileIsBetterQuality)
        {
            return VideoComparison.firstFileBetter;  //existing file is longer
        }

        if (newFileIsBetterQuality && !incumbantFileIsMuchLonger)
        {
            return VideoComparison.secondFileBetter;
        }

        if (newFileIsMuchLonger && !incumbantFileIsBetterQuality)
        {
            return VideoComparison.secondFileBetter;
        }

        if (newFileContainsTerm)
        {
            return VideoComparison.secondFileBetter;
        }

        if (incumbantFileContainsTerm)
        {
            return VideoComparison.firstFileBetter;
        }

        return VideoComparison.similar;
    }

    public static async Task<int?> GetFrameHeightAsync(this FileInfo movieFile)
    {
        try
        {
            var result = await analyzer.AnalyzeAsync(movieFile.FullName).WaitAsync(TimeSpan.FromSeconds(10));
            return result.Success ? result.BestVideoStream?.Height : null;
        }
        catch (Exception e)
        {
            Logger.Warn(e, $"Could not get frame height for {movieFile.FullName}");
            return null;
        }
    }

    public static (string codeType, int code)? ExtractIdsFrom(string name)
    {
        //See http://regex101.com/r/0rVxkW/5
        string regex = @".*[{\[]{1}(?<codeType>imdb|tmdb|tvdb|tvmaze)(id)?[=-](tt)?(?<code>\d+)[\]}]{1}.*";
        try
        {
            Match m = Regex.Match(name, regex, RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture);
            if (!m.Success)
            {
                return null;
            }
            //We have a match!
            return (m.Groups["codeType"].Value, int.Parse(m.Groups["code"].Value));
        }
        catch (Exception e)
        {
            Logger.Error(e, $"Could not parse {regex} to tell whether {name} is a name that has an ID.");
        }
        return null;
    }

    public static (string hint, int? year) GuessShowName(string refinedHint)
    {
        refinedHint = FinderHelper.RemoveSceneTerms(refinedHint.CompareName());

        (string newRefinedHint, int? possibleYear) = FinderHelper.SplitIntoTitleYear(refinedHint);

        return (newRefinedHint.CompareName(), possibleYear);
    }
    public static bool IsImportant(this DirectoryInfo info)
    {
        string[] unimportantFolders = ["subs", "subtitles", "subfiles", ".actors", "actors", "sample", ".AppleDouble", "art"];

        foreach (string folderName in unimportantFolders)
        {
            if (info.Name.Equals(folderName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        
        return true;
    }

    public static bool IsSampleFile(this FileInfo fi) => fi.FullName.Contains("sample", StringComparison.OrdinalIgnoreCase) &&
                                                         fi.Length / (1024 * 1024) < TVSettings.Instance.SampleFileMaxSizeMB;

    public static bool IsDeletedStubFile(this FileInfo fi) =>
        (fi.Name.StartsWith("-.", StringComparison.Ordinal) || fi.Name.StartsWith("._", StringComparison.Ordinal)) && fi.Length / 1024 < 10;

    public static bool IsMovieFile(this FileInfo file) => TVSettings.Instance.FileHasUsefulExtension(file, false);

    public static bool IsThumb(this FileInfo file) =>
        file.FileNameNoExt().EndsWith("-thumb", StringComparison.OrdinalIgnoreCase);

    static string ARCHIVE_FILES => ".zip;.rar;.tar;.tar.gz;.gz;.7z";
    public static bool IsArchiveFile(this FileInfo file) => file.IsFileOfType(ARCHIVE_FILES);

    public static bool IsArchiveExtension(this string extensionToTest)
    {
        return ARCHIVE_FILES.FromScsv()
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(RemoveDotFrom)
            .Any(s => extensionToTest.EndsWith(s, StringComparison.InvariantCultureIgnoreCase));
    }

    private static string RemoveDotFrom(string s) => s.StartsWith('.') ? s[1..] : s;

    public static bool IsImageFile(this FileInfo file) => file.IsFileOfType(".jpg;.jpeg;.gif;.tbn");
    private static bool IsFileOfType(this FileInfo file, string extensions)
    {
        return extensions.FromScsv()
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Any(s => file.Name.EndsWith(s, StringComparison.InvariantCultureIgnoreCase));
    }

    public static bool IsMovieFile(this string filename) => TVSettings.Instance.FileHasUsefulExtension(filename, false);
    public static bool IsMovieOrUsefulFile(this FileInfo file) => TVSettings.Instance.FileHasUsefulExtension(file, true);

    public static (bool found, string extension) IsLanguageSpecificSubtitle(this FileInfo file)
    {
        const string TOKEN = "{EXTENSION}";

        //Important we have the longer ones first
        string[] regexPatterns =
        [
            @"(?<ext>\.synced\.\w{2}-\w{2}\" + TOKEN + ")$",
            @"(?<ext>\.synced\.\w{2,3}\" + TOKEN + ")$",
            @"(?<ext>\.\w{2,3}\.synced\" + TOKEN + ")$",
            @"(?<ext>\.\w{2}-\w{2}\.synced\" + TOKEN + ")$",

            @"(?<ext>\.forced\.\w{2}-\w{2}\" + TOKEN + ")$",
            @"(?<ext>\.forced\.\w{2,3}\" + TOKEN + ")$",
            @"(?<ext>\.\w{2,3}\.forced\" + TOKEN + ")$",
            @"(?<ext>\.\w{2}-\w{2}\.forced\" + TOKEN + ")$",

            @"(?<ext>\.cc\.\w{2}-\w{2}\" + TOKEN + ")$",
            @"(?<ext>\.cc\.\w{2,3}\" + TOKEN + ")$",
            @"(?<ext>\.\w{2,3}\.cc\" + TOKEN + ")$",
            @"(?<ext>\.\w{2}-\w{2}\.cc\" + TOKEN + ")$",

            @"(?<ext>\.sdh\.\w{2}-\w{2}\" + TOKEN + ")$",
            @"(?<ext>\.sdh\.\w{2,3}\" + TOKEN + ")$",
            @"(?<ext>\.\w{2,3}\.sdh\" + TOKEN + ")$",
            @"(?<ext>\.\w{2}-\w{2}\.sdh\" + TOKEN + ")$",

            @"(?<ext>\.\w{2,3}\" + TOKEN + ")$",
            @"(?<ext>\.\w{2}-\w{2}\" + TOKEN + ")$",
        ];

        foreach (string subExtension in TVSettings.Instance.SubtitleExtensionsArray
                     .Where(subExtension => file.Name.EndsWith(subExtension, StringComparison.CurrentCultureIgnoreCase))
                )
        {
            foreach (Match m in regexPatterns
                         .Select(oldpattern => oldpattern.Replace(TOKEN, subExtension))
                         .Select(regexPattern => Regex.Match(file.Name, regexPattern, RegexOptions.IgnoreCase))
                         .Where(m => m.Success)
                    )
            {
                return (true, m.Groups["ext"].ToString());
            }
        }

        return (false, string.Empty);
    }

    public static string UrlPathFullName(this FileInfo baseFile)
    {
        return baseFile.FullName;
    }

    public static FileInfo WithExtension(this FileInfo baseFile, string extension) => new(baseFile.RemoveExtension(true) + extension);

    public static async Task<TimeSpan?> GetFilmLengthAsync(this FileInfo movieFile)
    {
        try
        {
            var result = await analyzer.AnalyzeAsync(movieFile.FullName).WaitAsync(TimeSpan.FromSeconds(10));
            return result.Success ? result.General.Duration : null;
        }
        catch (Exception e)
        {
            Logger.Warn(e, $"Could not get film length for {movieFile.FullName}");
            return null;
        }
    }

    public static bool FileExistsCaseSensitive(string filename)
    {
        string name = Path.GetDirectoryName(filename);

        return name != null
               && Array.Exists(Directory.GetFiles(name), s => s == Path.GetFullPath(filename));
    }

    public static bool SameDirectoryLocation(this string directoryPath1, string directoryPath2)
    {
        // http://stackoverflow.com/questions/1794025/how-to-check-whether-2-directoryinfo-objects-are-pointing-to-the-same-directory
        try
        {
            return string.Compare(directoryPath1.NormalizePath().TrimEnd('\\'),
                       directoryPath2.NormalizePath().TrimEnd('\\'), StringComparison.InvariantCultureIgnoreCase) ==
                   0;
        }
        catch (UriFormatException e)
        {
            Logger.Warn(e, $"Could not compare {directoryPath1} and {directoryPath2}, assuming they are not the same location");
            return false;
        }
    }

    private static string NormalizePath(this string path)
    {
        //https://stackoverflow.com/questions/2281531/how-can-i-compare-directory-paths-in-c
        return Path.GetFullPath(new Uri(path).LocalPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
    }

    public static string RemoveExtension(this FileInfo file) => RemoveExtension(file, false);

    public static string RemoveExtension(this FileInfo file, bool useFullPath)
    {
        string root = useFullPath ? file.FullName : file.Name;
        return root.RemoveLast(file.Extension.Length);
    }

    public static string GetFilmDetails(this FileInfo movieFile)
    {
        using ShellPropertyCollection properties = new(movieFile.FullName);
        StringBuilder sb = new();
        foreach (IShellProperty prop in properties)
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            string value = prop.ValueAsObject is null
                ? string.Empty
                : prop.FormatForDisplay(PropertyDescriptionFormatOptions.None);

            sb.AppendLine($"{prop.CanonicalName} = {value}");
        }

        return sb.ToString();
    }

    public static bool IsSubfolderOf(this string thisOne, string ofThat)
    {
        // need terminating slash, otherwise "c:\abc def" will match "c:\abc"
        if (!thisOne.EndsWith(System.IO.Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
        {
            thisOne += System.IO.Path.DirectorySeparatorChar;
        }

        if (!ofThat.EndsWith(System.IO.Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
        {
            ofThat += System.IO.Path.DirectorySeparatorChar;
        }

        int l = ofThat.Length;
        return thisOne.Length >= l && string.Equals(thisOne.Take(l), ofThat, StringComparison.CurrentCultureIgnoreCase);
    }

    public static string TrimSlash(this string s) // trim trailing slash
    {
        return s.TrimEnd(System.IO.Path.DirectorySeparatorChar);
    }

    // ReSharper disable once InconsistentNaming
    public static string GBMB(this long value) => GBMB(value, 2);

    // ReSharper disable once InconsistentNaming
    public static string GBMB(this long value, int decimalPlaces)
    {
        const long ONE_KB = 1024;
        const long ONE_MB = ONE_KB * 1024;
        const long ONE_GB = ONE_MB * 1024;
        const long ONE_TB = ONE_GB * 1024;

        double asTb = Math.Round((double)value / ONE_TB, decimalPlaces);
        double asGb = Math.Round((double)value / ONE_GB, decimalPlaces);
        double asMb = Math.Round((double)value / ONE_MB, decimalPlaces);
        double asKb = Math.Round((double)value / ONE_KB, decimalPlaces);
        double asB = Math.Round((double)value, decimalPlaces);
        string chosenValue = asTb >= 1 ? $"{asTb:G3} TB"
            : asGb >= 1 ? $"{asGb:G3} GB"
            : asMb >= 1 ? $"{asMb:G3} MB"
            : asKb >= 1 ? $"{asKb:G3} KB"
            : $"{asB:G3} B";
        return chosenValue;
    }

    public static string ToCsv(this IEnumerable<FileInfo> files) => files.Select(f => f.Name).ToCsv();

    public static void Rotate(string filenameBase)
    {
        if (File.Exists(filenameBase))
        {
            for (int i = 8; i >= 0; i--)
            {
                string fn = filenameBase + "." + i;
                if (File.Exists(fn))
                {
                    string fn2 = filenameBase + "." + (i + 1);
                    if (File.Exists(fn2))
                    {
                        File.Delete(fn2);
                    }

                    File.Move(fn, fn2);
                }
            }
            File.Copy(filenameBase, filenameBase + ".0");
        }
    }

    public static bool Same(FileInfo a, FileInfo b)
    {
        return string.Compare(a.FullName, b.FullName, StringComparison.OrdinalIgnoreCase) == 0; // true->ignore case
    }

    public static bool Same(DirectoryInfo a, DirectoryInfo b)
    {
        string n1 = a.FullName.EnsureEndsWithSeparator();
        string n2 = b.FullName.EnsureEndsWithSeparator();

        return string.Compare(n1, n2, StringComparison.OrdinalIgnoreCase) == 0;
    }

    public static string EnsureEndsWithSeparator(this string source)
    {
        if (!source.HasValue())
        {
            return Path.DirectorySeparatorChar.ToString();
        }
        if (source.Trim().EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
        {
            return source.Trim();
        }
        return source.Trim() + Path.DirectorySeparatorChar;
    }

    public static FileInfo FileInFolder(string dir, string fn) => new(dir.EnsureEndsWithSeparator() + fn);


    public static FileInfo FileInFolder(DirectoryInfo di, string fn) => FileInFolder(di.FullName, fn);

    // see if showname is somewhere in filename
    public static bool SimplifyAndCheckFilename(string filename, string showName, bool simplifyfilename, bool simplifyshowname)
    {
        Match match = Regex.Match(simplifyfilename ? filename.CompareName() : filename, "\\b" + (simplifyshowname ? showName.CompareName() : showName) + "\\b", RegexOptions.IgnoreCase);
        return match.Success;
    }

    public static int SimplifyAndCheckFilenameLength(string filename, string showName, bool simplifyfilename, bool simplifyshowname)
    {
        Match match = Regex.Match(simplifyfilename ? filename.CompareName() : filename, "\\b" + (simplifyshowname ? showName.CompareName() : showName) + "\\b", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            return match.Length;
        }
        return 0;
    }

    public static bool SimplifyAndCheckFilenameAtStart(string filename, string showName) =>
        SimplifyAndCheckFilenameAtStart(filename, showName, true, true);

    private static bool SimplifyAndCheckFilenameAtStart(string filename, string showName, bool simplifyFilename, bool simplifyShowName)
    {
        string showPattern = simplifyShowName ? showName.CompareName() : showName;

        return (simplifyFilename ? filename.CompareName() : filename).StartsWith(showPattern, StringComparison.CurrentCultureIgnoreCase);
    }

    public static bool SimplifyAndCheckFilename(string filename, string showName)
    {
        return SimplifyAndCheckFilename(filename, showName, true, true);
    }

    public static string MakeValidPath(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        string directoryName = input;
        string invalid = new string(Path.GetInvalidFileNameChars()) + new string(Path.GetInvalidPathChars());

        foreach (char c in invalid)
        {
            directoryName = directoryName.Replace(c.ToString(), "");
        }
        return directoryName;
    }

    public static bool IgnoreFile(this FileInfo fi)
    {
        if (!fi.IsMovieFile())
        {
            return true; // move on
        }

        if (TVSettings.Instance.IgnoreSamples && fi.IsSampleFile())
        {
            return true;
        }

        if (fi.IsDeletedStubFile())
        {
            return true;
        }

        return false;
    }

    internal static bool FileExistsCaseSensitive(IEnumerable<FileInfo> files, FileInfo newFile)
    {
        return files.Any(testFile => string.Equals(testFile.Name, newFile.Name, StringComparison.CurrentCulture));
    }

    public static bool IsValidDirectory(this string directoryName)
    {
        if (directoryName.ContainsAnyCharactersFrom(Path.GetInvalidPathChars()))
        {
            return false;
        }

        if (directoryName.ContainsAnyCharactersFrom("*?"))
        {
            return false;
        }

        return true;
    }

    // see https://kodi.wiki/view/Naming_video_files/Movies#Split_Video_Files
    private static readonly List<string> Ending = ["part", "cd", "dvd", "pt", "disk", "disc"];

    public static bool IsDoublePartMovie(FileInfo f1, FileInfo f2)
    {
        return Ending.Any(end => HasEnding(f1, f2, end));
    }

    private static bool HasEnding(FileInfo f1, FileInfo f2, string part)
    {
        if (f1.FileNameNoExt().EndsWith(part + "1", true, CultureInfo.CurrentCulture) &&
            f2.FileNameNoExt().EndsWith(part + "2", true, CultureInfo.CurrentCulture))
        {
            return true;
        }
        if (f1.FileNameNoExt().EndsWith(part + "2", true, CultureInfo.CurrentCulture) &&
            f2.FileNameNoExt().EndsWith(part + "1", true, CultureInfo.CurrentCulture))
        {
            return true;
        }
        if (f1.FileNameNoExt().EndsWith(part + ".1", true, CultureInfo.CurrentCulture) &&
            f2.FileNameNoExt().EndsWith(part + ".2", true, CultureInfo.CurrentCulture))
        {
            return true;
        }
        if (f1.FileNameNoExt().EndsWith(part + ".2", true, CultureInfo.CurrentCulture) &&
            f2.FileNameNoExt().EndsWith(part + ".1", true, CultureInfo.CurrentCulture))
        {
            return true;
        }
        if (f1.FileNameNoExt().EndsWith(part + " 1", true, CultureInfo.CurrentCulture) &&
            f2.FileNameNoExt().EndsWith(part + " 2", true, CultureInfo.CurrentCulture))
        {
            return true;
        }
        if (f1.FileNameNoExt().EndsWith(part + " 2", true, CultureInfo.CurrentCulture) &&
            f2.FileNameNoExt().EndsWith(part + " 1", true, CultureInfo.CurrentCulture))
        {
            return true;
        }
        if (f1.FileNameNoExt().EndsWith(part + "01", true, CultureInfo.CurrentCulture) &&
            f2.FileNameNoExt().EndsWith(part + "02", true, CultureInfo.CurrentCulture))
        {
            return true;
        }
        if (f1.FileNameNoExt().EndsWith(part + "02", true, CultureInfo.CurrentCulture) &&
            f2.FileNameNoExt().EndsWith(part + "01", true, CultureInfo.CurrentCulture))
        {
            return true;
        }
        return false;
    }

    public static string FileNameNoExt(this FileInfo f) => f.Name.RemoveAfter(f.Extension);
    public static string FileFullNameNoExt(this FileInfo f) => f.FullName.RemoveAfter(f.Extension);

    private static readonly Regex[] MovieMultiPartRegex =
    [
        new(@"(?<base>.*)[ _.-]+(cd|dvd|pt|part|disc|disk)[ _.-0]*(?<part>[0-9]|[A-D])$", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(@"(?<base>.*)[ ._-]+(?<part>[A-D])$", RegexOptions.Compiled | RegexOptions.IgnoreCase),
    ];

    public static bool IsRecycleBin(this DirectoryInfo di2)
    {
        bool endsWith = di2.FullName.Contains("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)
                        || di2.FullName.Contains("\\@Recycle\\", StringComparison.OrdinalIgnoreCase)
                        || di2.FullName.EndsWith("\\@Recycle", StringComparison.OrdinalIgnoreCase);

        return endsWith;
    }

    public static string MovieFileNameBase(this FileInfo movieFile)
    {
        string longbase = movieFile.FileNameNoExt();
        foreach (Match x in MovieMultiPartRegex.Select(tets => tets.Match(longbase)).Where(x => x.Success))
        {
            return x.Groups["base"].Value;
        }

        return longbase;
    }

    public static bool IsRootDirectory(string folderName)
    {
        DirectoryInfo d = new(folderName);
        return d.Parent == null;
    }

    private static readonly DateTime WindowsStartDateTime = new(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static DateTime GetMinWindowsTime(DateTime dateTime)
    {
        //Any cachedSeries before 1980 will get 1980 as the timestamp
        return dateTime.CompareTo(WindowsStartDateTime) < 0 ? WindowsStartDateTime : dateTime;
    }

    public static FileSystemProperties GetFileSystemProperties(string volume)
        => NativeMethods.GetProperties(volume);

    public class CopyMoveProgress
    {
        public long BytesTransferred { get; set; }
        public long TotalBytes { get; set; }
        public double Percentage => TotalBytes > 0 ? (double)BytesTransferred / TotalBytes * 100 : 0;
    }


    /// <summary>
    /// Asynchronously checks whether the given directory path exists on disk.
    /// </summary>
    /// <param name="path">The path of the directory to check.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation, containing true if the directory exists; otherwise, false.</returns>
    public static async Task<bool> DirectoryExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        // Fail-fast checks to avoid spinning up a thread unnecessarily
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            // Offloads the synchronous disk check to the thread pool
            return await Task.Run(() =>
            {
                // Regularly check for cancellation prior to hitting the disk
                cancellationToken.ThrowIfCancellationRequested();

                return Directory.Exists(path);
            }, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Propagate cancellation correctly
            throw;
        }
        catch (Exception)
        {
            // Fallback for security exceptions, invalid characters, or path format errors
            return false;
        }
    }

    public static async Task<bool> DirectoryExistsAsync(DirectoryInfo path, CancellationToken cancellationToken = default)
    {
        try
        {
            // Offloads the synchronous disk check to the thread pool
            return await Task.Run(() =>
            {
                // Regularly check for cancellation prior to hitting the disk
                cancellationToken.ThrowIfCancellationRequested();

                return path.Exists;
            }, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Propagate cancellation correctly
            throw;
        }
        catch (Exception)
        {
            // Fallback for security exceptions, invalid characters, or path format errors
            return false;
        }
    }

    public static async Task MoveFileWithProgressAsync(
                                        FileInfo From,
                                        string To,
                                        IProgress<CopyMoveProgress>? progress,
                                        CancellationToken cancellationToken)
    {
        await CopyFileWithProgressAsync(From, To, progress, cancellationToken);

        // Complete the "move" by deleting the source file after a successful copy
        From.DeleteOrRecycleFile(null);
    }

    private static async Task CopyFileWithProgressAsync(FileInfo From, string To, IProgress<CopyMoveProgress>? progress, CancellationToken cancellationToken)
    {
        long totalBytes = From.Length;
        long bytesTransferred = 0;
        int bufferSize = 81920; // 80 KB large buffer

        using var sourceStream = new System.IO.FileStream(From.FullName, System.IO.FileMode.Open, FileAccess.Read, System.IO.FileShare.Read, bufferSize, useAsync: true);
        using var destStream = new System.IO.FileStream(To, System.IO.FileMode.Create, FileAccess.Write, System.IO.FileShare.None, bufferSize, useAsync: true);
        var buffer = new byte[bufferSize];
        int bytesRead;

        while ((bytesRead = await sourceStream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await destStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            bytesTransferred += bytesRead;

            progress?.Report(new CopyMoveProgress
            {
                BytesTransferred = bytesTransferred,
                TotalBytes = totalBytes
            });
        }
    }

    private static string TempFor(FileSystemInfo f) => f.FullName + ".tvrenametemp";
    public async static Task CopyMoveFileAsync(FileInfo From, FileInfo To, bool isMove, IProgress<CopyMoveProgress>? progress, CancellationToken cancellationToken)
    {
        //we use a temp name just in case we are interrupted or some other problem occurs
        string tempName = TempFor(To);

        if (!await DirectoryExistsAsync(To.Directory.FullName,cancellationToken))
        {
            Directory.CreateDirectory(To.Directory.FullName);
        }

        // If both full filenames are the same then we want to move it away and back
        //This deals with an issue on some systems (XP?) that case insensitive moves did not occur
        if (isMove || FileHelper.Same(From, To))
        {
            if (SameDrive(From, To))
            {
                FileSystemMoveCopy(From, progress, tempName);
            }
            else
            {
                // This step could be slow, so report progress
                if (TVSettings.Instance.DeferCopyToFileSystem)
                {
                    FileSystemMoveCopy(From, progress, tempName);
                }
                else
                {
                    await FileHelper.MoveFileWithProgressAsync(From, tempName, progress, cancellationToken);
                }
            }

            // Copying the temp file into the correct name is very quick, so no progress reporting
            File.Move(tempName, To.FullName, MoveOptions.ReplaceExisting);
            return;
        }
        else
        {
            //we are copying

            // This step could be slow, so report progress
            await FileHelper.CopyFileWithProgressAsync(From, tempName, progress, cancellationToken);

            // Copying the temp file into the correct name is very quick, so no progress reporting
            File.Move(tempName, To.FullName, MoveOptions.ReplaceExisting);
        }
    }

    private static void FileSystemMoveCopy(FileInfo From, IProgress<CopyMoveProgress>? progress, string tempName)
    {
        CallBackMapper x = new(progress);
        CopyMoveResult moveResult = File.Move(From.FullName, tempName, MoveOptions.CopyAllowed | MoveOptions.WriteThrough | MoveOptions.ReplaceExisting, x.CopyProgressCallback, null);
        if (moveResult.ErrorCode != 0)
        {
            throw new ActionFailedException(moveResult.ErrorMessage);
        }
    }

    private static bool SameFolder(FileInfo from, FileInfo to)
    {
        return from.DirectoryName == to.DirectoryName;
    }

    public static bool SameDrive(FileInfo file1, FileInfo file2)
    {
        if (file1 is null || file2 is null)
            return false;

        string? root1 = Path.GetPathRoot(file1.FullName);
        string? root2 = Path.GetPathRoot(file2.FullName);

        return root1.HasValue() && string.Equals(root1, root2, StringComparison.OrdinalIgnoreCase);
        // same device ... TODO: UNC paths?
    }
    private static bool SameDrive(string from, string to)
    {
        return SameDrive(new FileInfo(from),new FileInfo(to));
    }

    internal static void RemoveDirectory(string folderName) => DeleteOrRecycleFolder(new DirectoryInfo(folderName), null);
    public static void RemoveDirectory(DirectoryInfo? folderName) => DeleteOrRecycleFolder(folderName, null);
    internal static void DeleteOrRecycleFolder(DirectoryInfo? folderName, TVSettings.TidySettings? tidyup)
    {
        if (folderName is null)
        {
            return;
        }

        try
        {
            Logger.Info($"Removing {folderName.FullName} as part of the library clean up");
            foreach (string file in Directory.GetFiles(folderName.FullName, "*", System.IO.SearchOption.AllDirectories))
            {
                Logger.Info($"    Folder contains {file}");
            }
            foreach (string file in Directory.GetDirectories(folderName.FullName))
            {
                Logger.Info($"    Folder contains folder {file}");
            }

            if (tidyup == null || tidyup.DeleteEmptyIsRecycle)
            {
                Logger.Info($"Recycling {folderName.FullName}");
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folderName.FullName,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            else
            {
                Logger.Info($"Deleting {folderName.FullName}");
                folderName.Delete(true, true);
            }
        }
        catch (System.IO.DirectoryNotFoundException ex)
        {
            Logger.Warn(ex, $"Failed to remove {folderName.FullName}");
        }
        catch (ArgumentException ex)
        {
            Logger.Warn(ex, $"Failed to remove {folderName.FullName}");
        }
        catch (SecurityException ex)
        {
            Logger.Warn(ex, $"Failed to remove {folderName.FullName}");
        }
        catch (DirectoryReadOnlyException ex)
        {
            Logger.Warn(ex, $"Could not remove {folderName.FullName} as we got a DirectoryReadOnlyException");
        }
        catch (FileReadOnlyException ex)
        {
            Logger.Warn(ex, $"Could not remove {folderName.FullName} as we got a FileReadOnlyException");
        }
        catch (UnauthorizedAccessException ex)
        {
            Logger.Warn(ex, $"Failed to remove {folderName.FullName}");
        }
        catch (OperationCanceledException ex)
        {
            Logger.Warn(ex, $"Failed to remove {folderName.FullName}");
        }
        catch (System.IO.PathTooLongException ex)
        {
            Logger.Warn(ex, $"Could not remove {folderName.FullName} as we got a PathTooLongException");
        }
        catch (DirectoryNotEmptyException ex)
        {
            Logger.Warn(ex, $"Could not remove {folderName.FullName} as we got a DirectoryNotEmptyException");
        }
        catch (System.IO.IOException ex)
        {
            Logger.Error(ex, $"Failed to remove {folderName.FullName}");
        }
    }

    public static void DoTidyUp(DirectoryInfo? di, TVSettings.TidySettings? settings)
    {
        if (settings is null || !settings.DeleteEmpty)
        {
            return;
        }

        // See if we should now delete the folder we just moved that file from.
        if (di is null)
        {
            return;
        }

        //if there are sub-directories then we shouldn't remove this one
        try
        {
            DirectoryInfo[] directories = di.GetDirectories();
            foreach (DirectoryInfo subdi in directories)
            {
                bool okToDelete = settings.EmptyIgnoreWordsArray.Any(word =>
                    subdi.Name.Contains(word, StringComparison.OrdinalIgnoreCase));

                if (!okToDelete)
                {
                    Logger.Info($"Not Removing {di.FullName} as it contains {subdi.Name} which does not have {settings.EmptyIgnoreWordsArray.ToCsv()} in the directory name.");
                    return;
                }
            }
            //we know that each subfolder is OK to delete

            //if the directory is the root download folder do not delete
            if (TVSettings.Instance.DownloadFolders.Contains(di.FullName))
            {
                return;
            }

            // Do not delete any monitor folders either
            if (TVSettings.Instance.LibraryFolders.Contains(di.FullName))
            {
                return;
            }
            if (TVSettings.Instance.MovieLibraryFolders.Contains(di.FullName))
            {
                return;
            }

            FileInfo[] files = di.GetFiles();
            if (files.Length == 0)
            {
                // its empty, so just delete it
                DeleteOrRecycleFolder(di, settings);
                return;
            }

            if (settings.EmptyIgnoreExtensions && !settings.EmptyIgnoreWords)
            {
                return; // nope
            }

            foreach (FileInfo fi in files.Where(x => !CanDelete(x, settings)))
            {
                Logger.Info($"Not Removing {di.FullName} as it contains {fi.Name} which does not have {settings.EmptyIgnoreExtensionsArray.ToCsv()} as extension or {settings.EmptyIgnoreWordsArray.ToCsv()} in the filename.");
                return;
            }

            if (settings.EmptyMaxSizeCheck)
            {
                // how many MB are we deleting?
                long totalBytes = files.Sum(fi => fi.Length);

                double mbytes = 1.0 * totalBytes / (1024 * 1024);
                if (mbytes > settings.EmptyMaxSizeMB)
                {
                    Logger.Info(
                        $"Not Removing {di.FullName} as it contains too much Mb of files [{mbytes} vs {settings.EmptyMaxSizeMB}]");
                    return; // too much
                }
            }

            DeleteOrRecycleFolder(di, settings);
        }
        catch (System.IO.DirectoryNotFoundException ex)
        {
            Logger.Warn(ex, "Could not accurately assess tidyup, so ignoring");
        }
        catch (UnauthorizedAccessException ex)
        {
            Logger.Warn(ex, "Could not accurately assess tidyup, so ignoring");
        }
        catch (System.IO.IOException ex)
        {
            Logger.Warn(ex, "Could not accurately assess tidyup, so ignoring");
        }
        catch (OverflowException ex)
        {
            Logger.Warn(ex, "Could not accurately assess tidyup, so ignoring");
        }
    }

    internal static void DeleteFile(FileInfo where, bool ignoreReadOnly)
    {
        where.Delete(ignoreReadOnly);
    }

    internal static void RemoveEmptyDirectory(string directory) 
    {
        if (!directory.HasValue() || DirectoryHasContents(directory))
        {
            return;
        }

        try
        {
            DeleteOrRecycleFolder(new DirectoryInfo(directory),null); 
        }
        catch (System.IO.DirectoryNotFoundException)
        {
            //Suppressed - we want it to be removed anyway
        }
    }

    internal static bool DirectoryIsMissingEmpty(string path) => !DirectoryHasContents(path);

    private static bool DirectoryHasContents(string path)
    {
        return path.HasValue()
               && Directory.Exists(path)
               && Directory.EnumerateFileSystemEntries(path).IsAny();
    }

    internal static bool FileExists(string destination)
    {
        return File.Exists(destination);
    }

    public static async Task MergeDirectoriesAsync(string sourceDir, string targetDir, CancellationToken cancellationToken)
    {
        // Create target directory if it doesn't exist
        Directory.CreateDirectory(targetDir);

        // Copy all files from source to target
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string fileName = Path.GetFileName(file);
            string destFile = Path.Combine(targetDir, fileName);

            FileInfo source = new(file);
            FileInfo destination = new(destFile);

            if (!File.Exists(destFile))
            {
                if (FileHelper.SameDrive(source, destination))
                {
                    source.MoveTo(destFile , MoveOptions.CopyAllowed);
                }
                else
                {
                    await FileHelper.CopyMoveFileAsync(source, destination,false,null, cancellationToken);
                    FileHelper.DeleteOrRecycleFile(source, null);
                }
            }
            else
            {
                if (source.Length == destination.Length)
                {
                    //Do nothing - just remove the old file
                     FileHelper.DeleteOrRecycleFile(source, null);
                }
                else
                {
                    await FileHelper.CopyMoveFileAsync(source, destination, false, null, cancellationToken);
                }
            }
        }

        // Recursively merge subdirectories
        foreach (string directory in Directory.GetDirectories(sourceDir))
        {
            string dirName = Path.GetFileName(directory);
            string destDir = Path.Combine(targetDir, dirName);

            await MergeDirectoriesAsync(directory, destDir, cancellationToken);
        }
        if (!DirectoryHasContents(sourceDir))
        {
            Directory.Delete(sourceDir);
        }
    }

    private class CallBackMapper(IProgress<CopyMoveProgress>? progress)
    {
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "<Pending>")]
        public CopyMoveProgressResult CopyProgressCallback(long totalFileSize, long totalBytesTransferred, long streamSize, long streamBytesTransferred, int streamNumber, CopyMoveProgressCallbackReason callbackReason, object userData)
        {
            progress?.Report(new CopyMoveProgress
            {
                BytesTransferred = totalBytesTransferred,
                TotalBytes = totalFileSize
            });
            return CopyMoveProgressResult.Continue;
        }
    }
}
