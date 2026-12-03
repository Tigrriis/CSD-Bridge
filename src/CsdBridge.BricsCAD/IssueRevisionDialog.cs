using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using CsdBridge.Core.Sheets;

namespace CsdBridge.BricsCAD
{
    /// <summary>
    /// Issue revision: tick the sheets going out, choose the description and date (and optionally
    /// a new project status), and each gets its next revision code (P4 to P5, A to B), or the same
    /// code on all of them (the first construction issue, C1, say). The list shows "P4 → P5" for
    /// each ticked sheet.
    /// </summary>
    internal sealed class IssueRevisionDialog : Form
    {
        private static readonly Color ChangeColour = Color.FromArgb(150, 80, 0);

        private readonly SheetRegisterSettings _settings;
        private readonly ProjectInfo _project;
        private readonly ListView _list;
        private readonly ColumnHeader _numberColumn, _titleColumn, _revisionColumn;
        private readonly RadioButton _next, _same;
        private readonly ComboBox _sameRev, _description, _status;
        private readonly DateTimePicker _date;
        private readonly Label _count, _statusHint;
        private readonly Button _ok;
        private readonly Font _bold;
        private bool _filling, _settingSameRev, _sameRevTouched;

        public IssueRevisionDialog(List<SheetRecord> sheets, ISet<SheetRecord> preselect, SheetRegisterSettings settings, ProjectInfo project)
        {
            _settings = settings;
            _project = project;

            Text = "Issue revision";
            Font = new Font("Segoe UI", 9f);
            _bold = new Font(Font, FontStyle.Bold);
            Size = new Size(760, 680);
            MinimumSize = new Size(620, 560);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;

            // ---------------------------------------------------------------- the sheets
            _list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                HideSelection = false,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                Margin = new Padding(0, 4, 0, 0),
                SmallImageList = new ImageList { ImageSize = new Size(1, 22) }, // roomier rows
            };
            _numberColumn = _list.Columns.Add("No.", 90);
            _titleColumn = _list.Columns.Add("Title", 360);
            _revisionColumn = _list.Columns.Add("Revision", 130);
            _list.ClientSizeChanged += (s, e) => FitTitleColumn();

            _filling = true;
            foreach (SheetRecord sheet in sheets)
            {
                string title = sheet.Included ? sheet.Title : $"{sheet.Title}  (excluded)";
                var item = new ListViewItem(new[] { sheet.Number, title, "" })
                {
                    Tag = sheet,
                    Checked = preselect.Contains(sheet),
                    UseItemStyleForSubItems = false, // so the new revision can be bold
                };
                if (!sheet.Included)
                {
                    foreach (ListViewItem.ListViewSubItem sub in item.SubItems)
                    {
                        sub.ForeColor = SystemColors.GrayText;
                    }
                }

                _list.Items.Add(item);
            }

