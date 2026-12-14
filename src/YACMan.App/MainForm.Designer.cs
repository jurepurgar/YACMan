#nullable enable

namespace YACMan.App;

partial class MainForm
{
    private System.ComponentModel.IContainer? components = null;

    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
        {
            components.Dispose();
        }
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        menuStrip = new MenuStrip();
        fileMenu = new ToolStripMenuItem();
        newFileMenuItem = new ToolStripMenuItem();
        openFileMenuItem = new ToolStripMenuItem();
        saveFileMenuItem = new ToolStripMenuItem();
        saveAsMenuItem = new ToolStripMenuItem();
        closeFileMenuItem = new ToolStripMenuItem();
        fileSeparator = new ToolStripSeparator();
        exitMenuItem = new ToolStripMenuItem();
        workspaceSplit = new SplitContainer();
        connectionTree = new TreeView();
        sessionPanel = new Panel();
        menuStrip.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)workspaceSplit).BeginInit();
        workspaceSplit.Panel1.SuspendLayout();
        workspaceSplit.Panel2.SuspendLayout();
        workspaceSplit.SuspendLayout();
        SuspendLayout();
        menuStrip.Items.AddRange(new ToolStripItem[] { fileMenu });
        fileMenu.Text = "&File";
        fileMenu.DropDownItems.AddRange(new ToolStripItem[] { newFileMenuItem, openFileMenuItem, saveFileMenuItem, saveAsMenuItem, closeFileMenuItem, fileSeparator, exitMenuItem });
        newFileMenuItem.Text = "&New...";
        newFileMenuItem.ShortcutKeys = Keys.Control | Keys.N;
        newFileMenuItem.Click += NewFileMenuItem_Click;
        openFileMenuItem.Text = "&Open...";
        openFileMenuItem.ShortcutKeys = Keys.Control | Keys.O;
        openFileMenuItem.Click += OpenFileMenuItem_Click;
        saveFileMenuItem.Text = "&Save";
        saveFileMenuItem.ShortcutKeys = Keys.Control | Keys.S;
        saveFileMenuItem.Enabled = false;
        saveFileMenuItem.Click += SaveFileMenuItem_Click;
        saveAsMenuItem.Text = "Save &As...";
        saveAsMenuItem.Enabled = false;
        saveAsMenuItem.Click += SaveAsMenuItem_Click;
        closeFileMenuItem.Text = "&Close File";
        closeFileMenuItem.Enabled = false;
        closeFileMenuItem.Click += CloseFileMenuItem_Click;
        exitMenuItem.Text = "E&xit";
        exitMenuItem.Click += ExitMenuItem_Click;
        workspaceSplit.Dock = DockStyle.Fill;
        workspaceSplit.Size = new Size(1000, 550);
        workspaceSplit.SplitterDistance = 240;
        workspaceSplit.Panel1.Controls.Add(connectionTree);
        workspaceSplit.Panel2.Controls.Add(sessionPanel);
        connectionTree.BorderStyle = BorderStyle.None;
        connectionTree.Dock = DockStyle.Fill;
        connectionTree.HideSelection = false;
        connectionTree.ShowNodeToolTips = true;
        connectionTree.AccessibleName = "Connection files";
        connectionTree.AfterSelect += ConnectionTree_AfterSelect;
        sessionPanel.Dock = DockStyle.Fill;
        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(1000, 600);
        Controls.Add(workspaceSplit);
        Controls.Add(menuStrip);
        MainMenuStrip = menuStrip;
        MinimumSize = new Size(650, 400);
        Name = "MainForm";
        Text = "YACMan";
        FormClosing += MainForm_FormClosing;
        menuStrip.ResumeLayout(false);
        menuStrip.PerformLayout();
        workspaceSplit.Panel1.ResumeLayout(false);
        workspaceSplit.Panel2.ResumeLayout(false);
        workspaceSplit.Panel2.PerformLayout();
        ((System.ComponentModel.ISupportInitialize)workspaceSplit).EndInit();
        workspaceSplit.ResumeLayout(false);
        ResumeLayout(false);
        PerformLayout();
    }

    private MenuStrip menuStrip = null!;
    private ToolStripMenuItem fileMenu = null!;
    private ToolStripMenuItem newFileMenuItem = null!;
    private ToolStripMenuItem openFileMenuItem = null!;
    private ToolStripMenuItem saveFileMenuItem = null!;
    private ToolStripMenuItem saveAsMenuItem = null!;
    private ToolStripMenuItem closeFileMenuItem = null!;
    private ToolStripSeparator fileSeparator = null!;
    private ToolStripMenuItem exitMenuItem = null!;
    private SplitContainer workspaceSplit = null!;
    private TreeView connectionTree = null!;
    private Panel sessionPanel = null!;
}
