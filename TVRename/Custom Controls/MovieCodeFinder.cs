//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

namespace TVRename;

public class MovieCodeFinder : CodeFinder
{
    public MovieCodeFinder(string? initialHint, TVDoc.ProviderType source, ICodeWindow parent) : base(initialHint, MediaConfiguration.MediaType.movie, source, parent)
    {
        lvMatches.Columns.Clear();
        lvMatches.Columns.Add(new ColumnHeader { Text = "Code", Width = LogicalToDeviceUnits(60) });
        lvMatches.Columns.Add(new ColumnHeader { Text = "Movie Name", Width = LogicalToDeviceUnits(184) });
        lvMatches.Columns.Add(new ColumnHeader { Text = "Year", Width = LogicalToDeviceUnits(39) });
        lvMatches.Columns.Add(new ColumnHeader { Text = "Rating", Width = LogicalToDeviceUnits(45) });
        lvMatches.Columns.Add(new ColumnHeader { Text = "Language", Width = LogicalToDeviceUnits(60) });
        lvMatches.Columns.Add(new ColumnHeader { Text = "Pop.", Width = LogicalToDeviceUnits(40) });
    }
    public CachedMovieInfo? MovieInitialFound { get; private set; }
    public int? MovieInitialFoundCode => MovieInitialFound?.IdCode(Source);
    private static ListViewItem NewLvi(CachedMovieInfo si, int num, bool numberMatch)
    {
        ListViewItem lvi = new() { Text = num.ToString() };
        lvi.SubItems.Add(si.Name);
        lvi.SubItems.Add(si.FirstAired.HasValue ? si.FirstAired.Value.Year.ToString() : string.Empty);
        lvi.SubItems.Add(si.ContentRating);
        lvi.SubItems.Add(si.ShowLanguage);
        lvi.SubItems.Add(si.Popularity.HasValue ? si.Popularity.Value.ToString("0.##") : string.Empty);
        lvi.ToolTipText = si.Overview;
        lvi.Tag = si;
        if (numberMatch)
        {
            lvi.Selected = true;
        }
        return lvi;
    }

    protected override int FindMedia(MediaCache cache, bool numeric, int matchnum, string what)
    {
        List<KeyValuePair<int, CachedMovieInfo>> lvis = [.. cache.CachedMovieData
                .Where(kvp => Matches(kvp.Key, kvp.Value, numeric, what, matchnum))
                .OrderByDescending(m => m.Value.Popularity)];

        foreach (ListViewItem lvi in lvis.Select(kvp => NewLvi(kvp.Value, kvp.Key, numeric && kvp.Key == matchnum)))
        {
            lvMatches.Items.Add(lvi);
        }

        int matchedMovies = lvis.Count;
        MovieInitialFound = lvis.FirstOrDefault().Value;
        txtSearchStatus.Text = "Found " + matchedMovies + " movie" + (matchedMovies != 1 ? "s" : string.Empty);
        return matchedMovies;
    }
}
