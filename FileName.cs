using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using static AttributeExplorer.MainForm;

namespace AttributeExplorer
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    public sealed class PropertyValue
    {
        public PROPERTYKEY Key;
        public string FriendlyName = "";
        public string TechnicalName = "";
        public string DisplayValue = "";
        public object? RawValue;
        public ushort Vt;
        public bool IsWritable;
    }

    public sealed class FileSnapshot
    {
        public string Path = "";
        public FileAttributes Attributes;
        public DateTime CreationLocal;
        public DateTime ModifiedLocal;
        public DateTime AccessedLocal;
        public long Size;
        public string Owner = "";
        public List<PropertyValue> ShellProperties = new List<PropertyValue>();
        public List<string> AlternateStreams = new List<string>();
        public List<FileSystemAccessRule> AccessRules = new List<FileSystemAccessRule>();
    }

    public sealed class MainForm : Form
    {
        // ---------------- controls ----------------
        private TextBox txtPath = null!;
        private Button btnBrowse = null!;
        private Button btnRefresh = null!;
        private Button btnRevert = null!;
        private ListView lvMetadata = null!;
        private ListView lvPermissions = null!;
        private TextBox txtFilter = null!;
        private CheckBox chkTechnicalNames = null!;
        private GroupBox grpAttributes = null!;
        private CheckBox chkReadOnly = null!, chkHidden = null!, chkSystem = null!, chkArchive = null!, chkNormal = null!, chkTemp = null!, chkOffline = null!, chkNotContentIndexed = null!;
        private DateTimePicker dtCreated = null!, dtModified = null!, dtAccessed = null!;
        private NumericUpDown nudCreatedMs = null!, nudModifiedMs = null!, nudAccessedMs = null!;
        private RadioButton rbLocal = null!, rbUtc = null!;
        private Button btnApplyAttributes = null!, btnApplyTimes = null!, btnNowCreated = null!, btnNowModified = null!, btnNowAccessed = null!;
        private StatusStrip statusStrip = null!;
        private ToolStripStatusLabel statusLabel = null!;
        private ToolStripProgressBar statusProgress = null!;
        private Button btnAddStream = null!, btnDeleteStream = null!;
        private ListBox lstStreams = null!;
        private Button btnExportCsv = null!;
        private TabControl tabs = null!;
        private TabPage tabMain = null!, tabStreams = null!, tabOwner = null!, tabPermissions = null!;
        private TextBox txtOwner = null!;
        private Button btnApplyOwner = null!;
        private Button btnAddTrustedInstaller = null!, btnAddSystem = null!;
        private Button btnRunAsSystem = null!;
        private Label lblLoadedWarning = null!;
        private SplitContainer mainSplit = null!;
        private TableLayoutPanel root = null!;
        private ToolTip tips = null!;

        // ---------------- state ----------------
        private string? currentFile;
        private FileSnapshot? originalSnapshot;
        private bool loading;
        private bool dirty;
        private string? lastDirectory;
        private int ownerClickCount = 0;
        private readonly Stack<UndoSnapshot> undoStack = new Stack<UndoSnapshot>();
        private readonly Stack<List<BatchSnapshot>> batchUndoStack = new Stack<List<BatchSnapshot>>();

        public MainForm()
        {
            Text = "AttributeExplorer";
            Width = 1000;
            Height = 820;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(720, 560);
            KeyPreview = true;
            AllowDrop = true;
            DragEnter += (s, e) => { if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += MainForm_DragDrop;
            KeyDown += MainForm_KeyDown;
            FormClosing += MainForm_FormClosing;
            Resize += (s, e) => { if (mainSplit != null && mainSplit.IsHandleCreated) mainSplit.Invalidate(); };

            tips = new ToolTip
            {
                AutoPopDelay = 12000,
                InitialDelay = 400,
                ReshowDelay = 100,
                ShowAlways = true
            };

            LoadSettings();
            BuildLayout();
            BuildExtraTabs();
            AttachTooltips();
            SetControlsEnabled(false);
        }

        // =====================================================================
        // LAYOUT
        // =====================================================================
        private void BuildLayout()
        {
            SuspendLayout();

            root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(6)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            root.Controls.Add(BuildPathBar(), 0, 0);
            root.Controls.Add(BuildFilterBar(), 0, 1);

            tabs = new TabControl { Dock = DockStyle.Fill };
            tabMain = new TabPage("Metadata");
            tabStreams = new TabPage("Alternate Streams");
            tabOwner = new TabPage("Owner");
            tabPermissions = new TabPage("Permissions");
            tabs.TabPages.AddRange(new[] { tabMain, tabStreams, tabOwner, tabPermissions });
            root.Controls.Add(tabs, 0, 2);

            statusStrip = new StatusStrip { Dock = DockStyle.Fill, SizingGrip = true };
            statusLabel = new ToolStripStatusLabel("Select a file to begin.") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            statusProgress = new ToolStripProgressBar { Visible = false, Width = 140 };
            statusStrip.Items.Add(statusLabel);
            statusStrip.Items.Add(statusProgress);
            root.Controls.Add(statusStrip, 0, 3);

            tabMain.Controls.Add(BuildMetadataTab());
            tabStreams.Controls.Add(BuildStreamsTab());
            tabOwner.Controls.Add(BuildOwnerTab());
            tabPermissions.Controls.Add(BuildPermissionsTab());

            Controls.Add(root);
            ResumeLayout(true);
        }

        private Control BuildPathBar()
        {
            var top = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 4)
            };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            top.Controls.Add(new Label { Text = "File:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoSize = true, Margin = new Padding(0, 6, 6, 0) }, 0, 0);

            txtPath = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 5, 6, 5) };
            top.Controls.Add(txtPath, 1, 0);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0)
            };
            btnBrowse = new Button { Text = "Browse...", AutoSize = true };
            btnBrowse.Click += BtnBrowse_Click;
            btnRefresh = new Button { Text = "Refresh", AutoSize = true };
            btnRefresh.Click += BtnRefresh_Click;
            buttons.Controls.Add(btnBrowse);
            buttons.Controls.Add(btnRefresh);
            top.Controls.Add(buttons, 2, 0);
            return top;
        }

        private Control BuildFilterBar()
        {
            var filter = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 4,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 4)
            };
            filter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            filter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            filter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            filter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            filter.Controls.Add(new Label { Text = "Filter:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoSize = true, Margin = new Padding(0, 6, 6, 0) }, 0, 0);

            txtFilter = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 5, 6, 5) };
            txtFilter.TextChanged += (s, e) => ApplyFilter();
            filter.Controls.Add(txtFilter, 1, 0);

            chkTechnicalNames = new CheckBox { Text = "Technical Names", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill };
            chkTechnicalNames.CheckedChanged += (s, e) => RefreshListNames();
            filter.Controls.Add(chkTechnicalNames, 2, 0);

            btnExportCsv = new Button { Text = "Export CSV", AutoSize = true, Margin = new Padding(6, 4, 0, 4) };
            btnExportCsv.Click += BtnExportCsv_Click;
            filter.Controls.Add(btnExportCsv, 3, 0);
            return filter;
        }

        private Control BuildMetadataTab()
        {
            mainSplit = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal
            };
            mainSplit.HandleCreated += (s, e) =>
            {
                try { mainSplit.SplitterDistance = Math.Max(150, mainSplit.Height / 2); }
                catch (InvalidOperationException) { }
                catch (ArgumentException) { }
            };

            lvMetadata = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = true,
                HideSelection = false,
                LabelEdit = false
            };
            lvMetadata.Columns.Add("Property", 240);
            lvMetadata.Columns.Add("Value", 620);
            lvMetadata.ColumnClick += LvMetadata_ColumnClick;
            lvMetadata.MouseDoubleClick += LvMetadata_MouseDoubleClick;
            var ctx = new ContextMenuStrip();
            ctx.Items.Add("Copy cell", null, (s, e) => CopySelectedCell());
            ctx.Items.Add("Copy all", null, (s, e) => CopyAll());
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add("Export as CSV…", null, (s, e) => ExportList("csv"));
            ctx.Items.Add("Export as JSON…", null, (s, e) => ExportList("json"));
            ctx.Items.Add("Export as Markdown…", null, (s, e) => ExportList("md"));
            lvMetadata.ContextMenuStrip = ctx;
            mainSplit.Panel1.Controls.Add(lvMetadata);

            var editors = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            editors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            editors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            editors.Controls.Add(BuildAttributesGroup(), 0, 0);
            editors.Controls.Add(BuildTimestampsGroup(), 1, 0);
            mainSplit.Panel2.Controls.Add(editors);

            return mainSplit;
        }

        private Control BuildAttributesGroup()
        {
            grpAttributes = new GroupBox { Text = "File Attributes", Dock = DockStyle.Fill, Padding = new Padding(8) };
            var attrGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 5
            };
            attrGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            attrGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            for (int i = 0; i < 5; i++)
                attrGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            chkReadOnly = new CheckBox { Text = "ReadOnly", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            chkHidden = new CheckBox { Text = "Hidden", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            chkSystem = new CheckBox { Text = "System", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            chkArchive = new CheckBox { Text = "Archive", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            chkNormal = new CheckBox { Text = "Normal", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            chkTemp = new CheckBox { Text = "Temporary", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            chkOffline = new CheckBox { Text = "Offline", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            chkNotContentIndexed = new CheckBox { Text = "NotContentIndexed", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            foreach (var cb in new[] { chkReadOnly, chkHidden, chkSystem, chkArchive, chkNormal, chkTemp, chkOffline, chkNotContentIndexed })
                cb.CheckedChanged += AttributeChanged;

            attrGrid.Controls.Add(chkReadOnly, 0, 0);
            attrGrid.Controls.Add(chkHidden, 0, 1);
            attrGrid.Controls.Add(chkSystem, 0, 2);
            attrGrid.Controls.Add(chkArchive, 0, 3);
            attrGrid.Controls.Add(chkNormal, 0, 4);
            attrGrid.Controls.Add(chkTemp, 1, 0);
            attrGrid.Controls.Add(chkOffline, 1, 1);
            attrGrid.Controls.Add(chkNotContentIndexed, 1, 2);

            btnApplyAttributes = new Button { Text = "Apply Attributes", AutoSize = true, Margin = new Padding(4) };
            btnApplyAttributes.Click += BtnApplyAttributes_Click;
            attrGrid.Controls.Add(btnApplyAttributes, 1, 4);

            grpAttributes.Controls.Add(attrGrid);
            return grpAttributes;
        }

        private Control BuildTimestampsGroup()
        {
            var grpTimes = new GroupBox { Text = "Timestamps", Dock = DockStyle.Fill, Padding = new Padding(8) };
            var timeGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 6 };
            timeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            timeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            timeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            timeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int i = 0; i < 5; i++)
                timeGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            timeGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            dtCreated = MakePicker();
            dtModified = MakePicker();
            dtAccessed = MakePicker();
            dtCreated.ValueChanged += (s, e) => MarkDirty();
            dtModified.ValueChanged += (s, e) => MarkDirty();
            dtAccessed.ValueChanged += (s, e) => MarkDirty();
            nudCreatedMs = MakeMs();
            nudModifiedMs = MakeMs();
            nudAccessedMs = MakeMs();

            btnNowCreated = new Button { Text = "Now", AutoSize = true };
            btnNowModified = new Button { Text = "Now", AutoSize = true };
            btnNowAccessed = new Button { Text = "Now", AutoSize = true };
            btnNowCreated.Click += (s, e) => { SetPickerNow(dtCreated, nudCreatedMs); MarkDirty(); };
            btnNowModified.Click += (s, e) => { SetPickerNow(dtModified, nudModifiedMs); MarkDirty(); };
            btnNowAccessed.Click += (s, e) => { SetPickerNow(dtAccessed, nudAccessedMs); MarkDirty(); };

            timeGrid.Controls.Add(new Label { Text = "Created:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoSize = true }, 0, 0);
            timeGrid.Controls.Add(dtCreated, 1, 0);
            timeGrid.Controls.Add(nudCreatedMs, 2, 0);
            timeGrid.Controls.Add(btnNowCreated, 3, 0);
            timeGrid.Controls.Add(new Label { Text = "Modified:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoSize = true }, 0, 1);
            timeGrid.Controls.Add(dtModified, 1, 1);
            timeGrid.Controls.Add(nudModifiedMs, 2, 1);
            timeGrid.Controls.Add(btnNowModified, 3, 1);
            timeGrid.Controls.Add(new Label { Text = "Accessed:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoSize = true }, 0, 2);
            timeGrid.Controls.Add(dtAccessed, 1, 2);
            timeGrid.Controls.Add(nudAccessedMs, 2, 2);
            timeGrid.Controls.Add(btnNowAccessed, 3, 2);

            var tzPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
            rbLocal = new RadioButton { Text = "Local", Checked = true, AutoSize = true, Margin = new Padding(0, 6, 8, 0) };
            rbUtc = new RadioButton { Text = "UTC", AutoSize = true, Margin = new Padding(0, 6, 8, 0) };
            rbLocal.CheckedChanged += (s, e) => RefreshPickers();
            rbUtc.CheckedChanged += (s, e) => RefreshPickers();
            tzPanel.Controls.Add(new Label { Text = "Write as:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
            tzPanel.Controls.Add(rbLocal);
            tzPanel.Controls.Add(rbUtc);
            timeGrid.Controls.Add(tzPanel, 0, 3);
            timeGrid.SetColumnSpan(tzPanel, 4);

            btnApplyTimes = new Button { Text = "Apply Timestamps", Dock = DockStyle.Fill };
            btnApplyTimes.Click += BtnApplyTimes_Click;
            btnRevert = new Button { Text = "Revert", Dock = DockStyle.Fill };
            btnRevert.Click += BtnRevert_Click;
            timeGrid.Controls.Add(btnApplyTimes, 0, 4);
            timeGrid.SetColumnSpan(btnApplyTimes, 2);
            timeGrid.Controls.Add(btnRevert, 2, 4);
            timeGrid.SetColumnSpan(btnRevert, 2);

            lblLoadedWarning = new Label { Dock = DockStyle.Fill, ForeColor = Color.DarkRed, TextAlign = ContentAlignment.MiddleLeft, AutoSize = true };
            timeGrid.Controls.Add(lblLoadedWarning, 0, 5);
            timeGrid.SetColumnSpan(lblLoadedWarning, 4);

            grpTimes.Controls.Add(timeGrid);
            return grpTimes;
        }

        private Control BuildStreamsTab()
        {
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            split.HandleCreated += (s, e) => { try { split.SplitterDistance = Math.Max(180, split.Width / 3); } catch { } };

            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(6) };
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lstStreams = new ListBox { Dock = DockStyle.Fill };
            left.Controls.Add(lstStreams, 0, 0);
            var streamButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
            btnAddStream = new Button { Text = "Add Stream", AutoSize = true };
            btnDeleteStream = new Button { Text = "Delete Stream", AutoSize = true };
            btnAddStream.Click += BtnAddStream_Click;
            btnDeleteStream.Click += BtnDeleteStream_Click;
            streamButtons.Controls.Add(btnAddStream);
            streamButtons.Controls.Add(btnDeleteStream);
            left.Controls.Add(streamButtons, 0, 1);
            split.Panel1.Controls.Add(left);

            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(4) };
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var txtPreview = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, ReadOnly = true, Name = "txtStreamPreview" };
            right.Controls.Add(txtPreview, 0, 0);
            var previewButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
            var btnSaveStream = new Button { Text = "Save stream to file…", AutoSize = true };
            var btnRenameStream = new Button { Text = "Rename stream", AutoSize = true };
            previewButtons.Controls.Add(btnSaveStream);
            previewButtons.Controls.Add(btnRenameStream);
            right.Controls.Add(previewButtons, 0, 1);
            split.Panel2.Controls.Add(right);

            lstStreams.SelectedIndexChanged += (s, e) => PreviewStream(txtPreview);
            btnSaveStream.Click += (s, e) => SaveSelectedStream();
            btnRenameStream.Click += (s, e) => RenameSelectedStream();

            return split;
        }

        private Control BuildOwnerTab()
        {
            var ownerPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Padding = new Padding(6) };
            ownerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ownerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ownerPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            ownerPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            ownerPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            ownerPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            ownerPanel.Controls.Add(new Label { Text = "Owner:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoSize = true, Margin = new Padding(0, 6, 6, 0) }, 0, 0);
            txtOwner = new TextBox { Dock = DockStyle.Fill };
            ownerPanel.Controls.Add(txtOwner, 1, 0);

            var cb = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
            cb.Items.AddRange(new object[]
            {
                "NT AUTHORITY\\SYSTEM",
                "NT SERVICE\\TrustedInstaller",
                "BUILTIN\\Administrators",
                "BUILTIN\\Users",
                Environment.UserDomainName + "\\" + Environment.UserName
            });
            cb.TextChanged += (s, e) => { if (!string.IsNullOrEmpty(cb.Text)) txtOwner.Text = cb.Text; };
            ownerPanel.Controls.Add(cb, 1, 1);

            btnApplyOwner = new Button { Text = "Apply Owner", AutoSize = true };
            btnApplyOwner.Click += BtnApplyOwner_Click;
            ownerPanel.Controls.Add(btnApplyOwner, 1, 2);
            return ownerPanel;
        }

        private Control BuildPermissionsTab()
        {
            var permPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(6) };
            permPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            permPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            permPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lvPermissions = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true
            };
            lvPermissions.Columns.Add("Identity", 200);
            lvPermissions.Columns.Add("Type", 80);
            lvPermissions.Columns.Add("Rights", 300);
            lvPermissions.Columns.Add("Inherited", 80);
            permPanel.Controls.Add(lvPermissions, 0, 0);

            var row1 = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
            btnAddSystem = new Button { Text = "Add SYSTEM Full Control", AutoSize = true };
            btnAddSystem.Click += (s, e) => AddSpecialPermission("NT AUTHORITY\\SYSTEM");
            btnAddTrustedInstaller = new Button { Text = "Add TrustedInstaller Full Control", AutoSize = true };
            btnAddTrustedInstaller.Click += (s, e) => AddSpecialPermission("NT SERVICE\\TrustedInstaller");
            var btnRefreshPerms = new Button { Text = "Refresh Permissions", AutoSize = true };
            btnRefreshPerms.Click += (s, e) => LoadPermissions();
            btnRunAsSystem = new Button { Text = "Run as SYSTEM (PsExec)", AutoSize = true, BackColor = Color.LightCoral };
            btnRunAsSystem.Click += BtnRunAsSystem_Click;
            row1.Controls.Add(btnAddSystem);
            row1.Controls.Add(btnAddTrustedInstaller);
            row1.Controls.Add(btnRefreshPerms);
            row1.Controls.Add(btnRunAsSystem);
            permPanel.Controls.Add(row1, 0, 1);

            var row2 = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
            var btnRemove = new Button { Text = "Remove Selected ACE", AutoSize = true };
            btnRemove.Click += (s, e) => RemoveSelectedAce();
            var btnBreak = new Button { Text = "Break Inheritance", AutoSize = true };
            btnBreak.Click += (s, e) => BreakInheritance();
            var btnCustom = new Button { Text = "Add Custom ACE…", AutoSize = true };
            btnCustom.Click += (s, e) => AddCustomAce();
            row2.Controls.Add(btnRemove);
            row2.Controls.Add(btnBreak);
            row2.Controls.Add(btnCustom);
            permPanel.Controls.Add(row2, 0, 2);

            return permPanel;
        }

        // =====================================================================
        // EXTRA TABS (Batch, Presets, Folders, Digital Signature)
        // =====================================================================
        private void BuildExtraTabs()
        {
            BuildBatchTab();
            BuildPresetsTab();
            BuildFoldersTab();
            BuildSignatureTab();
        }

        private void BuildBatchTab()
        {
            var page = new TabPage("Batch");
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(6) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
            var btnAddFiles = new Button { Text = "Add Files…", AutoSize = true };
            var btnAddFolder = new Button { Text = "Add Folder…", AutoSize = true };
            var btnClear = new Button { Text = "Clear", AutoSize = true };
            top.Controls.Add(btnAddFiles);
            top.Controls.Add(btnAddFolder);
            top.Controls.Add(btnClear);
            root.Controls.Add(top, 0, 0);

            var lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, Name = "lvBatch" };
            lv.Columns.Add("Path", 500);
            lv.Columns.Add("Size", 100);
            lv.Columns.Add("Attributes", 200);
            root.Controls.Add(lv, 0, 1);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
            var btnApplyAttrs = new Button { Text = "Apply Attributes to All…", AutoSize = true };
            var btnApplyTimes = new Button { Text = "Apply Timestamps to All…", AutoSize = true };
            var btnApplyOwner = new Button { Text = "Apply Owner to All…", AutoSize = true };
            var btnPreset = new Button { Text = "Preset Combos…", AutoSize = true };
            var btnUndo = new Button { Text = "Undo Last Apply", AutoSize = true, Enabled = false };
            bottom.Controls.Add(btnApplyAttrs);
            bottom.Controls.Add(btnApplyTimes);
            bottom.Controls.Add(btnApplyOwner);
            bottom.Controls.Add(btnPreset);
            bottom.Controls.Add(btnUndo);
            root.Controls.Add(bottom, 0, 2);

            void RefreshList()
            {
                lv.BeginUpdate();
                lv.Items.Clear();
                foreach (var p in BatchPaths(lv))
                {
                    try
                    {
                        var fi = new FileInfo(p);
                        if (!fi.Exists) continue;
                        var it = new ListViewItem(p);
                        it.SubItems.Add(fi.Length.ToString("N0"));
                        it.SubItems.Add(fi.Attributes.ToString());
                        lv.Items.Add(it);
                    }
                    catch { }
                }
                lv.EndUpdate();
            }

            btnAddFiles.Click += (s, e) =>
            {
                using var ofd = new OpenFileDialog { Multiselect = true, Filter = "All files (*.*)|*.*" };
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                foreach (var f in ofd.FileNames) AddBatchPath(lv, f);
                RefreshList();
            };
            btnAddFolder.Click += (s, e) =>
            {
                using var fbd = new FolderBrowserDialog();
                if (fbd.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(fbd.SelectedPath, "*", SearchOption.AllDirectories))
                        AddBatchPath(lv, f);
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message); }
                RefreshList();
            };
            btnClear.Click += (s, e) => lv.Items.Clear();
            btnApplyAttrs.Click += (s, e) => BatchApplyAttributes(lv);
            btnApplyTimes.Click += (s, e) => BatchApplyTimes(lv);
            btnApplyOwner.Click += (s, e) => BatchApplyOwner(lv);
            btnPreset.Click += (s, e) => ShowBatchPresets(lv);
            btnUndo.Click += (s, e) =>
            {
                if (batchUndoStack.Count == 0) return;
                var snap = batchUndoStack.Pop();
                foreach (var entry in snap)
                {
                    try
                    {
                        File.SetAttributes(entry.Path, entry.Attributes);
                        File.SetCreationTime(entry.Path, entry.Created);
                        File.SetLastWriteTime(entry.Path, entry.Modified);
                        File.SetLastAccessTime(entry.Path, entry.Accessed);
                    }
                    catch { }
                }
                btnUndo.Enabled = batchUndoStack.Count > 0;
                RefreshList();
            };

            page.Controls.Add(root);
            tabs.TabPages.Add(page);
        }

        private void BuildPresetsTab()
        {
            var page = new TabPage("Presets");
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(6) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
            var txtName = new TextBox { Width = 200, PlaceholderText = "Preset name", Name = "txtPresetName" };
            var btnSave = new Button { Text = "Save current as preset", AutoSize = true };
            var btnDelete = new Button { Text = "Delete selected", AutoSize = true };
            top.Controls.Add(txtName);
            top.Controls.Add(btnSave);
            top.Controls.Add(btnDelete);
            root.Controls.Add(top, 0, 0);

            var lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, Name = "lvPresets" };
            lv.Columns.Add("Name", 200);
            lv.Columns.Add("Attributes", 300);
            lv.Columns.Add("Owner", 200);
            root.Controls.Add(lv, 0, 1);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
            var btnApply = new Button { Text = "Apply to batch files", AutoSize = true };
            bottom.Controls.Add(btnApply);
            root.Controls.Add(bottom, 0, 2);

            void RefreshPresets()
            {
                lv.Items.Clear();
                foreach (var p in LoadPresets())
                {
                    var it = new ListViewItem(p.Name);
                    it.SubItems.Add(p.Attributes);
                    it.SubItems.Add(p.Owner);
                    it.Tag = p;
                    lv.Items.Add(it);
                }
            }
            RefreshPresets();

            btnSave.Click += (s, e) =>
            {
                var name = txtName.Text.Trim();
                if (name.Length == 0) { MessageBox.Show(this, "Enter a name."); return; }
                var attrs = string.Join(",", new[] { chkReadOnly, chkHidden, chkSystem, chkArchive, chkNormal, chkTemp, chkOffline, chkNotContentIndexed }.Where(c => c.Checked).Select(c => c.Text));
                var owner = txtOwner?.Text ?? "";
                var list = LoadPresets();
                list.RemoveAll(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                list.Add(new Preset { Name = name, Attributes = attrs, Owner = owner });
                SavePresets(list);
                RefreshPresets();
            };
            btnDelete.Click += (s, e) =>
            {
                if (lv.SelectedItems.Count == 0) return;
                var name = lv.SelectedItems[0].Text;
                var list = LoadPresets();
                list.RemoveAll(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                SavePresets(list);
                RefreshPresets();
            };
            btnApply.Click += (s, e) =>
            {
                if (lv.SelectedItems.Count == 0) return;
                if (lv.SelectedItems[0].Tag is not Preset p) return;
                var batchPage = tabs.TabPages.Cast<TabPage>().FirstOrDefault(t => t.Text == "Batch");
                if (batchPage == null) return;
                var fileList = FindAll<ListView>(batchPage).FirstOrDefault(l => l.Name == "lvBatch");
                if (fileList == null) return;
                var attr = (FileAttributes)0;
                if (!string.IsNullOrEmpty(p.Attributes))
                    foreach (var a in p.Attributes.Split(','))
                        if (Enum.TryParse<FileAttributes>(a.Trim(), out var fa)) attr |= fa;
                foreach (ListViewItem it in fileList.Items)
                    try { File.SetAttributes(it.Text, attr); } catch { }
                MessageBox.Show(this, $"Applied preset '{p.Name}' to {fileList.Items.Count} file(s).");
            };

            page.Controls.Add(root);
            tabs.TabPages.Add(page);
        }

        private void BuildFoldersTab()
        {
            var page = new TabPage("Folders");
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, Padding = new Padding(6) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var txtPath = new TextBox { Dock = DockStyle.Fill };
            root.Controls.Add(new Label { Text = "Folder:", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
            root.Controls.Add(txtPath, 1, 0);

            var btnBrowse = new Button { Text = "Browse…", AutoSize = true };
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
            row.Controls.Add(btnBrowse);
            root.Controls.Add(row, 1, 1);

            var chkRecursive = new CheckBox { Text = "Recursive", AutoSize = true, Checked = true };
            root.Controls.Add(chkRecursive, 1, 2);

            var lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
            lv.Columns.Add("Path", 600);
            lv.Columns.Add("Type", 100);
            lv.Columns.Add("Attributes", 200);
            root.SetColumnSpan(lv, 2);
            root.Controls.Add(lv, 0, 3);

            btnBrowse.Click += (s, e) =>
            {
                using var fbd = new FolderBrowserDialog();
                if (fbd.ShowDialog(this) != DialogResult.OK) return;
                txtPath.Text = fbd.SelectedPath;
                lv.Items.Clear();
                try
                {
                    var opt = chkRecursive.Checked ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                    foreach (var f in Directory.EnumerateFileSystemEntries(fbd.SelectedPath, "*", opt))
                    {
                        try
                        {
                            var attr = File.GetAttributes(f);
                            var it = new ListViewItem(f);
                            it.SubItems.Add((attr & FileAttributes.Directory) != 0 ? "Dir" : "File");
                            it.SubItems.Add(attr.ToString());
                            lv.Items.Add(it);
                        }
                        catch { }
                    }
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message); }
            };

            page.Controls.Add(root);
            tabs.TabPages.Add(page);
        }

        private void BuildSignatureTab()
        {
            var page = new TabPage("Digital Signature");
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(6) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var btnCheck = new Button { Text = "Check signature", AutoSize = true };
            root.Controls.Add(btnCheck, 0, 0);

            var lblResult = new Label { AutoSize = true, Font = new Font("Segoe UI", 10, FontStyle.Bold) };
            root.SetColumnSpan(lblResult, 2);
            root.Controls.Add(lblResult, 0, 1);

            var txtDetails = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9) };
            root.SetColumnSpan(txtDetails, 2);
            root.Controls.Add(txtDetails, 0, 2);

            btnCheck.Click += (s, e) =>
            {
                txtDetails.Clear();
                lblResult.Text = "";
                var file = currentFile;
                if (string.IsNullOrEmpty(file) || !File.Exists(file))
                {
                    lblResult.ForeColor = Color.DarkRed;
                    lblResult.Text = "No file loaded.";
                    return;
                }
                try
                {
                    var cert = X509Certificate.CreateFromSignedFile(file);
                    var cert2 = new X509Certificate2(cert);
                    var chain = new X509Chain { ChainPolicy = { RevocationMode = X509RevocationMode.NoCheck } };
                    var valid = chain.Build(cert2);

                    lblResult.ForeColor = valid ? Color.DarkGreen : Color.DarkRed;
                    lblResult.Text = valid ? "Signature: VALID" : "Signature: PRESENT (chain not fully trusted)";

                    var sb = new StringBuilder();
                    sb.AppendLine($"Subject:       {cert2.Subject}");
                    sb.AppendLine($"Issuer:        {cert2.Issuer}");
                    sb.AppendLine($"Serial:        {cert2.SerialNumber}");
                    sb.AppendLine($"Thumbprint:    {cert2.Thumbprint}");
                    sb.AppendLine($"Not Before:    {cert2.NotBefore:yyyy-MM-dd HH:mm:ss}");
                    sb.AppendLine($"Not After:     {cert2.NotAfter:yyyy-MM-dd HH:mm:ss}");
                    sb.AppendLine();
                    sb.AppendLine("Chain:");
                    foreach (var el in chain.ChainElements)
                        sb.AppendLine($"  {el.Certificate.Subject}  -> {el.Certificate.Issuer}");
                    sb.AppendLine();
                    sb.AppendLine("Chain Status:");
                    foreach (var st in chain.ChainStatus)
                        sb.AppendLine($"  {st.Status}: {st.StatusInformation.Trim()}");
                    txtDetails.Text = sb.ToString();
                }
                catch (Exception ex)
                {
                    lblResult.ForeColor = Color.DarkRed;
                    lblResult.Text = "Signature: NONE (or unreadable)";
                    txtDetails.Text = ex.Message;
                }
            };

            page.Controls.Add(root);
            tabs.TabPages.Add(page);
        }

        // =====================================================================
        // TOOLTIPS (neutral/factual voice for every control)
        // =====================================================================
        private void AttachTooltips()
        {
            // Metadata > Attributes
            tips.SetToolTip(chkReadOnly, "Sets FILE_ATTRIBUTE_READONLY. Prevents writes by non-owners but does not prevent deletion.");
            tips.SetToolTip(chkHidden, "Sets FILE_ATTRIBUTE_HIDDEN. Excludes the file from the default Explorer view.");
            tips.SetToolTip(chkSystem, "Sets FILE_ATTRIBUTE_SYSTEM. Typically used by operating system files; rarely needed for user files.");
            tips.SetToolTip(chkArchive, "Sets FILE_ATTRIBUTE_ARCHIVE. Set when the file changes and cleared by backup software after archiving.");
            tips.SetToolTip(chkNormal, "Sets FILE_ATTRIBUTE_NORMAL. Only valid when no other attribute is set; checking this clears all others.");
            tips.SetToolTip(chkTemp, "Sets FILE_ATTRIBUTE_TEMPORARY. The OS may keep the file's contents in memory and delete it when space is needed.");
            tips.SetToolTip(chkOffline, "Sets FILE_ATTRIBUTE_OFFLINE. Indicates the file's contents are not immediately available locally and triggers a recall on access.");
            tips.SetToolTip(chkNotContentIndexed, "Sets FILE_ATTRIBUTE_NOT_CONTENT_INDEXED. Excludes the file from Windows Search indexing.");

            // Metadata > Timestamps
            tips.SetToolTip(dtCreated, "The file's creation time. Windows may hide this in some views; it can still be set with write access.");
            tips.SetToolTip(dtModified, "The file's last-write time. Displayed by Explorer as 'Date modified'.");
            tips.SetToolTip(dtAccessed, "The file's last-access time. NTFS updates this lazily, so it may not reflect every read.");
            tips.SetToolTip(nudCreatedMs, "Milliseconds component of the creation time (0 to 999). NTFS stores 100 ns units, so 1 ms is the practical precision here.");
            tips.SetToolTip(nudModifiedMs, "Milliseconds component of the last-write time (0 to 999). NTFS stores 100 ns units, so 1 ms is the practical precision here.");
            tips.SetToolTip(nudAccessedMs, "Milliseconds component of the last-access time (0 to 999). NTFS stores 100 ns units, so 1 ms is the practical precision here.");
            tips.SetToolTip(rbLocal, "Writes the timestamps using the standard local-time APIs. This matches normal user expectations.");
            tips.SetToolTip(rbUtc, "Writes the timestamps using the UTC variants of the APIs. Use this when you have known UTC timestamps.");
            tips.SetToolTip(btnNowCreated, "Fills the Created picker with the current time, matching the Local/UTC setting.");
            tips.SetToolTip(btnNowModified, "Fills the Modified picker with the current time, matching the Local/UTC setting.");
            tips.SetToolTip(btnNowAccessed, "Fills the Accessed picker with the current time, matching the Local/UTC setting.");
            tips.SetToolTip(btnApplyTimes, "Writes all three timestamps to disk. A confirmation dialog shows the before/after values first.");
            tips.SetToolTip(btnRevert, "Reloads the file from disk and discards any unsaved attribute or timestamp changes.");
            tips.SetToolTip(btnApplyAttributes, "Writes the checked attributes to disk. A confirmation dialog shows the old and new attribute masks first.");

            // Metadata > top bar
            tips.SetToolTip(btnBrowse, "Opens the file picker. Ctrl+O does the same.");
            tips.SetToolTip(btnRefresh, "Reloads all metadata for the current path. F5 does the same.");
            tips.SetToolTip(btnExportCsv, "Exports the visible rows (including groups) to a CSV file. Right-click the list for JSON and Markdown exports.");
            tips.SetToolTip(chkTechnicalNames, "Shows canonical names such as System.DateModified instead of friendly names such as Last Modified.");
            tips.SetToolTip(txtFilter, "Highlights rows whose property or value contains this text. Non-matching rows remain visible but shaded.");

            // Owner tab
            tips.SetToolTip(txtOwner, "Owner account in DOMAIN\\Account form, for example NT AUTHORITY\\SYSTEM, BUILTIN\\Administrators, or MACHINE\\User.");
            foreach (var cb in FindAll<ComboBox>(tabOwner))
                tips.SetToolTip(cb, "Quick-pick list of common owner accounts. Selecting one copies it into the text box.");
            tips.SetToolTip(btnApplyOwner, "Applies the owner to the file. Requires SeRestorePrivilege (Administrator). If it fails, take ownership from the Permissions tab first.");

            // Permissions tab
            tips.SetToolTip(btnAddSystem, "Grants NT AUTHORITY\\SYSTEM FullControl on this file. Requires Administrator rights and ownership.");
            tips.SetToolTip(btnAddTrustedInstaller, "Grants NT SERVICE\\TrustedInstaller FullControl. Reverting requires taking ownership again.");
            foreach (var b in FindAll<Button>(tabPermissions))
            {
                if (b.Text == "Refresh Permissions") tips.SetToolTip(b, "Re-reads the access control list from disk. Use after an external tool changed permissions.");
                else if (b.Text == "Run as SYSTEM (PsExec)") tips.SetToolTip(b, "Launches psexec -s -i cmd.exe. psexec.exe must be on PATH or beside this application. Requires Administrator.");
                else if (b.Text == "Remove Selected ACE") tips.SetToolTip(b, "Deletes the selected access rule from the ACL. This cannot be undone.");
                else if (b.Text == "Break Inheritance") tips.SetToolTip(b, "Stops the ACL from inheriting from its parent folder and copies the inherited rules as explicit entries.");
                else if (b.Text == "Add Custom ACE…") tips.SetToolTip(b, "Opens a dialog to specify the identity, allow/deny type, and exact rights for a new access rule.");
            }

            // Alternate Streams tab
            tips.SetToolTip(btnAddStream, "Creates an alternate data stream named file.txt:StreamName. Empty names are rejected.");
            tips.SetToolTip(btnDeleteStream, "Deletes the selected alternate data stream. There is no recycle bin for streams.");
            tips.SetToolTip(lstStreams, "Lists every alternate data stream attached to this file. Select one to preview its contents.");
            var preview = FindAll<TextBox>(tabStreams).FirstOrDefault(t => t.Name == "txtStreamPreview");
            if (preview != null) tips.SetToolTip(preview, "Shows the stream contents. Text streams display as text; binary streams display as a hex dump. Large streams are skipped.");
            foreach (var b in FindAll<Button>(tabStreams))
            {
                if (b.Text == "Save stream to file…") tips.SetToolTip(b, "Saves the selected stream's contents to a regular file so it can be inspected or edited.");
                else if (b.Text == "Rename stream") tips.SetToolTip(b, "Copies the stream to a new name and then deletes the original. Windows does not support renaming streams in place.");
            }

            // Batch tab
            var batchPage = tabs.TabPages.Cast<TabPage>().FirstOrDefault(t => t.Text == "Batch");
            if (batchPage != null)
            {
                foreach (var b in FindAll<Button>(batchPage))
                {
                    if (b.Text == "Add Files…") tips.SetToolTip(b, "Adds one or more files to the batch list. Duplicate paths are ignored.");
                    else if (b.Text == "Add Folder…") tips.SetToolTip(b, "Recursively adds every file under the selected folder.");
                    else if (b.Text == "Clear") tips.SetToolTip(b, "Empties the batch list without touching any files on disk.");
                    else if (b.Text == "Apply Attributes to All…") tips.SetToolTip(b, "Overwrites the entire attribute mask on every file in the list. This replaces, it does not merge.");
                    else if (b.Text == "Apply Timestamps to All…") tips.SetToolTip(b, "Sets created, modified, and accessed times for every file. 'Shift by days' adds to existing values; 'Set specific' overwrites all three.");
                    else if (b.Text == "Apply Owner to All…") tips.SetToolTip(b, "Sets the owner for every file in the list. Fails without SeRestorePrivilege if the current owner differs.");
                    else if (b.Text == "Preset Combos…") tips.SetToolTip(b, "Applies a predefined attribute combination such as Hidden + System or Reset to Normal.");
                    else if (b.Text == "Undo Last Apply") tips.SetToolTip(b, "Restores attributes and timestamps captured immediately before the last batch apply.");
                }
                var lvBatch = FindAll<ListView>(batchPage).FirstOrDefault(l => l.Name == "lvBatch");
                if (lvBatch != null) tips.SetToolTip(lvBatch, "Files queued for batch operations. Columns show path, size, and current attributes.");
            }

            // Presets tab
            var presetsPage = tabs.TabPages.Cast<TabPage>().FirstOrDefault(t => t.Text == "Presets");
            if (presetsPage != null)
            {
                foreach (var b in FindAll<Button>(presetsPage))
                {
                    if (b.Text == "Save current as preset") tips.SetToolTip(b, "Stores the current attribute checkboxes and owner field under the name entered.");
                    else if (b.Text == "Delete selected") tips.SetToolTip(b, "Removes the selected preset from the settings file. No files on disk are affected.");
                    else if (b.Text == "Apply to batch files") tips.SetToolTip(b, "Applies the selected preset's attributes to every file currently in the batch list.");
                }
                var txtPreset = FindAll<TextBox>(presetsPage).FirstOrDefault(t => t.Name == "txtPresetName");
                if (txtPreset != null) tips.SetToolTip(txtPreset, "Name under which this preset will be saved. Reusing a name overwrites the existing preset.");
            }

            // Signature tab
            var sigPage = tabs.TabPages.Cast<TabPage>().FirstOrDefault(t => t.Text == "Digital Signature");
            if (sigPage != null)
            {
                foreach (var b in FindAll<Button>(sigPage))
                    tips.SetToolTip(b, "Reads the Authenticode signature and validates the chain against the local certificate store. No network calls are made.");
                foreach (var t in FindAll<TextBox>(sigPage))
                    tips.SetToolTip(t, "Displays subject, issuer, thumbprint, chain, and any chain status problems for the file's signature.");
            }
        }

        // =====================================================================
        // BATCH / PRESETS HELPERS
        // =====================================================================
        private static List<string> BatchPaths(ListView lv) => lv.Items.Cast<ListViewItem>().Select(i => i.Text).ToList();
        private static void AddBatchPath(ListView lv, string p) { if (!lv.Items.Cast<ListViewItem>().Any(i => string.Equals(i.Text, p, StringComparison.OrdinalIgnoreCase))) lv.Items.Add(p); }

        private List<BatchSnapshot> SnapshotBatch(ListView lv)
        {
            var result = new List<BatchSnapshot>();
            foreach (var p in BatchPaths(lv))
            {
                try
                {
                    var fi = new FileInfo(p);
                    if (fi.Exists) result.Add(new BatchSnapshot { Path = p, Attributes = fi.Attributes, Created = fi.CreationTime, Modified = fi.LastWriteTime, Accessed = fi.LastAccessTime });
                }
                catch { }
            }
            return result;
        }

        private void BatchApplyAttributes(ListView lv)
        {
            using var dlg = new Form { Text = "Batch Attributes", Width = 400, Height = 300, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
            var chk = new CheckBox[8];
            var names = new[] { "ReadOnly", "Hidden", "System", "Archive", "Normal", "Temporary", "Offline", "NotContentIndexed" };
            for (int i = 0; i < 8; i++)
            {
                chk[i] = new CheckBox { Text = names[i], Left = 12, Top = 15 + i * 24, Width = 200, AutoSize = true };
                dlg.Controls.Add(chk[i]);
            }
            var ok = new Button { Text = "Apply", Left = 220, Top = 220, Width = 75, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 305, Top = 220, Width = 75, DialogResult = DialogResult.Cancel };
            dlg.Controls.Add(ok); dlg.Controls.Add(cancel);
            dlg.AcceptButton = ok; dlg.CancelButton = cancel;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var attr = (FileAttributes)0;
            if (chk[0].Checked) attr |= FileAttributes.ReadOnly;
            if (chk[1].Checked) attr |= FileAttributes.Hidden;
            if (chk[2].Checked) attr |= FileAttributes.System;
            if (chk[3].Checked) attr |= FileAttributes.Archive;
            if (chk[4].Checked) attr |= FileAttributes.Normal;
            if (chk[5].Checked) attr |= FileAttributes.Temporary;
            if (chk[6].Checked) attr |= FileAttributes.Offline;
            if (chk[7].Checked) attr |= FileAttributes.NotContentIndexed;
            var before = SnapshotBatch(lv);
            var errors = new List<string>();
            foreach (var p in BatchPaths(lv))
                try { File.SetAttributes(p, attr); } catch (Exception ex) { errors.Add($"{p}: {ex.Message}"); }
            if (before.Count > 0) batchUndoStack.Push(before);
            if (errors.Count > 0) MessageBox.Show(this, string.Join("\n", errors), "Errors");
        }

        private void BatchApplyTimes(ListView lv)
        {
            using var dlg = new Form { Text = "Batch Timestamps", Width = 420, Height = 260, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
            var cbMode = new ComboBox { Left = 12, Top = 38, Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
            cbMode.Items.AddRange(new object[] { "Set now", "Shift by days", "Set specific value" });
            cbMode.SelectedIndex = 0;
            var txtVal = new TextBox { Left = 12, Top = 95, Width = 380, Text = "0" };
            var ok = new Button { Text = "Apply", Left = 240, Top = 180, Width = 75, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 325, Top = 180, Width = 75, DialogResult = DialogResult.Cancel };
            dlg.Controls.AddRange(new Control[] { new Label { Text = "Mode:", Left = 12, Top = 15, Width = 60 }, cbMode, new Label { Text = "Value:", Left = 12, Top = 72, Width = 60 }, txtVal, ok, cancel });
            dlg.AcceptButton = ok; dlg.CancelButton = cancel;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var before = SnapshotBatch(lv);
            var errors = new List<string>();
            foreach (var p in BatchPaths(lv))
            {
                try
                {
                    var fi = new FileInfo(p);
                    switch (cbMode.SelectedIndex)
                    {
                        case 0:
                            var now = DateTime.Now;
                            File.SetCreationTime(p, now);
                            File.SetLastWriteTime(p, now);
                            File.SetLastAccessTime(p, now);
                            break;
                        case 1:
                            if (!int.TryParse(txtVal.Text, out var days)) { MessageBox.Show(this, "Invalid day count."); return; }
                            File.SetCreationTime(p, fi.CreationTime.AddDays(days));
                            File.SetLastWriteTime(p, fi.LastWriteTime.AddDays(days));
                            File.SetLastAccessTime(p, fi.LastAccessTime.AddDays(days));
                            break;
                        case 2:
                            if (!DateTime.TryParse(txtVal.Text, out var dt)) { MessageBox.Show(this, "Invalid date."); return; }
                            File.SetCreationTime(p, dt);
                            File.SetLastWriteTime(p, dt);
                            File.SetLastAccessTime(p, dt);
                            break;
                    }
                }
                catch (Exception ex) { errors.Add($"{p}: {ex.Message}"); }
            }
            if (before.Count > 0) batchUndoStack.Push(before);
            if (errors.Count > 0) MessageBox.Show(this, string.Join("\n", errors), "Errors");
        }

        private void BatchApplyOwner(ListView lv)
        {
            using var dlg = new Form { Text = "Batch Owner", Width = 420, Height = 180, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
            var cb = new ComboBox { Left = 12, Top = 20, Width = 380, DropDownStyle = ComboBoxStyle.DropDown };
            cb.Items.AddRange(new object[] { "NT AUTHORITY\\SYSTEM", "NT SERVICE\\TrustedInstaller", "BUILTIN\\Administrators", Environment.UserDomainName + "\\" + Environment.UserName });
            cb.Text = Environment.UserDomainName + "\\" + Environment.UserName;
            var ok = new Button { Text = "Apply", Left = 240, Top = 100, Width = 75, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 325, Top = 100, Width = 75, DialogResult = DialogResult.Cancel };
            dlg.Controls.AddRange(new Control[] { cb, ok, cancel });
            dlg.AcceptButton = ok; dlg.CancelButton = cancel;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var account = cb.Text.Trim();
            if (account.Length == 0) return;
            var errors = new List<string>();
            foreach (var p in BatchPaths(lv))
            {
                try
                {
                    var fi = new FileInfo(p);
                    var sec = fi.GetAccessControl();
                    sec.SetOwner(new NTAccount(account));
                    fi.SetAccessControl(sec);
                }
                catch (Exception ex) { errors.Add($"{p}: {ex.Message}"); }
            }
            if (errors.Count > 0) MessageBox.Show(this, string.Join("\n", errors), "Errors");
        }

        private void ShowBatchPresets(ListView lv)
        {
            using var dlg = new Form { Text = "Preset Combos", Width = 360, Height = 260, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
            var presets = new (string label, FileAttributes attr)[]
            {
                ("Hidden + System", FileAttributes.Hidden | FileAttributes.System),
                ("Archive off", FileAttributes.Normal),
                ("Clear ReadOnly", FileAttributes.Normal),
                ("Reset to Normal", FileAttributes.Normal),
                ("ReadOnly + Archive", FileAttributes.ReadOnly | FileAttributes.Archive),
                ("Hidden", FileAttributes.Hidden),
                ("System", FileAttributes.System),
                ("Offline", FileAttributes.Offline),
            };
            var y = 12;
            foreach (var (label, attr) in presets)
            {
                var b = new Button { Text = label, Left = 12, Top = y, Width = 320, Height = 26, Tag = attr };
                b.Click += (_, _) =>
                {
                    var before = SnapshotBatch(lv);
                    foreach (var p in BatchPaths(lv)) { try { File.SetAttributes(p, attr); } catch { } }
                    if (before.Count > 0) batchUndoStack.Push(before);
                };
                dlg.Controls.Add(b);
                y += 30;
            }
            dlg.ShowDialog(this);
        }

        private sealed class BatchSnapshot
        {
            public string Path = "";
            public FileAttributes Attributes;
            public DateTime Created, Modified, Accessed;
        }

        private sealed class UndoSnapshot
        {
            public string Path = "";
            public FileAttributes Attributes;
            public DateTime Created, Modified, Accessed;
        }

        private sealed class Preset
        {
            public string Name = "";
            public string Attributes = "";
            public string Owner = "";
        }

        private static List<Preset> LoadPresets()
        {
            var result = new List<Preset>();
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AttributeExplorer");
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, "presets.ini");
                if (!File.Exists(file)) return result;
                foreach (var line in File.ReadAllLines(file))
                {
                    var parts = line.Split('|');
                    if (parts.Length >= 3) result.Add(new Preset { Name = parts[0], Attributes = parts[1], Owner = parts[2] });
                }
            }
            catch { }
            return result;
        }

        private static void SavePresets(List<Preset> presets)
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AttributeExplorer");
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, "presets.ini");
                File.WriteAllLines(file, presets.Select(p => $"{p.Name}|{p.Attributes}|{p.Owner}"));
            }
            catch { }
        }

        // =====================================================================
        // ORIGINAL UI / LOGIC (unchanged behavior)
        // =====================================================================
        private DateTimePicker MakePicker() => new DateTimePicker
        {
            Dock = DockStyle.Fill,
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "yyyy-MM-dd HH:mm:ss",
            Margin = new Padding(0, 3, 4, 3)
        };

        private NumericUpDown MakeMs()
        {
            var n = new NumericUpDown
            {
                Dock = DockStyle.Fill,
                Minimum = 0,
                Maximum = 999,
                Width = 60,
                Margin = new Padding(0, 3, 4, 3)
            };
            n.ValueChanged += (s, e) => MarkDirty();
            return n;
        }

        private void SetPickerNow(DateTimePicker p, NumericUpDown ms)
        {
            var now = rbUtc.Checked ? DateTime.UtcNow : DateTime.Now;
            p.Value = now;
            ms.Value = now.Millisecond;
        }

        private void RefreshPickers()
        {
            if (loading || string.IsNullOrEmpty(currentFile) || originalSnapshot == null) return;
            loading = true;
            try
            {
                var s = originalSnapshot;
                if (rbUtc.Checked)
                {
                    dtCreated.Value = Clamp(s.CreationLocal.ToUniversalTime());
                    dtModified.Value = Clamp(s.ModifiedLocal.ToUniversalTime());
                    dtAccessed.Value = Clamp(s.AccessedLocal.ToUniversalTime());
                }
                else
                {
                    dtCreated.Value = Clamp(s.CreationLocal);
                    dtModified.Value = Clamp(s.ModifiedLocal);
                    dtAccessed.Value = Clamp(s.AccessedLocal);
                }
                nudCreatedMs.Value = s.CreationLocal.Millisecond;
                nudModifiedMs.Value = s.ModifiedLocal.Millisecond;
                nudAccessedMs.Value = s.AccessedLocal.Millisecond;
            }
            finally { loading = false; }
        }

        private DateTime Clamp(DateTime dt)
        {
            if (dt < DateTimePicker.MinimumDateTime) return DateTimePicker.MinimumDateTime;
            if (dt > DateTimePicker.MaximumDateTime) return DateTimePicker.MaximumDateTime;
            return dt;
        }

        private void SetControlsEnabled(bool enabled)
        {
            grpAttributes.Enabled = enabled;
            tabs.TabPages[1].Enabled = enabled;
            tabs.TabPages[2].Enabled = enabled;
            tabs.TabPages[3].Enabled = enabled;
            btnRefresh.Enabled = enabled;
            btnExportCsv.Enabled = enabled;
            dtCreated.Enabled = enabled;
            dtModified.Enabled = enabled;
            dtAccessed.Enabled = enabled;
            nudCreatedMs.Enabled = enabled;
            nudModifiedMs.Enabled = enabled;
            nudAccessedMs.Enabled = enabled;
            btnApplyTimes.Enabled = enabled;
            btnNowCreated.Enabled = enabled;
            btnNowModified.Enabled = enabled;
            btnNowAccessed.Enabled = enabled;
            rbLocal.Enabled = enabled;
            rbUtc.Enabled = enabled;
            btnApplyAttributes.Enabled = enabled;
            btnAddStream.Enabled = enabled;
            btnDeleteStream.Enabled = enabled;
            btnApplyOwner.Enabled = enabled;
            btnAddSystem.Enabled = enabled;
            btnAddTrustedInstaller.Enabled = enabled;
            btnRunAsSystem.Enabled = enabled;
            chkTechnicalNames.Enabled = enabled;
        }

        private void MarkDirty()
        {
            if (loading) return;
            dirty = true;
            btnRevert.Enabled = !string.IsNullOrEmpty(currentFile);
            UpdateTitle();
        }

        private void UpdateTitle()
        {
            Text = "AttributeExplorer" + (dirty ? " *" : "") + (string.IsNullOrEmpty(currentFile) ? "" : " - " + Path.GetFileName(currentFile));
        }

        private void AttributeChanged(object? sender, EventArgs e)
        {
            if (loading) return;
            if (sender == chkNormal && chkNormal.Checked)
            {
                loading = true;
                chkReadOnly.Checked = chkHidden.Checked = chkSystem.Checked = chkArchive.Checked =
                    chkTemp.Checked = chkOffline.Checked = chkNotContentIndexed.Checked = false;
                loading = false;
            }
            else if (sender != chkNormal)
            {
                var cb = sender as CheckBox;
                if (cb != null && cb.Checked)
                {
                    loading = true;
                    chkNormal.Checked = false;
                    loading = false;
                }
            }
            MarkDirty();
        }

        private void LvMetadata_MouseDoubleClick(object? sender, MouseEventArgs e)
        {
            if (lvMetadata.SelectedItems.Count == 0) return;
            var item = lvMetadata.SelectedItems[0];
            var hit = lvMetadata.HitTest(e.Location);
            if (hit.SubItem == null || hit.SubItem != item.SubItems[1]) return;
            if (item.Tag is not PropertyValue pv) return;

            using var dlg = new Form { Text = $"Edit '{pv.FriendlyName}'", Width = 450, Height = 200, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
            Control editor;
            if (pv.Vt == 64)
            {
                var dtp = new DateTimePicker { Left = 12, Top = 40, Width = 400, Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd HH:mm:ss" };
                if (DateTime.TryParse(item.SubItems[1].Text, out var dt)) dtp.Value = dt;
                editor = dtp;
            }
            else if (pv.Vt == 11)
            {
                editor = new CheckBox { Left = 12, Top = 40, Width = 400, Text = "Value", Checked = item.SubItems[1].Text == "True" };
            }
            else if (pv.Vt == 18 || pv.Vt == 19)
            {
                var nud = new NumericUpDown { Left = 12, Top = 40, Width = 400, Maximum = 1_000_000_000, Minimum = -1_000_000_000 };
                if (decimal.TryParse(item.SubItems[1].Text, out var d)) nud.Value = d;
                editor = nud;
            }
            else
            {
                editor = new TextBox { Left = 12, Top = 40, Width = 400, Text = item.SubItems[1].Text };
            }
            var btnRemove = new Button { Text = "Remove", Left = 150, Top = 110, Width = 75 };
            var ok = new Button { Text = "OK", Left = 235, Top = 110, Width = 75, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 320, Top = 110, Width = 75, DialogResult = DialogResult.Cancel };
            dlg.Controls.AddRange(new Control[] { new Label { Text = pv.FriendlyName, Left = 12, Top = 12, Width = 400 }, editor, btnRemove, ok, cancel });
            dlg.AcceptButton = ok;
            dlg.CancelButton = cancel;

            string? result = null;
            bool remove = false;
            btnRemove.Click += (_, _) => { remove = true; dlg.DialogResult = DialogResult.OK; };
            ok.Click += (_, _) =>
            {
                result = editor switch
                {
                    DateTimePicker p => p.Value.ToString("yyyy-MM-dd HH:mm:ss"),
                    CheckBox c => c.Checked.ToString(),
                    NumericUpDown n => n.Value.ToString(),
                    TextBox t => t.Text,
                    _ => null
                };
            };

            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                if (remove)
                {
                    ClearShellProperty(pv.Key);
                    item.SubItems[1].Text = "";
                }
                else if (result != null)
                {
                    SetShellProperty(currentFile!, pv.Key, result);
                    item.SubItems[1].Text = result;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Write failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SetShellProperty(string path, PROPERTYKEY key, string newValue)
        {
            IPropertyStore? store = null;
            try
            {
                var iid = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
                store = SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 2, ref iid);
                if (store == null) throw new Exception("Failed to open property store.");
                PROPVARIANT pv = new PROPVARIANT { vt = 31, p = Marshal.StringToCoTaskMemUni(newValue) };
                int hr = store.SetValue(ref key, ref pv);
                if (hr != 0) throw new COMException("SetValue failed", hr);
                hr = store.Commit();
                if (hr != 0) throw new COMException("Commit failed", hr);
            }
            finally
            {
                if (store != null) Marshal.ReleaseComObject(store);
            }
        }

        private void ClearShellProperty(PROPERTYKEY key)
        {
            IPropertyStore? store = null;
            try
            {
                var iid = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
                store = SHGetPropertyStoreFromParsingName(currentFile!, IntPtr.Zero, 2, ref iid);
                if (store == null) throw new Exception("Failed to open property store.");
                PROPVARIANT pv = new PROPVARIANT { vt = 0 };
                int hr = store.SetValue(ref key, ref pv);
                if (hr != 0) throw new COMException("SetValue failed", hr);
                hr = store.Commit();
                if (hr != 0) throw new COMException("Commit failed", hr);
            }
            finally
            {
                if (store != null) Marshal.ReleaseComObject(store);
            }
        }

        private void LoadSettings()
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AttributeExplorer");
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, "settings.ini");
                if (File.Exists(file))
                {
                    foreach (var line in File.ReadAllLines(file))
                    {
                        var i = line.IndexOf('=');
                        if (i <= 0) continue;
                        var k = line.Substring(0, i);
                        var v = line.Substring(i + 1);
                        if (k == "LastDir") lastDirectory = v;
                        if (k == "Width" && int.TryParse(v, out var w) && w >= 400) Width = w;
                        if (k == "Height" && int.TryParse(v, out var h) && h >= 300) Height = h;
                    }
                }
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AttributeExplorer");
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, "settings.ini");
                File.WriteAllLines(file, new[] { "LastDir=" + (lastDirectory ?? ""), "Width=" + Width, "Height=" + Height });
            }
            catch { }
        }

        private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
        {
            if (dirty)
            {
                var r = MessageBox.Show(this, "You have unsaved changes. Exit anyway?", "Unsaved Changes", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
            }
            SaveSettings();
        }

        private void MainForm_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.O) { BtnBrowse_Click(null, EventArgs.Empty); e.Handled = true; }
            else if (e.KeyCode == Keys.F5) { BtnRefresh_Click(null, EventArgs.Empty); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.S) { if (btnApplyAttributes.Enabled) BtnApplyAttributes_Click(null, EventArgs.Empty); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.Z) { DoUndo(); e.Handled = true; }
        }

        private void DoUndo()
        {
            if (undoStack.Count == 0) return;
            var snap = undoStack.Pop();
            try
            {
                File.SetAttributes(snap.Path, snap.Attributes);
                File.SetCreationTime(snap.Path, snap.Created);
                File.SetLastWriteTime(snap.Path, snap.Modified);
                File.SetLastAccessTime(snap.Path, snap.Accessed);
                statusLabel.Text = "Undid last apply.";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Undo failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void MainForm_DragDrop(object? sender, DragEventArgs e)
        {
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0)
            {
                txtPath.Text = files[0];
                LoadFileInfo(files[0]);
            }
        }

        private void BtnBrowse_Click(object? sender, EventArgs e)
        {
            using var ofd = new OpenFileDialog
            {
                Title = "Select any file",
                Filter = "All files (*.*)|*.*",
                CheckFileExists = true
            };
            if (!string.IsNullOrEmpty(lastDirectory) && Directory.Exists(lastDirectory))
                ofd.InitialDirectory = lastDirectory;
            if (ofd.ShowDialog(this) != DialogResult.OK) return;
            lastDirectory = Path.GetDirectoryName(ofd.FileName);
            txtPath.Text = ofd.FileName;
            LoadFileInfo(ofd.FileName);
        }

        private void BtnRefresh_Click(object? sender, EventArgs e)
        {
            if (!string.IsNullOrEmpty(currentFile) && File.Exists(currentFile)) LoadFileInfo(currentFile);
            else if (!string.IsNullOrEmpty(txtPath.Text) && File.Exists(txtPath.Text)) LoadFileInfo(txtPath.Text);
        }

        private async void LoadFileInfo(string path)
        {
            if (loading) return;
            try
            {
                if (!File.Exists(path))
                {
                    MessageBox.Show(this, "File not found.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                loading = true;
                SetControlsEnabled(false);
                statusLabel.Text = "Loading " + Path.GetFileName(path) + "...";
                statusProgress.Visible = true;
                statusProgress.Style = ProgressBarStyle.Marquee;
                lvMetadata.Items.Clear();

                var snapshot = await Task.Run(() => BuildSnapshot(path));

                currentFile = snapshot.Path;
                originalSnapshot = snapshot;
                dirty = false;
                UpdateTitle();

                lvMetadata.BeginUpdate();
                try
                {
                    AddRow("Full Path", snapshot.Path);
                    AddRow("Name", Path.GetFileName(snapshot.Path));
                    AddRow("Extension", Path.GetExtension(snapshot.Path));
                    AddRow("Directory", Path.GetDirectoryName(snapshot.Path) ?? "");
                    AddRow("Size (bytes)", snapshot.Size.ToString("N0", CultureInfo.CurrentCulture));
                    AddRow("Size (human)", FormatSize(snapshot.Size));
                    AddRow("Attributes (raw)", "0x" + ((int)snapshot.Attributes).ToString("X8") + " (" + snapshot.Attributes + ")");
                    AddRow("Created (local)", snapshot.CreationLocal.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture));
                    AddRow("Last Modified (local)", snapshot.ModifiedLocal.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture));
                    AddRow("Last Accessed (local)", snapshot.AccessedLocal.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture));
                    AddRow("Created (UTC)", snapshot.CreationLocal.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture) + " UTC");
                    AddRow("Last Modified (UTC)", snapshot.ModifiedLocal.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture) + " UTC");
                    AddRow("Last Accessed (UTC)", snapshot.AccessedLocal.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture) + " UTC");
                    AddRow("ReadOnly", ((snapshot.Attributes & FileAttributes.ReadOnly) != 0).ToString());
                    AddRow("Is System", ((snapshot.Attributes & FileAttributes.System) != 0).ToString());
                    AddRow("Is Hidden", ((snapshot.Attributes & FileAttributes.Hidden) != 0).ToString());
                    AddRow("Is Directory", ((snapshot.Attributes & FileAttributes.Directory) != 0).ToString());
                    AddRow("Owner", snapshot.Owner ?? "");
                    AddRow("Alternate Streams", snapshot.AlternateStreams.Count == 0 ? "none" : string.Join(", ", snapshot.AlternateStreams));

                    var groups = new Dictionary<string, ListViewGroup>();
                    foreach (var pv in snapshot.ShellProperties)
                    {
                        var groupKey = GroupNameForKey(pv.Key);
                        if (!groups.TryGetValue(groupKey, out var g))
                        {
                            g = new ListViewGroup(groupKey, groupKey);
                            groups[groupKey] = g;
                            lvMetadata.Groups.Add(g);
                        }
                        var displayName = chkTechnicalNames.Checked ? pv.TechnicalName : pv.FriendlyName;
                        var item = new ListViewItem(displayName) { Group = g, Tag = pv };
                        item.SubItems.Add(pv.DisplayValue ?? "");
                        lvMetadata.Items.Add(item);
                    }
                }
                finally { lvMetadata.EndUpdate(); }

                loading = true;
                try
                {
                    var attr = snapshot.Attributes;
                    chkReadOnly.Checked = (attr & FileAttributes.ReadOnly) != 0;
                    chkHidden.Checked = (attr & FileAttributes.Hidden) != 0;
                    chkSystem.Checked = (attr & FileAttributes.System) != 0;
                    chkArchive.Checked = (attr & FileAttributes.Archive) != 0;
                    chkNormal.Checked = (attr & FileAttributes.Normal) != 0 || ((attr & ~FileAttributes.Normal) == 0);
                    chkTemp.Checked = (attr & FileAttributes.Temporary) != 0;
                    chkOffline.Checked = (attr & FileAttributes.Offline) != 0;
                    chkNotContentIndexed.Checked = (attr & FileAttributes.NotContentIndexed) != 0;

                    dtCreated.Value = Clamp(snapshot.CreationLocal);
                    dtModified.Value = Clamp(snapshot.ModifiedLocal);
                    dtAccessed.Value = Clamp(snapshot.AccessedLocal);
                    nudCreatedMs.Value = snapshot.CreationLocal.Millisecond;
                    nudModifiedMs.Value = snapshot.ModifiedLocal.Millisecond;
                    nudAccessedMs.Value = snapshot.AccessedLocal.Millisecond;

                    txtOwner.Text = snapshot.Owner ?? "";
                    lstStreams.Items.Clear();
                    foreach (var s in snapshot.AlternateStreams) lstStreams.Items.Add(s);
                    lblLoadedWarning.Text = "";
                }
                finally { loading = false; }

                LoadPermissions();
                SetControlsEnabled(true);
                dirty = false;
                btnRevert.Enabled = true;
                UpdateTitle();
                statusLabel.Text = "Loaded: " + Path.GetFileName(snapshot.Path) + "   (" + FormatSize(snapshot.Size) + ")";
            }
            catch (UnauthorizedAccessException ex) { MessageBox.Show(this, "Access denied:\r\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            catch (IOException ex) { MessageBox.Show(this, "I/O error:\r\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            catch (Exception ex) { MessageBox.Show(this, "Failed to load file info:\r\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally
            {
                statusProgress.Visible = false;
                statusProgress.Style = ProgressBarStyle.Blocks;
                if (!string.IsNullOrEmpty(currentFile)) SetControlsEnabled(true);
            }
        }

        private static FileSnapshot BuildSnapshot(string path)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) throw new FileNotFoundException(path);
            var snapshot = new FileSnapshot
            {
                Path = fi.FullName,
                Attributes = fi.Attributes,
                CreationLocal = fi.CreationTime,
                ModifiedLocal = fi.LastWriteTime,
                AccessedLocal = fi.LastAccessTime,
                Size = fi.Length
            };

            try { snapshot.Owner = fi.GetAccessControl().GetOwner(typeof(NTAccount))?.Value ?? ""; } catch { snapshot.Owner = ""; }

            try
            {
                var h = CreateFileW(fi.FullName, 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
                if (h != INVALID_HANDLE_VALUE)
                {
                    try
                    {
                        var data = new WIN32_FIND_STREAM_DATA();
                        var findHandle = FindFirstStreamW(fi.FullName, 0, ref data, 0);
                        if (findHandle != INVALID_HANDLE_VALUE)
                        {
                            try
                            {
                                do
                                {
                                    if (data.cStreamName != null && data.cStreamName != "::$DATA")
                                        snapshot.AlternateStreams.Add(data.cStreamName + " (" + data.StreamSize + " bytes)");
                                }
                                while (FindNextStreamW(findHandle, ref data));
                            }
                            finally { FindClose(findHandle); }
                        }
                    }
                    finally { CloseHandle(h); }
                }
            }
            catch { }

            try { snapshot.ShellProperties = ReadShellProperties(fi.FullName); } catch { }
            return snapshot;
        }

        private void PreviewStream(TextBox target)
        {
            target.Clear();
            if (lstStreams.SelectedIndex < 0 || string.IsNullOrEmpty(currentFile)) return;
            var name = GetStreamName(lstStreams.SelectedItem?.ToString() ?? "");
            try
            {
                using var fs = new FileStream(currentFile + ":" + name, FileMode.Open, FileAccess.Read);
                if (fs.Length > 4096) { target.Text = "[large stream, use Save to extract]"; return; }
                var buf = new byte[fs.Length];
                fs.Read(buf, 0, buf.Length);
                var isText = buf.All(b => b >= 0x20 || b == 0x09 || b == 0x0A || b == 0x0D || b == 0);
                target.Text = isText ? Encoding.UTF8.GetString(buf) : BitConverter.ToString(buf);
            }
            catch (Exception ex) { target.Text = "[read error: " + ex.Message + "]"; }
        }

        private void SaveSelectedStream()
        {
            if (lstStreams.SelectedIndex < 0 || string.IsNullOrEmpty(currentFile)) return;
            var name = GetStreamName(lstStreams.SelectedItem?.ToString() ?? "");
            using var sfd = new SaveFileDialog { FileName = name };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                using var src = new FileStream(currentFile + ":" + name, FileMode.Open, FileAccess.Read);
                using var dst = File.Create(sfd.FileName);
                src.CopyTo(dst);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
        }

        private void RenameSelectedStream()
        {
            if (lstStreams.SelectedIndex < 0 || string.IsNullOrEmpty(currentFile)) return;
            var old = GetStreamName(lstStreams.SelectedItem?.ToString() ?? "");
            var newName = Microsoft.VisualBasic.Interaction.InputBox("New stream name:", "Rename", old);
            if (string.IsNullOrEmpty(newName) || newName == old) return;
            try
            {
                using var src = new FileStream(currentFile + ":" + old, FileMode.Open, FileAccess.Read);
                using var dst = new FileStream(currentFile + ":" + newName, FileMode.Create, FileAccess.Write);
                src.CopyTo(dst);
                File.Delete(currentFile + ":" + old);
                LoadFileInfo(currentFile);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
        }

        private static string GetStreamName(string s)
        {
            var idx = s.IndexOf(" (", StringComparison.Ordinal);
            return (idx > 0 ? s.Substring(0, idx) : s).TrimStart(':');
        }

        private void RefreshListNames()
        {
            if (lvMetadata == null || originalSnapshot == null) return;
            lvMetadata.BeginUpdate();
            try
            {
                foreach (ListViewItem item in lvMetadata.Items)
                    if (item.Tag is PropertyValue pv)
                        item.Text = chkTechnicalNames.Checked ? pv.TechnicalName : pv.FriendlyName;
            }
            finally { lvMetadata.EndUpdate(); }
        }

        private void ApplyFilter()
        {
            if (lvMetadata == null) return;
            var filter = (txtFilter.Text ?? "").Trim();
            lvMetadata.BeginUpdate();
            try
            {
                foreach (ListViewItem item in lvMetadata.Items)
                {
                    if (filter.Length == 0) { item.BackColor = SystemColors.Window; continue; }
                    var match = item.Text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (item.SubItems.Count > 1 && item.SubItems[1].Text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
                    item.BackColor = match ? SystemColors.Window : SystemColors.GradientInactiveCaption;
                }
            }
            finally { lvMetadata.EndUpdate(); }
        }

        private void LvMetadata_ColumnClick(object? sender, ColumnClickEventArgs e)
        {
            var list = (ListView)sender!;
            var current = list.Tag as string;
            var direction = current == "asc" ? "desc" : "asc";
            list.Tag = direction;
            var col = e.Column;
            var items = list.Items.Cast<ListViewItem>().ToList();
            items.Sort((a, b) =>
            {
                var sa = col == 0 ? a.Text : (a.SubItems.Count > col ? a.SubItems[col].Text : "");
                var sb = col == 0 ? b.Text : (b.SubItems.Count > col ? b.SubItems[col].Text : "");
                var cmp = string.Compare(sa, sb, StringComparison.OrdinalIgnoreCase);
                return direction == "asc" ? cmp : -cmp;
            });
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                list.Items.AddRange(items.ToArray());
            }
            finally { list.EndUpdate(); }
        }

        private void CopySelectedCell()
        {
            if (lvMetadata.SelectedItems.Count == 0) return;
            var item = lvMetadata.SelectedItems[0];
            var sb = new StringBuilder();
            sb.Append(item.Text);
            foreach (ListViewItem.ListViewSubItem sub in item.SubItems) if (sub != item.SubItems[0]) sb.Append('\t').Append(sub.Text);
            try { Clipboard.SetText(sb.ToString()); } catch { }
        }

        private void CopyAll()
        {
            var sb = new StringBuilder();
            foreach (ListViewItem item in lvMetadata.Items)
            {
                sb.Append(item.Text);
                foreach (ListViewItem.ListViewSubItem sub in item.SubItems)
                    if (sub != item.SubItems[0]) sb.Append('\t').Append(sub.Text);
                sb.AppendLine();
            }
            try { Clipboard.SetText(sb.ToString()); } catch { }
        }

        private void AddRow(string key, string value)
        {
            var item = new ListViewItem(key);
            item.SubItems.Add(value ?? "");
            lvMetadata.Items.Add(item);
        }

        private static string GroupNameForKey(PROPERTYKEY key)
        {
            if (key.fmtid == new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9")) return "Document";
            if (key.fmtid == new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC")) return "Filesystem";
            if (key.fmtid == new Guid("14B81DA1-0135-4D31-96D9-6CBFC9671A99")) return "Image";
            if (key.fmtid == new Guid("64440490-4C8B-11D1-8B70-080036B11A03")) return "Media";
            if (key.fmtid == new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3")) return "Audio";
            if (key.fmtid == new Guid("D5CDD502-2E9C-101B-9397-08002B2CF9AE")) return "Document";
            if (key.fmtid == new Guid("0CEF7D53-FA64-11D1-A203-0000F81FEDEE")) return "Version";
            return "Other";
        }

        private static string FormatSize(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return v.ToString("0.##", CultureInfo.CurrentCulture) + " " + units[u];
        }

        private FileAttributes ReadCheckedAttributes()
        {
            var attr = (FileAttributes)0;
            if (chkReadOnly.Checked) attr |= FileAttributes.ReadOnly;
            if (chkHidden.Checked) attr |= FileAttributes.Hidden;
            if (chkSystem.Checked) attr |= FileAttributes.System;
            if (chkArchive.Checked) attr |= FileAttributes.Archive;
            if (chkTemp.Checked) attr |= FileAttributes.Temporary;
            if (chkOffline.Checked) attr |= FileAttributes.Offline;
            if (chkNotContentIndexed.Checked) attr |= FileAttributes.NotContentIndexed;
            if (chkNormal.Checked) attr |= FileAttributes.Normal;
            return attr;
        }

        private void BtnApplyAttributes_Click(object? sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(currentFile)) return;
            try
            {
                var newAttr = ReadCheckedAttributes();
                var oldAttr = originalSnapshot != null ? originalSnapshot.Attributes : File.GetAttributes(currentFile);
                if (!ConfirmDiff("attributes", oldAttr.ToString(), newAttr.ToString())) return;
                undoStack.Push(new UndoSnapshot { Path = currentFile, Attributes = oldAttr, Created = originalSnapshot?.CreationLocal ?? File.GetCreationTime(currentFile), Modified = originalSnapshot?.ModifiedLocal ?? File.GetLastWriteTime(currentFile), Accessed = originalSnapshot?.AccessedLocal ?? File.GetLastAccessTime(currentFile) });
                File.SetAttributes(currentFile, newAttr);
                statusLabel.Text = "Attributes applied at " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
                LoadFileInfo(currentFile);
            }
            catch (UnauthorizedAccessException ex) { HandleAccessError(ex); }
            catch (Exception ex) { MessageBox.Show(this, "Failed to set attributes:\r\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void BtnApplyTimes_Click(object? sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(currentFile)) return;
            try
            {
                var created = Combine(dtCreated, nudCreatedMs);
                var modified = Combine(dtModified, nudModifiedMs);
                var accessed = Combine(dtAccessed, nudAccessedMs);
                var oldDesc = string.Format(CultureInfo.CurrentCulture,
                    "Created: {0:yyyy-MM-dd HH:mm:ss.fff}\r\nModified: {1:yyyy-MM-dd HH:mm:ss.fff}\r\nAccessed: {2:yyyy-MM-dd HH:mm:ss.fff}",
                    originalSnapshot?.CreationLocal ?? DateTime.MinValue,
                    originalSnapshot?.ModifiedLocal ?? DateTime.MinValue,
                    originalSnapshot?.AccessedLocal ?? DateTime.MinValue);
                var newDesc = string.Format(CultureInfo.CurrentCulture,
                    "Created: {0:yyyy-MM-dd HH:mm:ss.fff}\r\nModified: {1:yyyy-MM-dd HH:mm:ss.fff}\r\nAccessed: {2:yyyy-MM-dd HH:mm:ss.fff}",
                    created, modified, accessed);
                if (!ConfirmDiff("timestamps", oldDesc, newDesc)) return;
                if (originalSnapshot != null)
                    undoStack.Push(new UndoSnapshot { Path = currentFile, Attributes = originalSnapshot.Attributes, Created = originalSnapshot.CreationLocal, Modified = originalSnapshot.ModifiedLocal, Accessed = originalSnapshot.AccessedLocal });
                if (rbUtc.Checked)
                {
                    File.SetCreationTimeUtc(currentFile, created);
                    File.SetLastWriteTimeUtc(currentFile, modified);
                    File.SetLastAccessTimeUtc(currentFile, accessed);
                }
                else
                {
                    File.SetCreationTime(currentFile, created);
                    File.SetLastWriteTime(currentFile, modified);
                    File.SetLastAccessTime(currentFile, accessed);
                }
                statusLabel.Text = "Timestamps applied at " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
                LoadFileInfo(currentFile);
            }
            catch (UnauthorizedAccessException ex) { HandleAccessError(ex); }
            catch (Exception ex) { MessageBox.Show(this, "Failed to set timestamps:\r\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private static DateTime Combine(DateTimePicker picker, NumericUpDown ms)
        {
            var v = picker.Value;
            return new DateTime(v.Year, v.Month, v.Day, v.Hour, v.Minute, v.Second, (int)ms.Value, v.Kind);
        }

        private bool ConfirmDiff(string what, string oldValue, string newValue)
        {
            if (oldValue == newValue) return true;
            var msg = "Apply the following " + what + " changes?\r\n\r\nFrom:\r\n" + oldValue + "\r\n\r\nTo:\r\n" + newValue;
            return MessageBox.Show(this, msg, "Confirm", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
        }

        private void HandleAccessError(Exception ex)
        {
            var r = MessageBox.Show(this, "Access denied:\r\n" + ex.Message + "\r\n\r\nRestart as administrator?", "Access Denied", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r == DialogResult.Yes) RestartElevated();
        }

        private void BtnRevert_Click(object? sender, EventArgs e)
        {
            if (originalSnapshot == null || string.IsNullOrEmpty(currentFile)) return;
            if (MessageBox.Show(this, "Revert all pending changes to the original file state?", "Revert", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            LoadFileInfo(currentFile);
        }

        private void BtnExportCsv_Click(object? sender, EventArgs e) => ExportList("csv");

        private void ExportList(string format)
        {
            if (lvMetadata.Items.Count == 0) return;
            using var sfd = new SaveFileDialog();
            switch (format)
            {
                case "csv": sfd.Filter = "CSV (*.csv)|*.csv"; sfd.FileName = "metadata.csv"; break;
                case "json": sfd.Filter = "JSON (*.json)|*.json"; sfd.FileName = "metadata.json"; break;
                case "md": sfd.Filter = "Markdown (*.md)|*.md"; sfd.FileName = "metadata.md"; break;
            }
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                switch (format)
                {
                    case "csv":
                        using (var w = new StreamWriter(sfd.FileName, false, new UTF8Encoding(true)))
                        {
                            w.WriteLine("Group,Property,Value");
                            foreach (ListViewItem it in lvMetadata.Items)
                                w.WriteLine($"{Csv(it.Group?.Header ?? "")},{Csv(it.Text)},{Csv(it.SubItems.Count > 1 ? it.SubItems[1].Text : "")}");
                        }
                        break;
                    case "json":
                        var rows = lvMetadata.Items.Cast<ListViewItem>().Select(it => new
                        {
                            group = it.Group?.Header ?? "",
                            property = it.Text,
                            value = it.SubItems.Count > 1 ? it.SubItems[1].Text : ""
                        }).ToList();
                        File.WriteAllText(sfd.FileName, JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
                        break;
                    case "md":
                        using (var w = new StreamWriter(sfd.FileName, false, new UTF8Encoding(true)))
                        {
                            w.WriteLine("| Group | Property | Value |");
                            w.WriteLine("|-------|----------|-------|");
                            foreach (ListViewItem it in lvMetadata.Items)
                                w.WriteLine($"| {Escape(it.Group?.Header ?? "")} | {Escape(it.Text)} | {Escape(it.SubItems.Count > 1 ? it.SubItems[1].Text : "")} |");
                        }
                        break;
                }
                statusLabel.Text = "Exported to " + sfd.FileName;
            }
            catch (Exception ex) { MessageBox.Show(this, "Export failed:\r\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private static string Csv(string? s)
        {
            if (s == null) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        private static string Escape(string s) => s.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");

        private void BtnAddStream_Click(object? sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(currentFile)) return;
            using var dlg = new Form { Text = "Add Alternate Stream", Width = 380, Height = 200, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
            var txtName = new TextBox { Left = 12, Top = 38, Width = 340 };
            var txtData = new TextBox { Left = 12, Top = 91, Width = 340 };
            var ok = new Button { Text = "OK", Left = 190, Top = 125, Width = 75, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 277, Top = 125, Width = 75, DialogResult = DialogResult.Cancel };
            dlg.Controls.AddRange(new Control[]
            {
                new Label { Text = "Stream name:", Left = 12, Top = 15, Width = 100 },
                txtName,
                new Label { Text = "Data:", Left = 12, Top = 68, Width = 100 },
                txtData,
                ok, cancel
            });
            dlg.AcceptButton = ok;
            dlg.CancelButton = cancel;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var name = txtName.Text.Trim();
            if (name.Length == 0) return;
            try
            {
                File.WriteAllText(currentFile + ":" + name, txtData.Text ?? "");
                LoadFileInfo(currentFile);
            }
            catch (Exception ex) { MessageBox.Show(this, "Failed to add stream:\r\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void BtnDeleteStream_Click(object? sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(currentFile) || lstStreams.SelectedIndex < 0) return;
            var name = GetStreamName(lstStreams.SelectedItem?.ToString() ?? "");
            if (MessageBox.Show(this, "Delete stream '" + name + "'?", "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try
            {
                File.Delete(currentFile + ":" + name);
                LoadFileInfo(currentFile);
            }
            catch (Exception ex) { MessageBox.Show(this, "Failed to delete stream:\r\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void BtnApplyOwner_Click(object? sender, EventArgs e)
        {
            ownerClickCount++;
            if (ownerClickCount == 5)
                Task.Run(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = "cmd.exe", Arguments = "/c \"echo STOP CLICKING ME & pause\"", UseShellExecute = true }));
            else if (ownerClickCount > 5)
                Task.Run(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = "cmd.exe", Arguments = "/c \"echo (┬┬﹏┬┬) & pause\"", UseShellExecute = true }));

            if (string.IsNullOrEmpty(currentFile)) return;
            var owner = txtOwner.Text.Trim();
            if (owner.Length == 0) return;
            try
            {
                var fi = new FileInfo(currentFile);
                var sec = fi.GetAccessControl();
                sec.SetOwner(new NTAccount(owner));
                fi.SetAccessControl(sec);
                statusLabel.Text = "Owner applied at " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
                LoadFileInfo(currentFile);
            }
            catch (UnauthorizedAccessException ex) { HandleAccessError(ex); }
            catch (Exception ex) { MessageBox.Show(this, "Failed to set owner:\r\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private async void AddSpecialPermission(string accountName)
        {
            if (string.IsNullOrEmpty(currentFile)) return;
            try
            {
                if (!IsAdmin())
                {
                    var res = MessageBox.Show(this, "Administrator privileges are required to modify permissions. Restart as Admin?", "Elevation Required", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (res == DialogResult.Yes) RestartElevated();
                    return;
                }
                if (!await Task.Run(() => EnablePrivilege("SeTakeOwnershipPrivilege")))
                {
                    MessageBox.Show(this, "Could not enable the Take Ownership privilege. Ensure you are running as Administrator.", "Permission Denied", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                var fi = new FileInfo(currentFile);
                var security = fi.GetAccessControl();
                var currentUser = WindowsIdentity.GetCurrent().Name;
                var owner = security.GetOwner(typeof(NTAccount))?.Value;
                if (!string.Equals(owner, currentUser, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        security.SetOwner(new NTAccount(currentUser));
                        fi.SetAccessControl(security);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, $"Could not take ownership of the file. Reason: {ex.Message}\n\nYou may need to change the Owner in the Owner tab first.", "Ownership Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                }
                security = fi.GetAccessControl();
                security.AddAccessRule(new FileSystemAccessRule(accountName, FileSystemRights.FullControl, AccessControlType.Allow));
                fi.SetAccessControl(security);
                statusLabel.Text = $"Added {accountName} FullControl at {DateTime.Now:HH:mm:ss}";
                LoadPermissions();
            }
            catch (UnauthorizedAccessException) { MessageBox.Show(this, "Access denied. You must be the owner or have Take Ownership privileges.", "Access Denied", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            catch (Exception ex) { MessageBox.Show(this, $"Failed to add {accountName}. Reason: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private void RemoveSelectedAce()
        {
            if (string.IsNullOrEmpty(currentFile) || lvPermissions.SelectedItems.Count == 0) return;
            if (MessageBox.Show(this, "Remove this access rule?", "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            var item = lvPermissions.SelectedItems[0];
            try
            {
                var fi = new FileInfo(currentFile);
                var sec = fi.GetAccessControl();
                var rule = new FileSystemAccessRule(new NTAccount(item.SubItems[0].Text), ParseRights(item.SubItems[2].Text), item.SubItems[1].Text == "Deny" ? AccessControlType.Deny : AccessControlType.Allow);
                sec.RemoveAccessRule(rule);
                fi.SetAccessControl(sec);
                LoadPermissions();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
        }

        private void BreakInheritance()
        {
            if (string.IsNullOrEmpty(currentFile)) return;
            try
            {
                var fi = new FileInfo(currentFile);
                var sec = fi.GetAccessControl();
                sec.SetAccessRuleProtection(true, false);
                fi.SetAccessControl(sec);
                LoadPermissions();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
        }

        private void AddCustomAce()
        {
            if (string.IsNullOrEmpty(currentFile)) return;
            using var dlg = new Form { Text = "Add ACE", Width = 500, Height = 400, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
            var txtId = new TextBox { Left = 100, Top = 10, Width = 380, Text = Environment.UserDomainName + "\\" + Environment.UserName };
            var cbType = new ComboBox { Left = 100, Top = 44, Width = 150, DropDownStyle = ComboBoxStyle.DropDownList };
            cbType.Items.AddRange(new object[] { "Allow", "Deny" });
            cbType.SelectedIndex = 0;
            var clb = new CheckedListBox { Left = 100, Top = 78, Width = 380, Height = 200, CheckOnClick = true };
            foreach (FileSystemRights r in Enum.GetValues(typeof(FileSystemRights)).Cast<FileSystemRights>().Distinct())
            {
                if (r == 0) continue;
                if (r.ToString() == "FullControl") { clb.Items.Add(r, true); continue; }
                clb.Items.Add(r, false);
            }
            var ok = new Button { Text = "Add", Left = 300, Top = 300, Width = 80, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 390, Top = 300, Width = 80, DialogResult = DialogResult.Cancel };
            dlg.Controls.AddRange(new Control[]
            {
                new Label { Text = "Identity:", Left = 12, Top = 12, Width = 80 }, txtId,
                new Label { Text = "Type:", Left = 12, Top = 46, Width = 80 }, cbType,
                new Label { Text = "Rights:", Left = 12, Top = 80, Width = 80 }, clb,
                ok, cancel
            });
            dlg.AcceptButton = ok;
            dlg.CancelButton = cancel;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var rights = (FileSystemRights)0;
            foreach (var r in clb.CheckedItems) rights |= (FileSystemRights)r;
            try
            {
                var fi = new FileInfo(currentFile);
                var sec = fi.GetAccessControl();
                sec.AddAccessRule(new FileSystemAccessRule(new NTAccount(txtId.Text.Trim()), rights, cbType.SelectedIndex == 1 ? AccessControlType.Deny : AccessControlType.Allow));
                fi.SetAccessControl(sec);
                LoadPermissions();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message); }
        }

        private static FileSystemRights ParseRights(string s)
        {
            if (Enum.TryParse<FileSystemRights>(s, out var r)) return r;
            var result = (FileSystemRights)0;
            foreach (var part in s.Split(','))
                if (Enum.TryParse<FileSystemRights>(part.Trim(), out var p)) result |= p;
            return result;
        }

        private void BtnRunAsSystem_Click(object? sender, EventArgs e)
        {
            if (!IsAdmin())
            {
                var res = MessageBox.Show(this, "This will restart AttributeExplorer with Administrator privileges (UAC prompt) so it can launch PsExec as SYSTEM. Continue?", "Elevate to Admin", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (res == DialogResult.Yes) RestartElevated();
                return;
            }
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "psexec.exe",
                    Arguments = "-s -i cmd.exe /c \"echo This is running as SYSTEM & whoami & pause\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    CreateNoWindow = false
                };
                System.Diagnostics.Process.Start(psi);
                statusLabel.Text = "Attempted to launch PsExec as SYSTEM.";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not launch PsExec. Make sure psexec.exe is on PATH or beside this app.\n\nError: {ex.Message}", "PsExec Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static bool IsAdmin()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

        private void RestartElevated()
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = Application.ExecutablePath, UseShellExecute = true, Verb = "runas" });
                Close();
            }
            catch { }
        }

        private void LoadPermissions()
        {
            if (string.IsNullOrEmpty(currentFile)) return;
            lvPermissions.Items.Clear();
            try
            {
                var fi = new FileInfo(currentFile);
                var security = fi.GetAccessControl();
                var rules = security.GetAccessRules(true, true, typeof(NTAccount));
                foreach (FileSystemAccessRule rule in rules)
                {
                    var item = new ListViewItem(rule.IdentityReference.Value);
                    item.SubItems.Add(rule.AccessControlType.ToString());
                    item.SubItems.Add(rule.FileSystemRights.ToString());
                    item.SubItems.Add(rule.IsInherited ? "Yes" : "No");
                    lvPermissions.Items.Add(item);
                }
            }
            catch (Exception ex) { MessageBox.Show(this, "Failed to load permissions:\r\n" + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        private static IEnumerable<T> FindAll<T>(Control root) where T : Control
        {
            foreach (Control c in root.Controls)
            {
                if (c is T t) yield return t;
                foreach (var nested in FindAll<T>(c)) yield return nested;
            }
        }

        // =====================================================================
        // INTEROP
        // =====================================================================
        [StructLayout(LayoutKind.Sequential)]
        public struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Explicit)]
        public struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(2)] public ushort wReserved1;
            [FieldOffset(4)] public ushort wReserved2;
            [FieldOffset(6)] public ushort wReserved3;
            [FieldOffset(8)] public sbyte cVal;
            [FieldOffset(8)] public byte bVal;
            [FieldOffset(8)] public short iVal;
            [FieldOffset(8)] public ushort uiVal;
            [FieldOffset(8)] public int lVal;
            [FieldOffset(8)] public uint ulVal;
            [FieldOffset(8)] public long hVal;
            [FieldOffset(8)] public ulong uhVal;
            [FieldOffset(8)] public float fltVal;
            [FieldOffset(8)] public double dblVal;
            [FieldOffset(8)] public short boolVal;
            [FieldOffset(8)] public IntPtr p;
            [FieldOffset(8)] public IntPtr puuid;
            [FieldOffset(8)] public FILETIME filetime;
            [FieldOffset(8)] public CAUB caub;
            [FieldOffset(8)] public CALPWSTR calpwstr;
        }

        [StructLayout(LayoutKind.Sequential)] public struct CAUB { public uint cElems; public IntPtr pElems; }
        [StructLayout(LayoutKind.Sequential)] public struct CALPWSTR { public uint cElems; public IntPtr pElems; }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint cProps);
            [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
            [PreserveSig] int Commit();
        }

        [DllImport("ole32.dll")] public static extern int PropVariantClear(ref PROPVARIANT pvar);
        [DllImport("propsys.dll", CharSet = CharSet.Unicode)] public static extern int PSGetNameFromPropertyKey(ref PROPERTYKEY propkey, out IntPtr ppszCanonicalName);
        [DllImport("ole32.dll")] public static extern void CoTaskMemFree(IntPtr pv);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        public static extern IPropertyStore SHGetPropertyStoreFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string pszPath, IntPtr pbc, int flags, ref Guid riid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstStreamW(string lpFileName, int infoLevel, ref WIN32_FIND_STREAM_DATA lpFindStreamData, uint dwFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool FindNextStreamW(IntPtr hFindStream, ref WIN32_FIND_STREAM_DATA lpFindStreamData);

        [DllImport("kernel32.dll", SetLastError = true)] static extern bool FindClose(IntPtr hFindFile);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WIN32_FIND_STREAM_DATA
        {
            public long StreamSize;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
            public string cStreamName;
        }

        const uint FILE_SHARE_READ = 0x00000001;
        const uint FILE_SHARE_WRITE = 0x00000002;
        const uint FILE_SHARE_DELETE = 0x00000004;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        static List<PropertyValue> ReadShellProperties(string path)
        {
            var result = new List<PropertyValue>();
            IPropertyStore? store = null;
            try
            {
                var iid = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
                store = SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid);
                if (store == null) return result;
                if (store.GetCount(out var count) != 0) return result;
                for (uint i = 0; i < count && i < 500; i++)
                {
                    if (store.GetAt(i, out var key) != 0) continue;
                    var pv = new PROPVARIANT();
                    if (store.GetValue(ref key, out pv) != 0) continue;
                    var techName = GetRawPropertyName(key);
                    var p = new PropertyValue
                    {
                        Key = key,
                        Vt = pv.vt,
                        TechnicalName = techName,
                        FriendlyName = GetFriendlyPropertyName(techName),
                        RawValue = PropVariantToObject(ref pv)!,
                        DisplayValue = PropVariantToString(ref pv) ?? "",
                        IsWritable = (pv.vt == 31 || pv.vt == 30)
                    };
                    if (!string.IsNullOrEmpty(p.DisplayValue)) result.Add(p);
                    PropVariantClear(ref pv);
                }
            }
            catch { }
            finally { if (store != null) Marshal.ReleaseComObject(store); }
            return result;
        }

        static object? PropVariantToObject(ref PROPVARIANT pv)
        {
            switch (pv.vt)
            {
                case 2: return pv.iVal;
                case 3: return pv.lVal;
                case 4: return pv.fltVal;
                case 5: return pv.dblVal;
                case 11: return pv.boolVal != 0;
                case 17: return pv.bVal;
                case 18: return pv.uiVal;
                case 19: return pv.ulVal;
                case 20: return pv.hVal;
                case 21: return pv.uhVal;
                case 31: return Marshal.PtrToStringUni(pv.p);
                case 64:
                    var ft = pv.filetime;
                    var l = ((long)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
                    if (l == 0) return null;
                    try { return DateTime.FromFileTimeUtc(l).ToLocalTime(); } catch { return null; }
                default: return null;
            }
        }

        static string? PropVariantToString(ref PROPVARIANT pv)
        {
            try
            {
                if (pv.vt == 65 || pv.vt == 0x1011) return "[Binary Data]";
                if ((pv.vt & 0x1000) != 0 && (pv.vt & 0xFF) == 30)
                {
                    var vec = pv.calpwstr;
                    if (vec.cElems == 0 || vec.pElems == IntPtr.Zero) return "";
                    var parts = new string[vec.cElems];
                    for (uint i = 0; i < vec.cElems; i++)
                    {
                        var p = Marshal.ReadIntPtr(vec.pElems, (int)(i * IntPtr.Size));
                        parts[i] = p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(p) ?? "";
                    }
                    return string.Join("; ", parts);
                }
                switch (pv.vt)
                {
                    case 0: case 1: return null;
                    case 2: return pv.iVal.ToString(CultureInfo.CurrentCulture);
                    case 3: return pv.lVal.ToString(CultureInfo.CurrentCulture);
                    case 4: return pv.fltVal.ToString("0.####", CultureInfo.CurrentCulture);
                    case 5: return pv.dblVal.ToString("0.####", CultureInfo.CurrentCulture);
                    case 11: return (pv.boolVal != 0).ToString();
                    case 17: return pv.bVal.ToString(CultureInfo.CurrentCulture);
                    case 18: return pv.uiVal.ToString(CultureInfo.CurrentCulture);
                    case 19: return pv.ulVal.ToString(CultureInfo.CurrentCulture);
                    case 20: return pv.hVal.ToString(CultureInfo.CurrentCulture);
                    case 21: return pv.uhVal.ToString(CultureInfo.CurrentCulture);
                    case 30: return pv.p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(pv.p) ?? "";
                    case 31: return pv.p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(pv.p) ?? "";
                    case 64:
                        var ft = pv.filetime;
                        var l = ((long)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
                        if (l == 0) return null;
                        try { return DateTime.FromFileTimeUtc(l).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture); } catch { return l.ToString(CultureInfo.CurrentCulture); }
                    case 72: return pv.p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(pv.p) ?? "";
                    default: return "[" + pv.vt + "]";
                }
            }
            catch { return null; }
        }

        static string GetRawPropertyName(PROPERTYKEY key)
        {
            IntPtr namePtr;
            if (PSGetNameFromPropertyKey(ref key, out namePtr) == 0 && namePtr != IntPtr.Zero)
            {
                var name = Marshal.PtrToStringUni(namePtr);
                CoTaskMemFree(namePtr);
                if (!string.IsNullOrEmpty(name)) return name!;
            }
            return key.fmtid.ToString("B") + " / " + key.pid;
        }

        static string GetFriendlyPropertyName(string techName)
        {
            if (string.IsNullOrEmpty(techName)) return "Unknown Property";
            switch (techName)
            {
                case "System.ItemNameDisplay": return "File Name";
                case "System.ItemTypeText": return "File Type";
                case "System.Size": return "Size (in bytes)";
                case "System.FileAttributes": return "File Attributes (raw code)";
                case "System.DateModified": return "Last Modified";
                case "System.DateCreated": return "Date Created";
                case "System.DateAccessed": return "Last Opened";
                case "System.Title": return "Title";
                case "System.Subject": return "Subject";
                case "System.Author": return "Author";
                case "System.Keywords": return "Tags / Keywords";
                case "System.Comment": return "Comments";
                case "System.LastAuthor": return "Last Author";
            }
            if (techName.StartsWith("System.")) techName = techName.Substring(7);
            var sb = new StringBuilder();
            for (int i = 0; i < techName.Length; i++)
            {
                if (i > 0 && char.IsUpper(techName[i])) sb.Append(' ');
                sb.Append(techName[i]);
            }
            return sb.ToString();
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAllPrivileges, ref TOKEN_PRIVILEGES newState, int bufferLength, IntPtr previousState, IntPtr returnLength);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetCurrentProcess();
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_QUERY = 0x0008;
        private const int SE_PRIVILEGE_ENABLED = 0x00000002;

        [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint LowPart; public int HighPart; }
        [StructLayout(LayoutKind.Sequential)] private struct TOKEN_PRIVILEGES { public int PrivilegeCount; public LUID Luid; public int Attributes; }

        private static bool EnablePrivilege(string privilegeName)
        {
            if (!LookupPrivilegeValue(null, privilegeName, out LUID luid)) return false;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr tokenHandle)) return false;
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
            bool result = AdjustTokenPrivileges(tokenHandle, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            CloseHandle(tokenHandle);
            return result;
        }
    }
}
