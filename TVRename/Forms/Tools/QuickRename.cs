//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

namespace TVRename.Forms.Tools;

public partial class QuickRename : Form, IDialogParent
{
    private readonly TVDoc mDoc;
    private readonly UI parent;
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    public QuickRename(TVDoc tvDoc, UI ui)
    {
        mDoc = tvDoc;
        parent = ui;
        InitializeComponent();
        this.UpdateColorControls();

        mDoc.TheActionList.Clear();
        parent.FillActionList();

        txtFileFormatPreview.Text = TVSettings.Instance.NamingStyle.StyleString.ToUiVersion();
        txtFileFormatPreview.Enabled = false;

        cbShowList.Items.Add("<Auto>");

        foreach (ShowConfiguration si in tvDoc.TvLibrary.Shows.ToArray().OrderBy(item => item.ShowName))
        {
            cbShowList.Items.Add(si.ShowName);
        }

        cbShowList.SelectedItem = "<Auto>";
    }

    private delegate void ShowChildConsumer(Form childForm);

    public void ShowChildDialog(Form childForm)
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

    private async void Panel1_DragDrop(object sender, DragEventArgs e)
    {
        Logger.Info("Starting quick rename.");
        // Get a list of filenames being dragged
        if (e.Data is not null)
        {
            string[]? files = (string[]?)e.Data.GetData(DataFormats.FileDrop, false);

            if (files is not null)
                foreach (FileInfo droppedFile in files.Select(droppedFileName => new FileInfo(droppedFileName)))
                {
                    await ProcessUnknownAsync(droppedFile, this, new CancellationTokenSource());
                }
        }

        parent.FillActionList();
        parent.FocusOnScanResults();

        Logger.Info("Finished quick rename.");
    }

    private async Task ProcessDirectoryAsync(DirectoryInfo droppedDir, CancellationTokenSource cts)
    {
        if ((droppedDir.Attributes & System.IO.FileAttributes.Directory) != System.IO.FileAttributes.Directory)
        {
            Logger.Error($"{droppedDir.FullName} is not a directory, CONTACT DEV TEAM.");
            return;
        }

        foreach (FileInfo subFile in await droppedDir.GetFilesAsync())
        {
            await ProcessUnknownAsync(subFile, this, cts);
        }

        foreach (DirectoryInfo subFile in await droppedDir.GetDirectoriesAsync())
        {
            await ProcessDirectoryAsync(subFile, cts);
        }
    }

    private async Task ProcessUnknownAsync(FileInfo droppedFile, IDialogParent owner, CancellationTokenSource cts)
    {
        if ((droppedFile.Attributes & System.IO.FileAttributes.Directory) == System.IO.FileAttributes.Directory)
        {
            await ProcessDirectoryAsync(new DirectoryInfo(droppedFile.FullName), cts);
        }
        else
        {
            await ProcessFileAsync(droppedFile, owner, cts);
        }
    }

    private async Task ProcessFileAsync(FileInfo droppedFile, IDialogParent owner, CancellationTokenSource cts)
    {
        if ((droppedFile.Attributes & System.IO.FileAttributes.Directory) == System.IO.FileAttributes.Directory)
        {
            Logger.Error($"{droppedFile.FullName} is a directory, ignoring.");
            return;
        }

        if (!droppedFile.IsMovieFile())
        {
            Logger.Info($"{droppedFile.FullName} is not a movie file, ignoring.");
            return;
        }

        // Note that the extension of the file may not be fi.extension as users can put ".mkv.t" for example as an extension
        string otherExtension = TVSettings.Instance.FileHasUsefulExtensionDetails(droppedFile, true);

        ShowConfiguration? bestShow = (string?)cbShowList.SelectedItem == "<Auto>"
            ? FinderHelper.FindBestMatchingShow(droppedFile.FullName, mDoc.TvLibrary.Shows)
            : mDoc.TvLibrary.Shows.FirstOrDefault(item => item.ShowName == (string?)cbShowList.SelectedItem);

        if (bestShow is null)
        {
            if (TVSettings.Instance.AutoAddAsPartOfQuickRename)
            {
                IEnumerable<MediaConfiguration> addedShows = (await FinderHelper.FindMediaAsync([droppedFile], mDoc, owner, cts.Token)).Select(x => x.Configuration);
                bestShow = addedShows.OfType<ShowConfiguration>().FirstOrDefault();

                if (bestShow != null && !mDoc.AlreadyContains(bestShow))
                {
                    await mDoc.AddAsync(bestShow.AsList(), true);
                    await mDoc.TvAddedOrEditedAsync(true, false, false, parent, bestShow, cts);

                    Logger.Info($"Added new show called: {bestShow.ShowName}");
                }
            }

            if (bestShow is null)
            {
                Logger.Info($"Cannot find show for {droppedFile.FullName}, ignoring this file.");
                return;
            }
        }

        var matchResult = new Utility.FileMatcher().Match(droppedFile,bestShow);

        if (!matchResult.IsMatch || !matchResult.FoundSeason.HasValue || !matchResult.FoundEpisode.HasValue)
        {
            Logger.Info($"Cannot find episode for {bestShow.ShowName} for {droppedFile.FullName}, ignoring this file.");
            return;
        }

        try
        {
            ProcessedEpisode episode = bestShow.GetEpisode(matchResult.FoundSeason.Value, matchResult.FoundEpisode.Value);

            string filename = TVSettings.Instance.FilenameFriendly(
                TVSettings.Instance.NamingStyle.NameFor(episode, otherExtension,
                    droppedFile.DirectoryName.Length));

            FileInfo targetFile =
                new(droppedFile.DirectoryName.EnsureEndsWithSeparator() + filename);

            if (droppedFile.FullName == targetFile.FullName)
            {
                Logger.Info(
                    $"Can't rename file for {bestShow.ShowName} for {droppedFile.FullName}, as it already has the appropriate name.");

                return;
            }

            mDoc.TheActionList.Add(new ActionCopyMoveRename(droppedFile, targetFile, episode, mDoc));

            // if we're copying/moving a file across, we might also want to make a thumbnail or NFO for it
            mDoc.TheActionList.AddNullableRange(new DownloadIdentifiersController().ProcessEpisode(episode, targetFile));

            //If keep together is active then we may want to copy over related files too
            if (TVSettings.Instance.KeepTogether)
            {
                FileFinder.KeepTogether(mDoc.TheActionList, false, true, mDoc);
            }
            if (TVSettings.Instance.CopySubsFolders)
            {
                FileFinder.CopySubsFolders(mDoc.TheActionList, mDoc);
            }
        }
        catch (EpisodeNotFoundException)
        {
            Logger.Info(
                $"Can't rename file for {bestShow.ShowName} for {droppedFile.FullName}, as it does not have Episode {matchResult.FoundEpisode} for Season {matchResult.FoundSeason}.");
        }
    }

    private void Panel1_DragEnter(object sender, DragEventArgs e)
    {
        e.Effect = DragDropEffects.All;
    }

    private void BnCancel_Click(object sender, System.EventArgs e)
    {
        Close();
    }
}
