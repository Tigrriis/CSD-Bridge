using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using CsdBridge.Core.Layers;

namespace CsdBridge.BricsCAD
{
    /// <summary>
    /// AICMDWHEELSETUP: the commands on the command wheel, as a table to edit. Each row is a
    /// group, a label, what to type, and an optional colour. The order of the rows is the order
    /// round the wheel. Save writes the command wheel file; "Change file" points this PC at
    /// another one, e.g. the office's copy on a network drive.
    /// </summary>
    internal sealed class CommandWheelSetupForm : Form
    {
        private const int AllAtOnce = 50;

        private readonly CommandWheelSettings _settings;
        private readonly DataGridView _grid;
        private readonly Label _count;
        private readonly Label _file;
        private readonly ToolTip _tips = new ToolTip();

        public CommandWheelSetupForm(CommandWheelSettings settings)
        {
            _settings = settings;

            Text = "CSD-Bridge - Command wheel";
            Font = new Font("Segoe UI", 9f);
            Size = new Size(720, 620);
            MinimumSize = new Size(520, 360);
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = true,
                AllowUserToDeleteRows = true,
                AllowUserToResizeRows = false,
                RowHeadersWidth = 28,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = SystemColors.Window,
                BorderStyle = BorderStyle.None,
            };
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Group", HeaderText = "Group", FillWeight = 22, ToolTipText = "The ring it sits in (Draw, Modify...). Empty = straight off the middle." });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Label", HeaderText = "Label", FillWeight = 28, ToolTipText = "What the wheel shows. Empty = the command." });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Command", HeaderText = "Command", FillWeight = 34, ToolTipText = "What is typed, then Enter. ; is Enter (ZOOM;E). End with \\ to leave the command waiting for you." });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Colour", HeaderText = "Colour", FillWeight = 16, ToolTipText = "Optional: a colour number (30) or #RRGGBB. Empty = the group's colour." });
            foreach (CommandWheelItem c in settings.Commands)
            {
                _grid.Rows.Add(c.Group ?? "", c.Label, c.Command, c.Color ?? "");
            }

            _grid.CellEndEdit += (s, e) => ShowCount();
            _grid.RowsRemoved += (s, e) => ShowCount();
            _grid.CellPainting += PaintColourCell;

            var up = new Button { Text = "Move up", AutoSize = true };
            var down = new Button { Text = "Move down", AutoSize = true };
            var remove = new Button { Text = "Remove", AutoSize = true };
            up.Click += (s, e) => MoveRow(-1);
            down.Click += (s, e) => MoveRow(1);
            remove.Click += (s, e) => RemoveRow();
            _tips.SetToolTip(up, "Earlier round the wheel (clockwise from the top)");
            _tips.SetToolTip(down, "Later round the wheel");
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 6, 6, 2), WrapContents = false };
            top.Controls.Add(up);
            top.Controls.Add(down);
            top.Controls.Add(remove);
            top.Controls.Add(new Label
            {
                Text = "Rows go round the wheel clockwise from the top. Type in the empty last row to add one.",
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(12, 8, 0, 0),
            });

            _count = new Label { Dock = DockStyle.Bottom, Height = 22, Padding = new Padding(6, 3, 6, 0), AutoEllipsis = true };
            _file = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = SystemColors.GrayText, Padding = new Padding(6, 3, 6, 0), AutoEllipsis = true };

            var changeFile = new Button { Text = "Change file...", AutoSize = true };
            var save = new Button { Text = "Save", AutoSize = true };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            changeFile.Click += (s, e) => ChangeFile();
            save.Click += (s, e) => Save();
            _tips.SetToolTip(changeFile, "Use a command wheel file somewhere else, e.g. the office's copy on a network drive. If the file exists its commands are loaded; if not, Save creates it.");
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6, 4, 6, 6), FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            buttons.Controls.AddRange(new Control[] { cancel, save, changeFile });

            Controls.Add(_grid);
            Controls.Add(top);
            Controls.Add(_count);
            Controls.Add(_file);
            Controls.Add(buttons);
            CancelButton = cancel; // no AcceptButton: Enter moves between cells while editing

            ShowCount();
            ShowFile();
        }

        public string SavedPath { get; private set; } = "";

        public int SavedCount { get; private set; }

        /// <summary>The rows as commands, in order. Empty rows are left out.</summary>
        private List<CommandWheelItem> Rows()
        {
            _grid.EndEdit();
            var rows = new List<CommandWheelItem>();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.IsNewRow)
                {
                    continue;
                }

                string Cell(string column) => (row.Cells[column].Value as string ?? "").Trim();
                var item = new CommandWheelItem { Group = Cell("Group"), Label = Cell("Label"), Command = Cell("Command"), Color = Cell("Colour") };
                if (item.Group!.Length + item.Label.Length + item.Command.Length + item.Color!.Length > 0)
                {
                    rows.Add(item);
                }
            }

            return rows;
        }

        private void MoveRow(int by)
        {
            DataGridViewRow? row = _grid.CurrentRow;
            if (row == null || row.IsNewRow)
            {
                return;
            }

            int to = row.Index + by;
            if (to < 0 || to >= _grid.Rows.Count - (_grid.AllowUserToAddRows ? 1 : 0))
            {
                return;
            }

            _grid.EndEdit();
            int column = _grid.CurrentCell?.ColumnIndex ?? 0;
            _grid.Rows.RemoveAt(row.Index);
            _grid.Rows.Insert(to, row);
            _grid.CurrentCell = _grid.Rows[to].Cells[column];
        }

        private void RemoveRow()
        {
            DataGridViewRow? row = _grid.CurrentRow;
            if (row != null && !row.IsNewRow)
            {
                _grid.Rows.Remove(row);
            }
        }

        /// <summary>A swatch of each row's colour beside what is typed in the Colour column.</summary>
        private void PaintColourCell(object? sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != _grid.Columns["Colour"]!.Index || e.Graphics == null)
            {
                return;
            }

            e.Paint(e.CellBounds, DataGridViewPaintParts.All);
            string text = e.Value as string ?? "";
            if (CommandWheelSettings.TryColour(text, out (int R, int G, int B) c))
            {
                int size = Math.Max(8, e.CellBounds.Height - 10);
                var swatch = new Rectangle(e.CellBounds.Right - size - 5, e.CellBounds.Top + (e.CellBounds.Height - size) / 2, size, size);
                using (var brush = new SolidBrush(Color.FromArgb(c.R, c.G, c.B)))
                {
                    e.Graphics.FillRectangle(brush, swatch);
                    e.Graphics.DrawRectangle(SystemPens.ControlDark, swatch);
                }
            }

            e.Handled = true;
        }

        private void ShowCount()
        {
            var check = new CommandWheelSettings { Commands = Rows() };
            int n = check.Usable.Count;
            IReadOnlyList<string> problems = check.Problems();
            _count.Text = $"{n} command(s) on the wheel."
                + (n > AllAtOnce ? " That is too many to show at once, so the wheel will open on the groups." : "")
                + (problems.Count > 0 ? "  " + problems[0] + (problems.Count > 1 ? $" (and {problems.Count - 1} more)" : "") : "");
            _count.ForeColor = problems.Count > 0 || n > AllAtOnce ? Color.FromArgb(190, 90, 0) : SystemColors.ControlText;
        }

        private void ShowFile()
        {
            string path = AgentRunner.Settings.CommandWheelSavePath();
            _file.Text = "Saves to " + path;
            _tips.SetToolTip(_file, path);
        }

        /// <summary>Point this PC at another command wheel file; load it if it is already there.</summary>
        private void ChangeFile()
        {
            string current = AgentRunner.Settings.CommandWheelSavePath();
            using (var dialog = new SaveFileDialog
            {
                Title = "Command wheel file",
                Filter = "Command wheel file (*.json)|*.json",
                FileName = Path.GetFileName(current),
                InitialDirectory = Path.GetDirectoryName(current),
                OverwritePrompt = false,
                CheckPathExists = true,
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                string path = dialog.FileName;
                try
                {
                    if (File.Exists(path))
                    {
                        CommandWheelSettings found = CommandWheelSettings.Load(path);
                        _settings.ReleaseToPick = found.ReleaseToPick;
                        _settings.TextSize = found.TextSize;
                        _settings.SplitGroupsOver = found.SplitGroupsOver;
                        _grid.Rows.Clear();
                        foreach (CommandWheelItem c in found.Commands)
                        {
                            _grid.Rows.Add(c.Group ?? "", c.Label, c.Command, c.Color ?? "");
                        }
                    }

                    AgentRunner.SetCommandWheelFile(path);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Could not use that file: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                ShowCount();
                ShowFile();
            }
        }

        private void Save()
        {
            string path = AgentRunner.Settings.CommandWheelSavePath();
            try
            {
                _settings.Commands = Rows();
                _settings.Save(path);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not save {path}: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SavedPath = path;
            SavedCount = _settings.Usable.Count;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
