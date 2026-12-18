using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
using CsdBridge.Core.Drawing;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using CadApp = Bricscad.ApplicationServices.Application;

namespace CsdBridge.BricsCAD
{
    /// <summary>
    /// AIPARKNUM: numbers parking spaces in the order a picked polyline runs through them. Every closed
    /// polyline on the parking space layer that the line crosses gets an MText number at its middle,
    /// counting up from a start number along the line. Numbers already inside those spaces (MText or
    /// text on the number layer) are replaced, so drawing a new line and running it again renumbers.
    /// Numbers are level on the sheet, or run along their space and turn with the line's direction.
    /// AIPARKSETUP: the space layer, number layer, text height, annotative scale, prefix and alignment, kept in the user's
    /// settings.json for every drawing. No Claude call.
    /// </summary>
    internal static class ParkingNumberTool
    {
        private const string ScalesCollection = "ACDB_ANNOTATIONSCALES";

        public static void Run(Document doc)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;
            ParkingNumberSettings? settings = BridgeSettings.Load().ParkingNumbers ?? Setup(doc);
            if (settings == null)
            {
                return;
            }

            var pathOptions = new PromptEntityOptions("\nSelect the polyline drawn through the spaces or [Setup]: ");
            pathOptions.SetRejectMessage("\nPick a line or polyline.");
            pathOptions.AddAllowedClass(typeof(Curve), false);
            pathOptions.Keywords.Add("Setup");
            PromptEntityResult picked = ed.GetEntity(pathOptions);
            while (picked.Status == PromptStatus.Keyword)
            {
                settings = Setup(doc) ?? settings;
                picked = ed.GetEntity(pathOptions);
            }

            if (picked.Status != PromptStatus.OK)
            {
                return;
            }

            var startOptions = new PromptIntegerOptions("\nFirst number <1>: ") { DefaultValue = 1, UseDefaultValue = true, AllowNegative = false, AllowZero = true };
            PromptIntegerResult start = ed.GetInteger(startOptions);
            if (start.Status != PromptStatus.OK)
            {
                return;
            }

            new BricsCadDrawingHost(doc).EnsureLayers(new[] { new LayerSpec { Name = settings.TextLayer } });

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                AnnotationScale? scale = FindScale(db, settings.Scale);
                if (scale == null || scale.Scale <= 0)
                {
                    ed.WriteMessage($"\nCSD-Bridge: this drawing's scale list has no {settings.Scale}. Add it (SCALELISTEDIT) or choose another in AIPARKSETUP.\n");
                    return;
                }

                var path = (Curve)tr.GetObject(picked.ObjectId, OpenMode.ForRead);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var flat = new Plane(Point3d.Origin, Vector3d.ZAxis);
                var found = new List<(double Along, List<Point2> Outline, double Z, Vector3d Travel)>();
                var oldNumbers = new List<(ObjectId Id, Point2 At)>();
                foreach (ObjectId id in space)
                {
                    if (id == picked.ObjectId || !(tr.GetObject(id, OpenMode.ForRead) is Entity ent))
                    {
                        continue;
                    }

                    if (ent is Polyline pl && SameLayer(pl.Layer, settings.SpaceLayer))
                    {
                        List<Point2> outline = Enumerable.Range(0, pl.NumberOfVertices)
                            .Select(i => pl.GetPoint3dAt(i)).Select(p => new Point2(p.X, p.Y)).ToList();
                        if (outline.Count < 3 || !(pl.Closed || outline[0].Equals(outline[outline.Count - 1])))
                        {
                            continue;
                        }

                        // Spaces and the line may sit at different elevations: cross them in plan.
                        var hits = new Point3dCollection();
                        path.IntersectWith(pl, Intersect.OnBothOperands, flat, hits, IntPtr.Zero, IntPtr.Zero);
                        if (hits.Count > 0)
                        {
                            Point3d first = hits.Cast<Point3d>().Select(p => path.GetClosestPointTo(p, Vector3d.ZAxis, false))
                                .OrderBy(p => path.GetDistAtPoint(p)).First();
                            found.Add((path.GetDistAtPoint(first), outline, pl.Elevation, path.GetFirstDerivative(first)));
                        }
                    }
                    else if (SameLayer(ent.Layer, settings.TextLayer) && (ent is MText || ent is DBText))
                    {
                        Point3d at = ent is MText mt ? mt.Location : ((DBText)ent).Position;
                        oldNumbers.Add((id, new Point2(at.X, at.Y)));
                    }
                }

                if (found.Count == 0)
                {
                    ed.WriteMessage($"\nCSD-Bridge: the line crosses no closed polylines on layer {settings.SpaceLayer}. Check the layer in AIPARKSETUP.\n");
                    return;
                }

