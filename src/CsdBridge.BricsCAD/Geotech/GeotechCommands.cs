using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
using CsdBridge.BricsCAD.Csd;
using CsdBridge.Core.Civil;
using CsdBridge.Core.Drawing;
using CsdBridge.Core.Geotech;
using Teigha.DatabaseServices;
using Teigha.Geometry;

namespace CsdBridge.BricsCAD.Geotech
{
    /// <summary>
    /// The slope tools (no Claude call):
    /// AISLOPESETUP  the drawing's existing and design surfaces, soil units and analysis settings
    /// AIBOREHOLE    log a borehole at its location, or edit one
    /// AISLOPE       cut a section along a line, build the soil profile from the boreholes, find the
    ///               critical slip circle on the design surface, and draw it all
    /// </summary>
    internal static class GeotechCommands
    {
        private const string SectionLineLayer = "GEO-SECTION-LINE";

        public static GeotechSettings? Setup(Document doc)
        {
            Database db = doc.Database;
            List<string> surfaces = GroundSampler.SurfaceNames(doc);
            if (surfaces.Count == 0)
            {
                doc.Editor.WriteMessage(
                    "\nCSD-Bridge: there is no BricsCAD TIN surface in this drawing. Make BricsCAD copies of the existing and design " +
                    "surfaces first (from Civil Site Design: Surfaces tab > BricsCAD Surfaces), then run AISLOPESETUP.\n");
                return null;
            }

            GeotechSettings current;
            List<string> logged;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                current = GeotechStore.ReadSettings(db, tr) ?? new GeotechSettings();
                logged = GeotechStore.LoggedUnits(db, tr);
                tr.Commit();
            }

            using (var dialog = new SlopeSetupDialog(current, surfaces, logged))
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                {
                    return null;
                }

                using (doc.LockDocument())
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    GeotechStore.WriteSettings(db, tr, dialog.Result);
                    tr.Commit();
                }

