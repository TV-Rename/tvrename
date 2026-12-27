//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using TVRename.Forms;

namespace TVRename;

public partial class AutoAddMedia : Form, ICodeWindow
{
    private readonly TvCodeFinder tvCodeFinder;
    private readonly MovieCodeFinder movieCodeFinder;
    private string? originalHint;
    public  bool? SingleTvShowFound;
    public  bool? SingleMovieFound;
    private readonly bool assumeMovie;

    public AutoAddMedia(FileInfo file, bool assumeMovie)
    {
        InitializeComponent();
        this.UpdateColorControls();
        ShowConfiguration = new ShowConfiguration();
        MovieConfiguration = new MovieConfiguration();

        this.assumeMovie = assumeMovie;

        lblFileName.Text = "Filename: " + file.FullName;

        tvCodeFinder = new TvCodeFinder("", TVDoc.ProviderType.libraryDefault, this) { Dock = DockStyle.Fill };
        movieCodeFinder = new MovieCodeFinder("", TVDoc.ProviderType.libraryDefault, this) { Dock = DockStyle.Fill };

        //These are added after the window has scaled, so need to scale the columns here
        SizeF factor = new(DeviceDpi / 96F, 1F);
        tvCodeFinder.lvMatches.ScaleListViewColumns(factor);
        movieCodeFinder.lvMatches.ScaleListViewColumns(factor);

        tvCodeFinder.SelectionChanged += MTCCF_SelectionChanged;
        movieCodeFinder.SelectionChanged += MTCCF_SelectionChanged;
    }

    public async Task SetHint(string hint, CancellationToken token) {
        bool tvHintFound = await (tvCodeFinder.SetHintAsync(hint, TVSettings.Instance.DefaultProvider, token));
        SingleTvShowFound = tvHintFound && TVSettings.Instance.DefShowAutoFolders && TVSettings.Instance.DefShowUseDefLocation;

        bool movieHintFound = await movieCodeFinder.SetHintAsync(hint, TVSettings.Instance.DefaultMovieProvider, token);
        SingleMovieFound = movieHintFound && TVSettings.Instance.DefMovieDefaultLocation.HasValue() && TVSettings.Instance.DefMovieUseDefaultLocation && assumeMovie;

        originalHint = hint;

        if (SingleTvShowFound??false && tvCodeFinder.TvShowInitialFoundCode.HasValue && tvCodeFinder.TvShowInitialFound != null)
        {
            string filenameFriendly = TVSettings.Instance.DefaultTVShowFolder(tvCodeFinder.TvShowInitialFound!);
            SetShowItem(tvCodeFinder.TvShowInitialFoundCode!.Value, tvCodeFinder.Source, TVSettings.Instance.DefShowLocation + System.IO.Path.DirectorySeparatorChar + filenameFriendly);
            if (!ShowConfiguration.Code.HasValue)
            {
                SetShowItem();
            }
        }
        if (SingleMovieFound ?? false && movieCodeFinder.MovieInitialFoundCode.HasValue)
        {
            SetMovieItem(movieCodeFinder.MovieInitialFoundCode!.Value, movieCodeFinder.Source, TVSettings.Instance.DefMovieDefaultLocation ?? string.Empty);
            if (!MovieConfiguration.Code.HasValue)
            {
                SetMovieItem();
            }
        }

        pnlCF.SuspendLayout();
        pnlCF.Controls.Add(tvCodeFinder);
        pnlCF.ResumeLayout();

        panel1.SuspendLayout();
        panel1.Controls.Add(movieCodeFinder);
        panel1.ResumeLayout();

        UpdateDirectoryDropDown(cbDirectory, TVSettings.Instance.LibraryFolders, TVSettings.Instance.DefShowLocation, TVSettings.Instance.DefShowAutoFolders && TVSettings.Instance.DefShowUseDefLocation, tpTV);
        UpdateDirectoryDropDown(cbMovieDirectory, TVSettings.Instance.MovieLibraryFolders, TVSettings.Instance.DefMovieDefaultLocation, true, tpMovie);
    }

    private static void UpdateDirectoryDropDown(ComboBox comboBox, SafeList<string> folders, string? defaultValue, bool useDefaultValue, TabPage tabToDisable)
    {
        comboBox.SuspendLayout();
        comboBox.Items.Clear();
        if (folders.Count == 0)
        {
            tabToDisable.Enabled = false;
        }
        else
        {
            foreach (string folder in folders)
            {
                comboBox.Items.Add(folder.TrimEnd(Path.DirectorySeparatorChar.ToString()));
            }

            if (useDefaultValue && defaultValue.HasValue())
            {
                comboBox.Text = defaultValue.TrimEnd(Path.DirectorySeparatorChar.ToString());
            }
            else
            {
                comboBox.SelectedIndex = 0;
            }
        }

        comboBox.ResumeLayout();
    }

    private void MTCCF_SelectionChanged(object? sender, EventArgs e)
    {
        if (tabControl1.SelectedTab == tpTV)
        {
            CachedSeriesInfo? cachedSeriesInfo = tvCodeFinder.SelectedShow();
            if (cachedSeriesInfo is not null)
            {
                string filenameFriendly = TVSettings.Instance.DefaultTVShowFolder(cachedSeriesInfo);
                lblDirectoryName.Text = System.IO.Path.DirectorySeparatorChar + filenameFriendly;
            }
        }
    }

    public ShowConfiguration ShowConfiguration { get; private set; }
    public MovieConfiguration MovieConfiguration { get; private set; }
    public Language? SelectedLanguage() => null;

