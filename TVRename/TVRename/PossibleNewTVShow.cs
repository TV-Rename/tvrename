//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//



using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace TVRename;

// "PossibleNewTVShow" represents a folder found by doing a Check in the 'Bulk Add TV Shows' dialog
public class PossibleNewTvShow(DirectoryInfo directory, bool seasonFolders, string folderFormat) : ISeriesSpecifier, INotifyPropertyChanged
{
    // ReSharper disable once InconsistentNaming
    internal int? ProviderCode;

    public virtual string FolderName => directory.FullName;
    public virtual string Show => (CodeKnown ? CachedSeries?.Name : RefinedHint) ?? string.Empty;
    public virtual string Type => HasSeasonFoldersGuess ? "Folder per season" : "Flat";
    public virtual string SourceCode => ProviderCode.HasValue ? ProviderCode.Value.ToString() : string.Empty;
    public virtual int ImageTypeName => CodeKnown && !string.IsNullOrWhiteSpace(FolderName) ? 1 : 0;

    internal TVDoc.ProviderType SourceProvider;
    public readonly bool HasSeasonFoldersGuess = seasonFolders;
    public readonly string SeasonFolderFormat = folderFormat;
    public string? RefinedHint;

    public bool CodeKnown => !CodeUnknown;
    public bool CodeUnknown => !ProviderCode.HasValue;

    public CachedSeriesInfo? CachedSeries => TVDoc.GetTVCache(Provider).GetSeries(ProviderCode);

    public ProcessedSeason.SeasonType SeasonOrder => ProcessedSeason.SeasonType.aired; //Just assume for now

    public void UpdateId(int id, TVDoc.ProviderType source)
    {
        SourceProvider = source;
        ProviderCode = id;

        NotifyPropertyChanged(nameof(Show));
        NotifyPropertyChanged(nameof(SourceCode));
        NotifyPropertyChanged(nameof(ImageTypeName));
    }

    public TVDoc.ProviderType Provider => SourceProvider;

    public int? TvdbId => Provider == TVDoc.ProviderType.TheTVDB && ProviderCode.HasValue ? ProviderCode : null;

    public string Name => RefinedHint ?? string.Empty;

    public MediaConfiguration.MediaType Media => MediaConfiguration.MediaType.tv;

    public int? TvMazeId => Provider == TVDoc.ProviderType.TVmaze && ProviderCode.HasValue ? ProviderCode : null;

    public int? TmdbId => Provider == TVDoc.ProviderType.TMDB && ProviderCode.HasValue ? ProviderCode : null;

    public string? ImdbCode => null;

    public Locale TargetLocale => new();

    public event PropertyChangedEventHandler? PropertyChanged;

    // This method is called by the Set accessor of each property.
    // The CallerMemberName attribute that is applied to the optional propertyName
    // parameter causes the property name of the caller to be substituted as an argument.
    protected void NotifyPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    internal IEnumerable<FileInfo> FindFiles(string fileName)
    {
        return directory.EnumerateFiles(fileName);
    }

    public override string ToString()
    {
        return $"Possible New TV Show: {Name} ({FolderName} Hint:{RefinedHint} Provider:{SourceProvider.PrettyPrint()}:{ProviderCode}";
    }
}
