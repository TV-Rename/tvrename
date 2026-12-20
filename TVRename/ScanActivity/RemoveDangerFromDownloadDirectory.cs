//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

namespace TVRename;

internal class RemoveDangerFromDownloadDirectory(TVDoc doc, TVDoc.ScanSettings settings) : ScanActivity(doc, settings)
{
    public override bool Active() => TVSettings.Instance.RemoveDangerousExtensions;

    protected override string CheckName() => "Remove danger from download directory";

    protected override async Task DoCheckAsync(SetProgressDelegate progress)
    {
        //for each directory in settings directory
        //for each file in directory

        int totalDownloadFolders = TVSettings.Instance.DownloadFolders.Count;
        ThreadSafeCounter c = new();

        foreach (string dirPath in TVSettings.Instance.DownloadFolders.ToList())
        {
            UpdateStatus(c.Increment(), totalDownloadFolders, dirPath);

            if (!await FileHelper.DirectoryExistsAsync(dirPath) || Settings.Token.IsCancellationRequested)
            {
                continue;
            }

            await RemoveDangerousFilesInDownloadDirectoryAsync(dirPath, Settings.Owner);
        }
    }

    private async Task RemoveDangerousFilesInDownloadDirectoryAsync(string dirPath, IDialogParent owner)
    {
        try
        {
            var options = new System.IO.EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = System.IO.FileAttributes.ReparsePoint // optional: avoid symlink/junction loops
            };

            var allFiles = System.IO.Directory.EnumerateFiles(dirPath, "*", options)
                .Select(f => new FileInfo(f))
                .Where(f => f.Exists);

            var files = allFiles ?? [];

            foreach (FileInfo fi in files)
            {
                if (Settings.Token.IsCancellationRequested)
                {
                    return;
                }

                if (ProblematicFile(fi))
                {
                    try
                    {
                        FileHelper.DeleteFile(fi, true);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        LOGGER.Warn(ex, $"Could not access file {fi.FullName}");
                    }
                    catch (System.IO.DirectoryNotFoundException ex)
                    {
                        LOGGER.Warn(ex, $"Could not access file {fi.FullName}");
                    }
                    catch (System.IO.IOException ex)
                    {
                        LOGGER.Warn(ex, $"Could not access file {fi.FullName}");
                    }
                }
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            LOGGER.Warn(ex, $"Could not access files in {dirPath}");
        }
        catch (System.IO.DirectoryNotFoundException ex)
        {
            LOGGER.Warn(ex, $"Could not access files in {dirPath}");
        }
        catch (System.IO.IOException ex)
        {
            LOGGER.Warn(ex, $"Could not access files in {dirPath}");
        }
    }

    private static bool ProblematicFile(FileInfo fi)
    {
        foreach (string ext in TVSettings.Instance.DangerousExtensionsArray)
        {
            if (fi.Extension.EndsWith(ext, StringComparison.InvariantCultureIgnoreCase))
            {
                LOGGER.Warn($"Found {fi.FullName} which is a dangerous file type ({ext}) - Removing immediately");
                return true;
            }
        }

        return false;
    }
}
