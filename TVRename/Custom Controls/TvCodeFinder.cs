//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

namespace TVRename;

public class TvCodeFinder : CodeFinder
{
    public TvCodeFinder(string? initialHint, TVDoc.ProviderType source, ICodeWindow parent) : base(initialHint, MediaConfiguration.MediaType.tv, source, parent)
    {
        lvMatches.Columns.Clear();
        lvMatches.Columns.Add(new ColumnHeader { Text = "Code", Width = LogicalToDeviceUnits(60) });
        lvMatches.Columns.Add(new ColumnHeader { Text = "Show Name", Width = LogicalToDeviceUnits(188) });
        lvMatches.Columns.Add(new ColumnHeader { Text = "Year", Width = LogicalToDeviceUnits(39) });
        lvMatches.Columns.Add(new ColumnHeader { Text = "Network", Width = LogicalToDeviceUnits(52) });
        lvMatches.Columns.Add(new ColumnHeader { Text = "Status", Width = LogicalToDeviceUnits(58) });
        lvMatches.Columns.Add(new ColumnHeader { Text = "Pop.", Width = LogicalToDeviceUnits(40) });
    }
    public CachedSeriesInfo? TvShowInitialFound { get; private set; }
    public int? TvShowInitialFoundCode => TvShowInitialFound?.IdCode(Source);

    private static ListViewItem NewLvi(CachedSeriesInfo si, int num, bool numberMatch)
    {
        ListViewItem lvi = new() { Text = num.ToString() };
        lvi.SubItems.Add(si.Name);
        lvi.SubItems.Add(si.Year);
        lvi.SubItems.Add(si.Networks.FirstOrDefault() ?? string.Empty);
        lvi.SubItems.Add(si.Status);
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
        List<KeyValuePair<int, CachedSeriesInfo>> lvis = [.. cache.CachedShowData.Where(kvp => Matches(kvp.Key, kvp.Value, numeric, what, matchnum))];

        foreach (ListViewItem lvi in lvis.Select(kvp => NewLvi(kvp.Value, kvp.Key, numeric && kvp.Key == matchnum)))
        {
            lvMatches.Items.Add(lvi);
        }

        int matchedTvShows = lvis.Count;
        TvShowInitialFound = lvis.FirstOrDefault().Value;
        txtSearchStatus.Text = "Found " + matchedTvShows + " show" + (matchedTvShows != 1 ? "s" : string.Empty);
        return matchedTvShows;
    }
}