                doc.Editor.WriteMessage("\nCSD-Bridge: slope set-up saved in this drawing.\n");
                return dialog.Result;
            }
        }

        public static void Borehole(Document doc)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;
            if (!InModelSpace(doc))
            {
                return;
            }

            var options = new PromptPointOptions("\nPick the borehole's location or [Edit/Import]: ") { AllowNone = true };
            options.Keywords.Add("Edit");
            options.Keywords.Add("Import");
            PromptPointResult picked = ed.GetPoint(options);
            if (picked.Status == PromptStatus.Keyword)
            {
                if (picked.StringResult == "Import")
                {
                    GeotechImport.Run(doc);
                }
                else
                {
                    EditBorehole(doc);
                }

                return;
            }

            if (picked.Status != PromptStatus.OK)
            {
                return;
            }

            Point3d at = picked.Value.TransformBy(ed.CurrentUserCoordinateSystem);
            List<string> known;
            int count;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                known = KnownUnits(db, tr);
                count = GeotechStore.Boreholes(db, tr).Count;
                tr.Commit();
            }

            using (var dialog = new BoreholeDialog(new BoreholeLog { Id = "BH" + (count + 1) }, known))
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                {
                    return;
                }

                BoreholeLog log = dialog.Result;
                string? error = Place(doc, BoreholeLayer(db), at, log);
                if (error != null)
                {
                    ed.WriteMessage($"\nCSD-Bridge: the borehole marker couldn't be drawn ({error}).\n");
                    return;
                }

                ed.WriteMessage($"\nCSD-Bridge: logged {log.Id}, {log.Layers.Count} layer(s) to {log.Layers.Last().Bottom:0.##} m. " +
                                "Move the circle to move the borehole; AIBOREHOLE Edit changes its log.\n");
            }
        }

        /// <summary>The drawing's borehole layer (AISLOPESETUP / the import), or GEO-BOREHOLE.</summary>
        internal static string BoreholeLayer(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                string? layer = GeotechStore.ReadSettings(db, tr)?.BoreholeLayer;
                tr.Commit();
                return string.IsNullOrWhiteSpace(layer) ? SlopeSectionDrawing.BoreholeLayer : layer!;
            }
        }

        /// <summary>
        /// Draw a borehole on the layer: a point at its position, the marker circle that carries its log, and its
        /// name. Returns why it failed, or null.
        /// </summary>
        internal static string? Place(Document doc, string layer, Point3d at, BoreholeLog log)
        {
            Database db = doc.Database;
            var host = new BricsCadDrawingHost(doc);
            host.EnsureLayers(new[] { new LayerSpec { Name = layer, ColorIndex = 6, Description = "Boreholes" } });
            double size = db.Textsize > 0 ? db.Textsize : 1;
            IReadOnlyList<ItemResult> made = host.CreateEntities(new List<EntitySpec>
            {
                new CircleSpec { Layer = layer, Center = new Point2(at.X, at.Y), Radius = 0.6 * size },
                new TextSpec { Layer = layer, Position = new Point2(at.X + 0.9 * size, at.Y + 0.4 * size), Height = size, Text = log.Id },
            });
            if (!made[0].Ok || made[0].Handle == null)
            {
                return made[0].Error ?? "unknown error";
            }

            log.LabelHandle = made[1].Ok ? made[1].Handle : null;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var marker = (Entity)tr.GetObject(ByHandle(db, made[0].Handle!), OpenMode.ForWrite);
                GeotechStore.WriteLog(tr, marker, log);
                var space = (BlockTableRecord)tr.GetObject(marker.BlockId, OpenMode.ForWrite);
                var point = new DBPoint(new Point3d(at.X, at.Y, 0)) { Layer = layer };
                space.AppendEntity(point);
                tr.AddNewlyCreatedDBObject(point, true);
                tr.Commit();
            }

            return null;
        }

        private static void EditBorehole(Document doc)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;
            var options = new PromptEntityOptions("\nSelect the borehole's circle: ");
            options.SetRejectMessage("\nThat isn't a borehole circle.");
            options.AddAllowedClass(typeof(Circle), true);
            PromptEntityResult picked = ed.GetEntity(options);
            if (picked.Status != PromptStatus.OK)
            {
                return;
            }

            BoreholeLog? log;
            List<string> known;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                log = GeotechStore.ReadLog(tr, tr.GetObject(picked.ObjectId, OpenMode.ForRead));
                known = KnownUnits(db, tr);
                tr.Commit();
            }

            if (log == null)
            {
                ed.WriteMessage("\nCSD-Bridge: that circle isn't a logged borehole. Pick a location with AIBOREHOLE to log one.\n");
                return;
            }

            using (var dialog = new BoreholeDialog(log, known))
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                {
                    return;
                }

                using (doc.LockDocument())
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    GeotechStore.WriteLog(tr, tr.GetObject(picked.ObjectId, OpenMode.ForWrite), dialog.Result);
                    if (dialog.Result.LabelHandle != null && TryByHandle(db, dialog.Result.LabelHandle, out ObjectId labelId)
                        && tr.GetObject(labelId, OpenMode.ForWrite) is DBText label)
                    {
                        label.TextString = dialog.Result.Id;
                    }

                    tr.Commit();
                }

                ed.WriteMessage($"\nCSD-Bridge: {dialog.Result.Id} updated.\n");
            }
        }

        public static void Slope(Document doc)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;
            if (!InModelSpace(doc))
            {
                return;
            }

            GeotechSettings? settings;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                settings = GeotechStore.ReadSettings(db, tr);
                tr.Commit();
            }

            if (settings?.ExistingSurface == null)
            {
                ed.WriteMessage("\nCSD-Bridge: choose this drawing's surfaces and soil units first (once per drawing).");
                settings = Setup(doc);
                if (settings == null)
                {
                    return;
                }
            }

            ObjectId lineId = SectionLine(doc);
            if (lineId.IsNull)
            {
                return;
            }

            var nameOptions = new PromptStringOptions("\nSection name <A>: ") { AllowSpaces = true, DefaultValue = "A", UseDefaultValue = true };
            PromptResult nameRes = ed.GetString(nameOptions);
            if (nameRes.Status != PromptStatus.OK)
            {
                return;
            }

            string name = string.IsNullOrWhiteSpace(nameRes.StringResult) ? "A" : nameRes.StringResult.Trim();
            SoilSection section;
            SlopeResult result;
            Point3d start, end;
            var notes = new List<string>();
            try
            {
                using (doc.LockDocument())
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    var curve = (Curve)tr.GetObject(lineId, OpenMode.ForRead);
                    start = curve.StartPoint;
                    end = curve.EndPoint;
                    double length = curve.GetDistanceAtParameter(curve.EndParam);
                    double interval = Math.Max(settings.SampleInterval, length / 450); // polylines stay under 500 points
                    GroundProfile existing = GroundSampler.Along(db, tr, curve, settings.ExistingSurface!, interval, out int exMissed);
                    GroundProfile? design = null;
                    int desMissed = 0;
                    if (!string.IsNullOrWhiteSpace(settings.DesignSurface))
                    {
                        design = GroundSampler.Along(db, tr, curve, settings.DesignSurface!, interval, out desMissed);
                    }

                    if (exMissed + desMissed > 0)
                    {
                        notes.Add("Part of the line is off a surface; the section covers only where there are levels.");
                    }

                    var near = new List<SectionBorehole>();
                    foreach (GeotechStore.Borehole b in GeotechStore.Boreholes(db, tr))
                    {
                        Point3d onLine = curve.GetClosestPointTo(new Point3d(b.At.X, b.At.Y, curve.StartPoint.Z), false);
                        double offset = Math.Sqrt(Math.Pow(onLine.X - b.At.X, 2) + Math.Pow(onLine.Y - b.At.Y, 2));
                        if (offset <= settings.BoreholeCorridor)
                        {
                            near.Add(new SectionBorehole(b.Log, curve.GetDistAtPoint(onLine), offset));
                        }
                    }

                    tr.Commit();
                    section = SoilSection.Build(existing, design, near, settings);
                    result = SlopeStability.Calculate(section.ToSlopeSection(settings));
                }
            }
            catch (GeotechException ex)
            {
                ed.WriteMessage($"\nCSD-Bridge: {ex.Message}\n");
                return;
            }
            catch (CsdException ex)
            {
                ed.WriteMessage($"\nCSD-Bridge: {ex.Message} Check the surfaces in AISLOPESETUP.\n");
                return;
            }

            section.Warnings.AddRange(notes);
            string fos = result.Error ?? $"FoS {result.Fos.ToString("0.00", CultureInfo.InvariantCulture)} " +
                $"({(result.Pass ? "passes" : "FAILS")} the target {result.TargetFos.ToString("0.00", CultureInfo.InvariantCulture)})";
            ed.WriteMessage($"\nCSD-Bridge: section {name}, {section.Boreholes.Count} borehole(s), {section.Strata.Count} strata: {fos}.");

            var place = new PromptPointOptions("\nPlace the section (bottom-left corner of its frame): ");
            PromptPointResult placed = ed.GetPoint(place);
            if (placed.Status != PromptStatus.OK)
            {
                return;
            }

            Point3d at = placed.Value.TransformBy(ed.CurrentUserCoordinateSystem);
            var host = new BricsCadDrawingHost(doc);
            host.EnsureLayers(SlopeSectionDrawing.Layers());
            List<EntitySpec> entities = SlopeSectionDrawing.Build(section, result, new Point2(at.X, at.Y), $"SECTION {name}-{name}'");
            double th = db.Textsize > 0 ? db.Textsize : 1;
            entities.Add(new TextSpec { Layer = SectionLineLayer, Position = new Point2(start.X, start.Y), Height = 2 * th, Align = TextAlign.Right, Text = name });
            entities.Add(new TextSpec { Layer = SectionLineLayer, Position = new Point2(end.X, end.Y), Height = 2 * th, Text = name + "'" });
            IReadOnlyList<ItemResult> made = host.CreateEntities(entities);
            int failed = made.Count(r => !r.Ok);
            ed.WriteMessage(failed == 0
                ? "\nCSD-Bridge: section drawn. One UNDO takes it back.\n"
                : $"\nCSD-Bridge: section drawn, but {failed} object(s) failed: {made.First(r => !r.Ok).Error}\n");
            foreach (string w in section.Warnings.Concat(result.Warnings))
            {
                ed.WriteMessage($"  {w}\n");
            }
        }

        /// <summary>A line or polyline picked, or one drawn now (kept on GEO-SECTION-LINE). Null if cancelled.</summary>
        private static ObjectId SectionLine(Document doc)
        {
            Editor ed = doc.Editor;
            var options = new PromptEntityOptions("\nSelect the section line or [Draw]: ");
            options.SetRejectMessage("\nPick a line or polyline.");
            options.AddAllowedClass(typeof(Curve), false);
            options.Keywords.Add("Draw");
            PromptEntityResult picked = ed.GetEntity(options);
            if (picked.Status == PromptStatus.OK)
            {
                return picked.ObjectId;
            }

            if (picked.Status != PromptStatus.Keyword)
            {
                return ObjectId.Null;
            }

            var points = new List<Point2>();
            PromptPointResult p = ed.GetPoint("\nSection start: ");
            while (p.Status == PromptStatus.OK)
            {
                Point3d w = p.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                points.Add(new Point2(w.X, w.Y));
                var next = new PromptPointOptions(points.Count < 2 ? "\nNext point: " : "\nNext point or <finish>: ")
                {
                    UseBasePoint = true,
                    BasePoint = p.Value,
                    AllowNone = points.Count >= 2,
                };
                p = ed.GetPoint(next);
            }

            if (points.Count < 2 || (p.Status != PromptStatus.None && p.Status != PromptStatus.OK))
            {
                return ObjectId.Null;
            }

            var host = new BricsCadDrawingHost(doc);
            host.EnsureLayers(new[] { new LayerSpec { Name = SectionLineLayer, ColorIndex = 4, Description = "Slope section lines" } });
            ItemResult made = host.CreateEntities(new[] { new PolylineSpec { Layer = SectionLineLayer, Points = points } })[0];
            return made.Ok && made.Handle != null ? ByHandle(doc.Database, made.Handle) : ObjectId.Null;
        }

        internal static List<string> KnownUnits(Database db, Transaction tr) =>
            (GeotechStore.ReadSettings(db, tr)?.Units.Select(u => u.Name) ?? Enumerable.Empty<string>())
                .Concat(GeotechStore.LoggedUnits(db, tr)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        internal static bool InModelSpace(Document doc)
        {
            if (doc.Database.CurrentSpaceId == SymbolUtilityServices.GetBlockModelSpaceId(doc.Database))
            {
                return true;
            }

            doc.Editor.WriteMessage("\nCSD-Bridge: switch to model space first: boreholes and sections live there.\n");
            return false;
        }

        private static ObjectId ByHandle(Database db, string handle) =>
            TryByHandle(db, handle, out ObjectId id) ? id : throw new InvalidOperationException($"No entity with handle {handle}.");

        private static bool TryByHandle(Database db, string handle, out ObjectId id)
        {
            id = ObjectId.Null;
            return long.TryParse(handle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long h)
                && db.TryGetObjectId(new Handle(h), out id) && !id.IsErased;
        }
    }
}
