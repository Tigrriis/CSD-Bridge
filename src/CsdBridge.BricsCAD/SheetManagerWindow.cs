using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Bricscad.ApplicationServices;
using CsdBridge.Core.Sheets;
using CadApp = Bricscad.ApplicationServices.Application;

namespace CsdBridge.BricsCAD
{
    /// <summary>
    /// AISHEETS: the sheet register, in place of the title block spreadsheet.
    ///
    /// Top: the project details, entered once (client, project, address, status and the
    /// designed / drawn / checked names every sheet uses unless it has its own).
    /// Left: one row per layout, in tab order: include tick, number, title, second title line,
    /// current revision and date, status, and a note when something needs a look (new layout,
    /// title block edited by hand, duplicate number, layout deleted).
    /// Right: the selected sheet(s): number, titles, own names, and the revision history. Status is
    /// the project's: every sheet shows it, and it picks the series of new revisions (D1, T1...).
    ///
    /// Every change is saved in the drawing and put on the title blocks straight away (one UNDO
    /// each); changing a number or title renames the layout tab, and renaming a tab changes the
    /// sheet. Issue revision adds the next revision to many sheets at once. No Claude, no API key.
    /// </summary>
    internal sealed class SheetManagerWindow : Form
    {
        private static SheetManagerWindow? _instance;

        private static readonly Color Muted = SystemColors.GrayText;
        private static readonly Color Warn = Color.FromArgb(200, 110, 0);
        private static readonly Color Bad = Color.FromArgb(190, 40, 40);

        private const int ColInclude = 0, ColNumber = 1, ColTitle = 2, ColTitle2 = 3, ColRev = 4, ColDate = 5, ColNote = 6;

        private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 15000 };

        // project
        private readonly TextBox _client, _projectNo, _projectTitle, _address1, _address2;
        private readonly ComboBox _status;
        private readonly TextBox _designed, _designCheck, _drawn, _drawCheck;
        private readonly Label _indexInfo;

        // sheets
        private readonly SheetGrid _grid;
        private readonly CheckBox _showExcluded;

        // selected sheet
        private readonly Label _detailHeading;
        private readonly TextBox _number, _title, _title2;
        private readonly CheckBox _title2Auto;
        private readonly TextBox _sheetDesigned, _sheetDesignCheck, _sheetDrawn, _sheetDrawCheck;
        private readonly DataGridView _revisions;
        private readonly Label _revisionHeading;
        private readonly Button _addRevision, _removeRevision, _dateToday;
        private readonly Label _blockInfo;
        private readonly Button _pushBlock, _takeBlock;
        private readonly Control[] _singleOnly;

        private readonly Label _statusBar;

        private SheetRegisterSettings _settings = new SheetRegisterSettings();
        private SheetDrawingState? _state;
        private List<SheetRow> _visible = new List<SheetRow>();
        private Dictionary<string, string> _title2s = new Dictionary<string, string>();
        private Dictionary<string, List<TitleBlockDifference>> _diffs = new Dictionary<string, List<TitleBlockDifference>>();
        private Dictionary<string, int> _duplicates = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private List<SheetRow> _shown = new List<SheetRow>(); // the sheets the detail pane shows
        private bool _busy;
        private bool _loading;
        private int _modal;           // one of this window's dialogs is open
        private bool _commitPending;  // a change is made in the register and not yet written
        private Document? _watched;

        private SheetManagerWindow()
        {
            Name = "CsdBridgeSheetManager"; // BricsCAD remembers size and position by this name
            Text = "CSD-Bridge - Sheet register";
            Font = new Font("Segoe UI", 9f);
            Size = new Size(1180, 720);
            MinimumSize = new Size(820, 480);
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            KeyPreview = true;

            // ------------------------------------------------------------ project (once per drawing)
            _client = Field(220);
            _projectNo = Field(110);
            _projectTitle = Field(260);
            _address1 = Field(220);
            _address2 = Field(220);
            _status = new ComboBox { Width = 170, DropDownStyle = ComboBoxStyle.DropDown };
            _designed = Field(90);
            _designCheck = Field(90);
            _drawn = Field(90);
            _drawCheck = Field(90);
            _indexInfo = new Label { AutoSize = true, ForeColor = Muted, Margin = new Padding(12, 7, 0, 0) };
            var placeIndex = new Button { Text = "Sheet index...", AutoSize = true };
            placeIndex.Click += (s, e) => RunCommand("AISHEETINDEX");
            _tips.SetToolTip(placeIndex, "Place or move the drawing list on the cover sheet (pick the top-left of its header), or remove it. It then keeps itself up to date.");

            var row1 = Row(Caption("Client"), _client, Caption("Project no."), _projectNo, Caption("Project"), _projectTitle);
            var row2 = Row(Caption("Address"), _address1, _address2, Caption("Status"), _status);
            var row3 = Row(Caption("Designed"), _designed, Caption("checked"), _designCheck, Caption("Drawn"), _drawn, Caption("checked"), _drawCheck, placeIndex, _indexInfo);
            var project = new GroupBox { Text = "Project - on every sheet", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 2, 6, 4) };
            var projectRows = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            projectRows.Controls.AddRange(new Control[] { row1, row2, row3 });
            project.Controls.Add(projectRows);

            HookCommit(_client, () => SetProject(p => p.Client = _client.Text.Trim()));
            HookCommit(_projectNo, () => SetProject(p => p.ProjectNo = _projectNo.Text.Trim()));
            HookCommit(_projectTitle, () => SetProject(p => p.ProjectTitle = _projectTitle.Text.Trim()));
            HookCommit(_address1, () => SetProject(p => p.Address1 = _address1.Text.Trim()));
            HookCommit(_address2, () => SetProject(p => p.Address2 = _address2.Text.Trim()));
            HookCommit(_status, () => SetProject(p => p.Status = _status.Text.Trim()));
            HookCommit(_designed, () => SetProject(p => p.Designed = _designed.Text.Trim()));
            HookCommit(_designCheck, () => SetProject(p => p.DesignCheck = _designCheck.Text.Trim()));
            HookCommit(_drawn, () => SetProject(p => p.Drawn = _drawn.Text.Trim()));
            HookCommit(_drawCheck, () => SetProject(p => p.DrawCheck = _drawCheck.Text.Trim()));
            _status.SelectionChangeCommitted += (s, e) => BeginInvoke((Action)(() => SetProject(p => p.Status = _status.Text.Trim())));

