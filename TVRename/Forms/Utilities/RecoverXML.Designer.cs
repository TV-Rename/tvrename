//
// Main website for TVRename is http://tvrename.com
//
// Source code available at https://github.com/TV-Rename/tvrename
//
// Copyright (c) TV Rename. This code is released under GPLv3 https://github.com/TV-Rename/tvrename/blob/master/LICENSE.md
//


namespace TVRename
{
    partial class RecoverXml
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(RecoverXml));
            bnOK = new Button();
            lbSettings = new ListBox();
            tableLayoutPanel1 = new TableLayoutPanel();
            panel4 = new Panel();
            label5 = new Label();
            lbTMDB = new ListBox();
            panel3 = new Panel();
            label4 = new Label();
            lbTVDB = new ListBox();
            panel2 = new Panel();
            label2 = new Label();
            lbTvMaze = new ListBox();
            panel1 = new Panel();
            label1 = new Label();
            label3 = new Label();
            lbHint = new Label();
            tableLayoutPanel2 = new TableLayoutPanel();
            bnCancel = new Button();
            tableLayoutPanel1.SuspendLayout();
            panel4.SuspendLayout();
            panel3.SuspendLayout();
            panel2.SuspendLayout();
            panel1.SuspendLayout();
            tableLayoutPanel2.SuspendLayout();
            SuspendLayout();
            // 
            // bnOK
            // 
            bnOK.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            bnOK.Location = new Point(848, 545);
            bnOK.Margin = new Padding(4, 3, 4, 3);
            bnOK.Name = "bnOK";
            bnOK.Size = new Size(88, 27);
            bnOK.TabIndex = 0;
            bnOK.Text = "OK";
            bnOK.UseVisualStyleBackColor = true;
            bnOK.Click += bnOK_Click;
            // 
            // lbSettings
            // 
            lbSettings.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lbSettings.FormattingEnabled = true;
            lbSettings.IntegralHeight = false;
            lbSettings.Location = new Point(0, 18);
            lbSettings.Margin = new Padding(4, 3, 4, 3);
            lbSettings.Name = "lbSettings";
            lbSettings.Size = new Size(184, 465);
            lbSettings.TabIndex = 1;
            // 
            // tableLayoutPanel1
            // 
            tableLayoutPanel1.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            tableLayoutPanel1.ColumnCount = 4;
            tableLayoutPanel1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25.8216F));
            tableLayoutPanel1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 39.4081F));
            tableLayoutPanel1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34.7352F));
            tableLayoutPanel1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 270F));
            tableLayoutPanel1.Controls.Add(panel4, 0, 0);
            tableLayoutPanel1.Controls.Add(panel3, 0, 0);
            tableLayoutPanel1.Controls.Add(panel2, 1, 0);
            tableLayoutPanel1.Controls.Add(panel1, 0, 0);
            tableLayoutPanel1.Location = new Point(4, 31);
            tableLayoutPanel1.Margin = new Padding(4, 3, 4, 3);
            tableLayoutPanel1.Name = "tableLayoutPanel1";
            tableLayoutPanel1.RowCount = 1;
            tableLayoutPanel1.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            tableLayoutPanel1.Size = new Size(1018, 490);
            tableLayoutPanel1.TabIndex = 2;
            // 
            // panel4
            // 
            panel4.Controls.Add(label5);
            panel4.Controls.Add(lbTMDB);
            panel4.Dock = DockStyle.Fill;
            panel4.Location = new Point(491, 3);
            panel4.Margin = new Padding(4, 3, 4, 3);
            panel4.Name = "panel4";
            panel4.Size = new Size(251, 484);
            panel4.TabIndex = 7;
            // 
            // label5
            // 
            label5.AutoSize = true;
            label5.Location = new Point(-4, 0);
            label5.Margin = new Padding(4, 0, 4, 0);
            label5.Name = "label5";
            label5.Size = new Size(102, 15);
            label5.TabIndex = 0;
            label5.Text = "TMDB local cache";
            // 
            // lbTMDB
            // 
            lbTMDB.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lbTMDB.FormattingEnabled = true;
            lbTMDB.IntegralHeight = false;
            lbTMDB.Location = new Point(0, 18);
            lbTMDB.Margin = new Padding(4, 3, 4, 3);
            lbTMDB.Name = "lbTMDB";
            lbTMDB.Size = new Size(250, 465);
            lbTMDB.TabIndex = 1;
            // 
            // panel3
            // 
            panel3.Controls.Add(label4);
            panel3.Controls.Add(lbTVDB);
            panel3.Dock = DockStyle.Fill;
            panel3.Location = new Point(197, 3);
            panel3.Margin = new Padding(4, 3, 4, 3);
            panel3.Name = "panel3";
            panel3.Size = new Size(286, 484);
            panel3.TabIndex = 6;
            // 
            // label4
            // 
            label4.AutoSize = true;
            label4.Location = new Point(-4, 0);
            label4.Margin = new Padding(4, 0, 4, 0);
            label4.Name = "label4";
            label4.Size = new Size(118, 15);
            label4.TabIndex = 0;
            label4.Text = "&TheTVDB local cache";
            // 
            // lbTVDB
            // 
            lbTVDB.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lbTVDB.FormattingEnabled = true;
            lbTVDB.IntegralHeight = false;
            lbTVDB.Location = new Point(0, 18);
            lbTVDB.Margin = new Padding(4, 3, 4, 3);
            lbTVDB.Name = "lbTVDB";
            lbTVDB.Size = new Size(286, 465);
            lbTVDB.TabIndex = 1;
            // 
            // panel2
            // 
            panel2.Controls.Add(label2);
            panel2.Controls.Add(lbTvMaze);
            panel2.Dock = DockStyle.Fill;
            panel2.Location = new Point(750, 3);
            panel2.Margin = new Padding(4, 3, 4, 3);
            panel2.Name = "panel2";
            panel2.Size = new Size(264, 484);
            panel2.TabIndex = 5;
            // 
            // label2
            // 
            label2.AutoSize = true;
            label2.Location = new Point(-4, 0);
            label2.Margin = new Padding(4, 0, 4, 0);
            label2.Name = "label2";
            label2.Size = new Size(131, 15);
            label2.TabIndex = 0;
            label2.Text = "&TheTVMaze local cache";
            // 
            // lbTvMaze
            // 
            lbTvMaze.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lbTvMaze.FormattingEnabled = true;
            lbTvMaze.IntegralHeight = false;
            lbTvMaze.Location = new Point(0, 18);
            lbTvMaze.Margin = new Padding(4, 3, 4, 3);
            lbTvMaze.Name = "lbTvMaze";
            lbTvMaze.Size = new Size(264, 465);
            lbTvMaze.TabIndex = 1;
            // 
            // panel1
            // 
            panel1.Controls.Add(label1);
            panel1.Controls.Add(lbSettings);
            panel1.Dock = DockStyle.Fill;
            panel1.Location = new Point(4, 3);
            panel1.Margin = new Padding(4, 3, 4, 3);
            panel1.Name = "panel1";
            panel1.Size = new Size(185, 484);
            panel1.TabIndex = 3;
            // 
            // label1
            // 
            label1.AutoSize = true;
            label1.Location = new Point(-4, 0);
            label1.Margin = new Padding(4, 0, 4, 0);
            label1.Name = "label1";
            label1.Size = new Size(113, 15);
            label1.TabIndex = 0;
            label1.Text = "&Application Settings";
            // 
            // label3
            // 
            label3.AutoSize = true;
            label3.Dock = DockStyle.Fill;
            label3.Location = new Point(4, 13);
            label3.Margin = new Padding(4, 0, 4, 0);
            label3.Name = "label3";
            label3.Size = new Size(1018, 15);
            label3.TabIndex = 1;
            label3.Text = "Select the versions of the settings files to use, then click OK.  Changes to your settings are not permanent, until you do a File->Save (or you exit and auto-save).";
            // 
            // lbHint
            // 
            lbHint.AutoSize = true;
            lbHint.Dock = DockStyle.Fill;
            lbHint.Font = new Font("Microsoft Sans Serif", 8.25F, FontStyle.Bold, GraphicsUnit.Point, 0);
            lbHint.Location = new Point(4, 0);
            lbHint.Margin = new Padding(4, 0, 4, 0);
            lbHint.Name = "lbHint";
            lbHint.Size = new Size(1018, 13);
            lbHint.TabIndex = 0;
            lbHint.Text = "<< Error Description >>";
            // 
            // tableLayoutPanel2
            // 
            tableLayoutPanel2.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            tableLayoutPanel2.ColumnCount = 1;
            tableLayoutPanel2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            tableLayoutPanel2.Controls.Add(lbHint, 0, 0);
            tableLayoutPanel2.Controls.Add(tableLayoutPanel1, 0, 2);
            tableLayoutPanel2.Controls.Add(label3, 0, 1);
            tableLayoutPanel2.Location = new Point(9, 14);
            tableLayoutPanel2.Margin = new Padding(4, 3, 4, 3);
            tableLayoutPanel2.Name = "tableLayoutPanel2";
            tableLayoutPanel2.RowCount = 3;
            tableLayoutPanel2.RowStyles.Add(new RowStyle());
            tableLayoutPanel2.RowStyles.Add(new RowStyle());
            tableLayoutPanel2.RowStyles.Add(new RowStyle());
            tableLayoutPanel2.Size = new Size(1026, 524);
            tableLayoutPanel2.TabIndex = 4;
            // 
            // bnCancel
            // 
            bnCancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            bnCancel.Location = new Point(940, 545);
            bnCancel.Margin = new Padding(4, 3, 4, 3);
            bnCancel.Name = "bnCancel";
            bnCancel.Size = new Size(88, 27);
            bnCancel.TabIndex = 5;
            bnCancel.Text = "Cancel";
            bnCancel.UseVisualStyleBackColor = true;
            bnCancel.Click += bnCancel_Click;
            // 
            // RecoverXml
            // 
            AcceptButton = bnOK;
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(1056, 579);
            Controls.Add(bnCancel);
            Controls.Add(tableLayoutPanel2);
            Controls.Add(bnOK);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            Icon = (Icon)resources.GetObject("$this.Icon");
            Margin = new Padding(4, 3, 4, 3);
            Name = "RecoverXml";
            StartPosition = FormStartPosition.CenterParent;
            Text = "TV Rename Recover";
            Load += RecoverXML_Load;
            tableLayoutPanel1.ResumeLayout(false);
            panel4.ResumeLayout(false);
            panel4.PerformLayout();
            panel3.ResumeLayout(false);
            panel3.PerformLayout();
            panel2.ResumeLayout(false);
            panel2.PerformLayout();
            panel1.ResumeLayout(false);
            panel1.PerformLayout();
            tableLayoutPanel2.ResumeLayout(false);
            tableLayoutPanel2.PerformLayout();
            ResumeLayout(false);

        }


        #endregion

        private System.Windows.Forms.Label lbHint;
        private System.Windows.Forms.TableLayoutPanel tableLayoutPanel2;
        private System.Windows.Forms.Button bnCancel;

        private System.Windows.Forms.Button bnOK;
        private System.Windows.Forms.ListBox lbSettings;


        private System.Windows.Forms.TableLayoutPanel tableLayoutPanel1;
        private System.Windows.Forms.Panel panel2;
        private System.Windows.Forms.Label label2;
        private System.Windows.Forms.ListBox lbTvMaze;

        private System.Windows.Forms.Panel panel1;
        private System.Windows.Forms.Label label1;
        private System.Windows.Forms.Label label3;
        private System.Windows.Forms.Panel panel3;
        private System.Windows.Forms.Label label4;
        private System.Windows.Forms.ListBox lbTVDB;
        private System.Windows.Forms.Panel panel4;
        private System.Windows.Forms.Label label5;
        private System.Windows.Forms.ListBox lbTMDB;
    }
}