    private void SetShowItem()
    {
        int? code = tvCodeFinder.SelectedCode();

        if (!code.HasValue) return;

        SetShowItem(code.Value, tvCodeFinder.Source, cbDirectory.Text + lblDirectoryName.Text);
    }

    private void SetShowItem(int code, TVDoc.ProviderType type, string folderbase)
    {
        ShowConfiguration.SetId(type, code);
        ShowConfiguration.AutoAddFolderBase = folderbase;
        ShowConfiguration.ConfigurationProvider = type == TVSettings.Instance.DefaultProvider ? TVDoc.ProviderType.libraryDefault : type;

        //Set Default Timezone and if not then set on Network
        ShowConfiguration.ShowTimeZone = TVSettings.Instance.DefaultShowTimezoneName ?? TimeZoneHelper.TimeZoneForNetwork(tvCodeFinder.SelectedShow()?.Networks.FirstOrDefault(), ShowConfiguration.ShowTimeZone);

        if (originalHint is null)
        {
            return;
        }
        if (!originalHint.Contains(tvCodeFinder.SelectedShow()?.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            ShowConfiguration.AliasNames.Add(originalHint);
        }
    }

    private void SetMovieItem()
    {
        int? code = movieCodeFinder.SelectedCode();

        if (!code.HasValue) return;

        SetMovieItem(code.Value, movieCodeFinder.Source, cbMovieDirectory.Text);
    }

    private void SetMovieItem(int code, TVDoc.ProviderType type, string folderbase)
    {
        MovieConfiguration.SetId(type, code);
        MovieConfiguration.UseAutomaticFolders = true;
        MovieConfiguration.AutomaticFolderRoot = folderbase;
        MovieConfiguration.Format = TVSettings.Instance.DefMovieFolderFormat;

        MovieConfiguration.UseCustomFolderNameFormat = false;
        MovieConfiguration.ConfigurationProvider = type == TVSettings.Instance.DefaultMovieProvider ? TVDoc.ProviderType.libraryDefault : type;


        if (originalHint is null)
        {
            return;
        }
        if (!originalHint.Contains(movieCodeFinder.SelectedMovie()?.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            MovieConfiguration.AliasNames.Add(originalHint);
        }
    }

    private void btnOK_Click(object sender, EventArgs e)
    {
        if (!OkToClose())
        {
            DialogResult = DialogResult.None;
            return;
        }

        //We only want what the user has picked, SetHint may have already set these up
        ShowConfiguration = new ShowConfiguration();
        MovieConfiguration = new MovieConfiguration();

        if (tabControl1.SelectedTab == tpTV)
        {
            SetShowItem();
        }
        if (tabControl1.SelectedTab == tpMovie)
        {
            SetMovieItem();
        }

        DialogResult = DialogResult.OK;
        Close();
    }

    private bool OkToClose()
    {
        int? tvCode = tvCodeFinder.SelectedCode();
        if (tabControl1.SelectedTab == tpTV && tvCode.HasValue && TVDoc.GetMediaCache(tvCodeFinder.Source).HasSeries(tvCode.Value))
        {
            return true;
        }
        int? movieCode = movieCodeFinder.SelectedCode();
        if (tabControl1.SelectedTab == tpMovie && movieCode.HasValue && TVDoc.GetMediaCache(movieCodeFinder.Source).HasMovie(movieCode.Value))
        {
            return true;
        }

        DialogResult dr = ThemeableMessageBox.Show("Code unknown, close anyway?", "TV Rename Auto Add Media",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning);

        return dr != DialogResult.No;
    }

    private void btnSkipAutoAdd_Click(object sender, EventArgs e)
    {
        DialogResult = DialogResult.Abort;
        Close();
    }

    private void btnIgnoreFile_Click(object sender, EventArgs e)
    {
        DialogResult = DialogResult.Ignore;
        Close();
    }

    private void AutoAddShow_Load(object sender, EventArgs e)
    {
        (assumeMovie ? tpMovie : tpTV).Visible = true;
        ActiveControl = assumeMovie ? movieCodeFinder : tvCodeFinder; // set initial focus to the code entry/show finder control
        tabControl1.SelectedTab = assumeMovie ? tpMovie : tpTV;
    }

    private void rdoMovieProvider_CheckedChanged(object sender, EventArgs e)
    {
        movieCodeFinder.SetSource(GetMovieProviderType());
    }

    private void rdoTVProvider_CheckedChanged(object sender, EventArgs e)
    {
        tvCodeFinder.SetSource(GetTvProviderType());
    }

    private TVDoc.ProviderType GetMovieProviderType()
    {
        if (rdoMovieLibraryDefault.Checked)
        {
            return TVDoc.ProviderType.libraryDefault;
        }
        if (rdoMovieTVDB.Checked)
        {
            return TVDoc.ProviderType.TheTVDB;
        }
        if (rdoMovieTMDB.Checked)
        {
            return TVDoc.ProviderType.TMDB;
        }
        return TVDoc.ProviderType.libraryDefault;
    }

    private TVDoc.ProviderType GetTvProviderType()
    {
        if (rdoTVTVMaze.Checked)
        {
            return TVDoc.ProviderType.TVmaze;
        }
        if (rdoTVDefault.Checked)
        {
            return TVDoc.ProviderType.libraryDefault;
        }
        if (rdoTVTVDB.Checked)
        {
            return TVDoc.ProviderType.TheTVDB;
        }
        if (rdoTVTMDB.Checked)
        {
            return TVDoc.ProviderType.TMDB;
        }
        return TVDoc.ProviderType.libraryDefault;
    }
}
