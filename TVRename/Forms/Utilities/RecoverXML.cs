//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using TVRename.Forms;

namespace TVRename;

/// <summary>
/// Summary for RecoverXML
///
/// WARNING: If you change the name of this class, you will need to change the
///          'Resource File Name' property for the managed resource compiler tool
///          associated with all .resx files this class depends on.  Otherwise,
///          the designers will not be able to interact properly with localized
///          resources associated with this form.
/// </summary>
public partial class RecoverXml : Form
{
    public FileInfo? TvDbFile;
    private readonly FileInfo[] availableTvDbFiles;

    public FileInfo? TvMazeFile;
    private readonly FileInfo[] availableTvMazeFiles;

    public FileInfo? TmdbFile;
    private readonly FileInfo[] availableTmdbFiles;

    public FileInfo? SettingsFile;
    private readonly FileInfo[] settingsList;

    private FileInfo? FailedToLoadFile;

    public RecoverXml(string? hint, FileInfo? recoverFile)
    {
        InitializeComponent();
        this.UpdateColorControls();
        settingsList = PathManager.GetPossibleSettingsHistory();
        availableTvDbFiles = PathManager.GetPossibleTvdbHistory();
        availableTvMazeFiles = PathManager.GetPossibleTvMazeHistory();
        availableTmdbFiles = PathManager.GetPossibleTmdbHistory();

        if (!string.IsNullOrEmpty(hint))
        {
            lbHint.Text = hint + "\r\n ";
        }

        FailedToLoadFile = recoverFile;
    }

    private void RecoverXML_Load(object sender, EventArgs e)
    {
        Setup(lbSettings, "Revert Settings", settingsList);
        Setup(lbTVDB, "No Cache", availableTvDbFiles);
        Setup(lbTvMaze, "No Cache", availableTvMazeFiles);
        Setup(lbTMDB, "No Cache", availableTmdbFiles);
    }

    private void Setup(ListBox lb, string defaultValue, IReadOnlyCollection<FileInfo> files)
    {
        lb.SelectedIndex = lb.Items.Add(defaultValue);

        FileInfo? bestFile = GetMostRecentNormalFile(files);
        if (files.IsAny())
        {
            foreach (FileInfo fi in files)
            {
                int id = lb.Items.Add($"{fi.LastWriteTime:g} - ({fi.Length.GBMB()})");

                if (!(fi == FailedToLoadFile) && lb.SelectedIndex <= 0)
                {
                    lb.SelectedIndex = id;
                }
            }
        }
    }

    private void bnOK_Click(object sender, EventArgs e)
    {
        TvDbFile = GetFile(lbTVDB, availableTvDbFiles);
        TvMazeFile = GetFile(lbTvMaze, availableTvMazeFiles);
        TmdbFile = GetFile(lbTMDB, availableTmdbFiles);
        SettingsFile = GetFile(lbSettings, settingsList);
        DialogResult = DialogResult.OK;
        Close();
    }

    private static FileInfo? GetFile(ListControl lb, FileInfo[] fileInfos)
    {
        // we added a 'none' item at the top of the list, so adjust for that
        int n = lb.SelectedIndex;
        if (n == -1)
        {
            n = 0;
        }
        return n == 0 ? null : fileInfos[n - 1];
    }

    private void bnCancel_Click(object sender, EventArgs e)
    {
        DialogResult = DialogResult.Cancel;
        Close();
    }


    public static FileInfo? GetMostRecentNormalFile(IEnumerable<FileInfo> files, double iqrMultiplier = 2)
    {
        var fileList = files.Where(f => f.Exists).ToList();

        if (fileList.Count == 0)
            return null;

        // With fewer than 4 files, statistical quartiles aren't meaningful;
        // fall back to simply returning the most recent file.
        if (fileList.Count < 4)
            return fileList.OrderByDescending(f => f.LastWriteTimeUtc).First();

        // 1. Sort sizes ascending to calculate quartiles
        var sortedSizes = fileList.Select(f => f.Length).OrderBy(s => s).ToList();

        // 2. Find Q1 (25th percentile) and Q3 (75th percentile)
        double q1 = GetPercentile(sortedSizes, 0.25);
        double q3 = GetPercentile(sortedSizes, 0.75);
        double iqr = q3 - q1;

        // 3. Define normal bounds
        double lowerBound = q1 - (iqrMultiplier * iqr);
        double upperBound = q3 + (iqrMultiplier * iqr);

        // 4. Filter out outliers and return the most recent file
        return fileList
            .Where(f => f.Length >= lowerBound && f.Length <= upperBound)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();
    }
    private static double GetPercentile(IReadOnlyList<long> sortedValues, double percentile)
    {
        double index = percentile * (sortedValues.Count - 1);
        int lowerIndex = (int)Math.Floor(index);
        int upperIndex = (int)Math.Ceiling(index);

        if (lowerIndex == upperIndex)
            return sortedValues[lowerIndex];

        double weight = index - lowerIndex;
        return sortedValues[lowerIndex] * (1 - weight) + sortedValues[upperIndex] * weight;
    }
}
