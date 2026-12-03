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
    /// a new status), and each gets its next revision code (P4 to P5, A to B), or the same code on
    /// all of them (the first construction issue, A, say). The list shows "P4 -> P5" for each.
    /// </summary>
    internal sealed class IssueRevisionDialog : Form
    {
        private readonly List<SheetRecord> _sheets;
        private readonly SheetRegisterSettings _settings;
        private readonly ProjectInfo _project;
        private readonly ListView _list;
        private readonly RadioButton _next, _same;
        private readonly ComboBox _sameRev, _description, _status;
        private readonly DateTimePicker _date;
        private readonly CheckBox _changeStatus;
        private readonly Label _count;
        private readonly Button _ok;
        private bool _filling;

        public IssueRevisionDialog(List<SheetRecord> sheets, ISet<SheetRecord> preselect, SheetRegisterSettings settings, ProjectInfo project)
        {
            _sheets = sheets;
            _settings = settings;
            _project = project;

            Text = "Issue revision";
            Font = new Font("Segoe UI", 9f);
            Size = new Size(640, 600);
            MinimumSize = new Size(520, 460);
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
            };
            _list.Columns.Add("No.", 80);
            _list.Columns.Add("Title", 280);
            _list.Columns.Add("Revision", 110);
            _list.Columns.Add("", 90);
            _filling = true;
            foreach (SheetRecord sheet in sheets)
            {
                var item = new ListViewItem(new[] { sheet.Number, sheet.Title, "", sheet.Included ? "" : "excluded" })
                {
                    Tag = sheet,
                    Checked = preselect.Contains(sheet),
                };
                if (!sheet.Included)
                {
                    item.ForeColor = SystemColors.GrayText;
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

            var all = new LinkLabel { Text = "All included", AutoSize = true, Margin = new Padding(0, 4, 10, 0) };
            var none = new LinkLabel { Text = "None", AutoSize = true, Margin = new Padding(0, 4, 10, 0) };
            var selected = new LinkLabel { Text = "Highlighted rows", AutoSize = true, Margin = new Padding(0, 4, 10, 0) };
            all.LinkClicked += (s, e) => CheckWhere(x => x.Included);
            none.LinkClicked += (s, e) => CheckWhere(x => false);
            selected.LinkClicked += (s, e) =>
            {
                var highlighted = new HashSet<SheetRecord>(_list.SelectedItems.Cast<ListViewItem>().Select(i => (SheetRecord)i.Tag!));
                CheckWhere(highlighted.Contains);
            };
            _count = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(10, 4, 0, 0) };
            var pickRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 4) };
            pickRow.Controls.AddRange(new Control[] { new Label { Text = "Tick:", AutoSize = true, Margin = new Padding(0, 4, 6, 0) }, all, none, selected, _count });

            // ---------------------------------------------------------------- what is issued
            _next = new RadioButton { Text = "Next revision for each sheet", AutoSize = true, Checked = true };
            _same = new RadioButton { Text = "The same revision on all:", AutoSize = true };
            _sameRev = new ComboBox { Width = 80, DropDownStyle = ComboBoxStyle.DropDown };
            _sameRev.Items.AddRange(settings.FirstRevisions.Cast<object>().ToArray());
            _sameRev.Text = settings.FirstRevisions.FirstOrDefault() ?? "";
            _next.CheckedChanged += (s, e) => Refill();
            var tips = new ToolTip { AutoPopDelay = 15000 };
            tips.SetToolTip(_next, "Each sheet counts on in the series of the status it is issued at (sheet-register.json revision_series): P1, P2 at PRELIMINARY; T1, T2 at TENDER. Change the status below to change series.");
            _sameRev.TextChanged += (s, e) =>
            {
                if (_same.Checked)
                {
                    Refill();
                }
            };
            _sameRev.Enter += (s, e) => _same.Checked = true;

            _description = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDown };
            _description.Items.AddRange(settings.RevisionDescriptions.Cast<object>().ToArray());
            string? last = sheets.Where(x => preselect.Contains(x)).Select(x => x.Current?.Description).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d));
            _description.Text = last ?? settings.RevisionDescriptions.FirstOrDefault() ?? "";
            _description.TextChanged += (s, e) => UpdateOk();

            _date = new DateTimePicker { Width = 130, Format = DateTimePickerFormat.Custom, CustomFormat = PickerFormat(settings.DateFormat), Value = DateTime.Today };

            _changeStatus = new CheckBox { Text = "Change the project status to", AutoSize = true, Margin = new Padding(0, 5, 4, 0) };
            _status = new ComboBox { Width = 200, DropDownStyle = ComboBoxStyle.DropDown, Enabled = false };
            _status.Items.AddRange(settings.Statuses.Cast<object>().ToArray());
            _status.Text = project.Status;
            _changeStatus.CheckedChanged += (s, e) =>
            {
                _status.Enabled = _changeStatus.Checked;
                Refill(); // the status picks the series (TENDER: T1, T2...)
            };
            _status.TextChanged += (s, e) =>
            {
                if (_changeStatus.Checked)
                {
                    Refill();
                }
            };
            var statusHint = new Label
            {
                Text = $"The status is the project's (now {(project.Status.Length > 0 ? project.Status : "blank")}): it goes on every sheet and picks the series (D1, T1...). Each series has its own history.",
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(0, 2, 0, 0),
            };

            var form = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 8, 0, 0) };
            form.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(form, "Revision", Flow(_next, _same, _sameRev));
            AddRow(form, "Description", _description);
            AddRow(form, "Date", _date);
            AddRow(form, "Status", Flow(_changeStatus, _status));
            form.Controls.Add(new Label());
            form.Controls.Add(statusHint);

            // ---------------------------------------------------------------- buttons
            _ok = new Button { Text = "Issue", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(90, 0) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(90, 0) };
            AcceptButton = _ok;
            CancelButton = cancel;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
            buttons.Controls.AddRange(new Control[] { cancel, _ok });

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
            body.Controls.Add(_list);
            body.Controls.Add(pickRow);
            body.Controls.Add(form);
            body.Controls.Add(buttons);
            Controls.Add(body);

            FormClosing += (s, e) =>
            {
                if (DialogResult == DialogResult.OK && !CanIssue(out string? problem))
                {
                    MessageBox.Show(this, problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    e.Cancel = true;
                }
            };

            Refill();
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

        /// <summary>The new status, or null to leave it.</summary>
        public string? Status => _changeStatus.Checked && _status.Text.Trim().Length > 0 ? _status.Text.Trim() : null;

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

        /// <summary>Show "P4 -> P5" for the ticked sheets and the count.</summary>
        private void Refill()
        {
            _list.BeginUpdate();
            try
            {
                foreach (ListViewItem item in _list.Items)
                {
                    var sheet = (SheetRecord)item.Tag!;
                    string now = sheet.CurrentRev.Length > 0 ? sheet.CurrentRev : "-";
                    string next = RevisionFor(sheet);
                    item.SubItems[2].Text = item.Checked ? $"{now} -> {next}" : now;
                }
            }
            finally
            {
                _list.EndUpdate();
            }

            int n = _list.CheckedItems.Count;
            _count.Text = n == 1 ? "1 sheet" : $"{n} sheets";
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

        /// <summary>The picker shows dates the way they are written on the title block.</summary>
        private static string PickerFormat(string? format) => string.IsNullOrWhiteSpace(format) ? "dd/MM/yyyy" : format!;

        private static FlowLayoutPanel Flow(params Control[] controls)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            panel.Controls.AddRange(controls);
            return panel;
        }

        private static void AddRow(TableLayoutPanel table, string caption, Control control)
        {
            table.Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new Padding(0, 7, 10, 0) });
            table.Controls.Add(control);
        }
    }
}
