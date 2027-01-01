//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

namespace TVRename;

public class MovieConfiguration : MediaConfiguration
{
    public bool UseManualLocations;
    public readonly List<string> ManualLocations;

    public bool UseAutomaticFolders;
    public string AutomaticFolderRoot;

    public bool UseCustomFolderNameFormat;
    internal string CustomFolderNameFormat;

    public string CustomNamingFormat;
    public bool UseCustomNamingFormat;

    public MovieFolderFormat Format;

    public enum MovieFolderFormat
    {
        singleDirectorySingleFile,
        multiPerDirectory,
        dvd,
        bluray
    }

    public MovieConfiguration()
    {
        UseCustomShowName = false;
        CustomShowName = string.Empty;
        UseCustomLanguage = false;
        UseManualLocations = false;
        UseCustomNamingFormat = false;
        UseCustomFolderNameFormat = false;
        UseCustomRegion = false;

        ManualLocations = [];
        CustomNamingFormat = string.Empty;
        CustomFolderNameFormat = string.Empty;
        CustomRegionCode = string.Empty;
        ConfigurationProvider = TVDoc.ProviderType.libraryDefault;

        Format = TVSettings.Instance.DefMovieFolderFormat;
        DoRename = TVSettings.Instance.DefMovieDoRenaming;
        DoMissingCheck = TVSettings.Instance.DefMovieDoMissingCheck;
        ForceCheckFuture = TVSettings.Instance.DefMovieCheckFutureDatedMovies;
        ForceCheckNoAirdate = TVSettings.Instance.DefMovieCheckNoDatedMovies;

        UseAutomaticFolders = TVSettings.Instance.DefMovieUseAutomaticFolders;
        AutomaticFolderRoot = TVSettings.Instance.DefMovieUseDefaultLocation ? TVSettings.Instance.DefMovieDefaultLocation ?? string.Empty : string.Empty;
    }

    public string ShowNameWithYear => $"{ShowName} ({CachedMovie?.Year})";

    public MovieConfiguration(int code, TVDoc.ProviderType type) : this()
    {
        ConfigurationProvider = type;
        SetId(type, code);
    }

    public MovieConfiguration(XElement xmlSettings) : this()
    {
        UseCustomShowName = xmlSettings.ExtractBool("UseCustomShowName", false);
        UseCustomLanguage = xmlSettings.ExtractBool("UseCustomLanguage", false);
        CustomLanguageCode = xmlSettings.ExtractString("CustomLanguageCode");
        UseCustomRegion = xmlSettings.ExtractBool("UseCustomRegion", false);
        CustomRegionCode = xmlSettings.ExtractString("CustomRegionCode");
        CustomShowName = xmlSettings.ExtractString("CustomShowName");
        TvdbCode = xmlSettings.ExtractInt("TVDBID");
        TVmazeCode = xmlSettings.ExtractInt("TVMAZEID");
        TmdbCode = xmlSettings.ExtractInt("TMDBID");
        DoRename = xmlSettings.ExtractBool("DoRename", true);
        DoMissingCheck = xmlSettings.ExtractBool("DoMissingCheck", true);
        ConfigurationProvider = GetConfigurationProviderType(xmlSettings.ExtractInt("ConfigurationProvider"));
        Format = GetFormatEnum(xmlSettings.ExtractInt("Format"));
        LastName = xmlSettings.ExtractStringOrNull("LastName");
        ImdbCode = xmlSettings.ExtractStringOrNull("ImdbCode");
        UseManualLocations = xmlSettings.ExtractBool("UseManualLocations", false);
        UseAutomaticFolders = xmlSettings.ExtractBool("useAutomaticFolders", true);
        AutomaticFolderRoot = xmlSettings.ExtractString("automaticFolderRoot");
        UseCustomFolderNameFormat = xmlSettings.ExtractBool("UseCustomFolderNameFormat", false);
        CustomFolderNameFormat = xmlSettings.ExtractString("CustomFolderNameFormat");
        CustomNamingFormat = xmlSettings.ExtractString("CustomNamingFormat");
        UseCustomNamingFormat = xmlSettings.ExtractBool("UseCustomNamingFormat", false);
        ForceCheckFuture = xmlSettings.ExtractBoolBackupDefault("ForceCheckFuture", "ForceCheckAll", false);
        ForceCheckNoAirdate = xmlSettings.ExtractBoolBackupDefault("ForceCheckNoAirdate", "ForceCheckAll", false);

        SetupAliases(xmlSettings);
        SetupLocations(xmlSettings);
    }

