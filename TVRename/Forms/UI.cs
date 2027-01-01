//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using BrightIdeasSoftware;
using CefSharp;
using CefSharp.WinForms;
using Humanizer;
using System.Globalization;
using System.Runtime.InteropServices;
using TVRename.Forms.Supporting;
using TVRename.Forms.Tools;
using TVRename.Forms.Utilities;
using TVRename.Utility.Helper;
using Control = System.Windows.Forms.Control;
using DataFormats = System.Windows.Forms.DataFormats;
using DragDropEffects = System.Windows.Forms.DragDropEffects;
using Resources = TVRename.Properties.Resources;
using Timer = System.Windows.Forms.Timer;

namespace TVRename.Forms;

///  <summary>
///  Summary for UI
///  WARNING: If you change the name of this class, you will need to change the
///           'Resource File Name' property for the managed resource compiler tool
///           associated with all .resx files this class depends on.  Otherwise,
///           the designers will not be able to interact properly with localized
///           resources associated with this form.
///  </summary>
// ReSharper disable once InconsistentNaming
public partial class UI : Form, IDialogParent
{
    public const string EXPLORE_PROXY = "http://www.tvrename.com/EXPLOREPROXY";
    public const string WATCH_PROXY = "http://www.tvrename.com/WATCHPROXY";

    #region Delegates

    public delegate Task AsyncScanDelegate(TVSettings.ScanType type, CancellationToken token);

    public readonly AsyncScanDelegate ScanAndDo;

    private Task? ActionTask;

    #endregion Delegates

    private readonly TVDoc mDoc;
    private Point mLastNonMaximizedLocation;
    private Size mLastNonMaximizedSize;
    private readonly AutoFolderMonitor? mAutoFolderMonitor;
    private bool treeExpandCollapseToggle = true;
    private ProcessedEpisode? switchToWhenOpenMyShows;
    private MovieConfiguration? switchToWhenOpenMyMovies;
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private int busyDoingDownload = 0;
    private bool IsBusyDoingBackgroundDownload => busyDoingDownload != 0;
    private bool actionsListBeingUpdated = false;
    private bool calendarBeingUpdated = false;
    private ScanProgress? scanProgDlg;
    private readonly AsyncShutdownManager _shutdownManager = new();

    public UI(TVDoc doc, TVRenameSplash splash, bool showUi)
    {
        CefWrapper.Instance.InitialiseBrowserFramework();

        mDoc = doc;

        InitializeComponent();
        this.UpdateColorControls();

        ShowInTaskbar = TVSettings.Instance.ShowInTaskbar && !mDoc.Args.Hide;

        chrSummary.RequestHandler = new BrowserRequestHandler();
        chrImages.RequestHandler = new BrowserRequestHandler();
        chrInformation.RequestHandler = new BrowserRequestHandler();
        chrMovieImages.RequestHandler = new BrowserRequestHandler();
        chrMovieInformation.RequestHandler = new BrowserRequestHandler();
        chrMovieTrailer.RequestHandler = new BrowserRequestHandler();
        chrTvTrailer.RequestHandler = new BrowserRequestHandler();

        tabMainUITabs.ItemSize = LogicalToDeviceUnits(tabMainUITabs.ItemSize);

        ScanAndDo = ScanAndActionAsync;

        try
        {
            bool layoutLoadSuccess = LoadLayoutXml();
            if (!layoutLoadSuccess)
            {
                Logger.Info("Error loading layout XML, but no error raised");
            }
        }
        catch (Exception e)
        {
            // silently fail, doesn't matter too much
            Logger.Info(e, "Error loading layout XML");
        }

        if (mDoc.Args.Hide || !showUi)
        {
            WaitForCefInitialised();
            WindowState = FormWindowState.Minimized;
            Visible = false;
            Hide();
        }

        tmrPeriodicScan.Enabled = false;

        UpdateSplashStatus(splash, "Filling Shows", 55);
        mDoc.TvLibrary.UpdateEpisodeCaches();
        UpdateSplashStatus(splash, "Filling Movies", 70);
        SetScan(TVSettings.Instance.UIScanType);
        ClearInfoWindows();
        UpdateSplashStatus(splash, "Updating WTW", 85);
        mDoc.UpdateDenormalisations();

        UpdateSplashStatus(splash, "Setting Notifications", 90);
        ShowHideNotificationIcon();

        UpdateSplashStatus(splash, "Creating Monitors", 92);
        mAutoFolderMonitor = new AutoFolderMonitor(mDoc, this, TVSettings.Instance.FolderMonitorDelaySeconds);
        if (TVSettings.Instance.MonitorFolders)
        {
            UpdateSplashStatus(splash, "Starting Monitor", 95);
            mAutoFolderMonitor.Start();
        }

        tmrPeriodicScan.Interval = TVSettings.Instance.PeriodicCheckPeriod();
        tmrPeriodicScan.Enabled = TVSettings.Instance.RunPeriodicCheck();

        SetupObjectListForScanResults();
        SetupObjectListForWhenToWatch();
        RevertWTWView();

        if (mDoc.Args.Hide || !showUi)
        {
            UpdateSplashStatus(splash, "Running Command line parameters", 99);
            quickTimer.Start();
            UpdateSplashStatus(splash, "Ready...", 100);
        }
        else
        {
            if (StartupScanWanted)
            {
                UpdateSplashStatus(splash, "Running Auto-scan", 100);
            }
            UpdateSplashStatus(splash, "Opening...", 100);
        }
    }

    // No startup scan straight after a theme restart
    private static bool StartupScanWanted => TVSettings.Instance.RunOnStartUp() && !App.Program.StartedByRestart;

    private static void WaitForCefInitialised()
    {
        WaitFor(() => Cef.IsInitialized ?? false, 10, "browser to initialise", true);
    }

    private static void WaitFor(Func<bool> func, int maxSeconds, string textMessage, bool doLogging)
    {
        int numberOfWaits = 0;
        while (!func())
        {
            Wait(100);
            numberOfWaits++;
            if (doLogging && WorthLogging(numberOfWaits))
            {
                Logger.Warn($"Waiting for {textMessage} {numberOfWaits}/{maxSeconds}");
            }
        }
    }

    private static bool WorthLogging(int numberOfWaits)
    {
        return numberOfWaits switch
        {
            < 20 => true,
            < 200 => numberOfWaits % 10 == 0,
            < 2000 => numberOfWaits % 100 == 0,
            < 20000 => numberOfWaits % 1000 == 0,
            < 200000 => numberOfWaits % 10000 == 0,
            < 2000000 => numberOfWaits % 100000 == 0,
            _ => numberOfWaits % 1000000 == 0
        };
    }

    private static void Wait(int milliseconds)
    {
        Timer timer1 = new();
        if (milliseconds is 0 or < 0)
        {
            return;
        }

        // Console.WriteLine("start wait timer");
        timer1.Interval = milliseconds;
        timer1.Enabled = true;
        timer1.Start();

        timer1.Tick += (_, _) =>
        {
            timer1.Enabled = false;
            timer1.Stop();
            // Console.WriteLine("stop wait timer");
        };

        while (timer1.Enabled)
        {
            Application.DoEvents();
        }
    }

    private void SetStartUpTab()
    {
        try
        {
            WaitForCefInitialised();

            int t = TVSettings.Instance.StartupTab;
            if (t < tabMainUITabs.TabCount)
            {
                tabMainUITabs.SelectedIndex = t;
            }

            tabControl1_SelectedIndexChanged(null, null);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Failed to set startup Tab");
        }
    }

    private delegate void ShowChildConsumer(Form childForm);

    public void ShowChildDialog(Form? childForm)
    {
        if (InvokeRequired)
        {
            ShowChildConsumer d = ShowChildDialog;
            Invoke(d, childForm);
        }
        else
        {
            if (IsDisposed || !IsHandleCreated)
            {
                childForm?.ShowDialog();
            }
            else
            {
                childForm?.ShowDialog(this);
            }
        }
    }

    private void ShowChild(Form childForm)
    {
        if (InvokeRequired)
        {
            ShowChildConsumer d = ShowChild;
            Invoke(d, childForm);
        }
        else
        {
            if (IsDisposed)
            {
                childForm.Show();
            }
            else
            {
                childForm.Show(this);
            }
        }
    }

    #region olvAction Methods

    private void SetupObjectListForScanResults()
    {
        olvAction.SetObjects(mDoc.TheActionList);

        olvShowColumn.AspectToStringConverter = ConvertShowNameDelegate;
        olvShowColumn.ImageGetter = ActionImageGetter;

        olvType.GroupKeyGetter = GroupItemsKeyDelegate;
        olvType.GroupKeyToTitleConverter = GroupItemsTitleDelegate;

        olvDate.GroupKeyGetter = GroupDateKeyDelegate;
        olvDate.GroupKeyToTitleConverter = GroupDateTitleDelegate;
        olvDate.DataType = typeof(DateTime);

        olvSeason.GroupKeyGetter = GroupSeasonKeyDelegate;

        olvFolder.GroupKeyGetter = GroupFolderTitleDelegate;

        SimpleDropSink currActionDropSink = (SimpleDropSink)olvAction.DropSink;
        currActionDropSink.FeedbackColor = Color.LightGray;

        olvAction.SortGroupItemsByPrimaryColumn = false;

        olvAction.CustomSorter = delegate (OLVColumn column, SortOrder order)
        {
            olvAction.ListViewItemSorter = new ColumnComparer(
                MapActionViewColumnToSortColumn(column), order);
        };
        olvAction.ShowSortIndicator();
    }

    private void SetupObjectListForWhenToWatch()
    {
        lvWhenToWatch.SetObjects(recentEps);

        olvWTWDate.GroupKeyGetter = GroupWTWDateKeyDelegate;
        olvWTWDate.GroupKeyToTitleConverter = GroupWTWDateTitleDelegate;
        olvWTWDate.DataType = typeof(DateTime);

        olvWTWSeason.GroupKeyGetter = GroupWTWSeasonKeyDelegate;

        lvWhenToWatch.SortGroupItemsByPrimaryColumn = false;

        lvWhenToWatch.CustomSorter = delegate (OLVColumn column, SortOrder order)
        {
            lvWhenToWatch.ListViewItemSorter = new ColumnComparer(
                MapEpisodeColumnToSortColumn(column), order);
        };
        lvWhenToWatch.ShowSortIndicator();
    }

    private void olvAction_BeforeCreatingGroups(object sender, CreateGroupsEventArgs e)
    {
        e.Parameters.ItemComparer = new OlvGroupComparer<Item>(MapItemColumnToSorter(e.Parameters.PrimarySort), e.Parameters.PrimarySortOrder);

        if (e.Parameters.PrimarySort == olvEpisode || e.Parameters.PrimarySort == olvSeason)
        {
            e.Parameters.GroupComparer = new SeasonGroupComparer(e.Parameters.GroupByOrder);
        }
    }

    private ListSorter<Item> MapItemColumnToSorter(OLVColumn column)
    {
        return column switch
        {
            _ when column == olvDate => new ActionItemDateSorter(),
            _ when column == olvShowColumn => new ActionItemNameSorter(),
            _ when column == olvEpisode => new ActionItemEpisodeSorter(),
            _ when column == olvSeason => new ActionItemSeasonSorter(),
            _ when column == olvErrors => new ActionItemErrorsSorter(),
            _ when column == olvFolder => new ActionItemFolderSorter(),
            _ when column == olvFilename => new ActionItemFilenameSorter(),
            _ when column == olvSource => new ActionItemSourceSorter(),
            _ when column == olvType => new DefaultActionItemSorter(),
            _ => new DefaultActionItemSorter()
        };
    }

    private ListSorter<ProcessedEpisode> MapEpisodeColumnToSorter(OLVColumn column)
    {
        return column switch
        {
            _ when column == olvWTWDate => new DefaultProcessedEpisodeSorter(),
            _ when column == olvWTWShowColumn => new EpisodeSeriesSorter(),
            _ when column == olvWTWEpisode => new EpisodeNumberSorter(),
            _ when column == olvWTWSeason => new SeasonNumberSorter(),
            _ when column == olvWTWDay => new DefaultProcessedEpisodeSorter(),
            _ when column == olvWTWTime => new DefaultProcessedEpisodeSorter(),
            _ when column == olvWTWLength => new DefaultProcessedEpisodeSorter(),
            _ when column == olvWTWNetwork => new EpisodeNetworkSorter(),
            _ when column == olvWTWName => new EpisodeNameSorter(),
            _ => new DefaultProcessedEpisodeSorter()
        };
    }

    private void DefaultOlvActionView()
    {
        olvAction.BeginUpdate();
        olvAction.ShowGroups = true;
        olvAction.AlwaysGroupByColumn = null;
        olvAction.Sort(olvType, SortOrder.Ascending);
        olvAction.BuildGroups(olvType, SortOrder.Ascending, olvShowColumn, SortOrder.Ascending, olvSeason, SortOrder.Ascending);
        olvAction.ResetColumnFiltering();
        olvAction.EndUpdate();
    }

    private async void OlvAction_Dropped(object sender, OlvDropEventArgs e)
    {
        // Get a list of filenames being dragged

        if (e.DataObject is not DataObject dataObject)
        {
            return;
        }

        dataObject.TryGetData<string[]>(DataFormats.FileDrop, false, out string[]? files);

        // Establish item in list being dragged to, and exit if no item matched
        // Check at least one file was being dragged, and that dragged-to item is a "Missing Item" item.
        if (files is null || files.Length <= 0 || e.DropTargetItem.RowObject is not ItemMissing mi)
        {
            return;
        }

        // Only want the first file if multiple files were dragged across.
        await ManuallyAddFileForItemAsync(mi, files[0]);
    }

    private void OlvAction_CanDrop(object sender, OlvDropEventArgs e)
    {
        if (e.DropSink?.DropTargetItem?.RowObject is not Item item)
        {
            e.Effect = DragDropEffects.None;
        }
        else
        {
            if (item is ItemMissing)
            {
                if (((DataObject)e.DataObject).GetDataPresent(DataFormats.FileDrop))
                {
                    e.Effect = DragDropEffects.All;
                }
                else
                {
                    e.Effect = DragDropEffects.None;
                    e.InfoMessage = "Can only drag files onto a missing episode";
                }
            }
            else
            {
                e.Effect = DragDropEffects.None;
                e.InfoMessage = "Can only drag onto a missing episode";
            }
        }
    }

    private OLVColumn MapActionViewColumnToSortColumn(OLVColumn source)
    {
        if (source == olvDate)
        {
            return new OLVColumn("RawDate", "AirDate");
        }
        if (source == olvEpisode)
        {
            return new OLVColumn("RawEp", "EpisodeString");
        }
        if (source == olvSeason)
        {
            return new OLVColumn("RawSe", "SeasonNumberAsInt");
        }

        return source;
    }

