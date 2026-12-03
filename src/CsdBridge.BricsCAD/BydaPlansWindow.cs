using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Bricscad.ApplicationServices;
using CsdBridge.Core.Byda;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using CadApp = Bricscad.ApplicationServices.Application;

namespace CsdBridge.BricsCAD
{
    /// <summary>
    /// Places the Before You Dig plans whose position could be worked out: each is attached to
    /// the active drawing as a PDF underlay, in model space, where it belongs in MGA coordinates
    /// and at its true scale, on a layer named for its asset owner. A plan already attached is
    /// moved back into place rather than attached twice.
    ///
    /// Most plans carry their own position. Telstra's don't, and are fitted to another owner's
    /// plan by their property boundaries. Owners with no plan that could be placed (NBN, so far)
    /// are named so they aren't forgotten; theirs are attached by hand.
    /// </summary>
    internal sealed class BydaPlansWindow : Form
    {
        private readonly ListView _list;
        private readonly ComboBox _datum;
        private readonly ComboBox _units;
        private readonly Label _status;
        private readonly Button _place;
        private readonly List<BydaPlan> _plans;

        /// <summary>The datum chosen, once plans were placed with it; null if the window was only looked at.</summary>
        public MgaDatum? PlacedWith { get; private set; }

        private BydaPlansWindow(List<BydaPlan> plans, IReadOnlyList<string> ownersWithoutPlans, IReadOnlyList<string> problems, MgaDatum datum)
        {
            _plans = plans;
            Text = "CSD-Bridge - Place Before You Dig plans";
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(860, 420);
            MinimumSize = new Size(640, 320);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;

            int zone = plans.Count > 0 ? plans[0].Zone : 55;
            var intro = new Label
            {
                Dock = DockStyle.Top,
                Height = 54,
                Padding = new Padding(9, 8, 9, 0),
                Text = plans.Count == 0
                    ? "None of the plans in these responses says where it is, so none can be placed automatically."
                    : $"Each plan is attached in model space as a PDF underlay, where it belongs in MGA zone {zone} coordinates, on a layer named for its owner. "
                        + "\"Position from\" says how each position was found: check a plan that was fitted by its property boundaries against the survey. Untick any you don't want.",
            };

            _list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                ShowItemToolTips = true,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
            };
            _list.Columns.Add("Asset owner", 210);
            _list.Columns.Add("Plan", 190);
            _list.Columns.Add("Page", 45, HorizontalAlignment.Right);
            _list.Columns.Add("Scale", 65, HorizontalAlignment.Right);
            _list.Columns.Add("Position from", 200);
            _list.Columns.Add("Expect it within", 130);
            foreach (BydaPlan plan in plans)
            {
                var item = new ListViewItem(plan.Authority.Length > 0 ? plan.Authority : "(not known)") { Tag = plan, Checked = true };
                item.SubItems.Add(plan.FileName);
                item.SubItems.Add(plan.Page.ToString(CultureInfo.InvariantCulture));
                item.SubItems.Add("1:" + Math.Round(plan.Scale).ToString("#,0", CultureInfo.InvariantCulture));
                item.SubItems.Add(plan.How);
                item.SubItems.Add(plan.Accuracy);
                item.ToolTipText = $"{plan.PdfPath}, page {plan.Page}\nLayer {BydaPlans.LayerFor(plan.Authority)}";
                _list.Items.Add(item);
            }

            _datum = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
            _datum.Items.AddRange(new object[] { "MGA94 (GDA94)", "MGA2020 (GDA2020)" });
            _datum.SelectedIndex = datum == MgaDatum.Gda2020 ? 1 : 0;
            _units = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
            _units.Items.AddRange(new object[] { "Metres", "Millimetres" });
            _units.SelectedIndex = ActiveDrawingIsMillimetres() ? 1 : 0;
            _place = new Button { Text = "Place plans", AutoSize = true, Enabled = plans.Count > 0 };
            var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
            _place.Click += (s, e) => Place();
            CancelButton = close;