            // ------------------------------------------------------------ toolbar
            var issue = new Button { Text = "Issue revision...", AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
            var include = new Button { Text = "Include", AutoSize = true };
            var exclude = new Button { Text = "Exclude", AutoSize = true };
            var goTo = new Button { Text = "Go to layout", AutoSize = true };
            var update = new Button { Text = "Update title blocks", AutoSize = true };
            var import = new Button { Text = "Import CSV...", AutoSize = true };
            var export = new Button { Text = "Export CSV...", AutoSize = true };
            var refresh = new Button { Text = "Refresh", AutoSize = true };
            _showExcluded = new CheckBox { Text = "Show excluded", Checked = true, AutoSize = true, Margin = new Padding(12, 7, 0, 0) };
            issue.Click += (s, e) => IssueRevision();
            include.Click += (s, e) => SetIncluded(true);
            exclude.Click += (s, e) => SetIncluded(false);
            goTo.Click += (s, e) => GoToLayout();
            update.Click += (s, e) => UpdateAll();
            import.Click += (s, e) => ImportCsv();
            export.Click += (s, e) => ExportCsv();
            refresh.Click += (s, e) => Reload();
            _showExcluded.CheckedChanged += (s, e) => Rebuild(SelectedIds());
            _tips.SetToolTip(issue, "Add a revision to the selected sheets (or all included sheets): the next code for each, a description and date, and optionally a new status");
            _tips.SetToolTip(include, "List the selected sheets in the sheet index and CSV (issued sheets)");
            _tips.SetToolTip(exclude, "Leave the selected sheets out of the sheet index and CSV (working sheets, sketches). Their title blocks are still kept up to date.");
            _tips.SetToolTip(goTo, "Switch to the selected sheet's layout");
            _tips.SetToolTip(update, "Write the register to every title block and the sheet index (also saves the register in a drawing that hasn't got one yet)");
            _tips.SetToolTip(import, "Bring a project across from the title block spreadsheet: read its \"Title Block Register.csv\"");
            _tips.SetToolTip(export, "Write \"Title Block Register.csv\" in the format UpdateTitleblock.lsp and the spreadsheet use");
            _tips.SetToolTip(refresh, "Read the drawing again (after UNDO, renaming or adding layouts, editing attributes by hand)");

            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 6, 2), WrapContents = false };
            toolbar.Controls.AddRange(new Control[] { issue, include, exclude, goTo, update, import, export, refresh, _showExcluded });

            // ------------------------------------------------------------ sheet list
            _grid = new SheetGrid
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                AllowUserToOrderColumns = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                BorderStyle = BorderStyle.None,
                BackgroundColor = SystemColors.Window,
                EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
                ShowCellToolTips = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            };
            _grid.RowTemplate.Height = 22;
            _grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(246, 248, 250);
            _grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "", Width = 26, ToolTipText = "Included: listed in the sheet index and CSV" });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "No.", Width = 76 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Title", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 160 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Title 2", Width = 110, ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Rev", Width = 44, ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Date", Width = 82, ReadOnly = true });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "", Width = 150, ReadOnly = true });
            foreach (DataGridViewColumn c in _grid.Columns)
            {
                c.SortMode = DataGridViewColumnSortMode.NotSortable;
            }

            _grid.CellFormatting += OnGridCellFormatting;
            _grid.CellToolTipTextNeeded += OnGridToolTip;
            _grid.CellEndEdit += OnGridCellEndEdit;
            _grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_grid.IsCurrentCellDirty && _grid.CurrentCell?.ColumnIndex == ColInclude)
                {
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); // the tick takes effect straight away
                }
            };
            _grid.CellValueChanged += OnGridCellValueChanged;
            _grid.SelectionChanged += (s, e) =>
            {
                if (!_loading)
                {
                    FlushDetail(); // what was typed belongs to the sheet that was showing
                    ShowDetail();
                }
            };
            _grid.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex >= ColTitle2)
                {
                    GoToLayout();
                }
            };
            _grid.CellMouseDown += (s, e) =>
            {
                // A right-click on an unselected row works on that row.
                if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && !_grid.Rows[e.RowIndex].Selected)
                {
                    _grid.ClearSelection();
                    _grid.Rows[e.RowIndex].Selected = true;
                }
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add("Issue revision...", null, (s, e) => IssueRevision());
            menu.Items.Add("Current revision dated today", null, (s, e) => DateCurrentToday(SelectedRows()));
            menu.Items.Add("Clear revisions...", null, (s, e) => ClearRevisions(SelectedRows()));
            menu.Items.Add("Go to layout", null, (s, e) => GoToLayout());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Include", null, (s, e) => SetIncluded(true));
            menu.Items.Add("Exclude", null, (s, e) => SetIncluded(false));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Write the register to the title block", null, (s, e) => PushTitleBlocks(SelectedRows()));
            menu.Items.Add("Take the title block's values into the register", null, (s, e) => TakeTitleBlocks(SelectedRows()));
            menu.Items.Add(new ToolStripSeparator());
            var forget = new ToolStripMenuItem("Remove from the register (layout deleted)", null, (s, e) => ForgetMissing());
            menu.Items.Add(forget);
            menu.Opening += (s, e) => forget.Enabled = SelectedRows().Any(r => !r.HasLayout);
            _grid.ContextMenuStrip = menu;

            // ------------------------------------------------------------ selected sheet
            _detailHeading = new Label { AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 4, 0, 6) };
            _number = Field(90);
            _title = Field(290);
            _title2 = Field(220);
            _title2Auto = new CheckBox { Text = "auto", AutoSize = true, Margin = new Padding(6, 5, 0, 0) };
            _sheetDesigned = Field(90);
            _sheetDesignCheck = Field(90);
            _sheetDrawn = Field(90);
            _sheetDrawCheck = Field(90);
            _tips.SetToolTip(_title2Auto, "Worked out: SHEET 1 OF 2 when several included sheets share a title, OVERALL for a sheet numbered ...00, otherwise blank");
            _tips.SetToolTip(_number, "Changing the number or title renames the layout tab to match");

            HookCommit(_number, () => SetSheetText(isNumber: true));
            HookCommit(_title, () => SetSheetText(isNumber: false));
            HookCommit(_title2, CommitTitle2);
            _title2Auto.CheckedChanged += (s, e) =>
            {
                if (!_loading)
                {
                    CommitTitle2();
                }
            };
            HookCommit(_sheetDesigned, () => SetOverride(SheetField.Designed, _sheetDesigned.Text));
            HookCommit(_sheetDesignCheck, () => SetOverride(SheetField.DesignCheck, _sheetDesignCheck.Text));
            HookCommit(_sheetDrawn, () => SetOverride(SheetField.Drawn, _sheetDrawn.Text));
            HookCommit(_sheetDrawCheck, () => SetOverride(SheetField.DrawCheck, _sheetDrawCheck.Text));

            _revisions = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                BorderStyle = BorderStyle.FixedSingle,
                BackgroundColor = SystemColors.Window,
                EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
            };
            _revisions.RowTemplate.Height = 22;
            _revisions.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Rev", Width = 50, SortMode = DataGridViewColumnSortMode.NotSortable });
            _revisions.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Description", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable });
            _revisions.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Date", Width = 86, SortMode = DataGridViewColumnSortMode.NotSortable });
            _revisions.CellEndEdit += (s, e) => CommitRevisionGrid();
            _revisions.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0)
                {
                    _revisions.BeginEdit(true);
                }
            };

            _addRevision = new Button { Text = "Add revision", AutoSize = true };
            _removeRevision = new Button { Text = "Remove", AutoSize = true };
            _dateToday = new Button { Text = "Date today", AutoSize = true };
            _dateToday.Click += (s, e) => DateCurrentToday(_shown);
            _tips.SetToolTip(_dateToday, "Change the date of the current (latest) revision to today: for a revision made earlier and issued now. Works on every selected sheet.");
            _addRevision.Click += (s, e) => AddRevisionToSelected();
            _removeRevision.Click += (s, e) => RemoveRevision();
            _tips.SetToolTip(_addRevision, "Add the next revision to this sheet with today's date (Issue revision does many sheets at once)");
            _tips.SetToolTip(_removeRevision, "Delete the selected revision from this sheet's history");

            _blockInfo = new Label { AutoSize = true, MaximumSize = new Size(440, 0), ForeColor = Muted, Margin = new Padding(0, 6, 0, 2) };
            _pushBlock = new Button { Text = "Write register to title block", AutoSize = true, Visible = false };
            _takeBlock = new Button { Text = "Take title block values", AutoSize = true, Visible = false };
            _pushBlock.Click += (s, e) => PushTitleBlocks(SelectedRows());
            _takeBlock.Click += (s, e) => TakeTitleBlocks(SelectedRows());
            _tips.SetToolTip(_pushBlock, "Put back what the register says (the title block was edited by hand)");
            _tips.SetToolTip(_takeBlock, "Keep what the title block says: copy it into the register");

            var detailTop = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(0) };
            detailTop.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            detailTop.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            detailTop.Controls.Add(_detailHeading, 0, 0);
            detailTop.SetColumnSpan(_detailHeading, 2);
            AddDetailRow(detailTop, "Number", _number);
            AddDetailRow(detailTop, "Title", _title);
            AddDetailRow(detailTop, "Title 2", Row(_title2, _title2Auto));
            AddDetailRow(detailTop, "Designed", Row(_sheetDesigned, Caption("checked"), _sheetDesignCheck));
            AddDetailRow(detailTop, "Drawn", Row(_sheetDrawn, Caption("checked"), _sheetDrawCheck));
            var hint = new Label
            {
                Text = "Blank names use the project's (shown in grey).",
                AutoSize = true,
                ForeColor = Muted,
                Margin = new Padding(0, 2, 0, 6),
            };
            detailTop.Controls.Add(hint);
            detailTop.SetColumnSpan(hint, 2);

            _revisionHeading = new Label { Text = "Revisions (oldest first; the last is current)", AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 4, 0, 2) };
            _tips.SetToolTip(_revisionHeading, "Each series (P, D, T, C) has its own history: changing the project status to another series shows that series' revisions, and changing back brings these back.");
            var revisionButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 2, 0, 0) };
            revisionButtons.Controls.AddRange(new Control[] { _addRevision, _removeRevision, _dateToday });
            var blockPanel = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 2) };
            blockPanel.Controls.AddRange(new Control[] { _blockInfo, _pushBlock, _takeBlock });
            blockPanel.SetFlowBreak(_blockInfo, true);

            var detail = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 4) };
            detail.Controls.Add(_revisions);
            detail.Controls.Add(_revisionHeading);
            detail.Controls.Add(detailTop);
            detail.Controls.Add(revisionButtons);
            detail.Controls.Add(blockPanel);

            _singleOnly = new Control[] { _number, _title, _title2, _title2Auto, _revisions, _addRevision, _removeRevision };

            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2, SplitterWidth = 5 };
            split.Panel1.Controls.Add(_grid);
            split.Panel2.Controls.Add(detail);

            _statusBar = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = Muted, Padding = new Padding(6, 3, 6, 0), AutoEllipsis = true };

            Controls.Add(split);
            Controls.Add(toolbar);
            Controls.Add(project);
            Controls.Add(_statusBar);

            Load += (s, e) =>
            {
                try
                {
                    split.SplitterDistance = Math.Max(300, split.Width - 470);
                }
                catch (Exception)
                {
                    // the window is too small for that; keep the default
                }
            };

            DocumentCollection docs = CadApp.DocumentManager;
            docs.DocumentActivated += OnDocumentActivated;
            docs.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
            Activated += (s, e) => Reload();
            Deactivate += (s, e) => CommitPendingEdit(); // clicking into the drawing doesn't fire Leave
            FormClosed += (s, e) =>
            {
                docs.DocumentActivated -= OnDocumentActivated;
                docs.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
                Watch(null);
                _instance = null;
            };

            Reload();
        }

        public static void ShowWindow()
        {
            if (_instance != null && !_instance.IsDisposed)
            {
                if (!_instance.Visible)
                {
                    _instance.Show();
                }

                if (_instance.WindowState == FormWindowState.Minimized)
                {
                    _instance.WindowState = FormWindowState.Normal;
                }

                _instance.Activate();
                _instance.Reload();
                return;
            }

            _instance = new SheetManagerWindow();
            try
            {
                CadApp.ShowModelessDialog(null, _instance, true);
            }
            catch (Exception)
            {
                _instance.Show();
            }
        }

        /// <summary>After a sheet command (AISHEETINDEX) changes the drawing, show it.</summary>
        public static void RefreshIfOpen()
        {
            if (_instance != null && !_instance.IsDisposed && _instance.Visible)
            {
                _instance.Reload();
            }
        }

        // ------------------------------------------------------------------ reading the drawing

        private void OnDocumentActivated(object? sender, DocumentCollectionEventArgs e)
        {
            if (Visible)
            {
                Reload();
            }
        }

        private void OnDocumentToBeDestroyed(object? sender, DocumentCollectionEventArgs e)
        {
            if (_state != null && _state.Document == e.Document)
            {
                Watch(null);
                _state = null;
                Rebuild(null);
                SetStatus("The drawing was closed.");
            }
        }

        /// <summary>Re-read after commands that can change layouts or attributes (UNDO, LAYOUT, ATTEDIT...).</summary>
        private void Watch(Document? doc)
        {
            if (_watched == doc)
            {
                return;
            }

            if (_watched != null)
            {
                try
                {
                    _watched.CommandEnded -= OnCommandEnded;
                }
                catch (Exception)
                {
                    // the drawing is closing
                }
            }

            _watched = doc;
            if (doc != null)
            {
                doc.CommandEnded += OnCommandEnded;
            }
        }

        private void OnCommandEnded(object? sender, CommandEventArgs e)
        {
            if (!Visible || _busy)
            {
                return;
            }

            string name = (e.GlobalCommandName ?? "").ToUpperInvariant().TrimStart('_', '.', '-');
            if (name.StartsWith("AISHEET", StringComparison.Ordinal))
            {
                return; // the sheet commands refresh the window themselves
            }

            // Cheap enough to just look again after any command; wait until BricsCAD is idle.
            BeginInvoke((Action)(() => Reload()));
        }

        /// <summary>Read the active drawing again, keeping the selection.</summary>
        private void Reload()
        {
            // Not while a dialog of ours is open (closing it re-activates this window) or a change
            // waits to be written: reading the drawing again would replace the sheets being changed.
            if (_busy || _modal > 0 || _commitPending)
            {
                return;
            }

            if (AgentRunner.IsBusy && _state != null)
            {
                SetStatus("Claude is working on a request; press Refresh when it has finished.");
                return;
            }

            _settings = BridgeSettings.Load().LoadSheetRegister(out _, out string? problem);

            Document? doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                Watch(null);
                _state = null;
                Rebuild(null);
                SetStatus("Open a drawing to see its sheets.");
                return;
            }

            List<string> keep = SelectedIds();
            if (_grid.IsCurrentCellInEditMode)
            {
                _grid.EndEdit();
            }

            _busy = true;
            SheetDrawingState state;
            try
            {
                state = SheetRegisterStore.Read(doc, _settings);
            }
            catch (Exception ex)
            {
                SetStatus("Could not read the drawing (is a command running?): " + ex.Message);
                return;
            }
            finally
            {
                _busy = false;
            }

            bool otherDrawing = _state == null || _state.Document != doc;
            _state = state;
            Watch(doc);
            Text = "CSD-Bridge - Sheet register - " + DrawingName(doc);

            // A drawing that already has a register: new layouts and tabs renamed by hand are
            // taken in and put on the title blocks now. One without: nothing is written until the
            // first change (it was read from the title blocks, so they already agree).
            string? note = null;
            SyncResult sync = state.Sync;
            if (sync.Register.Stored && (sync.Added > 0 || sync.RenamedOutside > 0 || sync.Relinked > 0 || sync.SeriesSwitched > 0))
            {
                note = Describe(sync);
                ApplyResult? applied = Write(state, rename: null);
                if (applied != null)
                {
                    note += Summary(applied);
                }

                // read again so the grid shows what is in the drawing now
                try
                {
                    _state = state = SheetRegisterStore.Read(doc, _settings);
                }
                catch (Exception)
                {
                    // keep the state we have
                }
            }

            Rebuild(otherDrawing ? null : keep);

            if (problem != null)
            {
                SetStatus("Sheet register settings couldn't be read, so the defaults are used: " + problem);
            }
            else if (!state.Sync.Register.Stored)
            {
                SetStatus(state.Sync.Rows.Count == 0
                    ? "This drawing has no layouts yet."
                    : $"This drawing has no sheet register yet: it was read from the {state.Sync.Rows.Count(r => r.Layout?.TitleBlock != null)} title block(s). It is saved in the drawing with your first change (or Update title blocks).");
            }
            else if (note != null)
            {
                SetStatus(note);
            }
            else
            {
                SetStatus(Summary());
            }
        }

        /// <summary>Rebuild the grid and detail from the state, selecting the given sheets.</summary>
        private void Rebuild(List<string>? select)
        {
            _loading = true;
            try
            {
                _grid.Rows.Clear();
                _visible = new List<SheetRow>();
                _diffs = new Dictionary<string, List<TitleBlockDifference>>();
                if (_state != null)
                {
                    SheetRegister register = _state.Sync.Register;
                    _title2s = SheetNaming.Title2s(_state.Sync.Rows, _settings);
                    _duplicates = SheetSync.DuplicateNumbers(_state.Sync.Rows);
                    foreach (SheetRow row in _state.Sync.Rows)
                    {
                        LayoutData? layout = _state.LayoutOf(row);
                        if (layout?.Main != null)
                        {
                            Dictionary<string, string> want = TitleBlockFields.Values(register.Project, row.Sheet, _title2s[row.Sheet.Id], layout.Main.RevisionRows, _settings.Tags);
                            List<TitleBlockDifference> d = TitleBlockFields.Differences(want, layout.Main.Attributes);
                            if (d.Count > 0)
                            {
                                _diffs[row.Sheet.Id] = d;
                            }
                        }

                        if (row.Sheet.Included || _showExcluded.Checked || !row.HasLayout)
                        {
                            _visible.Add(row);
                        }
                    }

                    foreach (SheetRow row in _visible)
                    {
                        int i = _grid.Rows.Add(RowValues(row));
                        if (!row.HasLayout)
                        {
                            _grid.Rows[i].ReadOnly = true; // kept for its history; nothing to edit
                        }
                    }

                    ShowProject(register.Project);
                }
                else
                {
                    ShowProject(new ProjectInfo());
                }

                _grid.ClearSelection();
                List<int> chosen = select == null ? new List<int>() : Enumerable.Range(0, _visible.Count).Where(i => select.Contains(_visible[i].Sheet.Id)).ToList();
                if (chosen.Count > 0)
                {
                    // Setting the current cell selects just that row, so it goes first.
                    _grid.CurrentCell = _grid.Rows[chosen[0]].Cells[ColNumber];
                    foreach (int i in chosen)
                    {
                        _grid.Rows[i].Selected = true;
                    }
                }
                else if (_grid.Rows.Count > 0)
                {
                    _grid.CurrentCell = null; // nothing selected until a row is clicked
                }
            }
            finally
            {
                _loading = false;
            }

            ShowDetail();
        }

        private object[] RowValues(SheetRow row)
        {
            SheetRecord s = row.Sheet;
            return new object[]
            {
                s.Included,
                s.Number,
                s.Title,
                _title2s.TryGetValue(s.Id, out string? t2) ? t2 : "",
                s.CurrentRev,
                s.CurrentDate,
                Note(row),
            };
        }

        /// <summary>The short note in the last column: what about this sheet needs a look.</summary>
        private string Note(SheetRow row)
        {
            if (!row.HasLayout)
            {
                return "layout deleted";
            }

            var notes = new List<string>();
            if (_duplicates.ContainsKey(row.Sheet.Number.Trim()))
            {
                notes.Add("duplicate no.");
            }

            if (_diffs.TryGetValue(row.Sheet.Id, out List<TitleBlockDifference>? d))
            {
                notes.Add(d.Count == 1 ? "title block differs" : $"title block: {d.Count} differ");
            }

            LayoutData? layout = _state?.LayoutOf(row);
            if (layout != null && layout.TitleBlocks.Count == 0)
            {
                notes.Add("no title block");
            }

            if (row.IsNew)
            {
                notes.Add("new");
            }

            return string.Join(", ", notes);
        }

        private void OnGridCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _visible.Count || e.CellStyle == null || _state == null)
            {
                return;
            }

            SheetRow row = _visible[e.RowIndex];
            if (!row.HasLayout)
            {
                e.CellStyle.ForeColor = Muted;
                e.CellStyle.Font = new Font(_grid.Font, FontStyle.Italic);
                return;
            }

            if (!row.Sheet.Included && e.ColumnIndex != ColNote)
            {
                e.CellStyle.ForeColor = Muted;
            }

            switch (e.ColumnIndex)
            {
                case ColTitle2 when row.Sheet.Title2 == null:
                    e.CellStyle.ForeColor = Muted; // worked out
                    break;
                case ColNote:
                    string note = e.Value as string ?? "";
                    e.CellStyle.ForeColor = note.Contains("duplicate") ? Bad : note.Length > 0 && note != "new" ? Warn : Muted;
                    break;
            }
        }

        private void OnGridToolTip(object? sender, DataGridViewCellToolTipTextNeededEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _visible.Count || _state == null)
            {
                return;
            }

            SheetRow row = _visible[e.RowIndex];
            switch (e.ColumnIndex)
            {
                case ColInclude:
                    e.ToolTipText = row.Sheet.Included ? "Included: listed in the sheet index and CSV" : "Excluded: not listed (its title block is still kept up to date)";
                    break;
                case ColTitle2:
                    e.ToolTipText = row.Sheet.Title2 == null ? "Worked out automatically (untick \"auto\" on the right to set your own)" : "Set by hand";
                    break;
                case ColRev:
                case ColDate:
                    e.ToolTipText = string.Join("\n", row.Sheet.Revisions.Select(r => $"{r.Rev}  {r.Description}  {r.Date}"));
                    break;
                case ColNote:
                    e.ToolTipText = NoteDetail(row);
                    break;
                default:
                    e.ToolTipText = row.HasLayout ? "Layout: " + row.Layout!.Name + "\nDouble-click Title 2, Rev or Date to go to the layout" : "This sheet's layout was deleted. Its details are kept until you remove it, and come back if a layout of the same name is made.";
                    break;
            }
        }

        private string NoteDetail(SheetRow row)
        {
            if (!row.HasLayout)
            {
                return $"The layout \"{row.Sheet.LayoutName}\" was deleted. Right-click > Remove from the register, or make a layout of that name to link it again.";
            }

            var sb = new StringBuilder();
            if (_duplicates.TryGetValue(row.Sheet.Number.Trim(), out int count))
            {
                sb.AppendLine($"{count} sheets are numbered {row.Sheet.Number}.");
            }

            if (_diffs.TryGetValue(row.Sheet.Id, out List<TitleBlockDifference>? d))
            {
                sb.AppendLine("The title block was edited outside the register:");
                foreach (TitleBlockDifference x in d.Take(12))
                {
                    sb.AppendLine("  " + x);
                }

                sb.AppendLine("Right-click to write the register to it, or take its values.");
            }

            LayoutData? layout = _state?.LayoutOf(row);
            if (layout != null && layout.TitleBlocks.Count == 0)
            {
                sb.AppendLine("No title block found on this layout (a block with the register's attribute tags).");
            }

            if (row.IsNew)
            {
                sb.AppendLine("A layout the register hadn't seen: added" + (layout?.Main != null ? " from its title block." : "."));
            }

            return sb.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------ the selected sheet

        private void ShowDetail()
        {
            List<SheetRow> rows = SelectedRows();
            _shown = rows;
            _loading = true;
            try
            {
                ProjectInfo project = _state?.Sync.Register.Project ?? new ProjectInfo();
                bool single = rows.Count == 1;
                bool any = rows.Count > 0;
                foreach (Control c in _singleOnly)
                {
                    c.Enabled = single && rows[0].HasLayout;
                }

                _dateToday.Enabled = rows.Any(r => r.HasLayout && r.Sheet.Current != null);
                foreach (Control c in new Control[] { _sheetDesigned, _sheetDesignCheck, _sheetDrawn, _sheetDrawCheck })
                {
                    c.Enabled = any;
                }

                _detailHeading.Text = !any ? "Select a sheet"
                    : single ? (rows[0].HasLayout ? rows[0].Layout!.Name : rows[0].Sheet + " (layout deleted)")
                    : $"{rows.Count} sheets selected: names and Today apply to all";

                SheetRecord? s = single ? rows[0].Sheet : null;
                _number.Text = s?.Number ?? "";
                _title.Text = s?.Title ?? "";
                _title2Auto.Checked = s == null || s.Title2 == null;
                _title2.ReadOnly = _title2Auto.Checked;
                _title2.Text = s == null ? "" : _title2s.TryGetValue(s.Id, out string? t2) ? t2 : "";

                ShowOverride(_sheetDesigned, rows, SheetField.Designed, project);
                ShowOverride(_sheetDesignCheck, rows, SheetField.DesignCheck, project);
                ShowOverride(_sheetDrawn, rows, SheetField.Drawn, project);
                ShowOverride(_sheetDrawCheck, rows, SheetField.DrawCheck, project);

                string active = project.ActiveSeries;
                _revisionHeading.Text = active.Length > 0
                    ? $"{SeriesName(active)} series revisions (oldest first; the last is current)"
                    : "Revisions (oldest first; the last is current)";
                _revisions.Rows.Clear();
                if (s != null)
                {
                    foreach (RevisionEntry r in s.Revisions)
                    {
                        _revisions.Rows.Add(r.Rev, r.Description, r.Date);
                    }

                    if (_revisions.Rows.Count > 0)
                    {
                        _revisions.CurrentCell = _revisions.Rows[_revisions.Rows.Count - 1].Cells[0];
                    }

                    _addRevision.Text = "Add " + SheetNaming.SuggestRevision(s, _settings, project.Status, project.ActiveSeries);
                }
                else
                {
                    _addRevision.Text = "Add revision";
                }

                ShowBlockInfo(single ? rows[0] : null);
            }
            finally
            {
                _loading = false;
            }
        }

        /// <summary>A status / name field: this sheet's own value, or blank with the project's in grey.</summary>
        private static void ShowOverride(Control box, List<SheetRow> rows, SheetField field, ProjectInfo project)
        {
            List<string?> values = rows.Select(r => r.Sheet.Override(field)).Distinct().ToList();
            box.Text = values.Count == 1 ? values[0] ?? "" : "";
            string projectValue = SheetRecord.ProjectValue(field, project);
            Cue(box, values.Count > 1 ? "(various)" : projectValue.Length > 0 ? projectValue + " (project)" : "(project: blank)");
        }

        private void ShowBlockInfo(SheetRow? row)
        {
            _pushBlock.Visible = _takeBlock.Visible = false;
            if (row == null || _state == null)
            {
                _blockInfo.Text = "";
                return;
            }

            LayoutData? layout = _state.LayoutOf(row);
            if (layout == null)
            {
                _blockInfo.Text = NoteDetail(row);
                return;
            }

            if (layout.Main == null)
            {
                _blockInfo.Text = "No title block on this layout. Insert the office title block and its attributes are filled in from here.";
                return;
            }

            int rows = layout.Main.RevisionRows;
            string shows = rows > 0 ? $" Its revision table shows the latest {rows}." : "";
            if (_diffs.TryGetValue(row.Sheet.Id, out List<TitleBlockDifference>? d))
            {
                _blockInfo.ForeColor = Warn;
                _blockInfo.Text = "The title block was edited outside the register: " +
                    string.Join("; ", d.Take(4).Select(x => $"{x.Tag} is \"{x.InDrawing}\", register \"{x.InRegister}\"")) +
                    (d.Count > 4 ? $" and {d.Count - 4} more." : ".");
                _pushBlock.Visible = _takeBlock.Visible = true;
            }
            else
            {
                _blockInfo.ForeColor = Muted;
                _blockInfo.Text = "Title block matches the register." + shows;
            }
        }

        // ------------------------------------------------------------------ edits

        private void OnGridCellValueChanged(object? sender, DataGridViewCellEventArgs e)
        {
            if (_loading || e.RowIndex < 0 || e.RowIndex >= _visible.Count || e.ColumnIndex != ColInclude)
            {
                return;
            }

            bool on = _grid.Rows[e.RowIndex].Cells[ColInclude].Value is bool b && b;
            SheetRecord sheet = _visible[e.RowIndex].Sheet;
            if (sheet.Included != on)
            {
                sheet.Included = on;
                Commit((on ? "Included " : "Excluded ") + sheet + ".");
            }
        }

        private void OnGridCellEndEdit(object? sender, DataGridViewCellEventArgs e)
        {
            if (_loading || e.RowIndex < 0 || e.RowIndex >= _visible.Count || (e.ColumnIndex != ColNumber && e.ColumnIndex != ColTitle))
            {
                return;
            }

            SheetRecord sheet = _visible[e.RowIndex].Sheet;
            string text = (_grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value as string ?? "").Trim();
            if (e.ColumnIndex == ColNumber)
            {
                if (text == sheet.Number)
                {
                    return;
                }

                sheet.Number = text;
            }
            else
            {
                if (text == sheet.Title)
                {
                    return;
                }

                sheet.Title = text;
            }

            Commit($"{sheet} changed.", rename: new[] { sheet });
        }

        private void SetSheetText(bool isNumber)
        {
            SheetRecord? sheet = SingleSheet();
            if (sheet == null)
            {
                return;
            }

            string text = (isNumber ? _number.Text : _title.Text).Trim();
            if (text == (isNumber ? sheet.Number : sheet.Title))
            {
                return;
            }

            if (isNumber)
            {
                sheet.Number = text;
            }
            else
            {
                sheet.Title = text;
            }

            Commit($"{sheet} changed.", rename: new[] { sheet });
        }

        private void CommitTitle2()
        {
            SheetRecord? sheet = SingleSheet();
            if (sheet == null)
            {
                return;
            }

            string? value = _title2Auto.Checked ? null : _title2.Text.Trim();
            _title2.ReadOnly = _title2Auto.Checked;
            if (value == sheet.Title2)
            {
                return;
            }

            sheet.Title2 = value;
            Commit(value == null ? $"{sheet}: second title line worked out automatically." : $"{sheet}: second title line set.");
        }

        private void SetOverride(SheetField field, string text)
        {
            if (_loading || _state == null)
            {
                return;
            }

            List<SheetRow> rows = _shown;
            if (rows.Count == 0)
            {
                return;
            }

            ProjectInfo project = _state.Sync.Register.Project;
            string value = text.Trim();

            // Several sheets showing "(various)": leaving it blank changes nothing.
            if (rows.Count > 1 && value.Length == 0 && rows.Select(r => r.Sheet.Override(field)).Distinct().Count() > 1)
            {
                return;
            }

            // Blank, or the same as the project, means "the project's".
            string? own = value.Length == 0 || string.Equals(value, SheetRecord.ProjectValue(field, project), StringComparison.Ordinal) ? null : value;
            bool changed = false;
            foreach (SheetRow row in rows)
            {
                if (row.Sheet.Override(field) != own)
                {
                    row.Sheet.SetOverride(field, own);
                    changed = true;
                }
            }

            if (changed)
            {
                Commit(rows.Count == 1 ? $"{rows[0].Sheet} updated." : $"{rows.Count} sheets updated.");
            }
        }

        private void SetProject(Action<ProjectInfo> change)
        {
            if (_loading || _state == null)
            {
                return;
            }

            ProjectInfo project = _state.Sync.Register.Project;
            List<KeyValuePair<string, string>> before = SheetRecordCodec.ToFields(project);
            string oldStatus = project.Status;
            change(project);
            if (SheetRecordCodec.ToFields(project).SequenceEqual(before))
            {
                return;
            }

            string what = "Project details changed on every sheet.";
            if (!string.Equals(oldStatus, project.Status, StringComparison.Ordinal))
            {
                what = $"Project status is now {(project.Status.Length > 0 ? project.Status : "blank")}." + SwitchSeries(project);
            }

            Commit(what);
        }

        private void SetIncluded(bool on)
        {
            List<SheetRow> rows = SelectedRows().Where(r => r.HasLayout && r.Sheet.Included != on).ToList();
            if (rows.Count == 0)
            {
                SetStatus(SelectedRows().Count == 0 ? "Select sheets first." : $"They are already {(on ? "included" : "excluded")}.");
                return;
            }

            foreach (SheetRow row in rows)
            {
                row.Sheet.Included = on;
            }

            Commit($"{(on ? "Included" : "Excluded")} {rows.Count} sheet(s).");
        }

        private void CommitRevisionGrid()
        {
            SheetRecord? sheet = SingleSheet();
            if (sheet == null || _loading)
            {
                return;
            }

            var list = new List<RevisionEntry>();
            foreach (DataGridViewRow r in _revisions.Rows)
            {
                var entry = new RevisionEntry(Cell(r, 0), Cell(r, 1), Cell(r, 2));
                if (!entry.IsBlank)
                {
                    list.Add(entry);
                }
            }

            if (list.Select(x => x.ToString()).SequenceEqual(sheet.Revisions.Select(x => x.ToString())))
            {
                return;
            }

            sheet.Revisions = list;
            Commit($"{sheet}: revision history changed.");
        }

        private void AddRevisionToSelected()
        {
            SheetRecord? sheet = SingleSheet();
            if (sheet == null)
            {
                return;
            }

            ProjectInfo project = _state!.Sync.Register.Project;
            string rev = SheetNaming.SuggestRevision(sheet, _settings, project.Status, project.ActiveSeries);
            string description = sheet.Current?.Description ?? _settings.RevisionDescriptions.FirstOrDefault() ?? "";
            sheet.Revisions.Add(new RevisionEntry(rev, description, SheetNaming.FormatDate(DateTime.Today, _settings.DateFormat)));
            Commit($"{sheet}: added revision {rev}. Edit its description or date in the list if needed.");
        }

        /// <summary>The current revision of each sheet dated today (made earlier, issued now).</summary>
        private void DateCurrentToday(List<SheetRow> rows)
        {
            string today = SheetNaming.FormatDate(DateTime.Today, _settings.DateFormat);
            List<RevisionEntry> current = rows.Where(r => r.HasLayout).Select(r => r.Sheet.Current).OfType<RevisionEntry>().ToList();
            if (current.Count == 0)
            {
                SetStatus("Select sheets that have a revision first.");
                return;
            }

            List<RevisionEntry> change = current.Where(r => r.Date != today).ToList();
            if (change.Count == 0)
            {
                SetStatus($"The current revision is already dated {today}.");
                return;
            }

            foreach (RevisionEntry r in change)
            {
                r.Date = today;
            }

            Commit(change.Count == 1 && rows.Count == 1
                ? $"{rows[0].Sheet}: revision {change[0].Rev} dated {today}."
                : $"The current revision of {change.Count} sheet(s) dated {today}.");
        }

        /// <summary>Empty the current series' revision list of the given sheets, after asking.</summary>
        private void ClearRevisions(List<SheetRow> rows)
        {
            if (_state == null)
            {
                return;
            }

            List<SheetRow> with = rows.Where(r => r.HasLayout && r.Sheet.Revisions.Any(x => !x.IsBlank)).ToList();
            if (with.Count == 0)
            {
                SetStatus(rows.Count == 0 ? "Select sheets first." : "Those sheets have no revisions to clear.");
                return;
            }

            string series = _state.Sync.Register.Project.ActiveSeries;
            int count = with.Sum(r => r.Sheet.Revisions.Count(x => !x.IsBlank));
            string which = with.Count == 1 ? with[0].Sheet.ToString() : $"{with.Count} sheets";
            string kept = series.Length > 0 && with.Any(r => r.Sheet.OtherSeries.Count > 0)
                ? $"\n\nOnly the {SeriesName(series)} series is cleared; the other series' history is kept."
                : "";
            if (Ask($"Clear all {count} revision(s) from {which}?{kept}\n\nThe title blocks' revision tables are emptied too. UNDO takes it back.",
                    "Clear revisions", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            {
                return;
            }

            foreach (SheetRow row in with)
            {
                row.Sheet.Revisions.Clear();
            }

            Commit($"Cleared {count} revision(s) from {which}.");
        }

        /// <summary>
        /// After the project status changed: show every sheet the history of the new status's
        /// series. Returns a note for the status bar.
        /// </summary>
        private string SwitchSeries(ProjectInfo project)
        {
            string before = project.ActiveSeries;
            SheetSync.ApplySeries(_state!.Sync.Register, _settings);
            if (string.Equals(before, project.ActiveSeries, StringComparison.OrdinalIgnoreCase))
            {
                return "";
            }

            return before.Length > 0
                ? $" Revision lists now show the {SeriesName(project.ActiveSeries)} series; the {SeriesName(before)} history is kept for when the status goes back."
                : $" Revision lists now show the {SeriesName(project.ActiveSeries)} series.";
        }

        /// <summary>"C1" → "C" (the letters before the count), for messages.</summary>
        internal static string SeriesName(string first)
        {
            string f = (first ?? "").Trim();
            string name = f.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            return name.Length > 0 ? name : f;
        }

        private void RemoveRevision()
        {
            SheetRecord? sheet = SingleSheet();
            DataGridViewRow? row = _revisions.CurrentRow;
            if (sheet == null || row == null || row.Index < 0 || row.Index >= sheet.Revisions.Count)
            {
                SetStatus("Select a revision in the list first.");
                return;
            }

            int index = row.Index; // the grid row may be gone once the question closes
            RevisionEntry entry = sheet.Revisions[index];
            if (Ask($"Delete revision {entry.Rev} ({entry.Description}, {entry.Date}) from {sheet}?", "Sheet register",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            {
                return;
            }

            if (!sheet.Revisions.Remove(entry))
            {
                return;
            }

            Commit($"{sheet}: revision {entry.Rev} deleted.");
        }

        private void IssueRevision()
        {
            if (_state == null)
            {
                return;
            }

            List<SheetRow> candidates = _state.Sync.Rows.Where(r => r.HasLayout).ToList();
            List<SheetRow> selected = SelectedRows().Where(r => r.HasLayout).ToList();
            var preselect = new HashSet<SheetRecord>(selected.Count > 1 ? selected.Select(r => r.Sheet) : candidates.Where(r => r.Sheet.Included).Select(r => r.Sheet));
            using (var dialog = new IssueRevisionDialog(candidates.Select(r => r.Sheet).ToList(), preselect, _settings, _state.Sync.Register.Project))
            {
                if (WhileOpen(() => dialog.ShowDialog(this)) != DialogResult.OK || dialog.Chosen.Count == 0)
                {
                    return;
                }

                ProjectInfo project = _state.Sync.Register.Project;
                List<SheetRecord> chosen = dialog.Chosen;
                Dictionary<SheetRecord, string> revs = chosen.ToDictionary(s => s, dialog.RevisionFor); // as previewed

                // A new status first: it may bring another series' list, which the revisions join.
                string statusNote = "";
                if (dialog.Status != null && !string.Equals(dialog.Status, project.Status, StringComparison.Ordinal))
                {
                    project.Status = dialog.Status; // the project's, so every sheet shows it
                    statusNote = $" Project status is now {dialog.Status}." + SwitchSeries(project);
                }

                foreach (SheetRecord sheet in chosen)
                {
                    sheet.Revisions.Add(new RevisionEntry(revs[sheet], dialog.Description, dialog.Date));
                }

                Commit($"Issued {dialog.Description} on {chosen.Count} sheet(s), dated {dialog.Date}.{statusNote}", select: chosen.Select(s => s.Id).ToList());
            }
        }

        private void ForgetMissing()
        {
            if (_state == null)
            {
                return;
            }

            List<SheetRow> gone = SelectedRows().Where(r => !r.HasLayout).ToList();
            if (gone.Count == 0)
            {
                return;
            }

            if (Ask($"Remove {gone.Count} sheet(s) whose layout was deleted, with their revision history, from the register?",
                    "Sheet register", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            {
                return;
            }

            foreach (SheetRow row in gone)
            {
                _state.Sync.Register.Sheets.Remove(row.Sheet);
                _state.Sync.Rows.Remove(row);
            }

            Commit($"Removed {gone.Count} sheet(s) from the register.");
        }

        private void PushTitleBlocks(List<SheetRow> rows)
        {
            // Every title block is written whenever anything is committed; this just commits.
            if (rows.Count == 0)
            {
                SetStatus("Select sheets first.");
                return;
            }

            Commit("Title blocks updated from the register.");
        }

        private void TakeTitleBlocks(List<SheetRow> rows)
        {
            if (_state == null)
            {
                return;
            }

            ProjectInfo project = _state.Sync.Register.Project;
            int taken = 0;
            foreach (SheetRow row in rows)
            {
                LayoutData? layout = _state.LayoutOf(row);
                if (layout?.Main == null)
                {
                    continue;
                }

                SheetRecord read = TitleBlockFields.ReadSheet(layout.Main.Attributes, project, _settings.Tags, out string title2);
                SheetRecord sheet = row.Sheet;
                bool renumber = read.Number != sheet.Number || read.Title != sheet.Title;
                if (read.Number.Length > 0)
                {
                    sheet.Number = read.Number;
                }

                if (read.Title.Length > 0)
                {
                    sheet.Title = read.Title;
                }

                foreach (SheetField field in TitleBlockFields.Fields)
                {
                    if (layout.Main.Attributes.ContainsKey(_settings.Tags.Field(field).Trim()))
                    {
                        sheet.SetOverride(field, read.Override(field));
                    }
                }

                string auto = _title2s.TryGetValue(sheet.Id, out string? a) ? a : "";
                sheet.Title2 = string.Equals(title2, auto, StringComparison.Ordinal) ? sheet.Title2 : title2;
                if (layout.Main.RevisionRows > 0)
                {
                    sheet.Revisions = TitleBlockFields.MergeRevisionRows(sheet.Revisions, read.Revisions, layout.Main.RevisionRows);
                }

                taken++;
                if (renumber)
                {
                    sheet.LayoutName = layout.Name; // keep the tab as it is
                }
            }

            if (taken > 0)
            {
                Commit($"Took the title block values into the register for {taken} sheet(s).");
            }
        }

        private void UpdateAll()
        {
            if (_state == null)
            {
                return;
            }

            Commit("Register saved and written to every title block.");
        }

        // ------------------------------------------------------------------ CSV

        private void ImportCsv()
        {
            if (_state == null)
            {
                return;
            }

            string folder = DrawingFolder(_state.Document);
            using (var dialog = new OpenFileDialog
            {
                Title = "Import title block register CSV",
                Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                InitialDirectory = folder,
                FileName = File.Exists(Path.Combine(folder, "Title Block Register.csv")) ? "Title Block Register.csv" : "",
            })
            {
                if (WhileOpen(() => dialog.ShowDialog(this)) != DialogResult.OK)
                {
                    return;
                }

                List<CsvSheetRow> rows;
                try
                {
                    rows = SheetCsv.Read(ReadShared(dialog.FileName), _settings);
                }
                catch (Exception ex)
                {
                    Ask("The CSV couldn't be read: " + ex.Message, "Sheet register", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (Ask(
                        $"{rows.Count} sheet row(s) found. The project details, and the titles, names, status and revision history of every matching sheet, will be replaced by the CSV's.\n\nUNDO takes it back.",
                        "Import CSV", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                {
                    return;
                }

                CsvImportReport report = SheetCsv.Apply(rows, _state.Sync.Register, _state.Sync.Rows, _state.Document.Name, _settings);
                Commit(report.Describe() + (report.FilteredByDrawing ? " (only this drawing's rows)" : ""));
            }
        }

        private void ExportCsv()
        {
            if (_state == null)
            {
                return;
            }

            int revisionRows = _state.Layouts.Values.Select(l => l.Main?.RevisionRows ?? 0).DefaultIfEmpty(0).Max();
            using (var dialog = new SaveFileDialog
            {
                Title = "Export title block register CSV",
                Filter = "CSV files (*.csv)|*.csv",
                InitialDirectory = DrawingFolder(_state.Document),
                FileName = "Title Block Register.csv",
                OverwritePrompt = true,
            })
            {
                if (WhileOpen(() => dialog.ShowDialog(this)) != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    string csv = SheetCsv.Write(_state.Document.Name, _state.Sync.Register, _state.Sync.Rows, _settings, revisionRows > 0 ? revisionRows : 5);
                    File.WriteAllText(dialog.FileName, csv, new UTF8Encoding(false));
                    SetStatus($"Exported {_state.Sync.Rows.Count(r => r.HasLayout && r.Sheet.Included)} sheet(s) to {dialog.FileName}.");
                }
                catch (Exception ex)
                {
                    Ask("The CSV couldn't be written (is it open in Excel?): " + ex.Message, "Sheet register", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        /// <summary>Read a file Excel may have open (it locks for writing, not reading).</summary>
        private static string ReadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, Encoding.Default, detectEncodingFromByteOrderMarks: true))
            {
                return reader.ReadToEnd();
            }
        }

        // ------------------------------------------------------------------ writing to the drawing

        /// <summary>
        /// Save the register and put it on the drawing, then show the result. The change to the
        /// register is already made; the drawing is written once the current UI event is over
        /// (a click on another row finishes selecting it first).
        /// </summary>
        private void Commit(string what, ICollection<SheetRecord>? rename = null, List<string>? select = null)
        {
            if (_state == null)
            {
                return;
            }

            SheetDrawingState state = _state;
            _commitPending = true;
            BeginInvoke((Action)(() =>
            {
                _commitPending = false;
                if (_state == state)
                {
                    CommitNow(what, rename, select);
                }
                else
                {
                    Reload();
                }
            }));
        }

        /// <summary>Show a dialog of this window's without the drawing being read again meanwhile.</summary>
        private T WhileOpen<T>(Func<T> show)
        {
            _modal++;
            try
            {
                return show();
            }
            finally
            {
                _modal--;
            }
        }

        private DialogResult Ask(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) =>
            WhileOpen(() => MessageBox.Show(this, text, caption, buttons, icon));

        private void CommitNow(string what, ICollection<SheetRecord>? rename, List<string>? select)
        {
            if (_state == null || _busy)
            {
                return;
            }

            if (AgentRunner.IsBusy)
            {
                SetStatus("Claude is working on a request; wait for it to finish. Nothing was changed.");
                Reload();
                return;
            }

            if (_state.Document != CadApp.DocumentManager.MdiActiveDocument)
            {
                Reload();
                SetStatus("The open drawing changed. Check the sheet and try again.");
                return;
            }

            List<string> keep = select ?? SelectedIds();
            ApplyResult? result = Write(_state, rename);
            if (result == null)
            {
                Reload();
                return;
            }

            Reload();
            Rebuild(keep);
            SetStatus(what + Summary(result));
        }

        private ApplyResult? Write(SheetDrawingState state, ICollection<SheetRecord>? rename)
        {
            _busy = true;
            Cursor = Cursors.WaitCursor;
            try
            {
                return SheetRegisterStore.Apply(state, state.Sync.Register, _settings, rename);
            }
            catch (Exception ex)
            {
                SetStatus("Could not change the drawing (is a command running?): " + ex.Message);
                return null;
            }
            finally
            {
                _busy = false;
                Cursor = Cursors.Default;
            }
        }

        private static string Summary(ApplyResult r)
        {
            var parts = new List<string>();
            if (r.TitleBlocksChanged > 0)
            {
                parts.Add($"{r.TitleBlocksChanged} title block(s) updated");
            }

            if (r.LayoutsRenamed > 0)
            {
                parts.Add($"{r.LayoutsRenamed} layout(s) renamed");
            }

            string text = parts.Count > 0 ? " " + string.Join(", ", parts) + "." : "";
            if (r.Problems.Count > 0)
            {
                text += " Note: " + string.Join("; ", r.Problems) + ".";
            }

            return text;
        }

        private static string Describe(SyncResult sync)
        {
            var parts = new List<string>();
            if (sync.Added > 0)
            {
                parts.Add($"{sync.Added} new layout(s) added to the register");
            }

            if (sync.RenamedOutside > 0)
            {
                parts.Add($"{sync.RenamedOutside} renamed tab(s) taken in");
            }

            if (sync.Relinked > 0)
            {
                parts.Add($"{sync.Relinked} sheet(s) linked to their layout again");
            }

            if (sync.SeriesSwitched > 0)
            {
                parts.Add($"{sync.SeriesSwitched} sheet(s)' revisions sorted into the {SeriesName(sync.Register.Project.ActiveSeries)} series");
            }

            return string.Join(", ", parts) + ".";
        }

        private string Summary()
        {
            if (_state == null)
            {
                return "";
            }

            List<SheetRow> rows = _state.Sync.Rows;
            int included = rows.Count(r => r.HasLayout && r.Sheet.Included);
            int excluded = rows.Count(r => r.HasLayout && !r.Sheet.Included);
            int missing = rows.Count(r => !r.HasLayout);
            var text = new StringBuilder($"{included} sheet(s) in the register");
            if (excluded > 0)
            {
                text.Append($", {excluded} excluded");
            }

            if (missing > 0)
            {
                text.Append($", {missing} with the layout deleted");
            }

            if (_diffs.Count > 0)
            {
                text.Append($". {_diffs.Count} title block(s) edited by hand (see the last column)");
            }

            if (_duplicates.Count > 0)
            {
                text.Append($". Duplicate numbers: {string.Join(", ", _duplicates.Keys)}");
            }

            return text.Append('.').ToString();
        }

        // ------------------------------------------------------------------ other actions

        private void GoToLayout()
        {
            SheetRow? row = SelectedRows().FirstOrDefault(r => r.HasLayout);
            if (row == null || _state == null)
            {
                return;
            }

            try
            {
                using (_state.Document.LockDocument())
                {
                    CadApp.SetSystemVariable("CTAB", row.Layout!.Name);
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Couldn't switch to {row.Layout!.Name}: {ex.Message}");
            }
        }

        private void RunCommand(string command)
        {
            Document? doc = CadApp.DocumentManager.MdiActiveDocument;
            doc?.SendStringToExecute(command + " ", true, false, true);
        }

        private void ShowProject(ProjectInfo p)
        {
            bool was = _loading;
            _loading = true;
            try
            {
                _client.Text = p.Client;
                _projectNo.Text = p.ProjectNo;
                _projectTitle.Text = p.ProjectTitle;
                _address1.Text = p.Address1;
                _address2.Text = p.Address2;
                _status.Items.Clear();
                _status.Items.AddRange(_settings.Statuses.Cast<object>().ToArray());
                _status.Text = p.Status;
                _designed.Text = p.Designed;
                _designCheck.Text = p.DesignCheck;
                _drawn.Text = p.Drawn;
                _drawCheck.Text = p.DrawCheck;

                string? where = null;
                if (_state != null && p.IndexLayoutHandle.Length > 0 && _state.Layouts.TryGetValue(p.IndexLayoutHandle, out LayoutData? l))
                {
                    where = l.Name;
                }

                _indexInfo.Text = where != null ? "Sheet index on " + where : "No sheet index placed";
            }
            finally
            {
                _loading = was;
            }
        }

        // ------------------------------------------------------------------ helpers

        private List<SheetRow> SelectedRows()
        {
            var rows = new List<SheetRow>();
            foreach (DataGridViewRow r in _grid.SelectedRows)
            {
                if (r.Index >= 0 && r.Index < _visible.Count)
                {
                    rows.Add(_visible[r.Index]);
                }
            }

            return rows.OrderBy(r => _visible.IndexOf(r)).ToList();
        }

        private List<string> SelectedIds() => SelectedRows().Select(r => r.Sheet.Id).ToList();

        private SheetRecord? SingleSheet()
        {
            if (_loading)
            {
                return null;
            }

            List<SheetRow> rows = _shown;
            return rows.Count == 1 && rows[0].HasLayout ? rows[0].Sheet : null;
        }

        private void SetStatus(string text) => _statusBar.Text = text;

        private static string Cell(DataGridViewRow row, int column) => (row.Cells[column].Value as string ?? "").Trim();

        private static TextBox Field(int width) => new TextBox { Width = width, Margin = new Padding(3, 3, 3, 3) };

        private static Label Caption(string text) => new Label { Text = text, AutoSize = true, Margin = new Padding(8, 7, 2, 0) };

        private static FlowLayoutPanel Row(params Control[] controls)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            row.Controls.AddRange(controls);
            return row;
        }

        private static void AddDetailRow(TableLayoutPanel table, string caption, Control control)
        {
            var label = new Label { Text = caption, AutoSize = true, Margin = new Padding(0, 7, 8, 0) };
            table.Controls.Add(label);
            table.Controls.Add(control);
        }

        private readonly Dictionary<Control, Action> _commits = new Dictionary<Control, Action>();

        /// <summary>Before the detail pane shows other sheets, keep what was typed in it.</summary>
        private void FlushDetail()
        {
            if (_revisions.IsCurrentCellInEditMode)
            {
                _revisions.EndEdit();
            }

            Control? active = ActiveControl;
            while (active is ContainerControl container && container.ActiveControl != null)
            {
                active = container.ActiveControl;
            }

            if (active != null && active != _grid && _commits.TryGetValue(active, out Action? commit))
            {
                commit();
            }
        }

        /// <summary>Save what is being typed when the window loses focus.</summary>
        private void CommitPendingEdit()
        {
            if (_loading || _busy)
            {
                return;
            }

            if (_grid.IsCurrentCellInEditMode)
            {
                _grid.EndEdit(); // CellEndEdit commits
            }

            FlushDetail(); // and the project fields, which are hooked the same way
        }

        /// <summary>Commit a field when the user leaves it or presses Enter (not on every keystroke).</summary>
        private void HookCommit(Control control, Action commit)
        {
            _commits[control] = commit;
            control.Leave += (s, e) =>
            {
                if (!_loading)
                {
                    commit();
                }
            };
            control.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !_loading)
                {
                    e.SuppressKeyPress = true;
                    commit();
                }
            };
        }

        private static string DrawingName(Document doc)
        {
            try
            {
                return Path.GetFileName(doc.Name);
            }
            catch (ArgumentException)
            {
                return doc.Name;
            }
        }

        private static string DrawingFolder(Document doc)
        {
            try
            {
                string? folder = Path.GetDirectoryName(doc.Name);
                return !string.IsNullOrEmpty(folder) && Directory.Exists(folder) ? folder! : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }
            catch (ArgumentException)
            {
                return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }
        }

        // Grey hint text in an empty box ("R. MOON (project)"). Works on .NET Framework and .NET 8.
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private const int EM_SETCUEBANNER = 0x1501;
        private const int CB_SETCUEBANNER = 0x1703;

        internal static void Cue(Control control, string text)
        {
            try
            {
                if (control is ComboBox)
                {
                    SendMessage(control.Handle, CB_SETCUEBANNER, IntPtr.Zero, text);
                }
                else
                {
                    SendMessage(control.Handle, EM_SETCUEBANNER, (IntPtr)1, text);
                }
            }
            catch (Exception)
            {
                // just no hint
            }
        }

        /// <summary>A DataGridView that doesn't flicker; Enter ends an edit instead of moving down a row.</summary>
        private sealed class SheetGrid : DataGridView
        {
            public SheetGrid()
            {
                DoubleBuffered = true;
            }
        }
    }
}