    private OLVColumn MapEpisodeColumnToSortColumn(OLVColumn source)
    {
        if (source == olvWTWDate)
        {
            return new OLVColumn("RawDate", "AirDate");
        }
        if (source == olvWTWEpisode)
        {
            return new OLVColumn("RawEp", "EpisodeString");
        }
        if (source == olvWTWSeason)
        {
            return new OLVColumn("RawSe", "SeasonNumberAsInt");
        }

        return source;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "<Pending>")]
    private static object GroupFolderTitleDelegate(object rowObject)
    {
        Item? ep = (Item?)rowObject;
        string? destFolder = ep?.DestinationFolder;

        if (destFolder is null)
        {
            return string.Empty;
        }

        foreach (string folder in TVSettings.Instance.LibraryFolders)
        {
            if (destFolder.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            {
                return folder;
            }
        }
        foreach (string folder in TVSettings.Instance.MovieLibraryFolders)
        {
            if (destFolder.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            {
                return folder;
            }
        }

        return destFolder;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "<Pending>")]
    private static object GroupSeasonKeyDelegate(object rowObject)
    {
        Item ep = (Item)rowObject;
        if (ep.Movie != null)
        {
            return GenerateShowUiName(ep.Movie);
        }

        if (ep.Series != null)
        {
            return ep.SeasonNumber.HasValue() ? $"{GenerateShowUiName(ep.Series)} - Season {ep.SeasonNumber}" : GenerateShowUiName(ep.Series);
        }

        return string.Empty;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "<Pending>")]
    private static object GroupWTWSeasonKeyDelegate(object rowObject)
    {
        ProcessedEpisode ep = (ProcessedEpisode)rowObject;
        if (ep.SeriesName != null)
        {
            return $"{PostpendTheIfNeeded(ep.SeriesName).ToUiVersion()} - Season {ep.AppropriateSeasonNumber}";
        }

        return string.Empty;
    }

    private static string GroupDateTitleDelegate(object? groupKey)
    {
        DateTime? episodeTime = (DateTime?)groupKey;

        if (!episodeTime.HasValue)
        {
            return string.Empty;
        }

        if (episodeTime.Value > TimeHelpers.LocalNow())
        {
            return "Future";
        }

        TimeSpan timeSince = TimeHelpers.LocalNow() - episodeTime.Value;

        if (timeSince < 7.Days())
        {
            return "This Week";
        }

        if (TimeHelpers.LocalNow().Year == episodeTime.Value.Year && TimeHelpers.LocalNow().Month == episodeTime.Value.Month)
        {
            return "Earlier this Month";
        }

        if (TimeHelpers.LocalNow().Year == episodeTime.Value.Year)
        {
            return episodeTime.Value.ToString("MMMM yyyy");
        }

        return episodeTime.Value.ToString("yyyy");
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "<Pending>")]
    private static object? GroupDateKeyDelegate(object rowObject)
    {
        DateTime? episodeTime = ((Item)rowObject).AirDate;
        DateTime now = TimeHelpers.LocalNow().Date;

        if (!episodeTime.HasValue)
        {
            return null;
        }

        if (episodeTime.Value > TimeHelpers.LocalNow())
        {
            return now.AddDays(1);
        }

        TimeSpan timeSince = TimeHelpers.LocalNow() - episodeTime.Value;

        if (timeSince < 7.Days())
        {
            return now.AddDays(-1);
        }

        if (TimeHelpers.LocalNow().Year == episodeTime.Value.Year && TimeHelpers.LocalNow().Month == episodeTime.Value.Month)
        {
            return now.AddDays(-8);
        }

        if (TimeHelpers.LocalNow().Year == episodeTime.Value.Year)
        {
            return new DateTime(episodeTime.Value.Year, episodeTime.Value.Month, 1);
        }

        return new DateTime(episodeTime.Value.Year, 1, 1);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "<Pending>")]
    private static object? GroupWTWDateKeyDelegate(object rowObject)
    {
        DateTime? episodeTime = ((ProcessedEpisode)rowObject).GetAirDateDt();
        if (episodeTime is null)
        {
            return string.Empty;
        }
        return CalculateWtwlviGroup((ProcessedEpisode)rowObject, episodeTime.Value);
    }

    private static string GroupWTWDateTitleDelegate(object? groupKey)
    {
        string? key = (string?)groupKey;

        if (key is null) return string.Empty;

        int dd = TVSettings.Instance.WTWRecentDays;

        return key switch
        {
            "1-justPassed" => "Aired in the last " + dd + " day" + (dd == 1 ? "" : "s"),
            "2-next7days" => "Next 7 Days",
            "3-futureEps" => "Returning Series",
            "4-later" => "Other Planned Episodes",
            _ => string.Empty
        };
    }

    private string GroupItemsTitleDelegate(object groupKey)
    {
        switch ((string)groupKey)
        {
            case "A-Missing":
                return HeaderName("Missing", mDoc.TheActionList.Missing.Count);

            case "H-UpdateFiles":
                return HeaderName("Media Center Metadata", mDoc.TheActionList.Count(item => item is ActionWriteMetadata));

            case "I-UpdateFileDates":
                return HeaderName("Update File/Directory Metadata", mDoc.TheActionList.Count(item => item is ActionFileMetaData));

            case "J-Downloading":
                return HeaderName("Downloading", mDoc.TheActionList.Count(item => item is ItemDownloading));

            case "G-DownloadImage":
                return HeaderName("Download", mDoc.TheActionList.SaveImages.Count);

            case "K-Unpack":
                return HeaderName("Unpack", mDoc.TheActionList.Count(action => action is ActionUnArchive));

            case "F-DownloadTorrent":
                return HeaderName("Start/Stop Download", mDoc.TheActionList.Count(action => action is ActionTDownload or ActionTRemove));

            case "E-Delete":
                return HeaderName("Remove", mDoc.TheActionList.Count(action => action is ActionDeleteFile or ActionDeleteDirectory));

            case "L-Other":
                return HeaderName("Remove from library", mDoc.TheActionList.Count(action => action is ActionChangeLibrary));

            case "B-Rename":
                // ReSharper disable once MergeSequentialPatterns (I think it's clearer this way)
                int renameCount = mDoc.TheActionList.Count(action => action is ActionCopyMoveRename cmr && cmr.Operation == ActionCopyMoveRename.Op.rename) + mDoc.TheActionList.Count(action => action is ActionMoveRenameDirectory);
                return HeaderName("Rename", renameCount);

            case "C-Copy":
                List<ActionCopyMoveRename> copyActions = [.. mDoc.TheActionList.CopyMove.Where(cmr => cmr.Operation == ActionCopyMoveRename.Op.copy)];

                long copySize = copyActions.Where(item => item.From.Exists).Sum(copy => copy.From.Length);
                return HeaderName("Copy", copyActions.Count, copySize);

            case "D-Move":
                List<ActionCopyMoveRename> moveActions = [.. mDoc.TheActionList.CopyMove.Where(cmr => cmr.Operation == ActionCopyMoveRename.Op.move)];

                List<ActionMoveRenameDirectory> x = [.. mDoc.TheActionList.OfType<ActionMoveRenameDirectory>()];

                long moveSize = moveActions.Where(item => item.From.Exists).Sum(copy => copy.From.Length);
                return HeaderName("Move", moveActions.Count + x.Count, moveSize);

            default:
                return "UNKNOWN";
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "<Pending>")]
    private static object GroupItemsKeyDelegate(object rowObject)
    {
        Item i = (Item)rowObject;
        return i.ScanListViewGroup switch
        {
            "lvgActionMissing" => "A-Missing",
            "lvgActionMeta" => "H-UpdateFiles",
            "lvgUpdateFileDates" => "I-UpdateFileDates",
            "lvgDownloading" => "J-Downloading",
            "lvgActionDownload" => "G-DownloadImage",
            "lvgActionDownloadRSS" => "F-DownloadTorrent",
            "lvgActionDelete" => "E-Delete",
            "lvgActionRename" => "B-Rename",
            "lvgActionCopy" => "C-Copy",
            "lvgActionMove" => "D-Move",
            "lvgActionUnpack" => "K-Unpack",
            "lvgActionOther" => "L-Other",
            _ => "UNKNOWN"
        };
    }

    private static string ConvertShowNameDelegate(object x)
    {
        string oringinalName = (string)x;
        return PostpendTheIfNeeded(oringinalName);
    }

    private void olv1_FormatRow(object sender, FormatRowEventArgs e)
    {
        if (e.Model is Action { Outcome.Error: true })
        {
            e.Item.BackColor = UiHelpers.WarningColor();
        }
    }

    #endregion

    private async Task ReceiveArgsAsync(string[] args)
    {
        // Send command-line arguments to already running instance

        // Parse command line arguments
        CommandLineArgs localArgs = new([.. args]);

        bool previousRenameBehavior = TVSettings.Instance.RenameCheck;
        // Temporarily override behaviour for renaming folders
        TVSettings.Instance.RenameCheck = localArgs.RenameCheck;
        // Temporarily override behaviour for missing folders
        mDoc.Args.TemporarilyUse(localArgs);

        await ProcessArgsAsync(localArgs);

        //Revert the settings
        TVSettings.Instance.RenameCheck = previousRenameBehavior;
        mDoc.Args.RevertFromTempUse();
    }

    private async Task ScanAndActionAsync(TVSettings.ScanType type, CancellationToken token)
    {
        await UiScanAsync(null, null, true, type, MediaConfiguration.MediaType.both);
        await ActionActionAsync(true, true, false, token);
    }

    private static void UpdateSplashStatus(TVRenameSplash splashScreen, string text, int percent)
    {
        if (!splashScreen.IsHandleCreated)
        {
            return;
        }

        Logger.Info($"Splash Screen Updated with: {percent}/100 {text}");
        splashScreen.Invoke(delegate { splashScreen.UpdateStatus(text); });
        splashScreen.Invoke(delegate { splashScreen.UpdateProgress(percent); });
    }

    private void ClearInfoWindows() => ClearInfoWindows(string.Empty);

    private void ClearMovieInfoWindows() => ClearMovieInfoWindows(string.Empty);

    private void ClearInfoWindows(string defaultText)
    {
        chrImages.SetSimpleHtmlBody(defaultText);
        chrInformation.SetSimpleHtmlBody(defaultText);
        chrSummary.SetSimpleHtmlBody(defaultText);
        chrTvTrailer.SetSimpleHtmlBody(defaultText);
    }

    private void ClearMovieInfoWindows(string defaultText)
    {
        chrMovieImages.SetSimpleHtmlBody(defaultText);
        chrMovieInformation.SetSimpleHtmlBody(defaultText);
        chrMovieTrailer.SetSimpleHtmlBody(defaultText);
    }

    private void MoreBusy()
    {
        btnScan.Enabled = false;
        tbQuickScan.Enabled = false;
        tpRecentScan.Enabled = false;
        tbFullScan.Enabled = false;

        Interlocked.Increment(ref busyDoingDownload);
    }

    private void LessBusy()
    {
        Interlocked.Decrement(ref busyDoingDownload);

        if (!IsBusyDoingBackgroundDownload)
        {
            btnScan.Enabled = true;
            tbQuickScan.Enabled = true;
            tpRecentScan.Enabled = true;
            tbFullScan.Enabled = true;
        }
    }

    private async Task ProcessArgsAsync(CommandLineArgs a)
    {
        const bool UNATTENDED = true;

        if (a.Hide)
        {
            WindowState = FormWindowState.Minimized;
        }

        if (a.Focus)
        {
            FocusWindow();
        }

        if (a.QuickUpdate)
        {
            var downloadCancellationToken = new CancellationTokenSource();
            _shutdownManager.TrackCancellationToken(downloadCancellationToken);
            await UiDownloadAsync(true, UNATTENDED, downloadCancellationToken);
        }

        if (a.ForceUpdate)
        {
            await UITVDBAccuracyCheck(UNATTENDED);
            await UITMDBAccuracyCheck(UNATTENDED);
        }

        if (a.ForceRefresh)
        {
            var forceRefreshCancellationToken = new CancellationTokenSource();
            _shutdownManager.TrackCancellationToken(forceRefreshCancellationToken);
            await ForceRefreshAsync(mDoc.TvLibrary.GetSortedShows(), UNATTENDED, forceRefreshCancellationToken);
            await ForceMovieRefreshAsync(mDoc.FilmLibrary.Movies, UNATTENDED);
        }

        if (a.Scan)
        {
            await UiScanAsync(null, null, UNATTENDED, TVSettings.ScanType.Full, MediaConfiguration.MediaType.both);
        }

        if (a.QuickScan)
        {
            await UiScanAsync(null, null, UNATTENDED, TVSettings.ScanType.Quick, MediaConfiguration.MediaType.both);
        }

        if (a.RecentScan)
        {
            await UiScanAsync(null, null, UNATTENDED, TVSettings.ScanType.Recent, MediaConfiguration.MediaType.both);
        }

        if (a.DoAll)
        {
            await ActionActionAsync(true, UNATTENDED, true, CancellationToken.None);
        }

        if (a.Save)
        {
            var saveCancellationToken = new CancellationTokenSource();
            await mDoc.WriteXMLSettingsAsync(saveCancellationToken.Token);
            await SaveCaches(saveCancellationToken.Token);
        }

        if (a.Export)
        {
            await mDoc.RunExportersAsync();
        }

        if (a.Quit)
        {
            Close();
        }
    }

    // ReSharper disable once InconsistentNaming
    private async Task UITVDBAccuracyCheck(bool unattended)
    {
        MoreBusy();
        CancellationTokenSource cts = new();
        _shutdownManager.TrackCancellationToken(cts);
        var progress = new DownloadProgressStatus(pbProgressBarx, txtDLStatusLabel);
        try
        {
            await mDoc.TVDBServerAccuracyCheck(
                unattended,
                WindowState == FormWindowState.Minimized,
                this,
                progress,
                cts);
        }
        catch (OperationCanceledException)
        {
            Logger.Info("TVDB accuracy check was cancelled");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error in TVDB accuracy check");
        }
        LessBusy();
    }

    private void UpdateSearchButtons()
    {
        Searchers searchers = GetUsedSearchers();
        string name = searchers.CurrentSearch.Name;
        bool enabled = name.HasValue() && searchers.IsAny();

        btnScheduleBTSearch.Enabled = enabled;
        btnScheduleBTSearch.Text = lvWhenToWatch.Selected().Any(pe => !string.IsNullOrWhiteSpace(pe.Show.CustomSearchUrl)) ? "Search" : name;

        btnActionBTSearch.Enabled = enabled;
        btnActionBTSearch.Text = olvAction.Selected().Any(i => i.Episode?.Show.UseCustomSearchUrl == true && i.Episode.Show.CustomSearchUrl.HasValue()) ? "Search" : name;
    }

    private Searchers GetUsedSearchers()
    {
        bool usingScanResults = tabMainUITabs.SelectedTab == tbScanResults;
        bool haveTvSelected = !usingScanResults || GetSelectedObjectType(olvAction) == MediaConfiguration.MediaType.tv;

        Searchers searchers = haveTvSelected ? TVDoc.GetSearchers() : TVDoc.GetMovieSearchers();
        return searchers;
    }

    private static MediaConfiguration.MediaType GetSelectedObjectType(ObjectListViewFlickerFree<Item> list)
    {
        List<Item> listSelectedObjects = list.Selected();
        if (listSelectedObjects.Count == listSelectedObjects.OfType<MovieItemMissing>().Count())
        {
            return MediaConfiguration.MediaType.movie;
        }

        if (listSelectedObjects.Count == listSelectedObjects.OfType<ShowItemMissing>().Count() + listSelectedObjects.OfType<ShowSeasonMissing>().Count())
        {
            return MediaConfiguration.MediaType.tv;
        }

        return MediaConfiguration.MediaType.both;
    }

    private void visitWebsiteToolStripMenuItem_Click(object sender, EventArgs eventArgs) =>
        "http://tvrename.com".OpenUrlInBrowser();

    private async void exitToolStripMenuItem_Click(object sender, EventArgs e)
    {
        try
        {
            await SafeClose();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error during application close");
        }
    }

    private async Task CancellAllTasksAsync()
    {
        if (_shutdownManager != null)
        {
            // Increase timeout to 30 seconds to allow caches to save properly
            await _shutdownManager.CancelAllAndWaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    private async Task SafeClose()
    {
        try
        {
            await CancellAllTasksAsync();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error during task cancellation on close");
        }
        finally
        {
            Close();
        }
    }

    private async void UI_LoadAsync(object sender, EventArgs e)
    {
        var cts = new CancellationTokenSource();
        var x = FillWhenToWatchListAsync(cts.Token);
        var y = FillMyShowsAsync(true);

        FillMyMovies();

        var m = mDoc.WriteUpcomingAsync();
        var n = mDoc.WriteRecentAsync();

        SetStartUpTab();
        ScheduleViewChanged();

        foreach (TabPage tp in tabMainUITabs.TabPages) // grr! why does it go white?
        {
            tp.BackColor = SystemColors.Control;
        }

        SetupFilterButton(filterTextBox, filterButton_Click);
        SetupFilterButton(filterMoviesTextbox, filterMovieButton_Click);

        UpdateVisibilityFromSettings();
        EnableDisableAccessibilty();

        await Task.WhenAll(x, y);
        UpdateSearchButtons();

        Show();
        UI_LocationChanged(null, null);
        UI_SizeChanged(null, null);

        backgroundDownloadToolStripMenuItem.Checked = TVSettings.Instance.BGDownload;
        offlineOperationToolStripMenuItem.Checked = TVSettings.Instance.OfflineMode;
        InformUserOffline();
        if (!mDoc.Args.Hide && !mDoc.Args.Unattended && Environment.UserInteractive)
        {
            ThemeManager.ShowStartupProblems(this);
        }

        BGDownloadTimer.Interval = 10000; // first time
        if (TVSettings.Instance.BGDownload)
        {
            BGDownloadTimer.Start();
        }

        await TriggerAppUpdateCheckAsync(CancellationToken.None);
        await Task.WhenAll(n, m);
        await SetShowsInTabs();

        quickTimer.Start();

        if (TVSettings.Instance.RunOnStartUp())
        {
            if (App.Program.StartedByRestart)
            {
                Logger.Info("Startup Scan not run as TV Rename has just restarted");
            }
            else
            {
                await RunAutoScanAsync("Startup Scan", CancellationToken.None);
            }
        }
    }

    private async Task SetShowsInTabs()
    {
        if (MyShowTree.SelectedNode is null)
        {
            var firstShow = mDoc.TvLibrary.GetSortedShows().FirstOrDefault();
            if (firstShow != null)
            {
                await SelectShowAsync(firstShow);
            }
        }
        if (movieTree.SelectedNode is null)
        {
            var firstMovie = mDoc.FilmLibrary.GetSortedMovies().FirstOrDefault();
            if (firstMovie != null)
            {
                SelectMovie(firstMovie);
            }
        }
    }

    private async Task TriggerAppUpdateCheckAsync(CancellationToken token)
    {
        switch (TVSettings.Instance.UpdateCheckType)
        {
            case TVSettings.UpdateCheckMode.Off:
                return;
            case TVSettings.UpdateCheckMode.Interval:
                {
                    TimeSpan? lastUpdate = mDoc.CurrentAppState?.LastUpdate;
                    TimeSpan interval = TVSettings.Instance.UpdateCheckInterval;
                    if (!lastUpdate.HasValue || lastUpdate >= interval)
                    {
                        await DoAppUpdateCheckAsync(token);
                    }
                    return;
                }
            case TVSettings.UpdateCheckMode.Everytime:
                {
                    await DoAppUpdateCheckAsync(token);
                    return;
                }
            default:
                {
                    await DoAppUpdateCheckAsync(token);
                    return;
                }
        }
    }

    private static void SetupFilterButton(TextBox textBox, EventHandler handler)
    {
        // MAH: Create a "Clear" button in the Filter Text Box
        Button filterButton = new()
        {
            Size = new Size(16, 16),
            Cursor = Cursors.Default,
            Image = Resources.DeleteSmall,
            Name = "Clear"
        };

        int clientSizeHeight = (textBox.ClientSize.Height - 16) / 2;
        filterButton.Location = new Point(textBox.ClientSize.Width - filterButton.Width, clientSizeHeight + 1);

        filterButton.Click += handler;
        textBox.Controls.Add(filterButton);

        UiHelpers.StopTextDisappearing(textBox, filterButton);
    }

    private void UpdateVisibilityFromSettings()
    {
        betaToolsToolStripMenuItem.Visible = TVSettings.Instance.IncludeBetaUpdates();
        tbActionJackettSearch.Visible = TVSettings.Instance.SearchJackettButton;
        tsbScheduleJackettSearch.Visible = TVSettings.Instance.SearchJackettButton;
    }

    private void EnableDisableAccessibilty()
    {
        tsbMyShowsContextMenu.Visible = TVSettings.Instance.ShowAccessibilityOptions;
        tsbMyMoviesContextMenu.Visible = TVSettings.Instance.ShowAccessibilityOptions;
        tsbScanContextMenu.Visible = TVSettings.Instance.ShowAccessibilityOptions;
        btnScheduleRightClick.Visible = TVSettings.Instance.ShowAccessibilityOptions;
        toolStripSeparator12.Visible = TVSettings.Instance.ShowAccessibilityOptions;
        toolStripSeparator13.Visible = TVSettings.Instance.ShowAccessibilityOptions;
        toolStripSeparator14.Visible = TVSettings.Instance.ShowAccessibilityOptions;
        toolStripSeparator16.Visible = TVSettings.Instance.ShowAccessibilityOptions;
    }

    // MAH: Added in support of the Filter TextBox Button
    private void filterButton_Click(object? sender, EventArgs e) => filterTextBox.Clear();

    private void filterMovieButton_Click(object? sender, EventArgs e) => filterMoviesTextbox.Clear();

    private ListView ListViewByName(string name)
    {
        return name switch
        {
            "WhenToWatch" => lvWhenToWatch,
            "AllInOne" => olvAction,
            _ => throw new ArgumentException("Inappropriate ListViewParameter " + name)
        };
    }

    private async void flushImageCacheToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (IsBusyDoingBackgroundDownload)
        {
            ThemeableMessageBox.Show("Can't refresh until background download is complete");
            return;
        }

        var scanCancellationToken = new CancellationTokenSource();
        _shutdownManager.TrackCancellationToken(scanCancellationToken);
        var progressUI = new TaskNotifier("Refresh all images", scanCancellationToken);
        TaskCompletionProgress progress = new(progressUI.UpdateProgress);

        var task = mDoc.UpdateImagesScanAsync(mDoc.TvLibrary.GetSortedShows(), mDoc.FilmLibrary.GetSortedMovies(), progress, scanCancellationToken);

        progressUI.Start(task);
        await task;
        progressUI.Close();

        tabMainUITabs.SelectTab(tbScanResults);
        FillActionList();

        await FillMyShowsAsync(true);
        await FillEpGuideHtmlAsync();
    }

    private async void flushCacheToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (IsBusyDoingBackgroundDownload)
        {
            ThemeableMessageBox.Show("Can't refresh until background download is complete");
            return;
        }

        DialogResult res = ThemeableMessageBox.Show(
            "Are you sure you want to remove all " +
            "locally stored TheTVDB, TMDB and TV Maze information?  This information will have to be downloaded again.  You " +
            "can force the refresh of a single show by holding down the \"Control\" key while clicking on " +
            "the \"Refresh\" button in the \"TV Shows\" tab.",
            "Force Refresh All", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);

        CancellationTokenSource cts = new();
        CancellationToken token = cts.Token;

        if (res == DialogResult.Yes)
        {
            await TheTVDB.LocalCache.Instance.ForgetEverythingAsync(token).ConfigureAwait(false);
            await TVmaze.LocalCache.Instance.ForgetEverythingAsync(token).ConfigureAwait(false);
            await TMDB.LocalCache.Instance.ForgetEverythingAsync(token).ConfigureAwait(false);

            this.Invoke(new System.Action(async () =>
            {
                await FillMyShowsAsync(true);
                FillMyMovies();

                await FillEpGuideHtmlAsync();
                await FillMovieGuideHtmlAsync();

                await FillWhenToWatchListAsync(token);
                BGDownloadTimer_QuickFire();
            }));
        }
    }

    #region Save and Load window size XML

    private bool LoadWidths(XElement xml)
    {
        string? forwho = xml.Attribute("For")?.Value;

        if (forwho is null)
        {
            return false;
        }

        ListView lv = ListViewByName(forwho);

        int c = 0;
        foreach (XElement w in xml.Descendants("Width"))
        {
            if (c >= lv.Columns.Count)
            {
                return false;
            }

            lv.Columns[c++].Width = XmlConvert.ToInt32(w.Value);
        }

        return true;
    }

    private bool LoadLayoutXml()
    {
        if (mDoc.Args.Hide)
        {
            return true;
        }

        bool ok = true;

        string fn = PathManager.UILayoutFile.FullName;
        if (!File.Exists(fn))
        {
            return true;
        }

        XElement x = XElement.Load(fn);

        if (x.Name.LocalName != "TVRename")
        {
            return false;
        }

        if (x.Attribute("Version")?.Value != "2.1")
        {
            return false;
        }

        XElement? layoutNode = x.Descendants("Layout").FirstOrDefault();
        if (layoutNode is null)
        {
            return false;
        }

        SetWindowSize(layoutNode.Descendants("Window").First());

        string? actionLayout = layoutNode.Descendants("ActionLayout").FirstOrDefault()?.Attribute("State")?.Value;
        if (actionLayout.HasValue())
        {
            olvAction.RestoreState(Convert.FromBase64String(actionLayout));
        }

        string? wtwLayout = layoutNode.Descendants("WTWLayout").FirstOrDefault()?.Attribute("State")?.Value;
        if (wtwLayout.HasValue())
        {
            lvWhenToWatch.RestoreState(Convert.FromBase64String(wtwLayout));
        }

        XElement? wtwNode = layoutNode.Descendants("WTWLayout").FirstOrDefault();
        scheduleGuide.SetTiles(wtwNode?.Attribute("GuideTiles")?.Value);
        tcSchedule.SelectedTab = bool.TryParse(wtwNode?.Attribute("Guide")?.Value, out bool guide) && guide ? tpScheduleGuide : tpScheduleList;

        foreach (XElement widthXmlElement in layoutNode.Descendants("ColumnWidths"))
        {
            ok = LoadWidths(widthXmlElement) && ok;
        }

        SetSplitter(layoutNode.Descendants("Splitter").First());

        return ok;
    }

    private void SetSplitter(XElement x)
    {
        splitContainer1.SplitterDistance = int.Parse(x.Attribute("Distance")?.Value ?? "100");
        splitContainer1.Panel2Collapsed = bool.Parse(x.Attribute("HTMLCollapsed")?.Value ?? "false");
        if (splitContainer1.Panel2Collapsed)
        {
            btnHideHTMLPanel.Image = Resources.FillLeft;
        }
    }

    private void SetWindowSize(XElement x)
    {
        SetSize(x.Descendants("Size").First());
        SetLocation(x.Descendants("Location").First());

        WindowState = x.ExtractBool("Maximized", false)
            ? FormWindowState.Maximized
            : FormWindowState.Normal;
    }

    private void SetLocation(XElement x)
    {
        XAttribute? valueX = x.Attribute("X");
        XAttribute? valueY = x.Attribute("Y");

        if (valueX is null)
        {
            Logger.Error($"Missing X from {x}");
        }
        if (valueY == null)
        {
            Logger.Error($"Missing Y from {x}");
        }

        int xloc = valueX == null ? 100 : int.Parse(valueX.Value);
        int yloc = valueY is null ? 100 : int.Parse(valueY.Value);

        Location = new Point(xloc, yloc);
    }

    private void SetSize(XElement x)
    {
        XAttribute? valueX = x.Attribute("Width");
        XAttribute? valueY = x.Attribute("Height");

        if (valueX is null)
        {
            Logger.Error($"Missing Width from {x}");
        }
        if (valueY is null)
        {
            Logger.Error($"Missing Height from {x}");
        }

        int xsize = valueX is null ? 100 : int.Parse(valueX.Value);
        int ysize = valueY is null ? 100 : int.Parse(valueY.Value);

        Size = new Size(xsize, ysize);
    }

    private async Task<bool> SaveLayoutXmlAsync(CancellationToken token)
    {
        if (mDoc.Args.Hide)
        {
            return true;
        }

        var layoutXML = GenerateLayoutXML();

        return await mDoc.SaveLayoutXmlAsync(layoutXML, token);
    }

    private XDocument GenerateLayoutXML()
    {
        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"), // XML Declaration
            new XElement("TVRename",                     // Root Element
                new XAttribute("Version", "2.1"),      // Attribute
                new XElement("Layout",
                    new XElement("Window",
                        new XElement("Size",
                            new XAttribute("Width", mLastNonMaximizedSize.Width),      // Attribute
                            new XAttribute("Height", mLastNonMaximizedSize.Height)      // Attribute
                            ),
                        new XElement("Location",
                            new XAttribute("X", mLastNonMaximizedLocation.X),
                            new XAttribute("Y", mLastNonMaximizedLocation.Y)
                            ),
                        new XElement("Maximized", WindowState == FormWindowState.Maximized)
                        ),
                    ColWidthsXElement("WhenToWatch", lvWhenToWatch),
                    ColWidthsXElement("AllInOne", olvAction),
                    new XElement("Splitter",
                        new XAttribute("Distance", splitContainer1.SplitterDistance),
                        new XAttribute("HTMLCollapsed", splitContainer1.Panel2Collapsed)
                        ),
                    new XElement("ActionLayout",
                        new XAttribute("State", Convert.ToBase64String(olvAction.SaveState())
                        ),
                    new XElement("WTWLayout",
                        new XAttribute("State", Convert.ToBase64String(lvWhenToWatch.SaveState())),
                        new XAttribute("Guide", tcSchedule.SelectedTab == tpScheduleGuide),
                        new XAttribute("GuideTiles", scheduleGuide.TilesText()))
                    )
                )
            )
        );
    }

    private static XElement ColWidthsXElement(string thingName, ListView lv)
    {
        var returnElement = new XElement("ColumnWidths", new XAttribute("For", thingName));
        foreach (ColumnHeader lvc in lv.Columns)
        {
            returnElement.Add(new XElement("Width", lvc.Width));
        }

        return returnElement;
    }

    #endregion

    private async void UI_FormClosing(object? sender, FormClosingEventArgs e)
    {
        //We never allow it to happen automatically
        e.Cancel = true;
        _shutdownManager.CancelAllTokens();

        await Task.Yield();
        bool close = await CloseAndTidyUpAsync(CancellationToken.None);

        if (close)
        {
            FormClosing -= UI_FormClosing; //prevent an infinite loop
            Close();
        }
    }

    private async Task<bool> CloseAndTidyUpAsync(CancellationToken token)
    {
        try
        {
            if (mDoc.Dirty() && !mDoc.Args.Unattended && !mDoc.Args.Hide && !TVSettings.Instance.AutoSaveOnExit && Environment.UserInteractive)
            {
                DialogResult res = ThemeableMessageBox.Show(
                    "Your changes have not been saved.  Do you wish to save before quitting?", "Unsaved data",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);

                switch (res)
                {
                    case DialogResult.Yes:
                        await mDoc.WriteXMLSettingsAsync(token);
                        break;

                    case DialogResult.Cancel:
                        return false;

                    case DialogResult.No:
                        break;

                    default:
                        throw new NotSupportedException($"UI_FormClosing: ThemeableMessageBox.Show returned invalid result {res}");
                }
            }

            if (mDoc.Dirty() && (mDoc.Args.Unattended || mDoc.Args.Hide || TVSettings.Instance.AutoSaveOnExit || !Environment.UserInteractive))
            {
                //We have to assume that they wanted to save any settings
                await mDoc.WriteXMLSettingsAsync(token);
            }

            this.Cursor = Cursors.WaitCursor;

            await SaveLayoutXmlAsync(token);
            mDoc.TidyCaches();
            await SaveCaches(token);  // This now tracks the cache save task with shutdown manager
            await mDoc.ClosingAsync();

            // Wait for all tracked tasks (including cache saves) to complete before proceeding
            await CancellAllTasksAsync();

            mAutoFolderMonitor?.Dispose();
            BGDownloadTimer.Dispose();
            quickTimer.Dispose();
            refreshWTWTimer.Dispose();

            // Dispose shutdown manager
            if (_shutdownManager != null)
            {
                await _shutdownManager.DisposeAsync();
            }

            CefWrapper.Shutdown();
        }
        catch (Exception ex)
        {
            ThemeableMessageBox.Show(this, ex.Message + "\r\n\r\n" + ex.StackTrace, "Form Closing Error",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        Cursor = Cursors.Default;
        return true;
    }

    private void ChooseSiteMenu(ToolStripSplitButton btn)
    {
        btn.DropDownItems.Clear();
        btn.DropDownItems.AddRange([.. GetUsedSearchers().Where(engine => engine.Name.HasValue()).Select(CreateSearcherMenuItem)]);
    }

    private static ToolStripItem CreateSearcherMenuItem(SearchEngine search)
    {
        ToolStripMenuItem tsi = new(search.Name.ToUiVersion()) { Tag = search };
        return tsi;
    }

    internal async Task FillMyShowsAsync() => await FillMyShowsAsync(false);

    private async Task FillMyShowsAsync(bool updateSelectedNode)
    {
        ProcessedSeason? currentSeas = TreeNodeToSeason(MyShowTree.SelectedNode);
        ShowConfiguration? currentSi = TreeNodeToShowItem(MyShowTree.SelectedNode);

        List<ShowConfiguration?> expanded = [.. MyShowTree.Nodes.Cast<TreeNode>()
            .Where(n => n.IsExpanded)
            .Select(TreeNodeToShowItem)];

        Logger.Info("UI: Updating MyShows");
        MyShowTree.BeginUpdate();

        MyShowTree.Nodes.Clear();
        List<ShowConfiguration> sil = [.. mDoc.TvLibrary.Shows];
        sil.Sort((a, b) => string.Compare(GenerateShowUIName(a), GenerateShowUIName(b), StringComparison.OrdinalIgnoreCase));

        ShowFilter filter = TVSettings.Instance.Filter;
        foreach (ShowConfiguration si in sil)
        {
            if (filter.Filter(si)
                && (string.IsNullOrEmpty(filterTextBox.Text) || si.NameMatchFilters(filterTextBox.Text)))
            {
                TreeNode tvn = AddShowItemToTree(si);
                if (expanded.Contains(si))
                {
                    tvn.Expand();
                }
            }
        }

        foreach (TreeNode n in MyShowTree.Nodes)
        {
            ShowConfiguration? showAtNode = TreeNodeToShowItem(n);
            if (expanded.Contains(showAtNode))
            {
                n.Expand();
            }
        }

        if (updateSelectedNode)
        {
            if (currentSeas != null)
            {
                await SelectSeasonAsync(currentSeas);
            }
            else if (currentSi != null)
            {
                await SelectShowAsync(currentSi);
            }
        }

        MyShowTree.EndUpdate();
        btnFilterMyShows.BackColor =
            filter.IsEnabled
                ? Color.LightGray
                : Color.Transparent;
    }
    private void FillMyMovies() => FillMyMovies(null);
    private void FillMyMovies(MovieConfiguration? selectedMovie)
    {
        selectedMovie ??= TreeNodeToMovieItem(movieTree.SelectedNode);

        Logger.Info("UI: Updating MyMovies");
        movieTree.BeginUpdate();

        movieTree.Nodes.Clear();
        List<MovieConfiguration> sil = [.. mDoc.FilmLibrary.Movies];
        sil.Sort((a, b) => string.Compare(GenerateShowUiName(a), GenerateShowUiName(b), StringComparison.OrdinalIgnoreCase));

        MovieFilter filter = TVSettings.Instance.MovieFilter;
        foreach (MovieConfiguration si in sil)
        {
            if (filter.Filter(si) && (string.IsNullOrEmpty(filterMoviesTextbox.Text) || si.NameMatchFilters(filterMoviesTextbox.Text)))
            {
                AddMovieToTree(si);
            }
        }

        if (selectedMovie != null)
        {
            SelectMovie(selectedMovie);
        }

        movieTree.EndUpdate();
        btnMovieFilter.BackColor =
            filter.IsEnabled
                ? Color.LightGray
                : Color.Transparent;
    }

    internal static string GenerateShowUiName(MovieConfiguration show) => PostpendTheIfNeeded(show.ShowName);
    internal static string GenerateShowUiName(ShowConfiguration show) => PostpendTheIfNeeded(show.ShowName);

    public static string QuickStartGuide() => "https://www.tvrename.com/guides/quick-start-guide";

    private void ShowTVQuickStartGuide()
    {
        try
        {
            chrInformation.SetHtmlEmbed(QuickStartGuide());
            chrImages.SetHtmlEmbed(QuickStartGuide());
            chrSummary.SetHtmlEmbed(QuickStartGuide());
            chrTvTrailer.SetHtmlEmbed(QuickStartGuide());
        }
        catch (COMException ex)
        {
            //Fail gracefully - no RHS episode guide is not too big of a problem.
            Logger.Warn(ex, "Could not update UI for the QuickStart Guide");
        }
        catch (Exception ex)
        {
            //Fail gracefully - no RHS episode guide is not too big of a problem.
            Logger.Error(ex);
        }
    }

    private void ShowMovieQuickStartGuide()
    {
        try
        {
            chrMovieInformation.SetHtmlEmbed(QuickStartGuide());
            chrMovieImages.SetHtmlEmbed(QuickStartGuide());
            chrMovieTrailer.SetHtmlEmbed(QuickStartGuide());
        }
        catch (COMException ex)
        {
            //Fail gracefully - no RHS episode guide is not too big of a problem.
            Logger.Warn(ex, "Could not update UI for the QuickStart Guide");
        }
        catch (Exception ex)
        {
            //Fail gracefully - no RHS episode guide is not too big of a problem.
            Logger.Error(ex);
        }
    }

    private async Task FillEpGuideHtmlAsync()
    {
        if (MyShowTree.Nodes.Count == 0)
        {
            ShowTVQuickStartGuide();
        }
        else
        {
            TreeNode? n = MyShowTree.SelectedNode;
            await FillEpGuideHtmlAsync(n);
        }
    }

    private async Task FillMovieGuideHtmlAsync()
    {
        if (movieTree.Nodes.Count == 0)
        {
            ShowMovieQuickStartGuide();
        }
        else
        {
            TreeNode? n = movieTree.SelectedNode;
            await FillMovieGuideHtml(TreeNodeToMovieItem(n));
        }
    }

    private void ShowQuickStartGuide()
    {
        ShowMovieQuickStartGuide();
        ShowTVQuickStartGuide();
    }

    private static MovieConfiguration? TreeNodeToMovieItem(TreeNode? n)
    {
        if (n is null)
        {
            return null;
        }

        return n.Tag switch
        {
            MovieConfiguration i => i,
            _ => null
        };
    }

    private static ShowConfiguration? TreeNodeToShowItem(TreeNode? n)
    {
        if (n is null)
        {
            return null;
        }

        return n.Tag switch
        {
            ShowConfiguration si => si,
            ProcessedEpisode pe => pe.Show,
            ProcessedSeason seas => seas.Show,
            _ => null
        };
    }

    private static ProcessedSeason? TreeNodeToSeason(TreeNode? n) => n?.Tag as ProcessedSeason;

    private async Task FillEpGuideHtmlAsync(TreeNode? n)
    {
        if (n is null)
        {
            await FillEpGuideHtmlAsync(null, null);
            return;
        }

        if (n.Tag is ProcessedEpisode pe)
        {
            await FillEpGuideHtmlAsync(pe.Show, pe.AppropriateSeasonNumber);
            return;
        }

        ProcessedSeason? seas = TreeNodeToSeason(n);
        if (seas != null)
        {
            // we have a TVDB season, but need to find the equivalent one in our local processed episode collection
            if (!seas.Episodes.IsEmpty)
            {
                await FillEpGuideHtmlAsync(seas.Show, seas.SeasonNumber);
                return;
            }

            await FillEpGuideHtmlAsync(null, null);
            return;
        }

        await FillEpGuideHtmlAsync(TreeNodeToShowItem(n), null);
    }

    private async Task FillEpGuideHtmlAsync(ShowConfiguration? si, int? snum)
    {
        if (tabMainUITabs.SelectedTab != tbMyShows)
        {
            return;
        }

        if (si is null)
        {
            ClearInfoWindows();
            return;
        }

        if (si.CachedShow is null)
        {
            ClearInfoWindows("Not downloaded, or not available");
            return;
        }

        if (TVSettings.Instance.OfflineMode || TVSettings.Instance.ShowBasicShowDetails)
        {
            if (snum.HasValue && si.AppropriateSeasons().TryGetValue(snum.Value, out ProcessedSeason? s))
            {
                chrInformation.SetSimpleHtmlBody(await si.GetSeasonHtmlOverviewOfflineAsync(s));
                chrImages.SetSimpleHtmlBody(si.GetSeasonImagesHtmlOverview(s));
            }
            else
            {
                // no epnum specified, just show an overview
                chrInformation.SetSimpleHtmlBody(si.GetShowHtmlOverviewOffline());
                chrImages.SetSimpleHtmlBody(si.GetShowImagesHtmlOverview());
            }
            chrSummary.SetSimpleHtmlBody("Not available offline");
            chrTvTrailer.SetSimpleHtmlBody("Not available offline");

            return;
        }

        if (snum.HasValue && si.AppropriateSeasons().TryGetValue(snum.Value, out ProcessedSeason? se))
        {
            chrImages.SetHtmlBody(se.GetSeasonImagesOverview());
            chrInformation.SetHtmlBody(await si.GetSeasonHtmlOverviewAsync(se, false));
            chrSummary.SetHtmlBody(await si.GetSeasonSummaryHtmlOverviewAsync(se, false));
            chrTvTrailer.UpdateTvTrailer(si);

            await UpdateSeasonHTML(se);
        }
        else
        {
            // no epnum specified, just show an overview
            chrImages.SetHtmlBody(si.GetShowImagesOverview());
            chrInformation.SetHtmlBody(await si.GetShowHtmlOverviewAsync(false));
            chrSummary.SetHtmlBody(await si.GetShowSummaryHtmlOverviewAsync(false));
            chrTvTrailer.UpdateTvTrailer(si);

            await UpdateShowHTML(si);
        }
    }

    private async Task UpdateShowHTML(ShowConfiguration si)
    {
        try
        {
            string html = await si.GetShowSummaryHtmlOverviewAsync(true);

            if (UiHasContextFor(si))
            {
                chrSummary.SetHtmlBody(html);
            }
        }
        catch (Exception exception)
        {
            Logger.Error(exception, $"Error Occurred Creating Show Summary for {si.ShowName} with order {si.Order}");
        }

        try
        {
            string html = await si.GetShowHtmlOverviewAsync(true);
            if (UiHasContextFor(si))
            {
                chrInformation.SetHtmlBody(html);
            }
        }
        catch (Exception exception)
        {
            Logger.Error(exception, $"Error Occurred Creating Show Summary for {si.ShowName} with order {si.Order}");
        }
    }

    private async Task UpdateSeasonHTML(ProcessedSeason s)
    {
        ShowConfiguration si = s.Show;

        try
        {
            string html = await si.GetSeasonHtmlOverviewAsync(s, true);
            if (UiHasContextFor(s))
            {
                chrInformation.SetHtmlBody(html);
            }

        }
        catch (Exception exception)
        {
            Logger.Error(exception, $"Error Occurred Creating Show Summary for {si.ShowName} with order {si.Order}");
        }

        try
        {
            string html = await si.GetSeasonSummaryHtmlOverviewAsync(s, true);
            if (UiHasContextFor(s))
            {
                chrSummary.SetHtmlBody(html);
            }

        }
        catch (Exception exception)
        {
            Logger.Error(exception, $"Error Occurred Creating Show Summary for {si.ShowName} with order {si.Order}");
        }
    }

    public static void TvSourceFor(ProcessedEpisode? e)
    {
        if (e?.WebsiteUrl != null && e.WebsiteUrl.HasValue())
        {
            e.WebsiteUrl.OpenUrlInBrowser();
        }
        else
        {
            TvSourceFor(e?.AppropriateProcessedSeason);
        }
    }

    public static void TvSourceFor(ProcessedSeason? seas)
    {
        if (seas?.WebsiteUrl != null && seas.WebsiteUrl.HasValue())
        {
            seas.WebsiteUrl.OpenUrlInBrowser();
        }
        else
        {
            TvSourceFor(seas?.Show);
        }
    }

    public static void TvSourceFor(ShowConfiguration? si)
    {
        if (si != null)
        {
            if (si.WebsiteUrl.HasValue())
            {
                si.WebsiteUrl.OpenUrlInBrowser();
            }
            else if (si.CachedShow?.WebUrl.HasValue() ?? false)
            {
                si.CachedShow?.WebUrl!.OpenUrlInBrowser();
            }
        }
    }

    private void menuSearchSites_ItemClicked(object sender, ToolStripItemClickedEventArgs e)
    {
        if (GetUsedSearchers() == TVDoc.GetMovieSearchers())
        {
            mDoc.SetMovieSearcher((SearchEngine?)e.ClickedItem?.Tag);
        }
        else
        {
            mDoc.SetSearcher((SearchEngine?)e.ClickedItem?.Tag);
        }

        UpdateSearchButtons();
    }

    private async void bnWhenToWatchCheck_Click(object? sender, EventArgs? e) =>
        await RefreshWTWAsync(true, false, CancellationToken.None);

    private async Task FillWhenToWatchListAsync(CancellationToken token)
    {
        await UpdateScheduleAsync(token);
    }
    IEnumerable<ProcessedEpisode> recentEps = [];

    private void lvWhenToWatch_FormatRow(object sender, FormatRowEventArgs e)
    {
        if (!TVSettings.Instance.UseColoursOnWtw)
        {
            return;
        }

        ProcessedEpisode pe = (ProcessedEpisode)e.Model;
        DateTime? airdt = pe.GetAirDateDt();
        if (airdt is null)
        {
            return;
        }
        DateTime dt = airdt.Value;

        (Color back, Color fore) = GetWtwColour(pe, dt);
        e.Item.BackColor = back;
        e.Item.ForeColor = fore;
    }

    private void lvWhenToWatch_Click(object sender, EventArgs e)
    {
        UpdateSearchButtons();

        if (!lvWhenToWatch.AnySelected())
        {
            txtWhenToWatchSynopsis.Text = string.Empty;
            switchToWhenOpenMyShows = null;
            return;
        }

        ProcessedEpisode? ei = SynopsisEpisode();
        if (ei != null)
        {
            switchToWhenOpenMyShows = ei;

            if (TVSettings.Instance.HideWtWSpoilers &&
                (ei.HowLong() != "Aired" || (ei.ImageTypeName == 1)))
            {
                txtWhenToWatchSynopsis.Text = Resources.Spoilers_Hidden_Text;
            }
            else if (ei.Type == ProcessedEpisode.ProcessedEpisodeType.merged)
            {
                txtWhenToWatchSynopsis.Text = string.Join(Environment.NewLine + Environment.NewLine, ei.SourceEpisodes.Select(episode => episode.Overview?.ToUiVersion()));
            }
            else
            {
                txtWhenToWatchSynopsis.Text = ei.Overview?.ToUiVersion();
            }

            calendarBeingUpdated = true;
            DateTime? dt = ei.GetAirDateDt();
            if (dt != null)
            {
                calCalendar.SelectionStart = (DateTime)dt;
                calCalendar.SelectionEnd = (DateTime)dt;
            }

            calendarBeingUpdated = false;
        }
    }

    // In the Guide the synopsis is for the episode in its details panel
    private ProcessedEpisode? SynopsisEpisode()
    {
        List<ProcessedEpisode> selected = lvWhenToWatch.Selected();
        return tcSchedule.SelectedTab == tpScheduleGuide && scheduleGuide.SelectedEpisodes is [var shown, ..] && selected.Contains(shown)
            ? shown
            : selected.FirstOrDefault();
    }

    private async void lvWhenToWatch_DoubleClick(object sender, EventArgs e)
    {
        if (!lvWhenToWatch.AnySelected())
        {
            return;
        }

        ProcessedEpisode? ei = lvWhenToWatch.FirstSelected();

        if (ei is null)
        {
            return;
        }

        List<FileInfo> fl = await FinderHelper.FindEpOnDiskAsync(null, ei);
        if (fl.Count != 0)
        {
            fl[0].OpenFile();
            return;
        }

        // Don't have the episode.  Scan or search?

        switch (TVSettings.Instance.WTWDoubleClick)
        {
            case TVSettings.WTWDoubleClickAction.Search:
                bnWTWBTSearch_Click(null, null);
                break;

            case TVSettings.WTWDoubleClickAction.Scan:
                await UiScanAsync([ei.Show], null, false, TVSettings.ScanType.SingleShow, MediaConfiguration.MediaType.tv);
                tabMainUITabs.SelectTab(tbScanResults);
                break;

            default:
                throw new NotSupportedException($"TVSettings.Instance.WTWDoubleClick = {TVSettings.Instance.WTWDoubleClick} is not supported by {System.Reflection.MethodBase.GetCurrentMethod()}");
        }
    }

    private void calCalendar_DateSelected(object sender, DateRangeEventArgs e)
    {
        if (calendarBeingUpdated)
        {
            return;
        }

        DateTime dt = calCalendar.SelectionStart;
        bool first = true;

        scheduleGuide.ShowDay(dt);
        lvWhenToWatch.DeselectAll();

        foreach (ProcessedEpisode ei in lvWhenToWatch.Objects)
        {
            DateTime? dt2 = ei?.GetAirDateDt();
            if (dt2 != null)
            {
                double h = dt2.Value.Subtract(dt).TotalHours;
                if (h is >= 0 and < 24.0)
                {
                    lvWhenToWatch.SelectObject(ei);
                    if (first)
                    {
                        lvWhenToWatch.EnsureModelVisible(ei);
                        first = false;
                    }
                }
            }
        }
        // The day's episodes are selected in the Guide too
        ShowSelectionInGuide();
        lvWhenToWatch.Focus();
    }

    private void tcSchedule_SelectedIndexChanged(object sender, EventArgs e) => ScheduleViewChanged();

    private void ScheduleViewChanged()
    {
        bool guide = tcSchedule.SelectedTab == tpScheduleGuide;
        if (guide)
        {
            // the list's filters may have changed while it was showing
            ShowSelectionInGuide();
        }
        tsbScheduleGuideFilter.Visible = guide;
        tsbScheduleGuideTiles.Visible = guide;

        // The calendar is only on the Guide
        calCalendar.Visible = guide;
        tableLayoutPanel1.ColumnStyles[1].SizeType = guide ? SizeType.Absolute : SizeType.AutoSize;
    }

    // The Guide shows what the list shows: one set of filters serves both views
    private void FillScheduleGuide()
    {
        List<ProcessedEpisode> shown = [.. lvWhenToWatch.FilteredObjects.OfType<ProcessedEpisode>()];
        scheduleGuide.SetEpisodes(shown, lvWhenToWatch.Selected(), recentEps.Count() - shown.Count);
    }

    // The synopsis follows the Guide's details panel
    private void ShowSelectionInGuide()
    {
        FillScheduleGuide();
        if (lvWhenToWatch.Selected().Count > 1)
        {
            lvWhenToWatch_Click(lvWhenToWatch, EventArgs.Empty);
        }
    }

    // A pick filters the list's own column, so the list and the Guide stay in step
    private void tsbScheduleGuideFilter_DropDownOpening(object sender, EventArgs e)
    {
        tsbScheduleGuideFilter.DropDownItems.Clear();
        AddScheduleFilterMenu(olvWTWShowColumn, "All Shows");
        AddScheduleFilterMenu(olvWTWNetwork, "All Networks");
        AddScheduleFilterMenu(olvWTWDay, "All Days");
        tsbScheduleGuideFilter.DropDownItems.Add(new ToolStripSeparator());
        tsbScheduleGuideFilter.DropDownItems.Add("Clear All Filters", null, (_, _) => ClearScheduleFilters());
    }

    private void AddScheduleFilterMenu(OLVColumn column, string allText)
    {
        List<object> chosen = [.. column.ValuesChosenForFiltering.Cast<object>()];
        ToolStripMenuItem menu = new(column.Text);
        tsbScheduleGuideFilter.DropDownItems.Add(menu);
        AddScheduleFilterItem(menu, column, allText, null, chosen.Count == 0);
        menu.DropDownItems.Add(new ToolStripSeparator());

        // Days in week order like the calendar, shows and networks alphabetically
        IEnumerable<IGrouping<object, ProcessedEpisode>> values = lvWhenToWatch.Objects.Cast<ProcessedEpisode>()
            .GroupBy(ep => column.ClusteringStrategy.GetClusterKey(ep))
            .Where(g => $"{g.Key}".HasValue());
        values = column == olvWTWDay
            ? values.OrderBy(g => ((int)(g.First().GetAirDateDt()?.DayOfWeek ?? DayOfWeek.Sunday) - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7)
            : values.OrderBy(g => $"{g.Key}", StringComparer.CurrentCultureIgnoreCase);

        foreach (IGrouping<object, ProcessedEpisode> value in values)
        {
            AddScheduleFilterItem(menu, column, $"{value.Key}", value.Key, chosen.Contains(value.Key));
        }
    }

    private void AddScheduleFilterItem(ToolStripMenuItem menu, OLVColumn column, string text, object? value, bool current)
    {
        ToolStripMenuItem item = new(text);
        menu.DropDownItems.Add(item);
        if (current)
        {
            item.Font = ScheduleGuide.BoldMenuFont(item.Font);
        }
        item.Click += (_, _) =>
        {
            column.ValuesChosenForFiltering = value is null ? [] : new List<object> { value };
            lvWhenToWatch.UpdateColumnFiltering();
            FillScheduleGuide();
        };
    }

    private void tsbScheduleGuideTiles_DropDownOpening(object sender, EventArgs e) =>
        scheduleGuide.FillTilesMenu(tsbScheduleGuideTiles.DropDownItems);

    private void ScheduleGuide_FilterCleared(object? sender, EventArgs e) => ClearScheduleFilters();

    // A click or Escape in the Guide closes any open menu
    private void ScheduleGuide_MenuDismissed(object? sender, EventArgs e)
    {
        showRightClickMenu.Close();
        foreach (ToolStripDropDownItem item in menuStrip1.Items.OfType<ToolStripDropDownItem>().Concat(tsWtW.Items.OfType<ToolStripDropDownItem>()))
        {
            item.HideDropDown();
        }
    }

    private void ClearScheduleFilters()
    {
        lvWhenToWatch.ResetColumnFiltering();
        FillScheduleGuide();
    }

    // The Guide works through the list's selection, so the list's own handlers do the rest
    private void SelectInSchedule(IReadOnlyList<ProcessedEpisode> eps)
    {
        List<ProcessedEpisode> current = lvWhenToWatch.Selected();
        if (current.Count != eps.Count || !current.TrueForAll(eps.Contains))
        {
            lvWhenToWatch.SelectedObjects = eps.ToList();
        }
    }

    private void ScheduleGuide_EpisodeSelected(object? sender, ProcessedEpisode ep) => SelectInSchedule(scheduleGuide.SelectedEpisodes);

    private void ScheduleGuide_EpisodeOpened(object? sender, ProcessedEpisode ep)
    {
        SelectInSchedule([ep]);
        lvWhenToWatch_DoubleClick(sender!, EventArgs.Empty);
    }

    // Several selected tiles get the list's menu for several episodes
    private async void ScheduleGuide_EpisodeRightClicked(object? sender, ProcessedEpisode ep)
    {
        SelectInSchedule(scheduleGuide.SelectedEpisodes);
        await WtwRightClickOnShowAsync(Cursor.Position);
    }

    private void ScheduleGuide_EpisodeSearched(object? sender, ProcessedEpisode ep)
    {
        SelectInSchedule([ep]);
        bnWTWBTSearch_Click(sender, EventArgs.Empty);
    }

    // ReSharper disable once InconsistentNaming
    private async Task RefreshWTWAsync(bool doDownloads, bool unattended, CancellationToken token)
    {
        var downloadCancellationToken = new CancellationTokenSource();
        _shutdownManager.TrackCancellationToken(downloadCancellationToken);
        await UiDownloadAsync(doDownloads, unattended, downloadCancellationToken);

        await FillMyShowsAsync(true);
        FillMyMovies();

        await FillWhenToWatchListAsync(token);
    }

    private async Task UiDownloadAsync(bool doDownloads, bool unattended, CancellationTokenSource cts)
    {
        await mDoc.UpdateMediaAsync(doDownloads, unattended, WindowState == FormWindowState.Minimized, this, cts);
    }

    private async void refreshWTWTimer_Tick(object sender, EventArgs e)
    {
        if (IsBusyDoingBackgroundDownload)
        {
            return;
        }

        await RefreshWTWAsync(false, true, CancellationToken.None);
    }

    // ReSharper disable once InconsistentNaming
    private void UpdateToolstripWTW()
    {
        // update toolstrip text too
        List<ProcessedEpisode> next1 = mDoc.TvLibrary.NextNShows(1, 0, 36500);

        tsNextShowTxt.Text = "Next airing: ";
        if (next1.IsAny())
        {
            ProcessedEpisode ei = next1.First();
            tsNextShowTxt.Text += $"{CustomEpisodeName.NameForNoExt(ei, CustomEpisodeName.OldNStyle(1), TargetType.Filename)}, {ei.HowLong()} ({ei.DayOfWeek()}, {ei.TimeOfDay()})".ToUiVersion();
        }
        else
        {
            tsNextShowTxt.Text += "---";
        }
    }

    private void bnWTWBTSearch_Click(object? sender, EventArgs? e)
    {
        foreach (ProcessedEpisode pe in lvWhenToWatch.Selected())
        {
            TVDoc.SearchForEpisode(pe);
        }
    }

    private void notifyIcon1_Click(object sender, MouseEventArgs e)
    {
        // double-click of notification icon causes a click then double-click event,
        // so we need to do a timeout before showing the single click's popup
        tmrShowUpcomingPopup.Start();
    }

    private void tmrShowUpcomingPopup_Tick(object sender, EventArgs e)
    {
        tmrShowUpcomingPopup.Stop();
        UpcomingPopup up = new(mDoc);
        up.Show();
    }

    public void FocusWindow()
    {
        if (!TVSettings.Instance.ShowInTaskbar)
        {
            Show();
        }

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
    }

    private void notifyIcon1_DoubleClick(object sender, MouseEventArgs e)
    {
        tmrShowUpcomingPopup.Stop();
        FocusWindow();
    }

    private void buyMeADrinkToolStripMenuItem_Click(object sender, EventArgs e)
    {
        BuyMeADrink bmad = new();
        bmad.ShowDialog(this);
    }

    public async Task GotoEpguideForAsync(ShowConfiguration si, bool changeTab)
    {
        if (changeTab)
        {
            tabMainUITabs.SelectTab(tbMyShows);
        }
        await SelectShowAsync(si);
        if (changeTab)
        {
            tabControl2.SelectTab(tpSummary);
        }
    }

    public async Task GotoEpguideForAsync(ProcessedEpisode ep, bool changeTab)
    {
        if (changeTab)
        {
            tabMainUITabs.SelectTab(tbMyShows);
        }

        await SelectSeasonAsync(ep.AppropriateProcessedSeason);
    }

    public void GotoMovieFor(MovieConfiguration mc, bool changeTab)
    {
        if (changeTab)
        {
            tabMainUITabs.SelectTab(tbMyMovies);
        }

        SelectMovie(mc);
    }

    private async Task RightClickOnMyShowsAsync(ShowConfiguration si, Point pt)
    {
        await BuildshowRightClickMenuAsync(pt, null, [si], null);
    }

    private async Task RightClickOnMyShowsAsync(ProcessedSeason seas, Point pt)
    {
        await BuildshowRightClickMenuAsync(pt, null, [seas.Show], seas);
    }

    private async Task WtwRightClickOnShowAsync(Point pt)
    {
        List<ProcessedEpisode> eps = lvWhenToWatch.Selected();

        if (eps.Count == 0)
        {
            return;
        }

        ProcessedEpisode? ep = eps.Count == 1 ? eps[0] : null;

        List<ShowConfiguration> sis = [.. eps.Select(e => e.Show).Distinct()];
        List<ProcessedSeason> seasons = [.. eps.Select(e => e.AppropriateProcessedSeason).Distinct()];
        ProcessedSeason? seasonToUse = seasons.Count == 1 ? seasons[0] : null;

        await BuildshowRightClickMenuAsync(pt, ep, sis, seasonToUse);
    }

    private void MenuGuideAndTvdb(ProcessedEpisode? ep, ShowConfiguration si, ProcessedSeason? seas)
    {
        if (ep != null)
        {
            showRightClickMenu.Add("Episode Guide", async (_, _) => await GotoEpguideForAsync(ep, true));
            string label = $"Visit {ep.Show.Provider.PrettyPrint()}...";
            showRightClickMenu.Add(label, (_, _) => TvSourceFor(ep));
        }
        else if (seas != null)
        {
            showRightClickMenu.Add("Episode Guide", async (_, _) => await GotoEpguideForAsync(seas.Show, true));
            string label = $"Visit {seas.Show.Provider.PrettyPrint()}...";
            showRightClickMenu.Add(label, (_, _) => TvSourceFor(seas));
        }
        // ReSharper disable once ConditionIsAlwaysTrueOrFalse
        else
        {
            showRightClickMenu.Add("Episode Guide", async (_, _) => await GotoEpguideForAsync(si, true));
            string label = $"Visit {si.Provider.PrettyPrint()}...";
            showRightClickMenu.Add(label, (_, _) => TvSourceFor(si));
        }
    }

    private async Task RightMenuScanAsync(List<ShowConfiguration> sil, TVSettings.ScanType x)
    {
        await UiScanAsync(sil, null, false, x, MediaConfiguration.MediaType.tv);
        tabMainUITabs.SelectTab(tbScanResults);
    }
    private async Task RightMenuMovieScanAsync(MovieConfiguration si, TVSettings.ScanType x)
    {
        await UiScanAsync(null, [si], false, x, MediaConfiguration.MediaType.movie);
        tabMainUITabs.SelectTab(tbScanResults);
    }

    private async Task MenuFoldersAsync(ItemList? lvr, ShowConfiguration? si, ProcessedSeason? seas, ProcessedEpisode? ep)
    {
        List<string> added = [];

        if (ep != null)
        {
            Dictionary<int, List<string>> afl = await ep.Show.AllExistngFolderLocationsAsync();
            if (afl.TryGetValue(ep.AppropriateSeasonNumber, out List<string>? folder))
            {
                AddFolders(folder, added);
            }
        }
        else if (seas != null && si is not null)
        {
            Dictionary<int, List<string>>? folders = await si.AllExistngFolderLocationsAsync();

            if (folders?.TryGetValue(seas.SeasonNumber, out List<string>? folder) is true)
            {
                AddFolders(folder, added);
            }
        }

        if (si != null)
        {
            if (si.AutoAddFolderBase.HasValue())
            {
                AddFolders([si.AutoAddFolderBase], added);
            }
            AddFoldersSubMenu([.. (await si.AllExistngFolderLocationsAsync()).Values.SelectMany(l => l)], added);
        }

        if (lvr is null || lvr.Count > 1)
        {
            return;
        }

        {
            AddFoldersSubMenu(lvr.Select(sli => sli.TargetFolder).OfType<string>(), added);
        }
    }

    private void AddFolders(IEnumerable<string> foldersList, List<string> alreadyAdded)
    {
        bool first = true;
        foreach (string folder in foldersList
                     .Where(folder => !string.IsNullOrEmpty(folder))
                     .Where(Directory.Exists)
                     .Where(folder => !alreadyAdded.Contains(folder)))
        {
            alreadyAdded.Add(folder); // don't show the same folder more than once

            if (first)
            {
                showRightClickMenu.AddSeparator();
                first = false;
            }

            showRightClickMenu.Items.Add("Open: " + folder, (_, _) => folder.OpenFolder());
        }
    }

    private void AddFoldersSubMenu(IEnumerable<string> foldersList, List<string> alreadyAdded)
    {
        ToolStripMenuItem tsi = new("Open Other Folders");

        foreach (string folder in foldersList.Where(folder => !string.IsNullOrEmpty(folder) && Directory.Exists(folder) && !alreadyAdded.Contains(folder)))
        {
            alreadyAdded.Add(folder); // don't show the same folder more than once
            tsi.DropDownItems.Add("Open: " + folder, (_, _) => folder.OpenFolder());
        }

        if (tsi.DropDownItems.Count > 0)
        {
            showRightClickMenu.AddSeparator();
            showRightClickMenu.Items.Add(tsi);
        }
    }

    private async Task RightClickOnMyMoviesAsync(MovieConfiguration si, Point pt, CancellationTokenSource cts)
    {
        showRightClickMenu.Items.Clear();

        showRightClickMenu.Add("Force Refresh", async (_, _) => await ForceMovieRefreshAsync(si, false));
        showRightClickMenu.Add("Update Images", async (_, _) => await UpdateImagesAsync([si]));

        showRightClickMenu.AddSeparator();

        showRightClickMenu.Add("Edit Movie", async (_, _) => await EditMovieAsync(si, cts));
        showRightClickMenu.Add("Delete Movie", async (_, _) => await DeleteMovieAsync(si, cts.Token));

        showRightClickMenu.AddSeparator();

        showRightClickMenu.Add("Mark as seen", async (_, _) => await MarkMovieAsSeen(si, cts));

        showRightClickMenu.AddSeparator();

        showRightClickMenu.Add($"Scan {si.ShowName.InDoubleQuotes()}", async (_, _) => await RightMenuMovieScanAsync(si, TVSettings.ScanType.SingleShow));
        showRightClickMenu.Add($"Quick Scan {si.ShowName.InDoubleQuotes()}", async (_, _) => await RightMenuMovieScanAsync(si, TVSettings.ScanType.FastSingleShow));

        if ((await si.LocationsAsync()).IsAny())
        {
            List<string> added = [];
            AddFolders(await si.LocationsAsync(), added);
        }

        showRightClickMenu.Show(pt);
    }

    private async Task MarkMovieAsSeen(MovieConfiguration si, CancellationTokenSource cts)
    {
        si.MarkAsSeen();
        await mDoc.MoviesAddedOrEditedAsync(false, false, WindowState == FormWindowState.Minimized, this, si, cts);
    }

    private async Task BuildshowRightClickMenuAsync(Point pt, ProcessedEpisode? ep, List<ShowConfiguration> sil, ProcessedSeason? seas)
    {
        showRightClickMenu.Items.Clear();

        if (sil.Count == 1)
        {
            MenuGuideAndTvdb(ep, sil[0], seas);
            showRightClickMenu.Items.Add("Schedule", (_, _) => GotoWtwFor(sil[0]));
        }

        ShowConfiguration? si = sil.Count >= 1 ? sil[0] : null;

        if (sil.IsAny())
        {
            showRightClickMenu.Add("Force Refresh", async (_, _) =>
            {
                var cts = new CancellationTokenSource();
                _shutdownManager.TrackCancellationToken(cts);
                await ForceRefreshAsync(sil, false, cts);
            });
            showRightClickMenu.Add("Update Images", async (_, _) => await UpdateImagesAsync(sil));
            showRightClickMenu.AddSeparator();

            string scanText = si is null || sil.Count > 1
                ? "Scan Multiple Shows"
                : "Scan " + si.ShowName.InDoubleQuotes();

            showRightClickMenu.Add(scanText, async (_, _) => await RightMenuScanAsync(sil, TVSettings.ScanType.SingleShow));
            showRightClickMenu.Add($"Quick {scanText}", async (_, _) => await RightMenuScanAsync(sil, TVSettings.ScanType.FastSingleShow));
        }

        if (sil.Count == 1 && si != null)
        {
            showRightClickMenu.Add("Edit TV Show", async (_, _) => await EditShowAsync(si, new CancellationTokenSource()));
            showRightClickMenu.Add("Delete TV Show", async (_, _) => await DeleteShowAsync(si, new CancellationTokenSource()));

            if (seas != null)
            {
                string uiFullSeasonWord = ProcessedSeason.UIFullSeasonWord(seas.SeasonNumber);
                showRightClickMenu.Add("Edit " + uiFullSeasonWord, async (_, _) => await EditSeasonAsync(si, seas.SeasonNumber, new CancellationTokenSource()));
                if (si.IgnoreSeasons.Contains(seas.SeasonNumber))
                {
                    showRightClickMenu.Add("Include " + uiFullSeasonWord, async (_, _) => await IncludeSeasonAsync(si, seas.SeasonNumber, new CancellationTokenSource()));
                }
                else
                {
                    showRightClickMenu.Add("Ignore " + uiFullSeasonWord, async (_, _) => await IgnoreSeasonAsync(si, seas.SeasonNumber, new CancellationTokenSource()));
                }
                showRightClickMenu.Add("Mark all as seen", async (_, _) => await MarkAllSeen(si, seas, new CancellationTokenSource()));
            }

            if (ep != null)
            {
                await AddEpisodesMenuAsync(ep);
            }
            else if (seas != null)
            {
                await AddSeasonEpisodesMenuAsync(seas, si);
            }

            await MenuFoldersAsync(null, sil[0], seas, ep);
        }

        if (ep != null)
        {
            showRightClickMenu.AddSeparator();
            MenuSearchFor(ep);
        }

        showRightClickMenu.Show(pt);
    }

    private async Task MarkAllSeen(ShowConfiguration si, ProcessedSeason season, CancellationTokenSource cts)
    {
        ShowConfiguration.MarkWholeSeasonAsSeen(season);
        await ShowAddedOrEditedAsync(false, false, si, true, cts); 
    }

    private async Task AddEpisodesMenuAsync(ProcessedEpisode ep)
    {
        List<FileInfo> fl = await FinderHelper.FindEpOnDiskAsync(null, ep);
        if (fl.IsAny())
        {
            showRightClickMenu.AddSeparator();

            foreach (FileInfo fi in fl)
            {
                showRightClickMenu.Items.Add("Watch: " + fi.FullName, (_, _) => fi.OpenFile());
            }
        }
    }

    private async Task AddSeasonEpisodesMenuAsync(ProcessedSeason seas, ShowConfiguration si)
    {
        ToolStripMenuItem tsis = new("Watch Episodes");

        // for each episode in season, find it on disk
        foreach (ProcessedEpisode epds in si.AllEpisodesForSeason(seas.SeasonNumber))
        {
            List<FileInfo> fl = await FinderHelper.FindEpOnDiskAsync(null, epds);
            if (fl.Count <= 0)
            {
                continue;
            }

            foreach (FileInfo fi in fl)
            {
                tsis.DropDownItems.Add("Watch: " + fi.FullName, (_, _) => fi.OpenFile());
            }
        }

        if (tsis.DropDownItems.Count > 0)
        {
            showRightClickMenu.AddSeparator();
            showRightClickMenu.Items.Add(tsis);
        }
    }

    private void showRightClickMenu_ItemClicked(object sender, ToolStripItemClickedEventArgs e)
    {
        showRightClickMenu.Close();
    }

    private ItemList GetSelectedItems()
    {
        Logger.Info("UI: Got selected actions");
        List<Item> items = olvAction.Selected();
        Logger.Info("UI: Got selected actions");

        return new() { items };
    }

    private ItemList GetCheckedItems()
    {
        Logger.Info("UI: Get checked actions");

        IEnumerable<Item> items = mDoc.TheActionList.Checked.Intersect(olvAction.FilteredObjects.OfType<Item>());
        Logger.Info("UI: Got checked actions");

        return new() { items };
    }

    private async Task IncludeSeasonAsync(ShowConfiguration si, int seasonNumber, CancellationTokenSource cts)
    {
        si.IgnoreSeasons.Remove(seasonNumber);
        await ShowAddedOrEditedAsync(false, false, si, true, cts);
    }

    private async Task IgnoreSeasonAsync(ShowConfiguration si, int seasonNumber, CancellationTokenSource cts)
    {
        si.IgnoreSeasons.Add(seasonNumber);
        await ShowAddedOrEditedAsync(false, false, si, true, cts);
    }

    private async Task BrowseForMissingItemAysnc(ItemMissing? mi)
    {
        if (mi is null)
        {
            return;
        }

        // browse for mLastActionClicked
        openFile.Filter = "Video Files|" +
                          TVSettings.Instance.GetVideoExtensionsString()
                              .Replace(".", "*.") +
                          "|All Files (*.*)|*.*";

        if (UiHelpers.ShowDialogAndOk(openFile, this))
        {
            await ManuallyAddFileForItemAsync(mi, openFile.FileName);
        }
    }

    private async Task ManuallyAddFileForItemAsync(ItemMissing mi, string fileName)
    {
        await mDoc.UpdateMissingActionAsync(mi, fileName);
        FillActionList();
    }

    private async Task IgnoreSelectedSeasons(IEnumerable<Item>? actions)
    {
        if (actions == null)
        {
            return;
        }

        foreach (Item ai in actions)
        {
            if (ai is ShowSeasonMissing ssm)
            {
                mDoc.IgnoreSeasonForItem(ssm.Series, ssm.SeasonNumberAsInt, ai.TargetFolder);
            }
            else
            {
                mDoc.IgnoreSeasonForItem(ai.Series, ai.Episode?.AppropriateSeasonNumber, ai.TargetFolder);
            }
        }

        await FillMyShowsAsync(true);
        FillActionList();
    }

    private void GotoWtwFor(ShowConfiguration show)
    {
        tabMainUITabs.SelectTab(tbSchedule);
        var y = lvWhenToWatch.AllObjects().Where(ei => ei.TheCachedSeries.IsCacheFor(show)).ToList();
        lvWhenToWatch.SelectObjects(y);
        lvWhenToWatch.Focus();
    }

    private async void tabControl1_DoubleClick(object sender, EventArgs e)
    {
        if (tabMainUITabs.SelectedTab == tbMyShows)
        {
            bnMyShowsRefresh_Click(null, null);
        }
        else if (tabMainUITabs.SelectedTab == tbSchedule)
        {
            bnWhenToWatchCheck_Click(null, null);
        }
        else if (tabMainUITabs.SelectedTab == tbScanResults)
        {
            BtnSearch_ButtonClick(null, null);
        }
        else if (tabMainUITabs.SelectedTab == tbMyMovies)
        {
            await ForceMovieRefreshAsync(false);
        }
        else
        {
            throw new NotSupportedException($"tabControl1.SelectedTab = {tabMainUITabs.SelectedTab} is not supported by {System.Reflection.MethodBase.GetCurrentMethod()}");
        }
    }

    private async void lvWhenToWatch_MouseClick(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right)
        {
            return;
        }

        if (!lvWhenToWatch.AnySelected())
        {
            return;
        }

        Point pt = lvWhenToWatch.PointToScreen(new Point(e.X, e.Y));
        await WtwRightClickOnShowAsync(pt);
    }

    private async void preferencesToolStripMenuItem_Click(object sender, EventArgs e) => await DoPrefs(false);

    private async Task DoPrefs(bool scanOptions)
    {
        MoreBusy(); // no background download while preferences are open!
        TVDoc.ScanBlocker token = mDoc.PreventAutoScan("Preferences are open");

        Preferences pref = new(mDoc, scanOptions, CurrentlySelectedSeason());
        await pref.InitialiseAsync();
        DialogResult dialogResult = pref.ShowDialog(this);

        if (dialogResult != DialogResult.OK)
        {
            mDoc.AllowAutoScan(token);
            LessBusy();
            return;
        }

        var cts = new CancellationTokenSource();

        if (RestartNowForTheme(pref.ThemeNeedingRestart,token))
        {
            // Save now, so closing does not ask, then start again with the new theme
            await mDoc.WriteXMLSettingsAsync(cts.Token);
            App.Program.RestartWhenClosed();

            mDoc.AllowAutoScan(token);
            LessBusy();

            Close();
            return;
        }

        mDoc.AllowAutoScan(token);
        LessBusy();

        mDoc.SetDirty();
        await TVDoc.ReconnectAsync(cts.Token);
        ShowHideNotificationIcon();
        await FillWhenToWatchListAsync(cts.Token);
        ShowInTaskbar = TVSettings.Instance.ShowInTaskbar;
        EnableDisableAccessibilty();
        await FillEpGuideHtmlAsync();
        mAutoFolderMonitor?.SettingsChanged(TVSettings.Instance.MonitorFolders);
        UpdateVisibilityFromSettings();
        await ForceRefreshAsync(false);
    }

    // A new theme only shows once TV Rename restarts. Copying and moving files must finish first, and anything
    // else that is running (a scan) is only stopped if the user agrees, so Later is the default then
    private bool RestartNowForTheme(string? theme, TVDoc.ScanBlocker token)
    {
        if (theme is null)
        {
            return false;
        }

        string message = $"TV Rename needs to restart to use the \"{theme}\" theme.";
        if (ActionTask is { IsCompleted: false })
        {
            ThemeableMessageBox.Show(this, message + " Files are still being copied or moved, so restart TV Rename once they have finished.",
                "Theme", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        message += " Restart now saves your settings first.";
        if (!mDoc.CurrentlyFreeExceptFor(token))
        {
            // A force refresh lists every show, so keep it short
            message += $"{Environment.NewLine}{Environment.NewLine}TV Rename is still busy ({mDoc.BusyWith.Truncate(60)}), and restarting now will stop it.";
        }
        else if (mDoc.TheActionList.Count > 0)
        {
            message += $"{Environment.NewLine}{Environment.NewLine}The results of the last scan will be cleared.";
        }

        return ThemeableMessageBox.Show(this, message, "Theme", "Restart now", "Later", MessageBoxIcon.Question, mDoc.CurrentlyBusy) == DialogResult.Yes;
    }

    private async void saveToolStripMenuItem_ClickAsync(object sender, EventArgs e)
    {
        try
        {
            var cts = new CancellationTokenSource();
            await mDoc.WriteXMLSettingsAsync(cts.Token);
            await SaveCaches(cts.Token);
            if (!await SaveLayoutXmlAsync(cts.Token))
            {
                Logger.Warn("Failed to Save Layout Configuration Files");
            }
        }
        catch (Exception ex)
        {
            Exception e2 = ex;
            while (e2.InnerException != null)
            {
                e2 = e2.InnerException;
            }

            Logger.Warn(e2, "Failed to Save Layout Configuration Files");
            string m2 = e2.Message;
            ThemeableMessageBox.Show(this,
                ex.Message + "\r\n\r\n" +
                m2 + "\r\n\r\n" +
                ex.StackTrace,
                "Save Error",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void UI_SizeChanged(object? sender, EventArgs? e)
    {
        if (WindowState == FormWindowState.Normal)
        {
            mLastNonMaximizedSize = Size;
        }

        if (WindowState == FormWindowState.Minimized && !TVSettings.Instance.ShowInTaskbar && this.Visible)
        {
            Hide();
        }
    }

    private void UI_LocationChanged(object? sender, EventArgs? e)
    {
        if (WindowState == FormWindowState.Normal)
        {
            mLastNonMaximizedLocation = Location;
        }
    }

    private async Task SaveCaches(CancellationToken token) => await mDoc.StartSavingCachesAsync(_shutdownManager, token);

    private void backgroundDownloadToolStripMenuItem_Click(object sender, EventArgs e)
    {
        TVSettings.Instance.BGDownload = !TVSettings.Instance.BGDownload;
        backgroundDownloadToolStripMenuItem.Checked = TVSettings.Instance.BGDownload;
        offlineOperationToolStripMenuItem.Checked = TVSettings.Instance.OfflineMode;
        InformUserOffline();

        mDoc.SetDirty();

        if (TVSettings.Instance.BGDownload)
        {
            BGDownloadTimer.Start();
        }
        else
        {
            BGDownloadTimer.Stop();
        }
    }

    private async Task DoAppUpdateCheckAsync(CancellationToken token)
    {
        ServerRelease? result = await CheckForUpdates(token).ConfigureAwait(false);

        // No update popup straight after a restart (the Update Available button still shows)
        this.SafeInvoke(async ()
            => await NotifyUpdatesAsync(result, false, mDoc.Args.Unattended || mDoc.Args.Hide || App.Program.StartedByRestart), true);
    }

    private async Task<ServerRelease?> CheckForUpdates(CancellationToken token)
    {
        ServerRelease? result = await VersionUpdater.CheckForUpdatesAsync().ConfigureAwait(false);

        try
        {
            var x = mDoc.CurrentAppState;
            if (x is not null)
            {
                await x.UpdateLastCheckTime(token);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Could not save app state file after update check!");
        }

        return result;
    }

    private void InformUserOffline()
    {
        txtDLStatusLabel.Text = (TVSettings.Instance.OfflineMode)
            ? "OFFLINE"
            : string.Empty;
        txtDLStatusLabel.Visible = true;
        txtDLStatusLabel.Enabled = true;
    }

    private async void BGDownloadTimer_Tick(object sender, EventArgs e)
    {
        if (IsBusyDoingBackgroundDownload)
        {
            BGDownloadTimer.Interval = 60000; // come back in 60 seconds
            BGDownloadTimer.Start();
            Logger.Info("BG Download is busy - try again in 60 seconds");
            return;
        }

        // after first time (10 seconds), put up to user defined period (by default 60 minutes)
        BGDownloadTimer.Interval = TVSettings.Instance.PeriodicUpdateCachePeriod();

        BGDownloadTimer.Start();

        if (TVSettings.Instance.BGDownload && !mDoc.DownloadsHappening())
        // only do auto-download if don't have stuff to do already
        {
            var cts = new CancellationTokenSource();
            await BackgroundDownloadNowAsync(cts.Token);
        }
    }

    private void BGDownloadTimer_QuickFire()
    {
        BGDownloadTimer.Stop();
        BGDownloadTimer.Interval = 1000;
        BGDownloadTimer.Start();
    }

    private async void backgroundDownloadNowToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (TVSettings.Instance.OfflineMode)
        {
            DialogResult res = ThemeableMessageBox.Show("Ignore offline mode and download anyway?",
                "Background Download", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);

            if (res != DialogResult.Yes)
            {
                return;
            }
        }

        var cts = new CancellationTokenSource();
        await BackgroundDownloadNowAsync(cts.Token);
        InformUserOffline();
    }

    private async Task BackgroundDownloadNowAsync(CancellationToken token)
    {
        BGDownloadTimer.Stop();
        BGDownloadTimer.Start();

        backgroundDownloadNowToolStripMenuItem.Enabled = false;

        var progress = new DownloadProgressStatus(pbProgressBarx, txtDLStatusLabel);

        try
        {
            var cts = new CancellationTokenSource();
            _shutdownManager.TrackCancellationToken(cts);

            var dl = mDoc.DoDownloadsBG(progress, cts);
            _shutdownManager.TrackTask(dl);
            await dl;

            if (!cts.IsCancellationRequested)
            {
                // we've just finished a bunch of background downloads
                await SaveCaches(token);
                await mDoc.SaveSettingsIfNeededAsync(token);
                await RefreshWTWAsync(false, true, token);
            }
            backgroundDownloadNowToolStripMenuItem.Enabled = true;
            progress.MarkFinished();
        }
        catch (OperationCanceledException)
        {
            Logger.Info("Background download was cancelled");
            backgroundDownloadNowToolStripMenuItem.Enabled = true;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error in background download");
            backgroundDownloadNowToolStripMenuItem.Enabled = true;
        }
    }

    private void offlineOperationToolStripMenuItem_Click(object sender, EventArgs e)
    {
        if (!TVSettings.Instance.OfflineMode)
        {
            if (ThemeableMessageBox.Show("Are you sure you wish to go offline?", "TV Rename", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning) == DialogResult.No)
            {
                return;
            }
        }

        TVSettings.Instance.OfflineMode = !TVSettings.Instance.OfflineMode;
        offlineOperationToolStripMenuItem.Checked = TVSettings.Instance.OfflineMode;
        mDoc.SetDirty();
        InformUserOffline();
    }

    private async void tabControl1_SelectedIndexChanged(object? sender, EventArgs? e)
    {
        if (tabMainUITabs.SelectedTab == tbMyShows)
        {
            if (switchToWhenOpenMyShows != null && TVSettings.Instance.AutoSelectShowInMyShows)
            {
                await GotoEpguideForAsync(switchToWhenOpenMyShows, false);
                switchToWhenOpenMyShows = null; //disable switching to this episode again
            }

            UpdateMyShowsButtonStatus();
            await FillEpGuideHtmlAsync();
        }
        if (tabMainUITabs.SelectedTab == tbMyMovies)
        {
            if (switchToWhenOpenMyMovies != null && TVSettings.Instance.AutoSelectShowInMyShows)
            {
                GotoMovieFor(switchToWhenOpenMyMovies, false);
                switchToWhenOpenMyMovies = null; //disable switching to this movie again
            }

            UpdateMyMoviesButtonStatus();
            await FillMovieGuideHtmlAsync();
        }
    }

    private void bugReportToolStripMenuItem_Click(object sender, EventArgs e)
    {
        BugReport br = new(mDoc);
        br.ShowDialog(this);
    }

    private void ShowHideNotificationIcon()
    {
        notifyIcon1.Visible = TVSettings.Instance.NotificationAreaIcon && !mDoc.Args.Hide;
    }

    private void statisticsToolStripMenuItem_Click(object sender, EventArgs e)
    {
        StatsWindow sw = new(mDoc.Stats());
        sw.ShowDialog(this);
    }

    private TreeNode AddShowItemToTree(ShowConfiguration si)
    {
        CachedSeriesInfo? ser = si.CachedShow;

        TreeNode n = new(GenerateShowUIName(ser, si)) { Tag = si };

        if (ser != null)
        {
            if (TVSettings.Instance.ShowStatusColors.AppliesTo(si))
            {
                n.ForeColor = TVSettings.Instance.ShowStatusColors.GetColour(si);
            }

            List<int> theKeys = [.. si.AppropriateSeasons().Keys];

            theKeys.Sort();

            SeasonFilter sf = TVSettings.Instance.SeasonFilter;
            foreach (int snum in theKeys)
            {
                ProcessedSeason s = si.AppropriateSeasons()[snum];

                //Ignore the season if it is filtered out
                if (!sf.Filter(si, s))
                {
                    continue;
                }

                if (snum == 0 && TVSettings.Instance.IgnoreAllSpecials)
                {
                    continue;
                }

                string nodeTitle = ShowHtmlHelper.SeasonName(si, snum);

                TreeNode n2 = new(nodeTitle);
                if (si.IgnoreSeasons.Contains(snum))
                {
                    n2.ForeColor = Color.Gray;
                }
                else
                {
                    if (TVSettings.Instance.ShowStatusColors.AppliesTo(s))
                    {
                        n2.ForeColor = TVSettings.Instance.ShowStatusColors.GetColour(s);
                    }
                }

                n2.Tag = s;
                n.Nodes.Add(n2);
            }
        }

        MyShowTree.Nodes.Add(n);

        return n;
    }

    private void AddMovieToTree(MovieConfiguration si)
    {
        movieTree.Nodes.Add(new TreeNode(GenerateShowUiName(si)) { Tag = si });
    }

    // ReSharper disable once InconsistentNaming
    public static string GenerateShowUIName(ProcessedEpisode? episode) => GenerateShowUIName(episode?.TheCachedSeries, episode?.Show);

    // ReSharper disable once InconsistentNaming
    private static string GenerateShowUIName(ShowConfiguration si)
    {
        CachedSeriesInfo? s = si.CachedShow;
        return GenerateShowUIName(s, si);
    }

    // ReSharper disable once InconsistentNaming
    private static string GenerateShowUIName(CachedSeriesInfo? ser, ShowConfiguration? si)
    {
        string name = GenerateBestName(ser, si);

        return PostpendTheIfNeeded(name);
    }

    private static string PostpendTheIfNeeded(string name)
    {
        if (!TVSettings.Instance.PostpendThe)
        {
            return name;
        }
        return TVSettings.Instance.PostpendTerms(name);
    }

    private static string GenerateBestName(CachedSeriesInfo? ser, ShowConfiguration? si)
    {
        string? name = si?.ShowName;

        if (!string.IsNullOrEmpty(name))
        {
            return name;
        }

        if (ser != null)
        {
            return ser.Name;
        }

        return "-- Unknown : " + si?.Code + " --";
    }

    private static (Color, Color) GetWtwColour(ProcessedEpisode ep, DateTime dt)
    {
        //any episodes that match "today's" date be highlighted in light gray so they stand out.
        //Or, really fancy: any future dates are light gray background,
        //past dates are light blue
        //and "today" is yellow..

        if (dt.Date == DateTime.Today)
        {
            return (Color.LightYellow, Color.Black);
        }

        if (ep.IsInFuture(true))
        {
            return (Color.LightGray, Color.Black);
        }

        return (Color.LightBlue, Color.Black);
    }

    public static string CalculateWtwlviGroup(ProcessedEpisode pe, DateTime dt)
    {
        double ttn = dt.Subtract(TimeHelpers.LocalNow()).TotalHours;

        if (ttn < 0)
        {
            return "1-justPassed";
        }
        if (ttn < 7 * 24)
        {
            return "2-next7days";
        }
        return !pe.NextToAir ? "4-later" : "3-futureEps";
    }

    internal static int ChooseWtwIcon(ProcessedEpisode.FoundStatus airedStatus)
    {
        return airedStatus switch
        {
            ProcessedEpisode.FoundStatus.OnDisk => 0,
            ProcessedEpisode.FoundStatus.Missing => 1,
            ProcessedEpisode.FoundStatus.PreviouslySeen => 2,
            ProcessedEpisode.FoundStatus.Future => 3,
            ProcessedEpisode.FoundStatus.Unknown => 3,
            _ => 3
        };
    }

    private async Task SelectSeasonAsync(ProcessedSeason seas)
    {
        TreeNode? n2 = MyShowTree.Nodes
                     .Cast<TreeNode>()
                     .Where(n => NodeIsForShow(seas.Show, n))
                     .SelectMany(n => n.Nodes.OfType<TreeNode>())
                     .FirstOrDefault(n2 => TreeNodeToSeason(n2)?.SeasonNumber == seas.SeasonNumber);

        if (n2 == null)
        {
            await FillEpGuideHtmlAsync(null);
        }
        else
        {
            n2.EnsureVisible();
            MyShowTree.SelectedNode = n2;
        }
    }

    private static bool NodeIsForShow(ShowConfiguration si, TreeNode n)
    {
        return TreeNodeToShowItem(n)?.IdFor(si.Provider) == si.IdFor(si.Provider);
    }

    private async Task SelectShowAsync(ShowConfiguration si)
    {
        TreeNode? n = MyShowTree.Nodes.Cast<TreeNode>().FirstOrDefault(n => NodeIsForShow(si, n));

        if (n is null)
        {
            await FillEpGuideHtmlAsync(null);
        }
        else
        {
            n.EnsureVisible();
            MyShowTree.SelectedNode = n;
        }
    }

    private void SelectMovie(MovieConfiguration m)
    {
        TreeNode? n = movieTree.Nodes.Cast<TreeNode>().FirstOrDefault(n => TreeNodeToMovieItem(n) == m);
        if (n is null)
        {
            return;
        }
        n.EnsureVisible();
        movieTree.SelectedNode = n;
    }

    private async void AddMovie_Click(object sender, EventArgs e)
    {
        Logger.Info("****************");
        Logger.Info("Adding New Movie");
        MoreBusy();
        var token = mDoc.PreventAutoScan("Add Movie");
        MovieConfiguration mov = new();

        AddEditMovie aem = new(mov, mDoc);
        DialogResult dr = aem.ShowDialog(this);
        if (dr == DialogResult.OK)
        {
            var cts = new CancellationTokenSource();
            await mDoc.AddAsync(mov.AsList(), false);
            FillMyMovies(mov);

            await mDoc.MoviesAddedOrEditedAsync(true, false, WindowState == FormWindowState.Minimized, this, mov, cts);
            FillMyMovies(mov);

            Logger.Info($"Added new movie called {mov.ShowName}");
        }
        else
        {
            Logger.Info("Cancelled adding new movie");
        }

        LessBusy();
        mDoc.AllowAutoScan(token);
    }

    private async void bnMyShowsAdd_Click(object sender, EventArgs e)
    {
        Logger.Info("****************");
        Logger.Info("Adding New TV Show");
        MoreBusy();
        var token = mDoc.PreventAutoScan("Add TV Show");
        ShowConfiguration si = new();

        AddEditShow aes = new(si, mDoc);
        DialogResult dr = aes.ShowDialog(this);
        if (dr == DialogResult.OK)
        {
            var cts = new CancellationTokenSource();
            await mDoc.AddAsync(si.AsList(), false);

            await ShowAddedOrEditedAsync(false, false, si, false, cts);
            await SelectShowAsync(si);
            await ShowAddedOrEditedAsync(true, false, si, false, cts);
            Logger.Info($"Added new show called {si.ShowName}");
        }
        else
        {
            Logger.Info("Cancelled adding new tv show");
        }
        LessBusy();
        mDoc.AllowAutoScan(token);
    }

    private async Task ShowAddedOrEditedAsync(bool download, bool unattended, ShowConfiguration si, bool updateSelectedNode, CancellationTokenSource cts)
    {
        await mDoc.TvAddedOrEditedAsync(download, unattended, WindowState == FormWindowState.Minimized, this, si, cts);

        await FillMyShowsAsync(updateSelectedNode);
        await FillWhenToWatchListAsync(cts.Token);
    }

    private async void bnMyShowsDelete_Click(object sender, EventArgs e)
    {
        TreeNode? n = MyShowTree.SelectedNode;
        ShowConfiguration? si = TreeNodeToShowItem(n);
        if (si is null)
        {
            return;
        }

        await DeleteShowAsync(si, new CancellationTokenSource());
    }

    private async Task DeleteShowAsync(ShowConfiguration si, CancellationTokenSource cts)
    {
        DialogResult res = ThemeableMessageBox.Show(
            $"Remove show {si.ShowName.InDoubleQuotes()}.  Are you sure?", "Confirmation", MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (res != DialogResult.Yes)
        {
            return;
        }

        if (TVSettings.Instance.DeleteShowFromDisk)
        {
            RemoveFromDisk(si.AutoAddFolderBase, si);
            if (si.UsesManualFolders())
            {
                foreach (string directory in si.ManualFolderLocations.Values.SelectMany(x => x))
                {
                    RemoveFromDisk(directory, si);
                }
            }
        }

        Logger.Info($"User asked to remove {si.ShowName} - removing now");
        mDoc.TvLibrary.Remove(si);
        await ShowAddedOrEditedAsync(false, false, si, true, cts);
    }

    private void RemoveFromDisk(string folderName, MediaConfiguration si)
    {
        if (!Directory.Exists(folderName))
        {
            return;
        }

        if (FileHelper.IsRootDirectory(folderName))
        {
            Logger.Warn($"Did not remove {folderName} as it is a root folder");
            return;
        }

        if (TVSettings.Instance.LibraryFolders.Any(x => x.IsSubfolderOf(folderName)))
        {
            Logger.Warn($"Did not remove {folderName} as it is a library folder");
            return;
        }
        if (TVSettings.Instance.MovieLibraryFolders.Any(x => x.IsSubfolderOf(folderName)))
        {
            Logger.Warn($"Did not remove {folderName} as it is a movie library folder");
            return;
        }

        DialogResult res3 = ThemeableMessageBox.Show(
            $"Remove folder {folderName.InDoubleQuotes()} from disk?",
            "Confirmation",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (res3 != DialogResult.Yes)
        {
            return;
        }
        try
        {
            string[] strings = Directory
                .GetFiles(folderName, "*", System.IO.SearchOption.AllDirectories);

            IEnumerable<string> videofilesThatWouldBeDeleted = strings
                .Where(f => f.IsMovieFile())
                .Select(s => s.TrimStartString(folderName));

            List<(ShowConfiguration, string)> showsthatmatchanyfiles =
                [.. mDoc.TvLibrary.Shows
                    .Where(show => show != si)
                    .SelectMany(_ => videofilesThatWouldBeDeleted, (show, filename) => new { show, filename })
                    .Where(t => t.show.NameMatch(t.filename))
                    .Select(t => (t.show, t.filename))];

            if (showsthatmatchanyfiles.IsAny())
            {
                string otherFilesDetails = showsthatmatchanyfiles.Select(m => $"{m.Item1.ShowName}:[{m.Item2}]").ToCsv();

                DialogResult res1 = ThemeableMessageBox.Show(
                    $"Do you want to remove {folderName}?  It contains files that match other shows {otherFilesDetails}",
                    "Confirmation",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Hand);

                if (res1 != DialogResult.Yes)
                {
                    Logger.Warn($"Did not remove {folderName} as it contains files that match other shows {otherFilesDetails}");
                    return;
                }
            }

            List<(MovieConfiguration, string)> moviesthatmatchanyfiles = [.. mDoc.FilmLibrary.Movies
                .Where(show => show != si)
                .SelectMany(_ => videofilesThatWouldBeDeleted, (show, filename) => new { show, filename })
                .Where(t => t.show.NameMatch(t.filename))
                .Select(t => (t.show, t.filename))];

            if (moviesthatmatchanyfiles.IsAny())
            {
                string otherFilesDetails = moviesthatmatchanyfiles.Select(m => $"{m.Item1.ShowName}:[{m.Item2}]").ToCsv();
                DialogResult res2 = ThemeableMessageBox.Show(
                    $"Do you want to remove {folderName}?  It contains files that match other movies {otherFilesDetails}",
                    "Confirmation",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Hand);

                if (res2 != DialogResult.Yes)
                {
                    Logger.Warn($"Did not remove {folderName} as contains files that match other movies {otherFilesDetails}");
                    return;
                }
            }

            Logger.Info($"Recycling {folderName} as part of the removal of {si.Name}");

            FileHelper.RemoveDirectory(folderName);
        }
        catch (OperationCanceledException)
        {
            Logger.Warn($"Failed to remove {folderName} as operation was cancelled.");
        }
        catch (System.IO.DirectoryNotFoundException e)
        {
            Logger.Warn($"Failed to remove {folderName} as it is not found: {e.Message}");
        }
        catch (UnauthorizedAccessException e)
        {
            Logger.Warn($"Failed to remove {folderName} we could not access it (or a subfolder): {e.Message}");
        }
        catch (Exception e)
        {
            Logger.Error(e, $"Failed to remove {folderName} as operation failed");
        }
    }

    private async Task DeleteMovieAsync(MovieConfiguration si, CancellationToken token)
    {
        DialogResult res = ThemeableMessageBox.Show(
            $"Remove movie {si.ShowName.InDoubleQuotes()}.  Are you sure?", "Confirmation", MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (res != DialogResult.Yes)
        {
            return;
        }

        if (TVSettings.Instance.DeleteMovieFromDisk && si.Format != MovieConfiguration.MovieFolderFormat.multiPerDirectory)
        {
            foreach (string directory in (await si.LocationsAsync()))
            {
                RemoveFromDisk(directory, si);
            }
        }

        Logger.Info($"User asked to remove {si.ShowName} - removing now");
        mDoc.FilmLibrary.Remove(si);
        await mDoc.RunExportersAsync();
        await mDoc.SaveSettingsIfNeededAsync(token);

        FillMyMovies();
    }

    private async void bnMyShowsEdit_Click(object sender, EventArgs e)
    {
        TreeNode? n = MyShowTree.SelectedNode;
        if (n is null)
        {
            return;
        }

        ProcessedSeason? seas = TreeNodeToSeason(n);
        if (seas != null)
        {
            ShowConfiguration? si = TreeNodeToShowItem(n);
            if (si != null)
            {
                await EditSeasonAsync(si, seas.SeasonNumber, new CancellationTokenSource());
            }

            return;
        }

        ShowConfiguration? si2 = TreeNodeToShowItem(n);
        if (si2 != null)
        {
            await EditShowAsync(si2, new CancellationTokenSource());
        }
    }

    internal async Task EditSeasonAsync(ShowConfiguration si, int seasnum, CancellationTokenSource cts)
    {
        MoreBusy();
        var LockToken = mDoc.PreventAutoScan($"Edit Season {si.Name}({seasnum})");

        EditSeason er = new(si, seasnum);
        DialogResult dr = er.ShowDialog(this);
        if (dr == DialogResult.OK)
        {
            await ShowAddedOrEditedAsync(false, false, si, true, cts);
            await SelectSeasonAsync(si.AppropriateSeasons()[seasnum]);
        }

        mDoc.AllowAutoScan(LockToken);
        LessBusy();
    }

    internal async Task EditShowAsync(ShowConfiguration si, CancellationTokenSource cts)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan($"Edit TV Show {si.Name}");

        AddEditShow aes = new(si, mDoc);
        DialogResult dr = aes.ShowDialog(this);

        if (dr == DialogResult.OK)
        {
            await ShowAddedOrEditedAsync(aes.HasChanged, false, si, true, cts);
            await SelectShowAsync(si);

            Logger.Info($"Modified show called {si.ShowName}");
        }

        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    internal async Task EditMovieAsync(MovieConfiguration si, CancellationTokenSource cts)
    {
        MoreBusy();
        var LockToken = mDoc.PreventAutoScan($"Edit Movie {si.Name}");

        AddEditMovie aes = new(si, mDoc);
        DialogResult dr = aes.ShowDialog(this);

        if (dr == DialogResult.OK)
        {
            await mDoc.MoviesAddedOrEditedAsync(aes.HasChanged, false, WindowState == FormWindowState.Minimized, this, si, cts);

            FillMyMovies(si);

            Logger.Info($"Modified movie called {si.ShowName}");
        }

        mDoc.AllowAutoScan(LockToken);
        LessBusy();
    }

    internal async Task ForceRefreshAsync(IEnumerable<ShowConfiguration>? sis, bool unattended, CancellationTokenSource cts)
    {
        var token = cts.Token;
        await mDoc.ForceRefreshShowsAsync(sis, unattended, WindowState == FormWindowState.Minimized, this, cts);

        if (token.IsCancellationRequested)
        {
            return;
        }

        await FillMyShowsAsync(true);
        FillMyMovies();
        await FillEpGuideHtmlAsync();
        await FillMovieGuideHtmlAsync();

        if (token.IsCancellationRequested)
        {
            return;
        }
        await RefreshWTWAsync(false, unattended, token);
    }

    private async Task ForceRefreshAndRescanShowsAsync(IEnumerable<Item>? sis, bool unattended, CancellationTokenSource cts)
    {
        if (sis is null)
        {
            return;
        }

        IEnumerable<Item> enumerable = [.. sis];
        List<ShowConfiguration> shows = [.. enumerable.Select(x => x.Series).OfType<ShowConfiguration>()];
        List<MovieConfiguration> movies = [.. enumerable.Select(x => x.Movie).OfType<MovieConfiguration>()];

        await mDoc.ForceRefreshBeforeRescanAsync(shows, movies, unattended, WindowState == FormWindowState.Minimized, this, cts);
        await UiScanAsync(shows, movies, unattended, TVSettings.ScanType.Incremental, MediaConfiguration.MediaType.both);
    }

    internal async Task ForceMovieRefreshAsync(IEnumerable<MovieConfiguration>? sis, bool unattended)
    {
        var downloadCancellationToken = new CancellationTokenSource();
        _shutdownManager.TrackCancellationToken(downloadCancellationToken);
        IEnumerable<MovieConfiguration>? movieConfigurations = sis?.ToList();
        await mDoc.ForceRefreshMoviesAsync(movieConfigurations, unattended, WindowState == FormWindowState.Minimized, this, downloadCancellationToken);
        FillMyMovies(movieConfigurations?.FirstOrDefault());
        await FillMovieGuideHtmlAsync();
        await RefreshWTWAsync(false, unattended, downloadCancellationToken.Token);
    }

    private async Task UpdateImagesAsync(IReadOnlyCollection<ShowConfiguration>? sis)
    {
        if (sis == null)
        {
            return;
        }
        var scanCancellationToken = new CancellationTokenSource();
        _shutdownManager.TrackCancellationToken(scanCancellationToken);
        await mDoc.UpdateShowImagesScanAsync(sis, scanCancellationToken);

        tabMainUITabs.SelectTab(tbScanResults);
        FillActionList();
    }

    private async Task UpdateImagesAsync(IReadOnlyCollection<MovieConfiguration>? sis)
    {
        if (sis == null)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _shutdownManager.TrackCancellationToken(cts);
        await mDoc.UpdateMovieImagesScanAsync(sis, cts);

        tabMainUITabs.SelectTab(tbScanResults);
        FillActionList();
    }

    private async void bnMyShowsRefresh_Click(object? sender, EventArgs? e)
    {
        if (ModifierKeys == Keys.Control)
        {
            // nuke currently selected show to force getting it fresh
            TreeNode? n = MyShowTree.SelectedNode;
            ShowConfiguration? si = TreeNodeToShowItem(n);
            if (si != null)
            {
                await ForceRefreshAsync(si, false);
            }
        }
        else
        {
            await ForceRefreshAsync(false);
        }
    }

    private async void MyShowTree_AfterSelect(object sender, TreeViewEventArgs e)
    {
        await FillEpGuideHtmlAsync(e.Node);
        UpdateMyShowsButtonStatus();
    }

    private async void MyMoviesTree_AfterSelect(object sender, TreeViewEventArgs e)
    {
        await FillMovieGuideHtml(TreeNodeToMovieItem(e.Node));
        UpdateMyMoviesButtonStatus();
    }

    private void UpdateMyMoviesButtonStatus()
    {
        bool movieSelected = movieTree.SelectedNode != null;
        btnEditMovie.Enabled = movieSelected;
        btnMovieDelete.Enabled = movieSelected;
        tsbMyMoviesContextMenu.Enabled = movieSelected;
    }

    private async Task FillMovieGuideHtml(MovieConfiguration? si)
    {
        if (tabMainUITabs.SelectedTab != tbMyMovies)
        {
            return;
        }

        if (si is null)
        {
            ClearMovieInfoWindows();
            return;
        }

        if (si.CachedData is null)
        {
            ClearMovieInfoWindows("Not downloaded, or not available");
            return;
        }

        if (TVSettings.Instance.OfflineMode || TVSettings.Instance.ShowBasicShowDetails)
        {
            chrMovieInformation.SetSimpleHtmlBody(si.GetMovieHtmlOverviewOffline());
            chrMovieImages.SetSimpleHtmlBody(si.GetMovieImagesHtmlOverview());
            chrMovieTrailer.SetSimpleHtmlBody("Not available offline");
            return;
        }

        chrMovieImages.SetHtmlBody(si.GetMovieImagesOverview());
        chrMovieInformation.SetHtmlBody(await si.GetMovieHtmlOverviewAsync(false));

        if (si.CachedMovie?.TrailerUrl?.HasValue() ?? false)
        {
            // ReSharper disable once AssignNullToNotNullAttribute
            chrMovieTrailer.SetHtmlEmbed(ShowHtmlHelper.YoutubeTrailer(si.CachedMovie));
        }
        else
        {
            chrMovieTrailer.SetSimpleHtmlBody("Not available for this Movie");
        }

        await UpdateMovieHTML(si);
    }

    private async Task UpdateMovieHTML(MovieConfiguration si)
    {
        try
        {
            string html = await si.GetMovieHtmlOverviewAsync(true);

            if (UiHasContextFor(si))
            {
                chrMovieInformation.SetHtmlBody(html);
            }
        }
        catch (Exception exception)
        {
            Logger.Error(exception, $"Error Occurred Creating Movie Summary for {si?.ShowName}");
        }
    }

    private async void MyMoviesTree_MouseClick(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right)
        {
            return;
        }

        movieTree.SelectedNode = movieTree.GetNodeAt(e.X, e.Y);

        Point pt = movieTree.PointToScreen(new Point(e.X, e.Y));
        TreeNode? n = movieTree.SelectedNode;

        if (n is null)
        {
            return;
        }

        MovieConfiguration? si = TreeNodeToMovieItem(n);
        if (si != null)
        {
            await RightClickOnMyMoviesAsync(si, pt, new CancellationTokenSource());
        }
    }

    private void UpdateMyShowsButtonStatus()
    {
        bool showSelected = MyShowTree.SelectedNode != null;
        btnEditShow.Enabled = showSelected;
        btnRemoveShow.Enabled = showSelected;
        tsbMyShowsContextMenu.Enabled = showSelected;
    }

    private async void MyShowTree_MouseClick(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right)
        {
            return;
        }

        MyShowTree.SelectedNode = MyShowTree.GetNodeAt(e.X, e.Y);

        Point pt = MyShowTree.PointToScreen(new Point(e.X, e.Y));
        TreeNode? n = MyShowTree.SelectedNode;

        if (n is null)
        {
            return;
        }

        ShowConfiguration? si = TreeNodeToShowItem(n);
        ProcessedSeason? seas = TreeNodeToSeason(n);

        if (seas != null)
        {
            await RightClickOnMyShowsAsync(seas, pt);
        }
        else if (si != null)
        {
            await RightClickOnMyShowsAsync(si, pt);
        }
    }

    private void quickstartGuideToolStripMenuItem_Click(object sender, EventArgs e) => ShowQuickStartGuide();

    private ProcessedSeason? CurrentlySelectedSeason()
    {
        ProcessedSeason? currentSeas = TreeNodeToSeason(MyShowTree.SelectedNode);
        if (currentSeas != null)
        {
            return currentSeas;
        }

        ShowConfiguration? currentShow = TreeNodeToShowItem(MyShowTree.SelectedNode);
        if (currentShow != null)
        {
            foreach (KeyValuePair<int, ProcessedSeason> s in currentShow.AppropriateSeasons())
            {
                //Find first season we can
                return s.Value;
            }
        }

        return mDoc.TvLibrary.GetSortedShows().SelectMany(si => si.AppropriateSeasons().Values).FirstOrDefault();
    }

    private List<ProcessedEpisode>? CurrentlySelectedPel()
    {
        ShowConfiguration? currentShow = TreeNodeToShowItem(MyShowTree.SelectedNode);

        if (currentShow != null)
        {
            ProcessedSeason? currentSeas = TreeNodeToSeason(MyShowTree.SelectedNode);
            int snum = currentSeas?.SeasonNumber ?? 1;

            List<ProcessedEpisode>? returnValue = currentShow.EpisodesForSeason(snum);
            if (returnValue != null && returnValue.Count > 0)
            {
                return returnValue;
            }

            returnValue = currentShow.GetRandomSeasonEpisodes();
            if (returnValue != null && returnValue.Count > 0)
            {
                return returnValue;
            }
        }

        return mDoc.TvLibrary.GetRandomSeasonEpisodes();
    }

    private void filenameTemplateEditorToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("Filename Templates are open");
        CustomEpisodeName cn = new(TVSettings.Instance.NamingStyle.StyleString);
        CustomNameDesigner cne = new(CurrentlySelectedPel(), cn);
        DialogResult dr = cne.ShowDialog(this);
        if (dr == DialogResult.OK)
        {
            TVSettings.Instance.NamingStyle = cn;
            mDoc.SetDirty();
        }
        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    private void searchEnginesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        List<ProcessedEpisode>? pel = CurrentlySelectedPel();

        AddEditSearchEngine aese = new(TVDoc.GetSearchers(),
            pel is { Count: > 0 } ? pel[0] : null);

        MoreBusy();
        var token = mDoc.PreventAutoScan("Search Engines are open");

        DialogResult dr = aese.ShowDialog(this);
        if (dr == DialogResult.OK)
        {
            mDoc.SetDirty();
            UpdateSearchButtons();
        }

        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    private async void filenameProcessorsToolStripMenuItem_Click(object sender, EventArgs e)
    {
        ShowConfiguration? currentShow = TreeNodeToShowItem(MyShowTree.SelectedNode);
        string theFolder = await GetFolderForShowAsync(currentShow);

        if (string.IsNullOrWhiteSpace(theFolder) && TVSettings.Instance.DownloadFolders.IsAny())
        {
            theFolder = TVSettings.Instance.DownloadFolders.First();
        }

        MoreBusy();
        var token = mDoc.PreventAutoScan("Filename Processors are open");

        AddEditSeasEpFinders d = new(TVSettings.Instance.FNPRegexs, mDoc.TvLibrary.GetSortedShows(), currentShow, theFolder);

        DialogResult dr = d.ShowDialog(this);
        if (dr == DialogResult.OK)
        {
            mDoc.SetDirty();
            TVSettings.Instance.FNPRegexs = d.OutputRegularExpressions;
        }

        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    private async static Task<string> GetFolderForShowAsync(MediaConfiguration? currentShow)
    {
        if (currentShow is null)
        {
            return string.Empty;
        }

        Dictionary<int, List<string>> folders = await currentShow.AllExistngFolderLocationsAsync();
        foreach (string folder in folders
            .Values
            .SelectMany(list => list)
            .Where(folder => !string.IsNullOrEmpty(folder) && Directory.Exists(folder)))
        {
            return folder;
        }

        return string.Empty;
    }

    private void actorsToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("Actors Grid is open");
        new ActorsGrid(mDoc).ShowDialog(this);

        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    private async void quickTimer_Tick(object sender, EventArgs e)
    {
        quickTimer.Stop();
        await ProcessArgsAsync(mDoc.Args);
    }

    private async void UI_KeyDown(object sender, KeyEventArgs e)
    {
        if (!e.Control)
        {
            return;
        }

        switch (e.KeyCode)
        {
            case Keys.F:
                await UiScanAsync(null, null, false, TVSettings.ScanType.Full, MediaConfiguration.MediaType.both);
                e.Handled = true;
                break;
            case Keys.Q:
                await UiScanAsync(null, null, false, TVSettings.ScanType.Quick, MediaConfiguration.MediaType.both);
                e.Handled = true;
                break;
            case Keys.R:
                await UiScanAsync(null, null, false, TVSettings.ScanType.Recent, MediaConfiguration.MediaType.both);
                e.Handled = true;
                break;
            case Keys.D:
                await ActionActionAsync(true, false, false, CancellationToken.None);
                e.Handled = true;
                break;
        }

        MoveToTab(e);
    }

    private void MoveToTab(KeyEventArgs e)
    {
        int? t = GetIndex(e.KeyCode);

        if (t.HasValue && t.Value < tabMainUITabs.TabCount)
        {
            tabMainUITabs.SelectedIndex = t.Value;
            e.Handled = true;
        }
    }

    private static int? GetIndex(Keys e)
    {
        // ReSharper disable once SwitchStatementMissingSomeCases
        return e switch
        {
            Keys.D1 => 0,
            Keys.D2 => 1,
            Keys.D3 => 2,
            Keys.D4 => 3,
            Keys.D5 => 4,
            Keys.D6 => 5,
            Keys.D7 => 6,
            Keys.D8 => 7,
            Keys.D9 => 8,
            Keys.D0 => 9,
            _ => null
        };
    }

    private async Task UiScanAsync(List<ShowConfiguration>? shows, List<MovieConfiguration>? movies, bool unattended, TVSettings.ScanType st, MediaConfiguration.MediaType media)
    {
        MoreBusy();

        bool hidden = WindowState == FormWindowState.Minimized;

        CancellationTokenSource scanCancellationToken = new();
        _shutdownManager.TrackCancellationToken(scanCancellationToken);

        TVDoc.ScanSettings scanSettings = new(shows ?? [], movies ?? [], unattended, hidden, st, media, this, scanCancellationToken.Token);
        mDoc.SetScanSettings(scanSettings);

        SetupScanUi(hidden, scanCancellationToken);

        UiHelpers.SetProgressStateNormal(Handle);
        Task scan = mDoc.ScanAsync(scanSettings, scanProgDlg, scanCancellationToken);
        _shutdownManager.TrackTask(scan);

        scanProgDlg?.Show(this);
        scanProgDlg?.Left = this.Left + 100;
        scanProgDlg?.Top = this.Top + 250;

        await scan;

        scanProgDlg?.Close();

        if (!IsDisposed)
        {
            UiHelpers.SetProgressStateNone(Handle);
        }
        await AskUserAboutShowProblemsAsync(scanSettings.Unattended, scanCancellationToken);

        LessBusy();

        if (!IsDisposed)
        {
            await FillMyShowsAsync(true); // scanning can download more info to be displayed in my shows
            FillMyMovies();
            FillActionList();
            UiHelpers.SetProgressStateNone(Handle);
        }
        offlineOperationToolStripMenuItem.Checked = TVSettings.Instance.OfflineMode;
        InformUserOffline();
    }

    private ScanProgress? SetupScanUi(bool hidden, CancellationTokenSource cancellationTokenSource)
    {
        if (!mDoc.Args.Hide && Environment.UserInteractive)
        {
            scanProgDlg = new ScanProgress(this,
                TVSettings.Instance.DoBulkAddInScan,
                TVSettings.Instance.RenameCheck || TVSettings.Instance.MissingCheck,
                TVSettings.Instance.RemoveDownloadDirectoriesFiles || TVSettings.Instance.RemoveDownloadDirectoriesFilesMatchMovies || TVSettings.Instance.ReplaceWithBetterQuality || TVSettings.Instance.ReplaceMoviesWithBetterQuality,
                mDoc.HasActiveLocalFinders,
                mDoc.HasActiveDownloadFinders,
                mDoc.HasActiveSearchFinders,
                cancellationTokenSource
            );

            if (hidden)
            {
                scanProgDlg.WindowState = FormWindowState.Minimized;
            }
        }
        else
        {
            scanProgDlg = null;
        }
        return scanProgDlg;
    }

    private async Task AskUserAboutShowProblemsAsync(bool unattended, CancellationTokenSource cts)
    {
        if (unattended)
        {
            return;
        }

        if (mDoc.ShowProblems.IsAny())
        {
            string message = mDoc.ShowProblems.Count() > 1
                ? $"Shows with Id {mDoc.ShowProblems.Select(exception => exception.Media.ToString()).ToCsv()} are not found on TVDB, TMDB and TVMaze. Please update them"
                : $"Show with {mDoc.ShowProblems.First().ShowIdProvider.PrettyPrint()} Id {mDoc.ShowProblems.First().Media.IdFor(mDoc.ShowProblems.First().Media.Provider)} is not found on {(mDoc.ShowProblems.First().ErrorProvider.PrettyPrint())}. Please Update";

            DialogResult result = ThemeableMessageBox.Show(message, "Series/Show No Longer Found", MessageBoxButtons.OKCancel,
                MessageBoxIcon.Error);

            if (result == DialogResult.Cancel)
            {
                return;
            }

            foreach (MediaNotFoundException problem in mDoc.ShowProblems)
            {
                if (mDoc.ShowProblems.Count() > 1)
                {
                    ThemeableMessageBox.Show(problem.Message, "Issue With Series Setup", MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }

                {
                    ShowConfiguration? problemShow = mDoc.TvLibrary.GetShowItem(problem.Media);
                    if (problemShow != null)
                    {
                        await EditShowAsync(problemShow, cts);
                    }
                }
            }
        }

        if (mDoc.MovieProblems.IsAny())
        {
            string message = mDoc.MovieProblems.Count() > 1
                ? $"Movies with Id {string.Join(",", mDoc.MovieProblems.Select(exception => exception.Media.ToString()))} are not found on TVDB, TMDB and TVMaze. Please update them"
                : $"Movie with {(mDoc.MovieProblems.First().ShowIdProvider.PrettyPrint())} Id {mDoc.MovieProblems.First().Media} is not found on {(mDoc.MovieProblems.First().ErrorProvider.PrettyPrint())}. Please Update";

            DialogResult result = ThemeableMessageBox.Show(message, "Movie No Longer Found", MessageBoxButtons.OKCancel,
                MessageBoxIcon.Error);

            if (result == DialogResult.Cancel)
            {
                return;
            }

            foreach (MediaNotFoundException problem in mDoc.MovieProblems)
            {
                if (mDoc.MovieProblems.Count() > 1)
                {
                    ThemeableMessageBox.Show(problem.Message, "Issue With Movie Setup", MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }

                MovieConfiguration? problemMovie = mDoc.FilmLibrary.GetMovie(problem.Media);
                if (problemMovie != null)
                {
                    await EditMovieAsync(problemMovie, cts);
                }
            }
        }

        mDoc.ClearCacheUpdateProblems();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "<Pending>")]
    private static object ActionImageGetter(object rowObject)
    {
        Item s = (Item)rowObject;
        return s.IconNumber;
    }

    public void FillActionList()
    {
        if (olvAction.IsDisposed)
        {
            return;
        }

        actionsListBeingUpdated = true;

        byte[] oldState = olvAction.SaveState();
        olvAction.BeginUpdate();
        Logger.Info("UI: Updating Actions: Adding Data");
        olvAction.SetObjects(mDoc.TheActionList, true);
        Logger.Info("UI: Updating Actions: Rebuilding Columns");
        olvAction.RebuildColumns();
        Logger.Info("UI: Updating Actions: Restoring State");
        olvAction.RestoreState(oldState);
        olvAction.EndUpdate();
        Logger.Info("UI: Updating Actions: Updating CheckBoxes after action list update");

        actionsListBeingUpdated = false;

        Logger.Info("UI: Update Action Checkboxes");
        UpdateActionCheckboxes();
    }

    private static string HeaderName(string name, int number) => $"{name} ({PrettyPrint(number)})";

    private static string PrettyPrint(int number) => number + " " + number.ItemItems();

    private static string HeaderName(string name, int number, long filesize) => $"{name} ({PrettyPrint(number)}, {filesize.GBMB(1)})";

    private async void bnActionAction_Click(object sender, EventArgs e) => await ActionActionAsync(true, false, false, CancellationToken.None);

    private async Task ActionActionAsync(bool checkedNotSelected, bool unattended, bool doAll, CancellationToken token)
    {
        var actionCancellationToken = new CancellationTokenSource();
        _shutdownManager.TrackCancellationToken(actionCancellationToken);
        if (ActionTask != null && !ActionTask.IsCompleted)
        {
            Logger.Warn("Can't do actions as they are already processing");
            return;
        }

        bool showUi = WindowState != FormWindowState.Minimized && !mDoc.Args.Hide && Visible && Environment.UserInteractive;
        // If not /hide, show CopyMoveProgress dialog
        if (showUi)
        {
            CopyMoveProgress cmp = doAll
                ? new CopyMoveProgress(mDoc, actionCancellationToken.Cancel)
                : new CopyMoveProgress(mDoc, GetSelectedItemsToScan(checkedNotSelected), actionCancellationToken.Cancel);
            ShowChild(cmp);
        }

        ActionTask = doAll
            ? mDoc.DoAllActionsAsync(actionCancellationToken)
            : mDoc.DoSelectedActionsAsync(GetSelectedItemsToScan(checkedNotSelected), actionCancellationToken);

        _shutdownManager.TrackTask(ActionTask);
        await ActionTask;

        FillActionList();
        await RefreshWTWAsync(false, unattended, token);

        ItemList GetSelectedItemsToScan(bool checkedNotSelected)
        {
            return checkedNotSelected ? GetCheckedItems() : GetSelectedItems();
        }
    }

    private async Task RevertAsync(CancellationToken token)
    {
        foreach (Item item in GetSelectedItems())
        {
            mDoc.RevertAction(item);
        }

        FillActionList();
        await RefreshWTWAsync(false, false, token);
    }
    private void RevertSeasons()
    {
        foreach (Item item in GetSelectedItems())
        {
            mDoc.RevertSeasonAction(item);
        }

        FillActionList();
    }
    private async void folderMonitorToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("Bulk add TV Shows is open");

        BulkAddSeriesManager bam = new(mDoc);
        BulkAddShow fm = new(mDoc, bam, this);
        fm.ShowDialog(this);
        await FillMyShowsAsync(true);

        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    private async void lvAction_MouseClick(object sender, MouseEventArgs e)
    {
        Point pt = ((ListView)sender).PointToScreen(new Point(e.X, e.Y));

        if (e.Button != MouseButtons.Right)
        {
            return;
        }
        await GenerateActionshowRightClickMenuAsync(pt);
    }
    private async Task GenerateActionshowRightClickMenuAsync(Point pt)
    {
        ItemList lvr = GetSelectedItems();

        Item? action = olvAction.FocusedObject as Item;

        if (lvr.Count == 0)
        {
            return; // nothing selected
        }

        showRightClickMenu.Items.Clear();

        ShowConfiguration? si = null;
        ProcessedSeason? seas = null;
        ProcessedEpisode? episode = null;
        MovieConfiguration? movie = null;

        if (lvr.Count == 1)
        {
            if (action?.Episode != null)
            {
                switchToWhenOpenMyShows = action.Episode;
                episode = action.Episode;
                seas = episode.AppropriateProcessedSeason;
                si = action.Episode.Show;
            }
            else if (action is ShowSeasonMissing ssm)
            {
                si = ssm.Series;
            }
            else if (action?.Movie != null)
            {
                switchToWhenOpenMyMovies = action.Movie;
                movie = action.Movie;
            }
        }

        // Action related items
        if (lvr.Actions.IsAny()) // not just missing selected
        {
            showRightClickMenu.Add("Action Selected", async (_, _) => await ActionActionAsync(false, false, false, CancellationToken.None));
        }
        if (lvr.CopyMove.IsAny() || lvr.DownloadTorrents.IsAny() || lvr.Downloading.IsAny())
        {
            showRightClickMenu.AddSeparator();
            showRightClickMenu.Add("Revert to Missing", async (_, _) => await RevertAsync(CancellationToken.None));
        }

        if (lvr.MissingSeasons.HasAny())
        {
            showRightClickMenu.Add("Revert to Missing Episodes", (_, _) => RevertSeasons());
        }

        bool missingonly = lvr.Count == lvr.MissingEpisodes.Count + lvr.MissingMovies.Count;

        if (missingonly) // only missing items selected?
        {
            if (lvr.Count == 1) // only one selected
            {
                showRightClickMenu.Add("Browse For...", async (_, _) => await BrowseForMissingItemAysnc((ItemMissing)lvr.First()));
            }
            if (episode != null)
            {
                showRightClickMenu.AddSeparator();
                MenuSearchFor(episode);
            }
            if (movie != null)
            {
                showRightClickMenu.AddSeparator();
                MenuSearchFor(movie);
            }
        }

        if (si is not null)
        {
            showRightClickMenu.AddSeparator();
            MenuGuideAndTvdb(episode, si, seas);
        }

        if (missingonly) // only missing items selected?
        {
            showRightClickMenu.AddSeparator();
            showRightClickMenu.Add("Ignore Selected", (_, _) => IgnoreSelected());
        }

        if (episode != null || lvr.MissingSeasons.HasAny())
        {
            showRightClickMenu.Add("Ignore Entire Season", async (_, _) => await IgnoreSelectedSeasons(lvr));
            showRightClickMenu.Add("Force Refresh and Rescan Show", async (_, _) =>
            {
                var x = new CancellationTokenSource();
                _shutdownManager.TrackCancellationToken(x);
                await ForceRefreshAndRescanShowsAsync(lvr, false, x);
            });
        }
        showRightClickMenu.Add("Remove Selected", (_, _) => ActionDeleteSelected());

        await MenuFoldersAsync(lvr, si, episode?.AppropriateProcessedSeason, episode);

        showRightClickMenu.Show(pt);
    }

    private void MenuSearchFor(ProcessedEpisode ep)
    {
        ToolStripMenuItem tsi = new("Search");
        tsi.Click += (_, _) => TVDoc.SearchForEpisode(ep);

        foreach (SearchEngine se in TVDoc.GetSearchers())
        {
            if (se.Name.HasValue())
            {
                tsi.DropDownItems.Add(se.Name, (_, _) => TVDoc.SearchForEpisode(se, ep));
            }
        }

        if (TVSettings.Instance.SearchJackett || TVSettings.Instance.SearchJackettButton)
        {
            if (TVDoc.GetSearchers().IsAny())
            {
                tsi.DropDownItems.Add(new ToolStripSeparator());
            }
            tsi.DropDownItems.Add("Jackett Search", (_, _) => JackettFinder.SearchForEpisode(ep));
        }

        showRightClickMenu.Items.Add(tsi);
    }

    private void MenuSearchFor(MovieConfiguration ep)
    {
        ToolStripMenuItem tsi = new("Search");
        tsi.Click += (_, _) => TVDoc.SearchForMovie(ep);

        foreach (SearchEngine se in TVDoc.GetMovieSearchers().Where(se => se.Name.HasValue()))
        {
            tsi.DropDownItems.Add(se.Name, (_, _) => TVDoc.SearchForMovie(se, ep));
        }

        if (TVSettings.Instance.SearchJackett || TVSettings.Instance.SearchJackettButton)
        {
            if (TVDoc.GetMovieSearchers().IsAny())
            {
                tsi.DropDownItems.Add(new ToolStripSeparator());
            }
            tsi.DropDownItems.Add("Jackett Search", (_, _) => JackettFinder.SearchForMovie(ep));
        }

        showRightClickMenu.Items.Add(tsi);
    }

    private void lvAction_SelectedIndexChanged(object sender, EventArgs e)
    {
        UpdateSearchButtons();

        ItemList lvr = GetSelectedItems();

        if (lvr.Count == 0)
        {
            // disable everything
            btnActionBTSearch.Enabled = false;
            tbActionJackettSearch.Enabled = false;
            return;
        }

        bool anyMissing = lvr.Missing.IsAny();
        btnActionBTSearch.Enabled = anyMissing;
        tbActionJackettSearch.Enabled = anyMissing;

        showRightClickMenu.Items.Clear();
    }

    private void ActionDeleteSelected()
    {
        ItemList toRemove = GetSelectedItems();
        mDoc.TheActionList.Remove(toRemove);

        actionsListBeingUpdated = true;
        Logger.Info("UI: Removing actions");

        olvAction.RemoveObjects(toRemove.ToList());

        Logger.Info("UI: Removed actions");
        actionsListBeingUpdated = false;

        UpdateActionCheckboxes();
    }

    private void lvAction_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Delete)
        {
            ActionDeleteSelected();
        }
    }

    private void cbActionIgnore_Click(object sender, EventArgs e) => IgnoreSelected();

    private void UpdateActionCheckboxes()
    {
        if (actionsListBeingUpdated)
        {
            return;
        }

        ItemList all = mDoc.TheActionList;
        List<Item> chk = mDoc.TheActionList.Checked;

        SetCheckbox(mcbRename, all.Where(IsRenameAction), chk.Where(IsRenameAction));
        SetCheckbox(mcbCopyMove, all.Where(IsCopyMoveAction), chk.Where(IsCopyMoveAction));
        SetCheckbox(mcbDeleteFiles, all.OfType<ActionDelete>(), chk.OfType<ActionDelete>());
        SetCheckbox(mcbSaveImages, all.OfType<ActionDownloadImage>(), chk.OfType<ActionDownloadImage>());
        SetCheckbox(mcbWriteMetadata, all.OfType<ActionWriteMetadata>(), chk.OfType<ActionWriteMetadata>());
        SetCheckbox(mcbModifyMetadata, all.OfType<ActionFileMetaData>(), chk.OfType<ActionFileMetaData>());
        SetCheckbox(mcbDownload, all.TorrentActions, chk.Where(item => item is ActionTRemove || item is ActionTDownload));

        SetCheckbox(mcbAll, all.Actions, chk.OfType<Action>());
    }

    private static bool IsCopyMoveAction(Item i) =>
        (i is ActionCopyMoveRename a && a.Operation != ActionCopyMoveRename.Op.rename)
        || i is ActionMoveRenameDirectory;

    private static bool IsRenameAction(Item a) => a is ActionCopyMoveRename { Operation: ActionCopyMoveRename.Op.rename };

    private static void SetCheckbox(ToolStripMenuItem box, IEnumerable<Item> all, IEnumerable<Item> chk)
    {
        IEnumerable<Item> enumerable = [.. chk];
        IEnumerable<Item> btn = all as Item[] ?? [.. all];
        if (!enumerable.IsAny())
        {
            box.CheckState = CheckState.Unchecked;
        }
        else
        {
            box.CheckState = enumerable.Count() == btn.Count()
                ? CheckState.Checked
                : CheckState.Indeterminate;
        }

        box.Enabled = btn.IsAny();
    }

    private async void bnActionOptions_Click(object sender, EventArgs e) => await DoPrefs(true);

    private void lvAction_MouseDoubleClick(object sender, MouseEventArgs e)
    {
        // double-click on an item will search for missing, do nothing (for now) for anything else
        foreach (Item i in GetSelectedItems())
        {
            if (i is ItemMissing miss)
            {
                if (miss.Episode != null)
                {
                    TVDoc.SearchForEpisode(miss.Episode);
                }
                if (miss.Movie != null)
                {
                    TVDoc.SearchForMovie(miss.Movie);
                }
            }
            else
            {
                olvAction.ToggleCheckObject(i);
            }
        }
    }

    private void bnActionBTSearch_Click(object sender, EventArgs e)
    {
        foreach (Item i in GetSelectedItems())
        {
            if (i.Episode != null)
            {
                TVDoc.SearchForEpisode(i.Episode);
            }
            if (i.Movie != null)
            {
                TVDoc.SearchForMovie(i.Movie);
            }
        }
    }

    private void bnRemoveSel_Click(object sender, EventArgs e) => ActionDeleteSelected();

    private void IgnoreSelected()
    {
        bool added = false;
        ItemList ignoreActions = GetSelectedItems();
        foreach (Item action in ignoreActions)
        {
            IgnoreItem? ii = action.Ignore;
            if (ii != null)
            {
                TVSettings.Instance.Ignore.Add(ii);
                added = true;
            }
        }

        if (added)
        {
            mDoc.SetDirty();
            mDoc.RemoveIgnored();

            actionsListBeingUpdated = true;
            olvAction.RemoveObjects(ignoreActions.ToList());
            actionsListBeingUpdated = false;

            UpdateActionCheckboxes();
        }
    }

    private void ignoreListToolStripMenuItem_Click(object sender, EventArgs e)
    {
        IgnoreEdit ie = new(mDoc, string.Empty);
        ie.ShowDialog(this);
    }

    private async void showSummaryToolStripMenuItem_Click(object sender, EventArgs e)
    {
        ShowSummary f = new(mDoc, this);
        Task x = f.StartScanAsync();
        f.Show(this);
        await x;
    }

    private void lvAction_ItemChecked(object sender, ItemCheckedEventArgs e) => UpdateActionCheckboxes();

    private async void btnFilter_Click(object sender, EventArgs e)
    {
        Filters filters = new(mDoc);
        if (UiHelpers.ShowDialogAndOk(filters, this))
        {
            await FillMyShowsAsync(true);
        }
    }

    private async void filterTextBox_TextChanged(object sender, EventArgs e) => await FillMyShowsAsync(true);

    private void filterMoviesTextBox_TextChanged(object sender, EventArgs e) => FillMyMovies();

    private void filterTextBox_SizeChanged(object sender, EventArgs e)
    {
        TextBoxSizeChanged(filterTextBox);
    }

    private void filterMoviesTextBox_SizeChanged(object sender, EventArgs e)
    {
        TextBoxSizeChanged(filterMoviesTextbox);
    }

    private static void TextBoxSizeChanged(TextBox tb)
    {
        // MAH: move the "Clear" button in the Filter Text Box
        if (tb.Controls.ContainsKey("Clear"))
        {
            Control? filterButton = tb.Controls["Clear"];
            int clientSizeHeight = (tb.ClientSize.Height - 16) / 2;

            if (filterButton is null) return;

            filterButton.Location = new Point(tb.ClientSize.Width - filterButton.Width, clientSizeHeight + 1);

            UiHelpers.StopTextDisappearing(tb, filterButton);
        }
    }

    private void visitSupportForumToolStripMenuItem_Click(object sender, EventArgs e)
        => "https://groups.google.com/forum/#!forum/tvrename".OpenUrlInBrowser();

    private async void checkForNewVersionToolStripMenuItem_Click(object sender, EventArgs e)
    {
        ServerRelease? result = await CheckForUpdates(CancellationToken.None).ConfigureAwait(false);
        this.SafeInvoke(async ()
            => await NotifyUpdatesAsync(result, true, false), true);
    }

    private async Task NotifyUpdatesAsync(ServerRelease? update, bool manuallyTriggered, bool inSilentMode)
    {
        btnUpdateAvailable.Visible = update is not null;

        if (update is null)
        {
            if (manuallyTriggered)
            {
                ThemeableMessageBox.Show(@"There is no update available please try again later.", @"No update available",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return;
        }

        Logger.Warn(update.LogMessage());

        if (inSilentMode || Helpers.InDebug() || !Environment.UserInteractive)
        {
            return;
        }

        if (TVSettings.Instance.SuppressUpdateAvailablePopup && !manuallyTriggered)
        {
            return;
        }

        UpdateNotification unForm = new(update);
        var updateMarkup = unForm.UpdateMarkup();

        if (IsDisposed || !IsHandleCreated)
        {
            Logger.Warn("Could not tell the user about the new update as the UI has closed");
            return;
        }
        unForm.ShowDialog(this);
        if (unForm.DialogResult != DialogResult.Abort)
        {
            await updateMarkup;
            return;
        }

        //User has decided to download and quit
        Logger.Info("Downloading New Release and Quiting");

        //We need to quit!
        Close();
        await updateMarkup;
    }

    private async void duplicateFinderLOGToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MergedEpisodeFinder form = new(mDoc, this);
        var x = form.StartScanAsync();

        form.ShowDialog(this);
        await x;
    }

    private async void btnUpdateAvailable_Click(object sender, EventArgs e)
    {
        btnUpdateAvailable.Visible = false;
        ServerRelease? result = await CheckForUpdates(CancellationToken.None).ConfigureAwait(false);
        this.SafeInvoke(async ()
            => await NotifyUpdatesAsync(result, true, false), true);
    }

    private async void tmrPeriodicScan_Tick(object sender, EventArgs e) => await RunAutoScanAsync("Periodic Scan", CancellationToken.None);

    private async Task RunAutoScanAsync(string scanType, CancellationToken token)
    {
        //We only wish to do a scan now if we are not already undertaking one
        if (mDoc.AutoScanCanRun())
        {
            Logger.Info("*******************************");
            Logger.Info(scanType + " fired");
            await UiScanAsync(null, null, true, TVSettings.Instance.MonitoredFoldersScanType, MediaConfiguration.MediaType.both);
            await ActionActionAsync(true, true, false, token);
            Logger.Info(scanType + " complete");
        }
        else
        {
            Logger.Info(scanType + " cancelled as the system is already busy");
        }
    }

    private void timezoneInconsistencyLOGToolStripMenuItem_Click(object sender, EventArgs e)
    {
        //Show Log Pane
        logToolStripMenuItem_Click(sender, e);

        TaskHelper.Run(() =>
        {
            TimeZoneTracker results = new();
            foreach (ShowConfiguration si in mDoc.TvLibrary.GetSortedShows())
            {
                CachedSeriesInfo? ser = si.CachedShow;
                if (ser != null)
                {
                    results.Add(ser.Networks.FirstOrDefault() ?? string.Empty, si.ShowTimeZone, si.ShowName);
                }
            }
            Logger.Info(results.PrintVersion());
        }, "Timezone Check");
    }

    private class TimeZoneTracker : Dictionary<string, Dictionary<string, List<string>>>
    {
        internal void Add(string network, string timezone, string show)
        {
            Dictionary<string, List<string>> snet = GetNetwork(network);
            List<string> snettz = GetTimezone(timezone, snet);
            snettz.Add(show);
        }

        private static List<string> GetTimezone(string timezone, Dictionary<string, List<string>> snet)
        {
            if (!snet.TryGetValue(timezone, out List<string>? value))
            {
                value = [];
                snet.Add(timezone, value);
            }

            return value;
        }

        private Dictionary<string, List<string>> GetNetwork(string network)
        {
            if (!ContainsKey(network))
            {
                Add(network, []);
            }

            Dictionary<string, List<string>> snet = this[network];
            return snet;
        }

        internal string PrintVersion()
        {
            StringBuilder sb = new();
            sb.AppendLine("***********************************");
            sb.AppendLine("****Timezone Comparison       *****");
            sb.AppendLine("***********************************");
            foreach (KeyValuePair<string, Dictionary<string, List<string>>> kvp in this)
            {
                foreach (KeyValuePair<string, List<string>> kvp2 in kvp.Value)
                {
                    sb.AppendLine($"{kvp.Key,-30}{kvp2.Key,-30}{kvp2.Value.ToCsv()}");
                }
            }

            return sb.ToString();
        }
    }

    private async void exportToolStripMenuItem_Click(object sender, EventArgs e)
    {
        await mDoc.RunExportersAsync();
    }

    private void logToolStripMenuItem_Click(object sender, EventArgs e)
    {
        LogViewer form = new();
        form.Show();
    }

    private async void episodeFileQualitySummaryLogToolStripMenuItem_Click(object sender, EventArgs e)
    {
        //Show Log Pane
        logToolStripMenuItem_Click(sender, e);

        await Beta.LogShowEpisodeSizesAsync(mDoc);
    }

    private void aboutToolStripMenuItem_Click(object sender, EventArgs e)
    {
        LicenceInfoForm form = new();
        form.ShowDialog(this);
    }

    private void QuickRenameToolStripMenuItem_Click(object sender, EventArgs e)
    {
        QuickRename form = new(mDoc, this);
        form.Show();
    }

    public void FocusOnScanResults()
    {
        tabMainUITabs.SelectedTab = tbScanResults;
    }

    private async void AccuracyCheckLogToolStripMenuItem_Click(object sender, EventArgs e)
    {
        //Show Log Pane
        logToolStripMenuItem_Click(sender, e);

        await UITVDBAccuracyCheck(false);
    }

    private void ToolStripButton5_Click(object sender, EventArgs e)
    {
        splitContainer1.Panel2Collapsed = !splitContainer1.Panel2Collapsed;
        btnHideHTMLPanel.Image = splitContainer1.Panel2Collapsed ? Resources.FillRight : Resources.FillLeft;
    }

    private void BtnMyShowsCollapse_Click(object sender, EventArgs e)
    {
        MyShowTree.BeginUpdate();
        treeExpandCollapseToggle = !treeExpandCollapseToggle;
        if (treeExpandCollapseToggle)
        {
            MyShowTree.CollapseAll();
        }
        else
        {
            MyShowTree.ExpandAll();
        }

        MyShowTree.SelectedNode?.EnsureVisible();

        MyShowTree.EndUpdate();
    }

    private void FullToolStripMenuItem_Click(object sender, EventArgs e)
    {
        SetScan(TVSettings.ScanType.Full);
    }

    private void SetScan(TVSettings.ScanType st)
    {
        btnScan.Text = st.PrettyPrint() + " Scan";
        mDoc.SetDefaultScanType(st);
    }

    private void RecentToolStripMenuItem_Click(object sender, EventArgs e)
    {
        SetScan(TVSettings.ScanType.Recent);
    }

    private void QuickToolStripMenuItem_Click(object sender, EventArgs e)
    {
        SetScan(TVSettings.ScanType.Quick);
    }

    private void BTSearch_DropDownOpening(object sender, EventArgs e)
    {
        ChooseSiteMenu((ToolStripSplitButton)sender);
    }

    private async void BtnSearch_ButtonClick(object? sender, EventArgs? e)
    {
        await UiScanAsync(null, null, false, TVSettings.Instance.UIScanType, MediaConfiguration.MediaType.both);
    }

    private void UpdateCheckboxGroup(ToolStripMenuItem menuItem, Func<Item, bool> isValid)
    {
        menuItem.CheckState = menuItem.CheckState switch
        {
            CheckState.Unchecked => CheckState.Checked,
            CheckState.Checked => CheckState.Unchecked,
            CheckState.Indeterminate => CheckState.Unchecked,
            _ => throw new ArgumentOutOfRangeException(nameof(menuItem), $"UpdateCheckboxGroup: menuItem has invalid CheckState {menuItem.CheckState}")
        };

        bool checkedStatus = menuItem.CheckState == CheckState.Checked;

        actionsListBeingUpdated = true;

        foreach (Item x in mDoc.TheActionList.Where(isValid))
        {
            x.CheckedItem = checkedStatus;
        }

        actionsListBeingUpdated = false;
        UpdateActionCheckboxes();
    }

    private void McbAll_Click(object sender, EventArgs e)
    {
        UpdateCheckboxGroup(mcbAll, item => item is Action);
    }

    private void McbRename_Click(object sender, EventArgs e)
    {
        UpdateCheckboxGroup(mcbRename, IsRenameAction);
    }

    private void McbCopyMove_Click(object sender, EventArgs e)
    {
        UpdateCheckboxGroup(mcbCopyMove, IsCopyMoveAction);
    }

    private void McbDeleteFiles_Click(object sender, EventArgs e)
    {
        UpdateCheckboxGroup(mcbDeleteFiles, i => i is ActionDelete);
    }

    private void McbSaveImages_Click(object sender, EventArgs e)
    {
        UpdateCheckboxGroup(mcbSaveImages, i => i is ActionDownloadImage);
    }

    private void McbDownload_Click(object sender, EventArgs e)
    {
        UpdateCheckboxGroup(mcbDownload, i => i is ActionTDownload || i is ActionTRemove);
    }

    private void McbWriteMetadata_Click(object sender, EventArgs e)
    {
        UpdateCheckboxGroup(mcbWriteMetadata, i => i is ActionWriteMetadata);
    }

    private void McbModifyMetadata_Click(object sender, EventArgs e)
    {
        UpdateCheckboxGroup(mcbModifyMetadata, i => i is ActionFileMetaData);
    }

    private void ThanksToolStripMenuItem_Click(object sender, EventArgs e)
    {
        ThanksForm form = new();
        form.ShowDialog(this);
    }

    private void TabControl1_DrawItem(object sender, DrawItemEventArgs e)
    {
        //Follow this advice https://docs.microsoft.com/en-us/dotnet/framework/winforms/controls/how-to-display-side-aligned-tabs-with-tabcontrol

        Graphics g = e.Graphics;

        TabControl? tabCtrl = sender as TabControl;

        using SolidBrush back = new(BackColor);
        g.FillRectangle(e.State == DrawItemState.Selected ? Brushes.White : back, e.Bounds);

        // Get the item from the collection.
        TabPage? tabPage = tabCtrl?.TabPages[e.Index];

        if (tabPage is null)
        {
            return;
        }

        // Get the real bounds for the tab rectangle.
        Rectangle? tabBounds = tabCtrl?.GetTabRect(e.Index);

        // Draw string. Center the text.
        using StringFormat stringFlags = new();

        stringFlags.Alignment = StringAlignment.Center;
        stringFlags.LineAlignment = StringAlignment.Center;
        const int INDENT = 15;

        //GetIcon
        if (tabCtrl?.ImageList?.Images[tabPage.ImageKey] is Bitmap bit && tabBounds != null)
        {
            ScaleBitmapLogicalToDevice(ref bit);

            // Images[] makes a new copy each time, so dispose of it
            using Bitmap icon = bit;

            float xIndent = (tabBounds.Value.Width - icon.Width) / 2.0f;
            float x = tabBounds.Value.X + xIndent;
            float y = tabBounds.Value.Y + INDENT;
            g.DrawImage(icon, x, y);

            Rectangle textarea = tabBounds.Value with { Y = tabBounds.Value.Y + INDENT + icon.Height, Height = tabBounds.Value.Height - (INDENT + icon.Height) };

            using SolidBrush fore = new(ForeColor);
            g.DrawString(tabPage.Text, tabPage.Font, fore, textarea, stringFlags);
        }
    }

    private bool UiHasContextFor(object context)
    {
        return context switch
        {
            //Check to see whether context is still valid
            MovieConfiguration when tabMainUITabs.SelectedTab != tbMyMovies => false,
            MovieConfiguration mc => TreeNodeToMovieItem(movieTree.SelectedNode) == mc,
            ShowConfiguration when tabMainUITabs.SelectedTab != tbMyShows => false,
            ShowConfiguration sc => TreeNodeToShowItem(MyShowTree.SelectedNode) == sc,
            ProcessedSeason when tabMainUITabs.SelectedTab != tbMyShows => false,
            ProcessedSeason season => TreeNodeToSeason(MyShowTree.SelectedNode) == season,
            _ => false
        };
    }

    private async Task UpdateScheduleAsync(CancellationToken token)
    {
        int dd = TVSettings.Instance.WTWRecentDays;
        recentEps = await mDoc.TvLibrary.GetRecentAndFutureEpsAsync(dd);


        if (lvWhenToWatch.IsDisposed)
        {
            return;
        }

        //try to maintain selections if we can
        List<ProcessedEpisode> selections = lvWhenToWatch.Selected();

        calendarBeingUpdated = true;
        lvWhenToWatch.BeginUpdate();

        lvWhenToWatch.SetObjects(recentEps, true);
        lvWhenToWatch.Refresh();

        calCalendar.BoldedDates = [.. recentEps.Select(ei => ei.GetAirDateDt()).OfType<DateTime>()];

        UpdateToolstripWTW();

        lvWhenToWatch.Sort();

        ProcessedSeason? currentSeas = TreeNodeToSeason(MyShowTree.SelectedNode);
        ShowConfiguration? currentShowConfiguration = TreeNodeToShowItem(MyShowTree.SelectedNode);

        if (currentSeas != null)
        {
            await SelectSeasonAsync(currentSeas);
        }
        else if (currentShowConfiguration != null)
        {
            await SelectShowAsync(currentShowConfiguration);
        }

        lvWhenToWatch.EndUpdate();
        calendarBeingUpdated = false;

        await UpdateIconsAsync(new DirFilesCache(), token);

        if (lvWhenToWatch.IsDisposed)
        {
            return;
        }

        FillScheduleGuide();
    }

    private async Task UpdateIconsAsync(DirFilesCache dfc, CancellationToken token)
    {
        //We use icons from https://icons8.com/icons/all--size-small in general as they are 16x16 in general

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = TVSettings.Instance.ParallelDownloads,
            CancellationToken = token
        };

        ThreadSafeCounter c = new();
        List<ProcessedEpisode> rowsToUpdate = [];

        if (lvWhenToWatch.IsDisposed)
        {
            return;
        }

        lvWhenToWatch.Invoke(new MethodInvoker(delegate
        {
            rowsToUpdate = lvWhenToWatch.AllObjects();
        }));
        try
        {
            Task x = Parallel.ForEachAsync(
                rowsToUpdate,
                options,
                async (episode, token) =>
                {
                    // Stop once TV Rename is closing
                    if (Disposing || IsDisposed)
                    {
                        return;
                    }

                    try
                    {
                        await UpdateIconAsync(episode, dfc);
                    }
                    catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException && (Disposing || IsDisposed))
                    {
                        // Closed while updating, doesn't matter
                        Logger.Warn("Schedule closed while updating its icons");
                    }
                }
            );
            _shutdownManager.TrackTask(x);
            await x;
        }
        catch (OperationCanceledException)
        {
            //OK
        }
    }

    private static async Task UpdateIconAsync(ProcessedEpisode episode, DirFilesCache dfc)
    {
        // Implementation for updating icon based on ProcessedEpisode
        // icon..
        await episode.UpdateSeenStatusAsync(dfc);
    }

    private async void TbFullScan_Click(object sender, EventArgs e)
    {
        await UiScanAsync(null, null, false, TVSettings.ScanType.Full, MediaConfiguration.MediaType.both);
    }

    private async void TpRecentScan_Click(object sender, EventArgs e)
    {
        await UiScanAsync(null, null, false, TVSettings.ScanType.Recent, MediaConfiguration.MediaType.both);
    }

    private async void TbQuickScan_Click(object sender, EventArgs e)
    {
        await UiScanAsync(null, null, false, TVSettings.ScanType.Quick, MediaConfiguration.MediaType.both);
    }

    private void UI_Resize(object sender, EventArgs e)
    {
        int targetWidth = 1100;
        if (TVSettings.Instance.ShowAccessibilityOptions)
        {
            targetWidth += 200;
        }

        if (TVSettings.Instance.SearchJackettButton)
        {
            targetWidth += 200;
        }

        bool isWide = Width > targetWidth;
        tpRecentScan.Visible = isWide;
        tbQuickScan.Visible = isWide;
        tbFullScan.Visible = isWide;
        btnScan.Visible = !isWide;
    }

    private void BtnRevertView_Click(object sender, EventArgs e)
    {
        DefaultOlvActionView();
    }

    private async void ToolStripButton1_Click(object sender, EventArgs e)
    {
        if (!lvWhenToWatch.AnySelected())
        {
            return;
        }

        ToolStripButton button = (ToolStripButton)sender;

        Point? pt = button.Owner?.PointToScreen(button.Bounds.Location);

        if (pt is null) return;

        await WtwRightClickOnShowAsync(pt.Value);
    }

    private async void TsbMyShowsContextMenu_Click(object sender, EventArgs e)
    {
        ToolStripButton button = (ToolStripButton)sender;
        Point? pt = button.Owner?.PointToScreen(button.Bounds.Location);

        TreeNode? n = MyShowTree.SelectedNode;

        if (n is null || pt is null)
        {
            return;
        }

        ShowConfiguration? si = TreeNodeToShowItem(n);
        ProcessedSeason? seas = TreeNodeToSeason(n);

        if (seas != null)
        {
            await RightClickOnMyShowsAsync(seas, pt.Value);
        }
        else if (si != null)
        {
            await RightClickOnMyShowsAsync(si, pt.Value);
        }
    }

    private async void TsbScanContextMenu_Click(object sender, EventArgs e)
    {
        ToolStripButton button = (ToolStripButton)sender;
        Point? pt = button.Owner?.PointToScreen(button.Bounds.Location);

        if (pt is null) return;

        await GenerateActionshowRightClickMenuAsync(pt.Value);
    }

    private async void ToolStripMenuItem1_Click(object sender, EventArgs e)
    {
        OrphanFiles ui = new(mDoc, this);
        Task x = ui.StartScanAsync();
        ui.Show(this);
        await x;
    }

    private void tbJackettSearch_Click(object sender, EventArgs e)
    {
        if (TVSettings.Instance.SearchJackettButton)
        {
            foreach (Item i in GetSelectedItems())
            {
                if (i.Episode != null)
                {
                    JackettFinder.SearchForEpisode(i.Episode);
                }
                else if (i is ShowSeasonMissing { Series: not null, SeasonNumberAsInt: not null } ssm)
                {
                    JackettFinder.SearchForSeason(ssm.Series, ssm.SeasonNumberAsInt.Value);
                }
                if (i.Movie != null)
                {
                    JackettFinder.SearchForMovie(i.Movie);
                }
            }
        }
    }

    private void tsbScheduleJackettSearch_Click(object sender, EventArgs e)
    {
        if (TVSettings.Instance.SearchJackettButton)
        {
            foreach (ProcessedEpisode pe in lvWhenToWatch.Selected())
            {
                JackettFinder.SearchForEpisode(pe);
            }
        }
    }

    public void ShowFgDownloadProgress(CacheUpdater cu, CancellationTokenSource cts)
    {
        if (!IsDisposed)
        {
            Invoke((MethodInvoker)delegate
            {
                UiHelpers.SetProgressStateNormal(Handle);
                var dl = new DownloadProgress(cu, cts);
                dl.Show(this);

                dl.Left = this.Left + 100;
                dl.Top = this.Top + 100;

            });
        }
    }

    private async void toolStripButton2_Click(object sender, EventArgs e)
    {
        MovieConfiguration? si2 = TreeNodeToMovieItem(movieTree?.SelectedNode);
        if (si2 != null)
        {
            await EditMovieAsync(si2, new CancellationTokenSource());
        }
    }

    private async void btnMovieDelete_Click(object sender, EventArgs e)
    {
        TreeNode? n = movieTree.SelectedNode;
        MovieConfiguration? si = TreeNodeToMovieItem(n);
        if (si is null)
        {
            return;
        }
        await DeleteMovieAsync(si, CancellationToken.None);
    }
    private void movieCollectionSummaryLogToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("Movie Collections are open");

        CollectionsView form = new(mDoc, this);
        form.ShowDialog(this);
        FillMyMovies();

        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    private void bulkAddMoviesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("Bulk Add Movies");

        BulkAddMovieManager bam = new(mDoc);
        BulkAddMovie fm = new(mDoc, bam, this);
        fm.ShowDialog(this);
        FillMyMovies();

        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    private async void tMDBAccuracyCheckLogToolStripMenuItem_Click(object sender, EventArgs e)
    {
        //Show Log Pane
        logToolStripMenuItem_Click(sender, e);

        Cursor.Current = Cursors.WaitCursor;

        await UITMDBAccuracyCheck(false);

        Cursor.Current = Cursors.Default;
    }

    // ReSharper disable once InconsistentNaming
    private async Task UITMDBAccuracyCheck(bool unattended)
    {
        MoreBusy();
        CancellationTokenSource cts = new();
        _shutdownManager.TrackCancellationToken(cts);
        var progress = new DownloadProgressStatus(pbProgressBarx, txtDLStatusLabel);
        await mDoc.TMDBServerAccuracyCheckAsync(unattended, WindowState == FormWindowState.Minimized, this, progress, cts);
        LessBusy();
    }

    private async void tsbMyMoviesContextMenu_Click(object sender, EventArgs e)
    {
        ToolStripButton button = (ToolStripButton)sender;
        Point? pt = button.Owner?.PointToScreen(button.Bounds.Location);

        TreeNode? n = movieTree.SelectedNode;

        if (n is null)
        {
            return;
        }

        MovieConfiguration? si = TreeNodeToMovieItem(n);
        if (si != null && pt != null)
        {
            await RightClickOnMyMoviesAsync(si, pt.Value, new CancellationTokenSource());
        }
    }

    private void btnMovieFilter_Click(object sender, EventArgs e)
    {
        if (UiHelpers.ShowDialogAndOk(new MovieFilters(mDoc), this))
        {
            FillMyMovies();
        }
    }

    private async void btnMovieRefresh_Click(object sender, EventArgs e)
    {
        if (ModifierKeys == Keys.Control)
        {
            // nuke currently selected show to force getting it fresh
            TreeNode? n = movieTree.SelectedNode;
            MovieConfiguration? si = TreeNodeToMovieItem(n);
            if (si is not null)
            {
                await ForceMovieRefreshAsync(si, false);
            }
        }
        else
        {
            await ForceMovieRefreshAsync(false);
        }
    }

    private async Task ForceMovieRefreshAsync(bool unattended)
    {
        await ForceMovieRefreshAsync((List<MovieConfiguration>?)null, unattended);
    }

    internal async Task ForceMovieRefreshAsync(MovieConfiguration sis, bool unattended)
    {
        await ForceMovieRefreshAsync([sis], unattended);
    }

    private async void recommendationsToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("Recommendations Open");
        RecommendationView form = new(mDoc, this, MediaConfiguration.MediaType.tv);
        form.ShowDialog(this);

        mDoc.AllowAutoScan(token);
        LessBusy();
        await FillMyShowsAsync(true);
        await FillWhenToWatchListAsync(CancellationToken.None);
    }

    private void duplicateMoviesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("Duplicate Movies Open");
        DuplicateMovieFinder form = new(mDoc, this);
        form.ShowDialog(this);
        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    private async void movieRecommendationsToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("Recommendations Open");
        RecommendationView form = new(mDoc, this, MediaConfiguration.MediaType.movie);
        form.ShowDialog(this);

        FillMyMovies();
        mDoc.AllowAutoScan(token);
        LessBusy();
        FillMyMovies();
    }

    internal async Task ForceRefreshAsync(ShowConfiguration show, bool unattended)
    {
        var downloadCancellationToken = new CancellationTokenSource();
        _shutdownManager.TrackCancellationToken(downloadCancellationToken);
        await ForceRefreshAsync([show], unattended, downloadCancellationToken);
    }

    private async Task ForceRefreshAsync(bool unattended)
    {
        var downloadCancellationToken = new CancellationTokenSource();
        _shutdownManager.TrackCancellationToken(downloadCancellationToken);
        await ForceRefreshAsync((List<ShowConfiguration>?)null, unattended, downloadCancellationToken);
    }

    private void settingsCheckToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("Settings check is open");

        SettingsReview form = new(mDoc, this);
        form.ShowDialog(this);
        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    private async void toolStripButton1_Click_1(object sender, EventArgs e)
    {
        await UiScanAsync(null, null, false, TVSettings.ScanType.Full, MediaConfiguration.MediaType.movie);
        tabMainUITabs.SelectTab(tbScanResults);
    }

    private void movieSearchEnginesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MovieConfiguration? m = CurrentlySelectedMovie();

        MoreBusy();
        var token = mDoc.PreventAutoScan("Search Engines are open");

        if (UiHelpers.ShowDialogAndOk(new AddEditSearchEngine(TVDoc.GetMovieSearchers(), m), this))
        {
            mDoc.SetDirty();
            UpdateSearchButtons();
        }
        mDoc.AllowAutoScan(token);
        LessBusy();
    }

    private MovieConfiguration? CurrentlySelectedMovie() =>
        TreeNodeToMovieItem(movieTree.SelectedNode)
        ?? mDoc.FilmLibrary.Movies.FirstOrDefault();

    private async void scanMovieFolderToolStripMenuItem_Click(object sender, EventArgs e)
    {
        //Show Log Pane
        logToolStripMenuItem_Click(sender, e);

        string downloadFolder = AskUserForFolder();
        if (!downloadFolder.HasValue())
        {
            return;
        }

        await mDoc.MovieFolderScanAsync(this, downloadFolder, new CancellationTokenSource());

        FillActionList();
        FocusOnScanResults();
        FillMyMovies(); //We may have updated movies
        Logger.Info("Finished looking for new movies.");
    }

    private static string AskUserForFolder()
    {
        using FolderBrowserDialog fbd = new();
        fbd.ShowDialog();
        return fbd.SelectedPath;

        /*            CommonOpenFileDialog dialog = new CommonOpenFileDialog {IsFolderPicker = true};
                    ui.ShowChildDialog(dialog);
                    return dialog.FileName;
        */
    }

    public (DialogResult, ActionTDownload?) AskAbout(ItemMissing epGroupKey, List<ActionTDownload> actions)
    {
        DialogResult dr = DialogResult.OK;
        ActionTDownload? userChosenAction = null;

        Invoke((MethodInvoker)delegate
        {
            // Running on the UI thread
            using ChooseDownload form = new(epGroupKey, actions);
            ShowChildDialog(form);
            dr = form.DialogResult;
            userChosenAction = form.UserChosenAction;
        });

        return (dr, userChosenAction);
    }

    private void browserTestToolStripMenuItem_Click(object sender, EventArgs e)
    {
        CefWrapper.Instance.CheckForBrowserDependencies(true);
    }

    private async void tsbScanTV_Click(object sender, EventArgs e)
    {
        await UiScanAsync(null, null, false, TVSettings.ScanType.Full, MediaConfiguration.MediaType.tv);
        tabMainUITabs.SelectTab(tbScanResults);
    }

    private async void cleanLibraryFoldersToolStripMenuItem_Click(object sender, EventArgs e)
    {
        await PartialScanAsync(new CleanUpEmptyLibraryFolders(mDoc));
    }

    private async void forceRefreshKodiTVShowNFOFIlesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        await PartialScanAsync(new ForceRefreshDownloadIdentifier(new DownloadKodiMetaData(), mDoc, "Refresh all Kodi NFO files"));
    }
    private async Task PartialScanAsync(PostScanActivity activity)
    {
        mDoc.TheActionList.Clear();
        var scanCancellationToken = new CancellationTokenSource();
        _shutdownManager.TrackCancellationToken(scanCancellationToken);
        DoScanPartNotifier f = new(activity, scanCancellationToken);
        await f.DoAsync();
        FillActionList();
        FocusOnScanResults();
    }

    private async void tVDBUPdateCheckerLogToolStripMenuItem_Click(object sender, EventArgs e)
    {
        TvdbUpdateChecker form = new(mDoc);
        if (form.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        //Show Log Pane
        logToolStripMenuItem_Click(sender, e);
        MediaConfiguration? config = form.SelectedMedia;
        long? timeSince = form.TimeSince;

        if (timeSince == null || config == null)
        {
            return;
        }

        Logger.Info($"BETA Update Checker: Testing: {config.Name} ({config.Id()}) since {timeSince.Value.FromUnixTime().ToLocalTime()} ({timeSince}), last update was {config.CachedData?.SrvLastUpdated.FromUnixTime().ToLocalTime()} ({config.CachedData?.SrvLastUpdated})");
        try
        {
            int? id = config.Id();
            if (id.HasValue)
            {
                await TheTVDB.TvdbAccuracyCheck.InvestigateUpdatesSinceAsync(id.Value, timeSince.Value, CancellationToken.None);
            }
        }
        catch (SourceConnectivityException ex)
        {
            Logger.Warn(ex);
        }
        catch (OperationCanceledException oce)
        {
            Logger.Warn(oce);
        }
        catch (SourceConsistencyException ex)
        {
            Logger.Error(ex);
        }
    }

    private void requestANewFeatureToolStripMenuItem_Click(object sender, EventArgs e)
        => "https://github.com/TV-Rename/tvrename/issues/new/choose".OpenUrlInBrowser();

    private async void yTSMoviePreviewToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("YTS Preview Open");
        YtsViewerView form = new(mDoc, this);
        form.ShowDialog(this);

        mDoc.AllowAutoScan(token);
        LessBusy();
        await FillMyShowsAsync(true);
        await FillWhenToWatchListAsync(CancellationToken.None);
    }

    private async void yTSMovieRecommendationsToolStripMenuItem_Click(object sender, EventArgs e)
    {
        MoreBusy();
        var token = mDoc.PreventAutoScan("YTS Recommendations Open");
        YtsRecommendationView form = new(mDoc, this, "1080p");
        form.ShowDialog(this);

        mDoc.AllowAutoScan(token);
        LessBusy();
        await FillMyShowsAsync(true);
        await FillWhenToWatchListAsync(CancellationToken.None);
    }

    public void ProcessReceivedArgs(string[] args)
    {
        if (!IsHandleCreated || IsDisposed)
        {
            Logger.Warn($"Could not pass the parameters {args.ToCsv()} to the running instance as the handle for the window has not been created (or is disposed).");
            return;
        }
        Invoke((MethodInvoker)async delegate
        {
            await ReceiveArgsAsync(args);
        });
    }

    private async void removeShowsWithNoFoldersToolStripMenuItem_Click(object sender, EventArgs e)
    {
        await PartialScanAsync(new RemoveShowsWithNoFolders(mDoc));
    }

    private async void exportFilteredToolStripMenuItem_Click(Object sender, EventArgs e)
    {
        await mDoc.RunExportersAsync(TVSettings.Instance.Filter, TVSettings.Instance.MovieFilter);
    }

    private void txtDLStatusLabel_Click(object sender, EventArgs e)
    {

    }

    private void lvWhenToWatch_BeforeCreatingGroups(object sender, CreateGroupsEventArgs e)
    {
        e.Parameters.ItemComparer = new OlvGroupComparer<ProcessedEpisode>(MapEpisodeColumnToSorter(e.Parameters.PrimarySort), e.Parameters.PrimarySortOrder);
    }

    private void toolStripButton1_Click_2(object sender, EventArgs e)
    {
        RevertWTWView();
        if (tcSchedule.SelectedTab == tpScheduleGuide)
        {
            RevertScheduleGuide();
        }
    }

    // The filters are cleared with the list's; the Guide goes back to this week with nothing picked
    private void RevertScheduleGuide()
    {
        lvWhenToWatch.DeselectAll();
        calendarBeingUpdated = true;
        calCalendar.SetDate(DateTime.Today);
        calendarBeingUpdated = false;
        scheduleGuide.Revert();
        FillScheduleGuide();
    }

    private void RevertWTWView()
    {
        lvWhenToWatch.BeginUpdate();
        lvWhenToWatch.AlwaysGroupByColumn = null;
        lvWhenToWatch.Sort(olvWTWDate, SortOrder.Ascending);
        lvWhenToWatch.ShowGroups = true;
        lvWhenToWatch.ResetColumnFiltering();
        lvWhenToWatch.EndUpdate();
    }

    private void testToolStripMenuItem_Click(object sender, EventArgs e)
    {
        Dictionary<string, string?> networks = [];

        foreach (var si in mDoc.TvLibrary.GetSortedShows())
        {
            foreach (var network in si.CachedShow?.Networks ?? [])
            {
                if (network.HasValue())
                {
                    networks[network] = TMDB.LocalCache.KnownNetworkLogo(network);
                }
            }
        }

        foreach (var kvp in networks.OrderBy(a=>a.Key))
        {
            Logger.Warn($"Network: {kvp.Key} Logo: {kvp.Value}");
        }
    }
}

public static class TvWebExtensions
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    public static void UpdateTvTrailer(this ChromiumWebBrowser web, ShowConfiguration? si)
    {
        if (si?.CachedShow?.TrailerUrl?.HasValue() ?? false)
        {
            SetHtmlEmbed(web, ShowHtmlHelper.YoutubeTrailer(si.CachedShow));
            //SetHtmlBody(web, ShowHtmlHelper.YoutubePage(ShowHtmlHelper.YoutubeTrailer(si.CachedShow!) ?? ""));
        }
        else
        {
            SetHtmlBody(web, ShowHtmlHelper.CreateOldPage("Not available for this TV show"));
        }
    }

    private static void SetWeb(this ChromiumWebBrowser web, System.Action a)
    {
        web.Visible = true;
        if (web.IsDisposed)
        {
            return;
        }

        if (!web.IsBrowserInitialized)
        {
            web.IsBrowserInitializedChanged += (_, _) =>
            {
                web.BeginInvoke((MethodInvoker)delegate { SetWeb(web, a); });
            };
            return;
        }

        try
        {
            using IFrame? frame = web.GetMainFrame();
            if (frame is { IsValid: true })
            {
                a();
            }
        }
        catch (Exception ex) when (ex.Message.Contains("underlying frame is no longer valid"))
        {
            Logger.Warn(ex, "Frame became invalid while updating the information pane.");
        }
        catch (COMException ex)
        {
            //Fail gracefully - no RHS episode guide is not too big of a problem.
            Logger.Warn(ex, "Could not update UI for the show/cachedSeries/movie information pane");
        }
        catch (Exception ex)
        {
            //Fail gracefully - no RHS episode guide is not too big of a problem.
            Logger.Error(ex, "Could not update UI for the show/cachedSeries/movie information pane");
        }
        if (!web.IsDisposed)
        {
            web.Update();
        }
    }

    public static void SetSimpleHtmlBody(this ChromiumWebBrowser web, string message)
    {
        web.SetHtmlBody(ShowHtmlHelper.CreateOldPage(message));
    }
    public static void SetHtmlBody(this ChromiumWebBrowser web, string body)
    {
        SetHtml(web, "data:text/html;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(body)));
    }

    public static void SetHtmlBodyWithEmoji(this ChromiumWebBrowser web, string body)
    {

        SetWeb(web,
            () =>
            {
                web.LoadHtml(body, true);
            });
    }

    internal static void SetHtmlEmbed(this ChromiumWebBrowser web, string? link)
    {
        SetHtml(web, link ?? string.Empty);
    }

    private static void SetHtml(this ChromiumWebBrowser web, string value)
    {
        SetWeb(web,
            () =>
            {
                web.Load(value);
            });
    }
}

public struct DownloadProgressReport
{
    public enum Type
    {
        ProviderUpdates,
        EpisodeDownload,
        Final
    }

    public Type UpdateType { get; set; }
    public TVDoc.ProviderType Provider { get; set; }
    public string Message { get; set; }
}