            var tips = new ToolTip();
            tips.SetToolTip(_datum, "The datum the drawing's coordinates are in, which follows the base survey. The owners' plans are in GDA94; GDA2020 is about 1.5 m from it, and the plans are shifted to suit.");
            tips.SetToolTip(_units, "What one drawing unit is. Taken from the drawing's insertion units when they are set.");

            var options = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6, 6, 6, 4), WrapContents = false };
            options.Controls.Add(new Label { Text = "Drawing coordinates:", AutoSize = true, Margin = new Padding(3, 7, 2, 0) });
            options.Controls.Add(_datum);
            options.Controls.Add(new Label { Text = "Drawing units:", AutoSize = true, Margin = new Padding(12, 7, 2, 0) });
            options.Controls.Add(_units);
            options.Controls.Add(new Label { Width = 16 });
            options.Controls.Add(_place);
            options.Controls.Add(close);

            var notes = new List<string>();
            if (ownersWithoutPlans.Count > 0)
            {
                notes.Add("No position found for the plans from " + string.Join(", ", ownersWithoutPlans) + ": attach those by hand (PDFATTACH, then ALIGN to the property boundaries).");
            }

            notes.AddRange(problems);
            _status = new Label
            {
                Dock = DockStyle.Bottom,
                Height = notes.Count > 0 ? 38 : 22,
                Padding = new Padding(9, 3, 9, 0),
                ForeColor = SystemColors.GrayText,
                Text = string.Join("  ", notes),
            };

            Controls.Add(_list);
            Controls.Add(options);
            Controls.Add(_status);
            Controls.Add(intro);
        }

        /// <summary>
        /// Shows the plans found in the responses and places the ones the user leaves ticked.
        /// Returns the datum they were placed with, or null if none were placed.
        /// </summary>
        public static MgaDatum? ShowFor(IWin32Window owner, string responses, IEnumerable<string> ownersWithFiles, MgaDatum datum)
        {
            List<BydaPlan> plans;
            List<string> problems;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                plans = BydaPlans.Locate(responses, out problems);
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, $"The responses at {responses} couldn't be read.\n\n{ex.Message}", "CSD-Bridge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            finally
            {
                Cursor.Current = Cursors.Default;
            }

            var located = new HashSet<string>(plans.Select(p => p.Authority), StringComparer.OrdinalIgnoreCase);
            List<string> without = ownersWithFiles.Where(o => !located.Contains(o)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            using (var window = new BydaPlansWindow(plans, without, problems, datum))
            {
                window.ShowDialog(owner);
                return window.PlacedWith;
            }
        }

        private static bool ActiveDrawingIsMillimetres()
        {
            try
            {
                return CadApp.DocumentManager.MdiActiveDocument?.Database.Insunits == UnitsValue.Millimeters;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void Place()
        {
            Document? doc = CadApp.DocumentManager.MdiActiveDocument;
            List<BydaPlan> chosen = _list.CheckedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<BydaPlan>().ToList();
            if (doc == null || chosen.Count == 0)
            {
                return;
            }

            MgaDatum datum = _datum.SelectedIndex == 1 ? MgaDatum.Gda2020 : MgaDatum.Gda94;
            double unitsPerMetre = _units.SelectedIndex == 1 ? 1000 : 1;
            List<BydaPlacement> placements = chosen.Select(p => p.PlacementFor(datum, unitsPerMetre)).ToList();

            // A drawing that isn't in these coordinates would get its plans somewhere far from
            // its linework: say so before anything is attached.
            if (DistanceFromDrawing(doc.Database, chosen, placements) is double away && away > 2000 * unitsPerMetre)
            {
                string distance = away / unitsPerMetre >= 10000
                    ? Math.Round(away / unitsPerMetre / 1000).ToString("#,0", CultureInfo.InvariantCulture) + " km"
                    : Math.Round(away / unitsPerMetre).ToString("#,0", CultureInfo.InvariantCulture) + " m";
                DialogResult answer = MessageBox.Show(this,
                    $"What is drawn in this drawing is about {distance} from where these plans belong, so the drawing doesn't look to be in {_datum.Text} coordinates in {_units.Text.ToLowerInvariant()}.\n\n" +
                    "Place the plans anyway? They will be correct relative to each other, so they can then be brought onto the site together: select them all and use ALIGN with two matching property corners.",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes)
                {
                    return;
                }
            }

            try
            {
                var layers = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                Box window = Attach(doc, chosen, placements, layers);
                PlacedWith = datum;
                _status.Height = 38;
                _status.ForeColor = SystemColors.ControlText;
                _status.Text = $"Placed {chosen.Count} {(chosen.Count == 1 ? "plan" : "plans")} on {(layers.Count == 1 ? "layer" : "layers")} {string.Join(", ", layers)}. " +
                    "Check each against the property boundaries before relying on it.";

                // Show them, once BricsCAD is free to run a command.
                string zoom = string.Format(CultureInfo.InvariantCulture, "_.ZOOM _W {0:0.###},{1:0.###} {2:0.###},{3:0.###} ",
                    window.X0, window.Y0, window.X1, window.Y1);
                doc.SendStringToExecute(zoom, true, false, false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"The plans couldn't be placed.\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>How far the drawing's own objects are from the plans; null when the drawing is empty or they overlap.</summary>
        private static double? DistanceFromDrawing(Database db, List<BydaPlan> plans, List<BydaPlacement> placements)
        {
            Point3d min = db.Extmin, max = db.Extmax;
            if (min.X > max.X || min.Y > max.Y)
            {
                return null;
            }

            Box box = BoundsOf(plans, placements);
            double dx = Math.Max(0, Math.Max(box.X0 - max.X, min.X - box.X1));
            double dy = Math.Max(0, Math.Max(box.Y0 - max.Y, min.Y - box.Y1));
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private struct Box
        {
            public double X0, Y0, X1, Y1;
        }

        /// <summary>The box around the placed pages (their rotation, always small, is ignored).</summary>
        private static Box BoundsOf(List<BydaPlan> plans, List<BydaPlacement> placements)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            for (int i = 0; i < plans.Count; i++)
            {
                x0 = Math.Min(x0, placements[i].X);
                y0 = Math.Min(y0, placements[i].Y);
                x1 = Math.Max(x1, placements[i].X + plans[i].WidthPoints * placements[i].UnitsPerPoint);
                y1 = Math.Max(y1, placements[i].Y + plans[i].HeightPoints * placements[i].UnitsPerPoint);
            }

            return new Box { X0 = x0, Y0 = y0, X1 = x1, Y1 = y1 };
        }

        /// <summary>Attaches each plan as a PDF underlay in model space, or moves the underlay it already has.</summary>
        private static Box Attach(Document doc, List<BydaPlan> plans, List<BydaPlacement> placements, ISet<string> layersUsed)
        {
            Database db = doc.Database;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                // The drawing's PDF underlay definitions.
                const string key = "ACAD_PDFDEFINITIONS";
                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                DBDictionary definitions;
                if (nod.Contains(key))
                {
                    definitions = (DBDictionary)tr.GetObject(nod.GetAt(key), OpenMode.ForWrite);
                }
                else
                {
                    nod.UpgradeOpen();
                    definitions = new DBDictionary();
                    nod.SetAt(key, definitions);
                    tr.AddNewlyCreatedDBObject(definitions, true);
                }

                var existing = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                foreach (DBDictionaryEntry entry in definitions)
                {
                    if (tr.GetObject(entry.Value, OpenMode.ForRead) is PdfDefinition d)
                    {
                        existing[d.SourceFileName + "|" + d.ItemName] = entry.Value;
                    }
                }

                var blocks = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var model = (BlockTableRecord)tr.GetObject(blocks[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                var references = new Dictionary<ObjectId, ObjectId>();   // definition -> its underlay in model space
                foreach (ObjectId id in model)
                {
                    if (string.Equals(id.ObjectClass.DxfName, "PDFUNDERLAY", StringComparison.OrdinalIgnoreCase)
                        && tr.GetObject(id, OpenMode.ForRead) is PdfReference r)
                    {
                        references[r.DefinitionId] = id;
                    }
                }

                for (int i = 0; i < plans.Count; i++)
                {
                    BydaPlan plan = plans[i];
                    BydaPlacement placement = placements[i];
                    string item = plan.Page.ToString(CultureInfo.InvariantCulture);
                    if (!existing.TryGetValue(plan.PdfPath + "|" + item, out ObjectId definitionId))
                    {
                        var definition = new PdfDefinition { SourceFileName = plan.PdfPath, ItemName = item };
                        string name = Path.GetFileNameWithoutExtension(plan.PdfPath) + " - " + item;
                        for (int n = 2; definitions.Contains(name); n++)
                        {
                            name = Path.GetFileNameWithoutExtension(plan.PdfPath) + " - " + item + " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
                        }

                        definitionId = definitions.SetAt(name, definition);
                        tr.AddNewlyCreatedDBObject(definition, true);
                        existing[plan.PdfPath + "|" + item] = definitionId;
                    }

                    PdfReference reference;
                    if (references.TryGetValue(definitionId, out ObjectId referenceId))
                    {
                        reference = (PdfReference)tr.GetObject(referenceId, OpenMode.ForWrite);
                    }
                    else
                    {
                        reference = new PdfReference { DefinitionId = definitionId };
                        model.AppendEntity(reference);
                        tr.AddNewlyCreatedDBObject(reference, true);
                        references[definitionId] = reference.ObjectId;
                    }

                    string layer = BydaPlans.LayerFor(plan.Authority);
                    reference.LayerId = EnsureLayer(db, tr, layer);
                    layersUsed.Add(layer);

                    // How big BricsCAD draws one PDF point at a scale of 1, measured rather than assumed.
                    reference.Position = Point3d.Origin;
                    reference.Rotation = 0;
                    reference.ScaleFactors = new Scale3d(1);
                    double native = NativeUnitsPerPoint(reference, plan);

                    reference.ScaleFactors = new Scale3d(placement.UnitsPerPoint / native);
                    reference.Rotation = placement.Rotation;
                    reference.Position = new Point3d(placement.X, placement.Y, 0);
                }

                tr.Commit();
            }

            return BoundsOf(plans, placements);
        }

        /// <summary>
        /// Drawing units per PDF point for an underlay at the origin with a scale of 1. A PDF
        /// underlay is normally drawn one unit to the inch (1/72 per point); this measures it, so
        /// a version that takes the drawing's units into account still gets the right size.
        /// </summary>
        private static double NativeUnitsPerPoint(PdfReference reference, BydaPlan plan)
        {
            const double usual = 1.0 / 72;
            try
            {
                Extents3d extents = reference.GeometricExtents;
                double across = (extents.MaxPoint.X - extents.MinPoint.X) / plan.WidthPoints;
                double up = (extents.MaxPoint.Y - extents.MinPoint.Y) / plan.HeightPoints;
                if (across > 0 && up > 0 && Math.Abs(across / up - 1) < 0.02)
                {
                    return (across + up) / 2;
                }
            }
            catch (Exception)
            {
                // Not measurable (the PDF isn't loaded yet): the usual size is assumed.
            }

            return usual;
        }

        private static ObjectId EnsureLayer(Database db, Transaction tr, string name)
        {
            var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (layers.Has(name))
            {
                return layers[name];
            }

            var record = new LayerTableRecord { Name = name };
            layers.UpgradeOpen();
            ObjectId id = layers.Add(record);
            tr.AddNewlyCreatedDBObject(record, true);
            return id;
        }
    }
}
