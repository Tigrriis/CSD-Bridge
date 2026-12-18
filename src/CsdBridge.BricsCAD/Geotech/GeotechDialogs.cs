using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using CsdBridge.Core.Geotech;

namespace CsdBridge.BricsCAD.Geotech
{
    /// <summary>Shared bits of the two dialogs: a labelled grid layout and number parsing.</summary>
    internal abstract class GeotechDialog : Form
    {
        protected readonly TableLayoutPanel Fields;

        protected GeotechDialog(string title, Size size)
        {
            Text = title;
            Font = new Font("Segoe UI", 9f);
            Size = size;
            MinimumSize = new Size(size.Width - 100, size.Height - 150);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            Padding = new Padding(10);

            Fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            Fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var ok = new Button { Text = "OK", Width = 90 };
            var cancel = new Button { Text = "Cancel", Width = 90, DialogResult = DialogResult.Cancel };
            ok.Click += (s, e) =>
            {
                string? problem = Save();
                if (problem != null)
                {
                    MessageBox.Show(this, problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                DialogResult = DialogResult.OK;
            };
            AcceptButton = ok;
            CancelButton = cancel;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            Controls.Add(buttons);
        }

        /// <summary>Copy the controls into the result; a message if something is wrong (the dialog then stays open).</summary>
        protected abstract string? Save();

        protected T Row<T>(string label, T control)
            where T : Control
        {
            control.Dock = DockStyle.Fill;
            Fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 10, 0) });
            Fields.Controls.Add(control);
            return control;
        }

