using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
using CsdBridge.Core.Geotech;
using Teigha.DatabaseServices;
using Teigha.Geometry;

namespace CsdBridge.BricsCAD.Geotech
{
    /// <summary>
    /// AIBOREHOLEIMPORT: read the boreholes out of a geotechnical report PDF with Claude and place them: a point,
    /// marker and label for each on a chosen layer, at the report's coordinates (or where the user picks, for
    /// holes the report gives no position for), with their logs; and add the report's soil units to the
    /// drawing's set-up with default strengths from their USCS group or rock type.
    /// </summary>
    internal static class GeotechImport
    {
        public static void Run(Document doc)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;
            if (!GeotechCommands.InModelSpace(doc))
            {
                return;
            }

            AnthropicClient? client = AgentRunner.Client(out string? keyError);
            if (client == null)
            {
                ed.WriteMessage($"\nCSD-Bridge: {keyError}\n");
                return;
            }

            string path;
            using (var open = new System.Windows.Forms.OpenFileDialog { Title = "Geotechnical report", Filter = "PDF files (*.pdf)|*.pdf" })
            {
                if (open.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                {
                    return;
                }

                path = open.FileName;
            }

            ReportExtract report;
            try
            {
                byte[] pdf = File.ReadAllBytes(path);
                ed.WriteMessage($"\nCSD-Bridge: reading {Path.GetFileName(path)} with Claude ({AgentRunner.Model}); this takes a minute or two. Esc cancels.");
                using (var cts = new CancellationTokenSource())
                {
                    Task<ReportExtract> task = Task.Run(() => GeotechReportReader.ReadAsync(client, AgentRunner.Model, pdf, cts.Token));
                    MainThreadPump.Instance.PumpUntil(task, AgentRunner.EscapePressed, () => cts.Cancel());
                    report = task.GetAwaiter().GetResult();
                }
            }
            catch (OperationCanceledException)
            {
                ed.WriteMessage("\nCSD-Bridge: cancelled.\n");
                return;
            }
            catch (Exception ex)
            {
                ed.WriteMessage($"\nCSD-Bridge: couldn't read the report: {ex.Message}\n");
                return;
            }

            if (report.Boreholes.Count == 0)
            {
                ed.WriteMessage("\nCSD-Bridge: no boreholes found in the report." + string.Join("", report.Notes.Select(n => "\n  " + n)) + "\n");
                return;
            }

            // What was found, before anything is drawn.
            GeotechSettings settings;
            HashSet<string> existing;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                settings = GeotechStore.ReadSettings(db, tr) ?? new GeotechSettings();
                existing = new HashSet<string>(GeotechStore.Boreholes(db, tr).Select(b => b.Log.Id), StringComparer.OrdinalIgnoreCase);
                tr.Commit();
            }

            ed.WriteMessage($"\nFound {report.Boreholes.Count} borehole(s){(report.CoordinateSystem != null ? ", coordinates in " + report.CoordinateSystem : "")}:");
            foreach (ReportBorehole b in report.Boreholes)
            {
                string where = b.TryGrid(out double e, out double n) ? $"E {e:0.00} N {n:0.00}" : "no position (you'll pick it)";
                string skip = existing.Contains(b.Id) ? "  [already in the drawing: skipped]" : "";
                ed.WriteMessage($"\n  {b.Id}: {where}, {b.Layers.Count} layer(s) to {b.Layers.Last().Bottom:0.##} m" +
                                (b.WaterDepth.HasValue ? $", water at {b.WaterDepth:0.##} m" : "") + skip);
            }

            foreach (string note in report.Notes)
            {
                ed.WriteMessage($"\n  Note: {note}");
            }

            var layerOptions = new PromptStringOptions($"\nLayer for the boreholes <{settings.BoreholeLayer}>: ")
            {
                AllowSpaces = true,
                DefaultValue = settings.BoreholeLayer,
                UseDefaultValue = true,
            };
            PromptResult layerRes = ed.GetString(layerOptions);
            if (layerRes.Status != PromptStatus.OK)
            {
                return;
            }

            string layer = string.IsNullOrWhiteSpace(layerRes.StringResult) ? settings.BoreholeLayer : layerRes.StringResult.Trim();
            var go = new PromptKeywordOptions("\nPlace them and add their soil units? [Yes/No]") { AllowNone = true };
            go.Keywords.Add("Yes");
            go.Keywords.Add("No");
            go.Keywords.Default = "Yes";
            PromptResult goRes = ed.GetKeywords(go);
            if (goRes.Status == PromptStatus.Cancel || goRes.StringResult == "No")
            {
                return;
            }

            int placed = 0;
            var picked = new List<string>();
            var far = new List<string>();
            Point3d min = db.Extmin, max = db.Extmax;
            bool extentsKnown = min.X <= max.X && min.Y <= max.Y;
            foreach (ReportBorehole b in report.Boreholes.Where(b => !existing.Contains(b.Id)))
            {
                Point3d at;
                if (b.TryGrid(out double e, out double n))
                {
                    at = new Point3d(e, n, 0);
                    if (extentsKnown && (e < min.X - 2000 || e > max.X + 2000 || n < min.Y - 2000 || n > max.Y + 2000))
                    {
                        far.Add(b.Id);
                    }
                }
                else
                {
                    var where = new PromptPointOptions($"\nPick {b.Id}'s location (the report gives none), or Enter to skip it: ") { AllowNone = true };
                    PromptPointResult p = ed.GetPoint(where);
                    if (p.Status == PromptStatus.Cancel)
                    {
                        break;
                    }

                    if (p.Status != PromptStatus.OK)
                    {
                        continue;
                    }

                    at = p.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                    picked.Add(b.Id);
                }

                string? error = GeotechCommands.Place(doc, layer, at, b.ToLog());
                if (error != null)
                {
                    ed.WriteMessage($"\n  {b.Id}: not placed ({error}).");
                    continue;
                }

                placed++;
            }

            // Units the drawing doesn't have yet get the defaults; ones it has keep their strengths.
            List<SoilUnit> added = report.Units().Where(u => settings.Unit(u.Name) == null).ToList();
            settings.Units.AddRange(added);
            settings.BoreholeLayer = layer;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                GeotechStore.WriteSettings(db, tr, settings);
                tr.Commit();
            }

            ed.WriteMessage($"\nCSD-Bridge: placed {placed} borehole(s) on {layer}.");
            if (far.Count > 0)
            {
                ed.WriteMessage($"\n  {string.Join(", ", far)} landed more than 2 km from the rest of the drawing: is the drawing in the report's grid ({report.CoordinateSystem ?? "not stated"})?");
            }

            if (added.Count > 0)
            {
                ed.WriteMessage("\n  Soil units added with default strengths (from USCS group or rock type; check them against the report in AISLOPESETUP):");
                foreach (SoilUnit u in added)
                {
                    ed.WriteMessage($"\n    {u.Name}: γ {u.Gamma:0.#}, γsat {u.GammaSat:0.#} kN/m³, c' {u.C:0.#} kPa, φ' {u.Phi:0.#}°{(u.Rock ? ", rock" : "")}");
                }
            }

            ed.WriteMessage("\n  Check each borehole's log with AIBOREHOLE Edit: Claude read them from the report.\n");
        }
    }
}
