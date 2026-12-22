//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

namespace TVRename.Forms.Utilities;

public partial class CannotConnectForm : Form
{
    private readonly TVDoc.ProviderType provider;

    public CannotConnectForm(string header, string message, TVDoc.ProviderType provider)
    {
        this.provider = provider;
        InitializeComponent();
        this.UpdateColorControls();
        label1.Text = message;
        Text = header;
        bnTVDB.Text = provider.PrettyPrint();
    }

    private void bnTVDB_Click(object sender, EventArgs e)
    {
        GetCoreUrl(provider).OpenUrlInBrowser();
    }

    private static string GetCoreUrl(TVDoc.ProviderType provider)
    {
        return provider switch
        {
            TVDoc.ProviderType.TVmaze => "https://www.tvmaze.com/",
            TVDoc.ProviderType.TheTVDB => "https://www.thetvdb.com/",
            TVDoc.ProviderType.TMDB => "https://themoviedb.org/",
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
        };
    }

    private void bnAPICheck_Click(object sender, EventArgs e)
    {
        GetIsDownUrl(provider).OpenUrlInBrowser();
    }

    private static string GetIsDownUrl(TVDoc.ProviderType provider)
    {
        return provider switch
        {
            TVDoc.ProviderType.TVmaze => "https://www.isitdownrightnow.com/api.tvmaze.com.html",
            TVDoc.ProviderType.TheTVDB => "https://www.isitdownrightnow.com/api.thetvdb.com.html",
            TVDoc.ProviderType.TMDB => "https://www.isitdownrightnow.com/api.themoviedb.org.html",
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
        };
    }

    private void bnOffline_Click(object sender, EventArgs e)
    {
        DialogResult = DialogResult.Abort;
        Close();
    }

    private void bnContinue_Click(object sender, EventArgs e)
    {
        DialogResult = DialogResult.Ignore;
        Close();
    }

    private void btnRelogin_Click(object sender, EventArgs e)
    {
        DialogResult = DialogResult.Retry;
        Close();
    }
}
