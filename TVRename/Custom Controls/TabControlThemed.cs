//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//

using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using CefSharp.WinForms;
using TVRename.Forms;

namespace TVRename;

// The native tab control always paints its tab strip and border light
public class TabControlThemed : TabControl
{
    private static Theme T => ThemeHelper.T;

    // How far the line joining the selected tab to its page reaches past the tab
    private const int JOIN_MARGIN = 2;

    // Gap between the left of a tab and its image
    private const int IMAGE_INDENT = 6;

    // Byte order of a 32 bpp pixel
    private const int BLUE = 0;
    private const int GREEN = 1;
    private const int RED = 2;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (ThemeManager.IsThemed)
        {
            Invalidate();
        }
    }

    protected override void OnParentChanged(EventArgs e)
    {
        // Dark mode creates the handle before the form scales, so let it be created later as in Light
        if (ThemeManager.IsDark && IsHandleCreated && Parent is { IsHandleCreated: false } && !HasBrowser(this))
        {
            DestroyHandle();
        }

        base.OnParentChanged(e);
    }

    // Destroying the handle would close an embedded browser
    private static bool HasBrowser(Control control)
    {
        foreach (Control child in control.Controls)
        {
            if (child is ChromiumWebBrowser { IsHandleCreated: true } || HasBrowser(child))
            {
                return true;
            }
        }

        return false;
    }

    protected override void WndProc(ref Message m)
    {
        if (!ThemeManager.IsThemed)
        {
            base.WndProc(ref m);
            return;
        }

        switch (m.Msg)
        {
            case ThemeHelper.WM_ERASEBKGND:
                m.Result = 1;
                return;

            case ThemeHelper.WM_PAINT:
                ThemeHelper.HandlePaint(ref m, PaintClipped);
                return;

            default:
                base.WndProc(ref m);
                return;
        }
    }

    private void PaintClipped(Graphics g)
    {
        try
        {
            Rectangle client = ClientRectangle;
            if (client.Width <= 0 || client.Height <= 0)
            {
                return;
            }

            // Showing or hiding a page repaints the control many times without touching the tabs
            RectangleF dirty = g.ClipBounds;

            // Never paint over the selected page
            if (SelectedTab is { Visible: true } page)
            {
                g.ExcludeClip(page.Bounds);
            }

            PaintTabs(g, client, dirty);
        }
        catch (Exception ex)
        {
            LogManager.GetCurrentClassLogger().Error(ex, $"Could not paint tab control {Name}");
        }
    }

    private void PaintTabs(Graphics g, Rectangle client, RectangleF dirty)
    {
        Color stripBack = Parent?.BackColor ?? T.Background;
        Color pageBack = SelectedTab?.BackColor ?? T.Background;

        using (SolidBrush strip = new(stripBack))
        {
            g.FillRectangle(strip, client);
        }

        if (TabCount == 0)
        {
            return;
        }

        Rectangle tabArea = GetTabRect(0);
        for (int i = 1; i < TabCount; i++)
        {
            tabArea = Rectangle.Union(tabArea, GetTabRect(i));
        }

        Rectangle pane = Alignment switch
        {
            TabAlignment.Bottom => Rectangle.FromLTRB(client.Left, client.Top, client.Right, tabArea.Top),
            TabAlignment.Left => Rectangle.FromLTRB(tabArea.Right, client.Top, client.Right, client.Bottom),
            TabAlignment.Right => Rectangle.FromLTRB(client.Left, client.Top, tabArea.Left, client.Bottom),
            _ => Rectangle.FromLTRB(client.Left, tabArea.Bottom, client.Right, client.Bottom)
        };

        using (SolidBrush paneBrush = new(pageBack))
        {
            g.FillRectangle(paneBrush, pane);
        }

        using Pen border = new(T.Border);
        g.DrawRectangle(border, pane.X, pane.Y, pane.Width - 1, pane.Height - 1);

        for (int i = 0; i < TabCount; i++)
        {
            Rectangle tab = GetTabRect(i);

            if (!dirty.IntersectsWith(Rectangle.Inflate(tab, JOIN_MARGIN, JOIN_MARGIN)))
            {
                continue;
            }

            bool selected = i == SelectedIndex;

            if (DrawMode == TabDrawMode.OwnerDrawFixed)
            {
                DrawOwnerDrawnTab(g, tab, i, selected);
                continue;
            }

            using (SolidBrush tabBrush = new(selected ? pageBack : T.TabStrip))
            {
                g.FillRectangle(tabBrush, tab);
            }

            g.DrawRectangle(border, tab.X, tab.Y, tab.Width - 1, tab.Height - 1);

            if (selected)
            {
                JoinSelectedTab(g, tab, pane, pageBack);
            }

            TabPage page = TabPages[i];
            Rectangle textArea = DrawTabImage(g, page, tab);

            Color text = page.Enabled ? T.Text : T.DisabledText;
            TextRenderer.DrawText(g, page.Text, Font, textArea, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    // Returns the space left for the tab's text
    private Rectangle DrawTabImage(Graphics g, TabPage page, Rectangle tab)
    {
        using Image? image = TabImage(page);
        if (image is null)
        {
            return tab;
        }

        int y = tab.Top + ((tab.Height - image.Height) / 2);
        g.DrawImage(image, tab.Left + IMAGE_INDENT, y, image.Width, image.Height);
        return Rectangle.FromLTRB(tab.Left + IMAGE_INDENT + image.Width, tab.Top, tab.Right, tab.Bottom);
    }

    private void JoinSelectedTab(Graphics g, Rectangle tab, Rectangle pane, Color pageBack)
    {
        using Pen joint = new(pageBack);
        switch (Alignment)
        {
            case TabAlignment.Top:
                g.DrawLine(joint, tab.Left + 1, tab.Bottom - 1, tab.Right - 2, tab.Bottom - 1);
                g.DrawLine(joint, tab.Left + 1, pane.Top, tab.Right - 2, pane.Top);
                break;
            case TabAlignment.Bottom:
                g.DrawLine(joint, tab.Left + 1, tab.Top, tab.Right - 2, tab.Top);
                g.DrawLine(joint, tab.Left + 1, pane.Bottom - 1, tab.Right - 2, pane.Bottom - 1);
                break;
            case TabAlignment.Left:
                g.DrawLine(joint, tab.Right - 1, tab.Top + 1, tab.Right - 1, tab.Bottom - 2);
                g.DrawLine(joint, pane.Left, tab.Top + 1, pane.Left, tab.Bottom - 2);
                break;
            case TabAlignment.Right:
                g.DrawLine(joint, tab.Left, tab.Top + 1, tab.Left, tab.Bottom - 2);
                g.DrawLine(joint, pane.Right - 1, tab.Top + 1, pane.Right - 1, tab.Bottom - 2);
                break;
            default:
                break;
        }
    }

    // Owner drawn tabs paint the selected tab white, so draw it as unselected and move its background to the theme
    private void DrawOwnerDrawnTab(Graphics g, Rectangle tab, int index, bool selected)
    {
        if (tab.Width <= 0 || tab.Height <= 0)
        {
            return;
        }

        using Bitmap bitmap = new(tab.Width, tab.Height, PixelFormat.Format32bppArgb);
        using (Graphics bg = Graphics.FromImage(bitmap))
        {
            bg.TranslateTransform(-tab.X, -tab.Y);
            OnDrawItem(new DrawItemEventArgs(bg, Font, tab, index, DrawItemState.None));
        }

        if (selected)
        {
            Rebackground(bitmap, T.SelectedSideTab, FindForm()?.ForeColor ?? T.Text);
        }

        g.DrawImageUnscaled(bitmap, tab.X, tab.Y);
    }

    private static void Rebackground(Bitmap bitmap, Color newBack, Color text)
    {
        // The corner is background in every TV Rename side tab
        Color oldBack = bitmap.GetPixel(0, 0);

        // Read once: a system colour looks its value up every time it is asked
        int oldB = oldBack.B;
        int oldG = oldBack.G;
        int oldR = oldBack.R;
        int newB = newBack.B;
        int newG = newBack.G;
        int newR = newBack.R;
        int textB = text.B;
        int textG = text.G;
        int textR = text.R;

        Rectangle all = new(0, 0, bitmap.Width, bitmap.Height);
        BitmapData data = bitmap.LockBits(all, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int byteCount = Math.Abs(data.Stride) * bitmap.Height;
            byte[] pixels = new byte[byteCount];
            Marshal.Copy(data.Scan0, pixels, 0, byteCount);

            for (int i = 0; i + 3 < byteCount; i += 4)
            {
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));
                if (max - min > 24)
                {
                    continue; // coloured, part of an icon
                }

                pixels[i + BLUE] = Remix(b, oldB, newB, textB);
                pixels[i + GREEN] = Remix(g, oldG, newG, textG);
                pixels[i + RED] = Remix(r, oldR, newR, textR);
                pixels[i + 3] = 255;
            }

            Marshal.Copy(pixels, 0, data.Scan0, byteCount);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static byte Remix(int value, int oldBack, int newBack, int text)
    {
        if (Math.Abs(text - oldBack) < 8)
        {
            return (byte)(value == oldBack ? newBack : value);
        }

        double t = Math.Clamp((value - oldBack) / (double)(text - oldBack), 0, 1);
        return (byte)Math.Round(newBack + ((text - newBack) * t));
    }

    private Image? TabImage(TabPage page)
    {
        if (ImageList is not { } list)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(page.ImageKey) && list.Images.ContainsKey(page.ImageKey))
        {
            return list.Images[page.ImageKey];
        }

        return page.ImageIndex >= 0 && page.ImageIndex < list.Images.Count ? list.Images[page.ImageIndex] : null;
    }
}