        protected static DataGridView Grid() => new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = true,
            AllowUserToDeleteRows = true,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            RowHeadersWidth = 24,
            BackgroundColor = SystemColors.Window,
        };

        protected static string N(double v) => v.ToString("0.###", CultureInfo.CurrentCulture);

        protected static string N(double? v) => v.HasValue ? N(v.Value) : "";

        /// <summary>A number from a cell or box, in the user's or the invariant format; null if blank.</summary>
        protected static double? Parse(object? value, string what)
        {
            string text = Convert.ToString(value, CultureInfo.CurrentCulture)?.Trim() ?? "";
            if (text.Length == 0)
            {
                return null;
            }

            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double v)
                || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
            {
                return v;
            }

            throw new FormatException($"{what}: \"{text}\" is not a number.");
        }
    }

    /// <summary>AISLOPESETUP: this drawing's surfaces, soil units and analysis settings.</summary>
    internal sealed class SlopeSetupDialog : GeotechDialog
    {
        private const string NoDesign = "(none: analyse the existing surface)";
        private readonly ComboBox _existing, _design, _fill, _method;
        private readonly TextBox _corridor, _interval, _target, _kh, _layer;
        private readonly DataGridView _units;

        public SlopeSetupDialog(GeotechSettings settings, IList<string> surfaces, IList<string> loggedUnits)
            : base("Slope analysis set-up", new Size(720, 640))
        {
            Result = settings;
            _existing = Row("Existing surface", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
            _existing.Items.AddRange(surfaces.Cast<object>().ToArray());
            _existing.SelectedItem = surfaces.FirstOrDefault(n => string.Equals(n, settings.ExistingSurface, StringComparison.OrdinalIgnoreCase));
            _design = Row("Design surface", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
            _design.Items.Add(NoDesign);
            _design.Items.AddRange(surfaces.Cast<object>().ToArray());
            _design.SelectedItem = surfaces.FirstOrDefault(n => string.Equals(n, settings.DesignSurface, StringComparison.OrdinalIgnoreCase)) ?? NoDesign;
            _fill = Row("Fill unit (design above existing)", new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Text = settings.FillUnit });
            _method = Row("Method", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
            _method.Items.AddRange(new object[] { "Bishop's simplified", "Fellenius (ordinary method of slices)" });
            _method.SelectedIndex = string.Equals(settings.Method, "fellenius", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _target = Row("Target factor of safety", new TextBox { Text = N(settings.TargetFos) });
            _kh = Row("Seismic coefficient kh", new TextBox { Text = N(settings.Kh) });
            _corridor = Row("Use boreholes within (m of the line)", new TextBox { Text = N(settings.BoreholeCorridor) });
            _interval = Row("Level every (m along the line)", new TextBox { Text = N(settings.SampleInterval) });
            _layer = Row("Borehole layer", new TextBox { Text = settings.BoreholeLayer });

            _units = Grid();
            _units.Columns.Add("name", "Soil unit");
            _units.Columns.Add("gamma", "γ (kN/m³)");
            _units.Columns.Add("gamma_sat", "γsat (blank = γ)");
            _units.Columns.Add("c", "c' (kPa)");
            _units.Columns.Add("phi", "φ' (°)");
            _units.Columns.Add(new DataGridViewCheckBoxColumn { Name = "rock", HeaderText = "Rock (no slip through)", FillWeight = 60 });
            _units.Columns[0].FillWeight = 160;
            foreach (SoilUnit u in settings.Units)
            {
                _units.Rows.Add(u.Name, N(u.Gamma), N(u.GammaSat), N(u.C), N(u.Phi), u.Rock);
            }

            // Units the boreholes name that have no strength yet: listed for the user to fill in.
            foreach (string name in loggedUnits.Where(n => settings.Unit(n) == null))
            {
                int i = _units.Rows.Add(name, "", "", "", "", false);
                _units.Rows[i].DefaultCellStyle.BackColor = Color.FromArgb(255, 244, 214);
            }

            _fill.Items.AddRange(settings.Units.Select(u => (object)u.Name).ToArray());

            var note = new Label
            {
                Dock = DockStyle.Top, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 8, 0, 4),
                Text = "Soil units: effective strength. Shaded rows are logged in the boreholes but have no strength yet.",
            };
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.Controls.Add(Fields, 0, 0);
            body.Controls.Add(note, 0, 1);
            body.Controls.Add(_units, 0, 2);
            Controls.Add(body);
            body.BringToFront();
        }

        public GeotechSettings Result { get; private set; }

        protected override string? Save()
        {
            if (_existing.SelectedItem == null)
            {
                return "Choose the existing surface: the boreholes' depths are measured from it.";
            }

            try
            {
                var units = new List<SoilUnit>();
                foreach (DataGridViewRow row in _units.Rows)
                {
                    string name = Convert.ToString(row.Cells["name"].Value)?.Trim() ?? "";
                    if (row.IsNewRow || name.Length == 0)
                    {
                        continue;
                    }

                    if (units.Any(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase)))
                    {
                        return $"The soil unit \"{name}\" is listed twice.";
                    }

                    double? gamma = Parse(row.Cells["gamma"].Value, name + " γ");
                    double? c = Parse(row.Cells["c"].Value, name + " c'");
                    double? phi = Parse(row.Cells["phi"].Value, name + " φ'");
                    if (gamma == null || c == null || phi == null)
                    {
                        return $"Give {name} its unit weight, cohesion and friction angle (or delete the row).";
                    }

                    if (gamma <= 0 || c < 0 || phi < 0 || phi >= 90)
                    {
                        return $"{name}: γ must be above 0, c' 0 or more, and φ' from 0 to under 90°.";
                    }

                    units.Add(new SoilUnit
                    {
                        Name = name, Gamma = gamma.Value, GammaSat = Parse(row.Cells["gamma_sat"].Value, name + " γsat"),
                        C = c.Value, Phi = phi.Value, Rock = row.Cells["rock"].Value is true,
                    });
                }

                double target = Parse(_target.Text, "Target factor of safety") ?? 1.5;
                double corridor = Parse(_corridor.Text, "Borehole corridor") ?? 30;
                double interval = Parse(_interval.Text, "Level spacing") ?? 0.5;
                if (target <= 0 || corridor <= 0 || interval <= 0)
                {
                    return "The target factor, borehole corridor and level spacing must be above 0.";
                }

                Result = new GeotechSettings
                {
                    ExistingSurface = (string)_existing.SelectedItem,
                    DesignSurface = _design.SelectedItem as string == NoDesign ? null : _design.SelectedItem as string,
                    FillUnit = string.IsNullOrWhiteSpace(_fill.Text) ? "Fill" : _fill.Text.Trim(),
                    Method = _method.SelectedIndex == 1 ? "fellenius" : "bishop",
                    TargetFos = target,
                    Kh = Parse(_kh.Text, "kh") ?? 0,
                    BoreholeCorridor = corridor,
                    SampleInterval = interval,
                    BoreholeLayer = string.IsNullOrWhiteSpace(_layer.Text) ? SlopeSectionDrawing.BoreholeLayer : _layer.Text.Trim(),
                    Units = units,
                };
                return null;
            }
            catch (FormatException ex)
            {
                return ex.Message;
            }
        }
    }

    /// <summary>AIBOREHOLE: one borehole's log, top to bottom.</summary>
    internal sealed class BoreholeDialog : GeotechDialog
    {
        private readonly TextBox _id, _water, _date, _notes;
        private readonly DataGridView _layers;

        public BoreholeDialog(BoreholeLog log, IEnumerable<string> knownUnits)
            : base("Borehole log", new Size(520, 560))
        {
            Result = log;
            _id = Row("Borehole", new TextBox { Text = log.Id });
            _water = Row("Groundwater depth (m, blank = none met)", new TextBox { Text = N(log.WaterDepth) });
            _date = Row("Date", new TextBox { Text = log.Date ?? "" });
            _notes = Row("Notes", new TextBox { Text = log.Notes ?? "" });

            _layers = Grid();
            var unit = new DataGridViewTextBoxColumn { Name = "unit", HeaderText = "Soil unit", FillWeight = 160 };
            _layers.Columns.Add(unit);
            _layers.Columns.Add("bottom", "Down to depth (m)");
            var names = new AutoCompleteStringCollection();
            names.AddRange(knownUnits.ToArray());
            _layers.EditingControlShowing += (s, e) =>
            {
                if (e.Control is TextBox box)
                {
                    bool isUnit = _layers.CurrentCell?.OwningColumn == unit;
                    box.AutoCompleteMode = isUnit ? AutoCompleteMode.SuggestAppend : AutoCompleteMode.None;
                    box.AutoCompleteSource = isUnit ? AutoCompleteSource.CustomSource : AutoCompleteSource.None;
                    box.AutoCompleteCustomSource = names;
                }
            };
            foreach (BoreholeLayer l in log.Layers)
            {
                _layers.Rows.Add(l.Unit, N(l.Bottom));
            }

            var note = new Label
            {
                Dock = DockStyle.Top, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 8, 0, 4),
                Text = "Layers top to bottom, depths below the ground at the hole. The last depth is the end of the hole.",
            };
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.Controls.Add(Fields, 0, 0);
            body.Controls.Add(note, 0, 1);
            body.Controls.Add(_layers, 0, 2);
            Controls.Add(body);
            body.BringToFront();
        }

        public BoreholeLog Result { get; private set; }

        protected override string? Save()
        {
            try
            {
                var log = new BoreholeLog
                {
                    Id = _id.Text.Trim(),
                    WaterDepth = Parse(_water.Text, "Groundwater depth"),
                    Date = string.IsNullOrWhiteSpace(_date.Text) ? null : _date.Text.Trim(),
                    Notes = string.IsNullOrWhiteSpace(_notes.Text) ? null : _notes.Text.Trim(),
                    LabelHandle = Result.LabelHandle,
                };
                if (log.Id.Length == 0)
                {
                    return "Give the borehole a name (BH1, say).";
                }

                foreach (DataGridViewRow row in _layers.Rows)
                {
                    string name = Convert.ToString(row.Cells["unit"].Value)?.Trim() ?? "";
                    double? bottom = Parse(row.Cells["bottom"].Value, "Depth");
                    if (row.IsNewRow || (name.Length == 0 && bottom == null))
                    {
                        continue;
                    }

                    log.Layers.Add(new BoreholeLayer { Unit = name, Bottom = bottom ?? 0 });
                }

                string? problem = log.Problem();
                if (problem != null)
                {
                    return problem;
                }

                Result = log;
                return null;
            }
            catch (FormatException ex)
            {
                return ex.Message;
            }
        }
    }
}