                double sheetAngle = -ed.GetCurrentView().ViewTwist; // level on the sheet in a twisted view
                double height = settings.TextHeight / scale.Scale; // plotted mm to drawing units at this scale
                AnnotationScale current = db.Cannoscale;
                int replaced = 0;
                int number = start.Value;
                try
                {
                    if (settings.Annotative)
                    {
                        db.Cannoscale = scale; // a newly annotative object takes the current scale, at its current size
                    }

                    foreach (var s in found.OrderBy(f => f.Along))
                    {
                        foreach (var old in oldNumbers.Where(o => !o.Id.IsErased && ParkingNumbers.Contains(s.Outline, o.At)))
                        {
                            tr.GetObject(old.Id, OpenMode.ForWrite).Erase();
                            replaced++;
                        }

                        Point2 c = ParkingNumbers.Centroid(s.Outline);
                        var text = new MText();
                        text.SetDatabaseDefaults(db);
                        text.Contents = settings.Prefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        text.Rotation = settings.MatchLayout ? sheetAngle : ParkingNumbers.AlongSpace(s.Outline, s.Travel.X, s.Travel.Y);
                        text.Location = new Point3d(c.X, c.Y, s.Z);
                        text.Attachment = AttachmentPoint.MiddleCenter;
                        text.TextStyleId = db.Textstyle;
                        text.TextHeight = height;
                        text.Layer = settings.TextLayer;
                        space.AppendEntity(text);
                        tr.AddNewlyCreatedDBObject(text, true);
                        if (settings.Annotative)
                        {
                            text.Annotative = AnnotativeStates.True;
                        }

                        number++;
                    }
                }
                finally
                {
                    db.Cannoscale = current;
                }

                tr.Commit();
                ed.WriteMessage($"\nCSD-Bridge: numbered {found.Count} space(s), {start.Value} to {number - 1}" +
                    (replaced > 0 ? $", replacing {replaced} old number(s)" : "") + ". One UNDO takes it back.");
                if (settings.Annotative && current.Name != scale.Name && Convert.ToInt32(CadApp.GetSystemVariable("ANNOALLVISIBLE")) == 0)
                {
                    ed.WriteMessage($"\nThe numbers are annotative at {scale.Name}; set the annotation scale to {scale.Name} or turn ANNOALLVISIBLE on to see them.");
                }

                ed.WriteMessage("\n");
            }
        }

        public static ParkingNumberSettings? Setup(Document doc)
        {
            Database db = doc.Database;
            BridgeSettings bridge = BridgeSettings.Load();
            List<string> layers, scales;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                layers = table.Cast<ObjectId>().Select(id => ((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                scales = db.ObjectContextManager.GetContextCollection(ScalesCollection).Cast<ObjectContext>().Select(c => c.Name).ToList();
                tr.Commit();
            }

            using (var dialog = new ParkingSetupDialog(bridge.ParkingNumbers ?? new ParkingNumberSettings(), layers, scales))
            {
                if (dialog.ShowDialog() != DialogResult.OK)
                {
                    return null;
                }

                bridge.ParkingNumbers = dialog.Result;
                try
                {
                    bridge.Save();
                    doc.Editor.WriteMessage("\nCSD-Bridge: parking number settings saved for every drawing.\n");
                }
                catch (Exception ex)
                {
                    doc.Editor.WriteMessage($"\nCSD-Bridge: using these settings now, but could not save them: {ex.Message}\n");
                }

                return dialog.Result;
            }
        }

        private static bool SameLayer(string a, string b) => string.Equals(a, b.Trim(), StringComparison.OrdinalIgnoreCase);

        private static AnnotationScale? FindScale(Database db, string name)
        {
            ObjectContextCollection scales = db.ObjectContextManager.GetContextCollection(ScalesCollection);
            return scales.Cast<ObjectContext>().OfType<AnnotationScale>()
                .FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>AIPARKSETUP's dialog.</summary>
    internal sealed class ParkingSetupDialog : Geotech.GeotechDialog
    {
        private readonly ComboBox _spaceLayer, _textLayer, _scale;
        private readonly TextBox _height, _prefix;
        private readonly CheckBox _annotative, _matchLayout;

        public ParkingSetupDialog(ParkingNumberSettings settings, IList<string> layers, IList<string> scales)
            : base("Parking space numbers", new Size(520, 360))
        {
            Result = settings;
            _spaceLayer = Row("Parking space layer", Combo(layers, settings.SpaceLayer));
            _textLayer = Row("Number layer", Combo(layers, settings.TextLayer));
            _height = Row("Text height on the sheet (mm)", new TextBox { Text = N(settings.TextHeight) });
            _scale = Row("Annotative scale", Combo(scales, settings.Scale));
            _annotative = Row("", new CheckBox { Text = "Annotative text (else plain text sized for this scale)", Checked = settings.Annotative, AutoSize = true });
            _prefix = Row("Prefix", new TextBox { Text = settings.Prefix });
            _matchLayout = Row("", new CheckBox { Text = "Level on the layout (else along each space, turned by the line's direction)", Checked = settings.MatchLayout, AutoSize = true });
            Controls.Add(Fields);
        }

        public ParkingNumberSettings Result { get; private set; }

        protected override string? Save()
        {
            double? height;
            try
            {
                height = Parse(_height.Text, "Text height");
            }
            catch (FormatException ex)
            {
                return ex.Message;
            }

            if (_spaceLayer.Text.Trim().Length == 0 || _textLayer.Text.Trim().Length == 0)
            {
                return "Name both layers.";
            }

            if (height == null || height <= 0)
            {
                return "Give a text height above 0.";
            }

            if (_scale.Text.Trim().Length == 0)
            {
                return "Choose a scale.";
            }

            Result = new ParkingNumberSettings
            {
                SpaceLayer = _spaceLayer.Text.Trim(),
                TextLayer = _textLayer.Text.Trim(),
                TextHeight = height.Value,
                Scale = _scale.Text.Trim(),
                Annotative = _annotative.Checked,
                Prefix = _prefix.Text,
                MatchLayout = _matchLayout.Checked,
            };
            return null;
        }

        // Editable, so a layer that doesn't exist yet can be named; it is made on the first run.
        private static ComboBox Combo(IList<string> items, string value)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
            box.Items.AddRange(items.Cast<object>().ToArray());
            box.Text = value;
            return box;
        }
    }
}