            _filling = false;
            _list.ItemChecked += (s, e) =>
            {
                if (!_filling)
                {
                    Refill();
                }
            };
            _list.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.A)
                {
                    foreach (ListViewItem item in _list.Items)
                    {
                        item.Selected = true;
                    }

                    e.Handled = true;
                }
            };

            var all = Link("All included", () => CheckWhere(x => x.Included));
            var none = Link("None", () => CheckWhere(x => false));
            var selected = Link("Highlighted rows", () =>
            {
                var highlighted = new HashSet<SheetRecord>(_list.SelectedItems.Cast<ListViewItem>().Select(i => (SheetRecord)i.Tag!));
                CheckWhere(highlighted.Contains);
            });
            var tickLabel = new Label { Text = "Tick:", AutoSize = true, Margin = new Padding(0, 0, 8, 0) };
            var links = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), Anchor = AnchorStyles.Left };
            links.Controls.AddRange(new Control[] { tickLabel, all, none, selected });
            _count = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
            var pickRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 6, 0, 0) };
            pickRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pickRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pickRow.Controls.Add(links, 0, 0);
            pickRow.Controls.Add(_count, 1, 0);

            // ---------------------------------------------------------------- what is issued
            var tips = new ToolTip { AutoPopDelay = 15000 };

            _next = new RadioButton { Text = "Next revision for each sheet", AutoSize = true, Checked = true, Margin = new Padding(0, 0, 0, 4) };
            _same = new RadioButton { Text = "The same revision on all:", AutoSize = true, Margin = new Padding(0, 3, 8, 0) };
            _sameRev = new ComboBox { Width = 90, DropDownStyle = ComboBoxStyle.DropDown, Margin = new Padding(0) };
            _sameRev.Items.AddRange(settings.FirstRevisions.Cast<object>().ToArray());
            tips.SetToolTip(_next, "Each sheet counts on in the series of the project status (P1, P2 at PRELIMINARY; T1, T2 at TENDER). Change the status below to change series.");
            tips.SetToolTip(_same, "For a first issue in a series (C1 on every sheet, say), or to bring the sheets into step.");
            _next.CheckedChanged += (s, e) => Refill();
            _sameRev.TextChanged += (s, e) =>
            {
                if (!_settingSameRev)
                {
                    _sameRevTouched = true;
                }

                if (_same.Checked)
                {
                    Refill();
                }
            };
            _sameRev.Enter += (s, e) => _same.Checked = true;

            _description = new ComboBox
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                DropDownStyle = ComboBoxStyle.DropDown,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend,
                AutoCompleteSource = AutoCompleteSource.ListItems,
            };
            _description.Items.AddRange(settings.RevisionDescriptions.Cast<object>().ToArray());
            string? last = sheets.Where(x => preselect.Contains(x)).Select(x => x.Current?.Description).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d));
            _description.Text = last ?? settings.RevisionDescriptions.FirstOrDefault() ?? "";
            _description.TextChanged += (s, e) => UpdateOk();

            _date = new DateTimePicker
            {
                Width = 140,
                Format = DateTimePickerFormat.Custom,
                CustomFormat = PickerFormat(settings.DateFormat),
                Value = DateTime.Today,
            };

            // The status is the project's: picking another here changes it for every sheet.
            _status = new ComboBox { Width = 240, DropDownStyle = ComboBoxStyle.DropDown, Margin = new Padding(0) };
            _status.Items.AddRange(settings.Statuses.Cast<object>().ToArray());
            _status.Text = project.Status;
            _status.TextChanged += (s, e) => StatusChanged();
            _statusHint = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 4, 0, 0) };

            var fields = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 6, 0, 0) };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(fields, "Revision", Stack(_next, Flow(_same, _sameRev)), 1);
            AddRow(fields, "Description", _description, 4);
            AddRow(fields, "Date", _date, 4);
            AddRow(fields, "Project status", Stack(_status, _statusHint), 4);
            fields.SizeChanged += (s, e) => WrapHint(fields);

            // ---------------------------------------------------------------- buttons
            _ok = new Button { Text = "Issue", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(110, 30), Margin = new Padding(8, 0, 0, 0) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(90, 30), Margin = new Padding(8, 0, 0, 0) };
            AcceptButton = _ok;
            CancelButton = cancel;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, 12, 0, 0) };
            buttons.Controls.AddRange(new Control[] { cancel, _ok });

            // ---------------------------------------------------------------- the whole
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(14, 10, 14, 12) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(Heading("Sheets to issue", 0), 0, 0);
            root.Controls.Add(pickRow, 0, 1);
            root.Controls.Add(_list, 0, 2);
            root.Controls.Add(Heading("Revision details", 16), 0, 3);
            root.Controls.Add(fields, 0, 4);
            root.Controls.Add(new Label { Dock = DockStyle.Fill, Height = 1, AutoSize = false, BackColor = SystemColors.ControlLight, Margin = new Padding(0, 14, 0, 0) }, 0, 5);
            root.Controls.Add(buttons, 0, 6);
            Controls.Add(root);

            FormClosing += (s, e) =>
            {
                if (DialogResult == DialogResult.OK && !CanIssue(out string? problem))
                {
                    MessageBox.Show(this, problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    e.Cancel = true;
                }
            };
            Shown += (s, e) =>
            {
                FitTitleColumn();
                WrapHint(fields);
                _list.Focus();
            };

            StatusChanged(); // the hint, the same-revision default and the list
        }

        /// <summary>The ticked sheets, in register order.</summary>
        public List<SheetRecord> Chosen => _list.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (SheetRecord)i.Tag!).ToList();

        /// <summary>The revision code for all of them, or null for each sheet's next.</summary>
        public string? SameRevision => _same.Checked ? _sameRev.Text.Trim() : null;

        public string Description => _description.Text.Trim();

        /// <summary>
        /// The revision this sheet gets: the one for all, or its next in the series of the status
        /// it is issued at (the new project status, else the project's current one).
        /// </summary>
        public string RevisionFor(SheetRecord sheet) =>
            SameRevision ?? SheetNaming.SuggestRevision(sheet, _settings, Status ?? _project.Status, _project.ActiveSeries);

        public string Date => SheetNaming.FormatDate(_date.Value.Date, _settings.DateFormat);

        /// <summary>The new project status, or null when it stays as it is.</summary>
        public string? Status
        {
            get
            {
                string chosen = _status.Text.Trim();
                return chosen.Length > 0 && !string.Equals(chosen, _project.Status.Trim(), StringComparison.OrdinalIgnoreCase) ? chosen : null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _bold.Dispose();
                _list.SmallImageList?.Dispose();
            }

            base.Dispose(disposing);
        }

        private bool CanIssue(out string? problem)
        {
            problem = null;
            if (Chosen.Count == 0)
            {
                problem = "Tick the sheets to issue.";
            }
            else if (_same.Checked && _sameRev.Text.Trim().Length == 0)
            {
                problem = "Enter the revision code for all the sheets, or choose the next revision for each.";
            }
            else if (Description.Length == 0)
            {
                problem = "Enter a description for the revision (ISSUED FOR APPROVAL, say).";
            }

            return problem == null;
        }

        /// <summary>
        /// The status picks the series: say what issuing at it does, offer that series' first
        /// code for "the same revision on all" (until the user types their own), and refill.
        /// </summary>
        private void StatusChanged()
        {
            string now = _project.Status.Trim();
            string? to = Status;
            string? series = _settings.SeriesFor(to ?? now);
            string? nowSeries = _settings.SeriesFor(now);
            string seriesText = series != null ? $"the {SheetManagerWindow.SeriesName(series)} series" : "the current revisions";

            if (to == null)
            {
                _statusHint.Text = now.Length > 0
                    ? $"Stays {now}: new revisions continue {seriesText}."
                    : $"No project status set: new revisions continue {seriesText}.";
                _statusHint.ForeColor = SystemColors.GrayText;
            }
            else
            {
                bool sameSeries = series != null && nowSeries != null && string.Equals(series, nowSeries, StringComparison.OrdinalIgnoreCase);
                _statusHint.Text = $"Changes the project from {(now.Length > 0 ? now : "no status")} to {to} on every sheet. "
                    + (sameSeries
                        ? $"Both use {seriesText}, so revisions carry on."
                        : $"Revisions move to {seriesText}, which keeps its own history.");
                _statusHint.ForeColor = ChangeColour;
            }

            if (!_sameRevTouched)
            {
                _settingSameRev = true;
                try
                {
                    _sameRev.Text = series ?? _settings.FirstRevisions.FirstOrDefault() ?? "";
                }
                finally
                {
                    _settingSameRev = false;
                }
            }

            Refill();
        }

        /// <summary>Show "P4 → P5" (in bold) for the ticked sheets, the count and the button.</summary>
        private void Refill()
        {
            _list.BeginUpdate();
            try
            {
                foreach (ListViewItem item in _list.Items)
                {
                    var sheet = (SheetRecord)item.Tag!;
                    ListViewItem.ListViewSubItem cell = item.SubItems[2];
                    string now = sheet.CurrentRev;
                    if (item.Checked)
                    {
                        cell.Text = $"{(now.Length > 0 ? now : "new")}  →  {RevisionFor(sheet)}";
                        cell.Font = _bold;
                        cell.ForeColor = sheet.Included ? SystemColors.WindowText : SystemColors.GrayText;
                    }
                    else
                    {
                        cell.Text = now;
                        cell.Font = Font;
                        cell.ForeColor = SystemColors.GrayText;
                    }
                }
            }
            finally
            {
                _list.EndUpdate();
            }

            int n = _list.CheckedItems.Count;
            _count.Text = $"{n} of {_list.Items.Count} ticked";
            _ok.Text = n == 0 ? "Issue" : n == 1 ? "Issue 1 sheet" : $"Issue {n} sheets";
            UpdateOk();
        }

        private void UpdateOk() => _ok.Enabled = _list.CheckedItems.Count > 0 && _description.Text.Trim().Length > 0;

        private void CheckWhere(Func<SheetRecord, bool> test)
        {
            _filling = true;
            try
            {
                foreach (ListViewItem item in _list.Items)
                {
                    item.Checked = test((SheetRecord)item.Tag!);
                }
            }
            finally
            {
                _filling = false;
            }

            Refill();
        }

        /// <summary>The title column takes the width the number and revision leave.</summary>
        private void FitTitleColumn()
        {
            int width = _list.ClientSize.Width - _numberColumn.Width - _revisionColumn.Width - 2;
            if (width > 120 && _titleColumn.Width != width)
            {
                _titleColumn.Width = width;
            }
        }

        /// <summary>The status hint wraps within its column rather than running off the side.</summary>
        private void WrapHint(TableLayoutPanel fields)
        {
            int[] widths = fields.GetColumnWidths();
            if (widths.Length == 2 && widths[1] > 100 && _statusHint.MaximumSize.Width != widths[1])
            {
                _statusHint.MaximumSize = new Size(widths[1], 0);
            }
        }

        /// <summary>The picker shows dates the way they are written on the title block.</summary>
        private static string PickerFormat(string? format) => string.IsNullOrWhiteSpace(format) ? "dd/MM/yyyy" : format!;

        private Label Heading(string text, int top) =>
            new Label { Text = text, AutoSize = true, Font = _bold, Margin = new Padding(0, top, 0, 0) };

        private static LinkLabel Link(string text, Action clicked)
        {
            var link = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(0, 0, 12, 0) };
            link.LinkClicked += (s, e) => clicked();
            return link;
        }

        private static FlowLayoutPanel Flow(params Control[] controls)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            panel.Controls.AddRange(controls);
            return panel;
        }

        private static FlowLayoutPanel Stack(params Control[] controls)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            panel.Controls.AddRange(controls);
            return panel;
        }

        /// <summary>A caption and its field; <paramref name="captionTop"/> lines the caption up with the field's text.</summary>
        private static void AddRow(TableLayoutPanel table, string caption, Control field, int captionTop)
        {
            table.Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new Padding(0, 4 + captionTop, 16, 0) });
            field.Margin = new Padding(0, 4, 0, 4);
            table.Controls.Add(field);
        }
    }
}