    private static MovieFolderFormat GetFormatEnum(int? value)
    {
        return value is null ? TVSettings.Instance.DefMovieFolderFormat : (MovieFolderFormat)value;
    }

    /// <exception cref="ArgumentOutOfRangeException">Condition.</exception>
    public MovieConfiguration(PossibleNewMovie movie) : this()
    {
        if (movie.CodeUnknown)
        {
            return;
        }
        switch (movie.SourceProvider)
        {
            case TVDoc.ProviderType.TheTVDB:
                TvdbCode = movie.ProviderCode;
                break;

            case TVDoc.ProviderType.TMDB:
                TmdbCode = movie.ProviderCode;
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(movie),
                    $"MovieConfiguration: movie has invalid SourceProvider {movie.SourceProvider}");
        }

        ConfigurationProvider = TVSettings.Instance.DefaultMovieProvider == movie.SourceProvider
            ? TVDoc.ProviderType.libraryDefault
            : movie.SourceProvider;
    }

    public override ProcessedSeason.SeasonType SeasonOrder => throw new InvalidOperationException();

    protected override MediaType GetMediaType() => MediaType.movie;

    protected override async Task<Dictionary<int, List<string>>> AllFolderLocationsAsync(bool manualToo, bool checkExist)
    {
        Dictionary<int, List<string>> fld = new()
        {
            [0] = []
        };

        if (manualToo && UseManualLocations)
        {
            foreach (string kvp in ManualLocations.ToList())
            {
                fld[0].Add(kvp.TrimSlash());
            }
        }

        if (UseAutomaticFolders && !string.IsNullOrEmpty(AutomaticFolderRoot))
        {
            string newName = AutoFolderNameForMovie();

            if (!checkExist || await FileHelper.DirectoryExistsAsync(newName))
            {
                if (!fld[0].Contains(newName))
                {
                    fld[0].Add(newName.TrimSlash());
                }
            }
        }
        return fld;
    }

    public string AutoFolderNameForMovie()
    {
        if (string.IsNullOrEmpty(AutomaticFolderRoot))
        {
            return string.Empty;
        }

        if (Format == MovieFolderFormat.multiPerDirectory)
        {
            return AutomaticFolderRoot.EnsureEndsWithSeparator();
        }

        if (UseCustomFolderNameFormat)
        {
            return AutomaticFolderRoot.EnsureEndsWithSeparator() + CustomMovieName.DirectoryNameFor(this, CustomFolderNameFormat);
        }

        return AutomaticFolderRoot.EnsureEndsWithSeparator() + CustomMovieName.DirectoryNameFor(this, TVSettings.Instance.MovieFolderFormat);
    }

    public (string, string, string) NeighbouringFolderNames()
    {
        int? year = CachedMovie?.Year;

        if (!year.HasValue)
        {
            return (AutoFolderNameForMovie(), AutoFolderNameForMovie(), AutoFolderNameForMovie());
        }
        return (AutoFolderNameForMovie(), AutoFolderNameForMovie(year.Value - 1), AutoFolderNameForMovie(year.Value + 1));
    }

    private string AutoFolderNameForMovie(int year)
    {
        if (string.IsNullOrEmpty(AutomaticFolderRoot))
        {
            return string.Empty;
        }

        if (Format == MovieFolderFormat.multiPerDirectory)
        {
            return AutomaticFolderRoot.EnsureEndsWithSeparator();
        }

        if (UseCustomFolderNameFormat)
        {
            return AutomaticFolderRoot.EnsureEndsWithSeparator() + CustomMovieName.NameFor(this, CustomFolderNameFormat, year);
        }

        return AutomaticFolderRoot.EnsureEndsWithSeparator() + CustomMovieName.NameFor(this, TVSettings.Instance.MovieFolderFormat, year);
    }

    private void SetupLocations(XElement xmlSettings)
    {
        foreach (string alias in xmlSettings.Descendants("Locations").Descendants("Location").Select(alias => alias.Value).Where(s => s.HasValue()).Distinct())
        {
            ManualLocations.Add(alias);
        }
    }

    protected override MediaCache LocalCache()
    {
        return Provider switch
        {
            TVDoc.ProviderType.libraryDefault => LocalCache(TVSettings.Instance.DefaultMovieProvider),
            _ => LocalCache(Provider)
        };
    }

    protected override TVDoc.ProviderType DefaultProvider() => TVSettings.Instance.DefaultMovieProvider;

    private static MediaCache LocalCache(TVDoc.ProviderType provider) => TVDoc.GetMediaCache(provider);

    public CachedMovieInfo? CachedMovie => CachedData as CachedMovieInfo;

    public async Task<IEnumerable<string>> LocationsAsync() => (await AllFolderLocationsAsync(true, false)).Values.SelectMany(x => x);

    public string ProposedFilename
    {//https://kodi.wiki/view/Naming_video_files/Movies
        get
        {
            if (Format == MovieFolderFormat.dvd)
            {
                return "VIDEO_TS.IFO";
            }
            if (Format == MovieFolderFormat.bluray)
            {
                return "index.bdmv";
            }

            return UseCustomNamingFormat
                ? CustomMovieName.NameFor(this, CustomNamingFormat, TargetType.Filename)
                : CustomMovieName.NameFor(this, TVSettings.Instance.MovieFilenameFormat, TargetType.Filename);
        }
    }

    public bool InCollection => CachedMovie?.InCollection ?? false;

    public int? CollectionOrder;

    internal XElement GenerateXElement()
    {
        return new XElement("MovieItem",
            new XElement("UseManualLocations", UseManualLocations),
            new XElement("useAutomaticFolders", UseAutomaticFolders),
            new XElement("automaticFolderRoot", AutomaticFolderRoot),
            new XElement("UseCustomFolderNameFormat", UseCustomFolderNameFormat),
            new XElement("CustomFolderNameFormat", CustomFolderNameFormat),
            new XElement("CustomNamingFormat", CustomNamingFormat),
            new XElement("UseCustomNamingFormat", UseCustomNamingFormat),
            new XElement("UseCustomShowName", UseCustomShowName),
            new XElement("CustomShowName", CustomShowName),
            new XElement("UseCustomLanguage", UseCustomLanguage),
            new XElement("CustomLanguageCode", CustomLanguageCode),
            new XElement("UseCustomRegion", UseCustomRegion),
            new XElement("CustomRegionCode", CustomRegionCode),
            new XElement("TVDBID", TvdbCode),
            new XElement("TVMAZEID", TVmazeCode),
            new XElement("TMDBID", TmdbCode),
            new XElement("DoRename", DoRename),
            new XElement("ImdbCode", ImdbCode),
            new XElement("LastName", LastName),
            new XElement("DoMissingCheck", DoMissingCheck),
            new XElement("ConfigurationProvider", (int)ConfigurationProvider),
            new XElement("Format", (int)Format),
            new XElement("ForceCheckNoAirdate", ForceCheckNoAirdate),
            new XElement("ForceCheckFuture", ForceCheckFuture),
            ManualLocations.Count != 0
                ? new XElement("Locations", ManualLocations.Select(str => new XElement("Location", str)))
                : null,
            AliasNames.Count != 0
                ? new XElement("AliasNames", AliasNames.Select(str => new XElement("Alias", str)))
                : null
        );
    }

    public async Task<IEnumerable<string>> AutomaticLocationsAsync() => (await AllFolderLocationsAsync(false, false)).Values.SelectMany(x => x);

    public bool IsDvdBluRay() => Format is MovieFolderFormat.bluray or MovieFolderFormat.dvd;

    public async Task<IEnumerable<FileInfo>> MovieFilesAsync()
    {
        IEnumerable<string> locations = await LocationsAsync();
        IEnumerable<DirectoryInfo> selectedlocations = locations
            .Where(location => location.HasValue())
            .Select(location => new DirectoryInfo(location));

        var x = new List<FileInfo>();

        foreach (DirectoryInfo dir in selectedlocations)
        {
            if (! await FileHelper.DirectoryExistsAsync(dir))
            {
                continue;
            }
            try
            {
                var y = dir.GetFiles();
                x.AddRange(y);
            }
            catch (UnauthorizedAccessException ex)
            {
                LogManager.GetCurrentClassLogger().Warn(ex, $"MovieFilesAsync: UnauthorizedAccessException for {dir.FullName}");
            }
        }

        return x.Where(f => f.IsMovieFile()).Distinct();
    }

    internal void MarkAsSeen()
    {
        TVSettings.Instance.PreviouslySeenMovies.EnsureAdded(this);
    }
}
