using System;
using System.Globalization;
using System.Linq;
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
using CsdBridge.Core.Sheets;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using CadApp = Bricscad.ApplicationServices.Application;

namespace CsdBridge.BricsCAD
{
    /// <summary>The command-line side of the sheet register (AISHEETINDEX, AISHEETUPDATE).</summary>
    internal static class SheetCommands
    {
        /// <summary>
        /// AISHEETINDEX: pick the top-left of the sheet index's static header on the cover sheet.
        /// One row per included sheet goes below it, and is kept up to date from then on.
        /// Remove takes the rows away; Rebuild inserts them again (after restyling the row block).
        /// </summary>
        public static void PlaceIndex(Document doc)
        {
            Editor ed = doc.Editor;
            if (AgentRunner.IsBusy)
            {
                ed.WriteMessage("\nA request is running. Press Esc first.\n");
                return;
            }

            SheetRegisterSettings settings = LoadSettings(ed);
            SheetDrawingState state = SheetRegisterStore.Read(doc, settings);
            SheetRegister register = state.Sync.Register;
            ProjectInfo project = register.Project;
            bool placed = project.IndexLayoutHandle.Length > 0 && state.Layouts.ContainsKey(project.IndexLayoutHandle);

            string? here = CurrentLayoutHandle(doc);
            if (here == null)
            {
                if (!placed)
                {
                    ed.WriteMessage("\nSwitch to the cover sheet layout (paper space, not inside a viewport) first.\n");
                    return;
                }

                // Not on a layout: only removing or rebuilding makes sense.
                var kw = new PromptKeywordOptions("\nSheet index") { AllowNone = true };
                kw.Keywords.Add("Remove");
                kw.Keywords.Add("Rebuild");
                PromptResult k = ed.GetKeywords(kw);
                if (k.Status == PromptStatus.OK && !string.IsNullOrEmpty(k.StringResult))
                {
                    Act(doc, state, settings, k.StringResult, null, null);
                }

                return;
            }

            var options = new PromptPointOptions("\nPick the top-left corner of the sheet index header")
            {
                AllowNone = true,
                AppendKeywordsToMessage = true,
            };
            if (placed)
            {
                options.Keywords.Add("Remove");
                options.Keywords.Add("Rebuild");
            }

            PromptPointResult res = ed.GetPoint(options);
            if (res.Status == PromptStatus.Keyword)
            {
                Act(doc, state, settings, res.StringResult, null, null);
                return;
            }

            if (res.Status != PromptStatus.OK)
            {
                return;
            }

            Point3d at = res.Value.TransformBy(ed.CurrentUserCoordinateSystem);
            Act(doc, state, settings, "Place", here, at);
        }

        private static void Act(Document doc, SheetDrawingState state, SheetRegisterSettings settings, string what, string? layoutHandle, Point3d? at)
        {
            Editor ed = doc.Editor;
            SheetRegister register = state.Sync.Register;
            ProjectInfo project = register.Project;
            try
            {
                switch (what)
                {
                    case "Remove":
                    {
                        int erased = SheetRegisterStore.RemoveIndex(state, register, settings);
                        ed.WriteMessage($"\nCSD-Bridge: sheet index removed ({erased} row(s) erased). Run AISHEETINDEX to place it again.\n");
                        break;
                    }

                    case "Rebuild":
                    {
                        ApplyResult result = SheetRegisterStore.Apply(state, register, settings, titleBlocks: false, forceIndex: true);
                        ed.WriteMessage($"\nCSD-Bridge: sheet index rebuilt with {Math.Max(0, result.IndexRows)} row(s).{Problems(result)}\n");
                        break;
                    }

                    default:
                    {
                        // Moving it to another layout: take the rows off the old one first.
                        if (project.IndexLayoutHandle.Length > 0 && !string.Equals(project.IndexLayoutHandle, layoutHandle, StringComparison.OrdinalIgnoreCase))
                        {
                            SheetRegisterStore.RemoveIndex(state, register, settings);
                        }

                        project.IndexLayoutHandle = layoutHandle ?? "";
                        project.IndexX = Math.Round(at!.Value.X, 3);
                        project.IndexY = Math.Round(at.Value.Y, 3);
                        ApplyResult result = SheetRegisterStore.Apply(state, register, settings, titleBlocks: false, forceIndex: true);
                        string layout = state.Layouts.TryGetValue(project.IndexLayoutHandle, out LayoutData? l) ? l.Name : "this layout";
                        ed.WriteMessage(string.Format(CultureInfo.InvariantCulture,
                            "\nCSD-Bridge: sheet index on {0} at ({1:0.###}, {2:0.###}): {3} row(s). It updates itself when sheets change.{4}\n",
                            layout, project.IndexX, project.IndexY, Math.Max(0, result.IndexRows), Problems(result)));
                        if (result.IndexRows == 0)
                        {
                            ed.WriteMessage("No sheets are included with a number yet: tick them in AISHEETS.\n");
                        }

                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                ed.WriteMessage("\nCSD-Bridge: the sheet index couldn't be changed: " + ex.Message + "\n");
            }

            SheetManagerWindow.RefreshIfOpen();
        }

        /// <summary>
        /// AISHEETUPDATE: take in new and renamed layouts, save the register and write it to every
        /// title block and the sheet index, without opening the window.
        /// </summary>
        public static void UpdateAll(Document doc)
        {
            Editor ed = doc.Editor;
            if (AgentRunner.IsBusy)
            {
                ed.WriteMessage("\nA request is running. Press Esc first.\n");
                return;
            }

            SheetRegisterSettings settings = LoadSettings(ed);
            SheetDrawingState state = SheetRegisterStore.Read(doc, settings);
            SyncResult sync = state.Sync;
            if (sync.Rows.Count == 0)
            {
                ed.WriteMessage("\nCSD-Bridge: this drawing has no layouts.\n");
                return;
            }

            bool first = !sync.Register.Stored;
            ApplyResult result = SheetRegisterStore.Apply(state, sync.Register, settings);
            int included = sync.Rows.Count(r => r.HasLayout && r.Sheet.Included);
            ed.WriteMessage($"\nCSD-Bridge: sheet register {(first ? "created from the title blocks and saved" : "saved")}: {included} included sheet(s)");
            if (sync.Added > 0)
            {
                ed.WriteMessage($", {sync.Added} new layout(s) added");
            }

            if (sync.RenamedOutside > 0)
            {
                ed.WriteMessage($", {sync.RenamedOutside} renamed tab(s) taken in");
            }

            ed.WriteMessage($"; {result.TitleBlocksChanged} title block(s) updated");
            if (result.IndexRows >= 0)
            {
                ed.WriteMessage($", sheet index {result.IndexRows} row(s)");
            }

            ed.WriteMessage("." + Problems(result) + "\n");
            SheetManagerWindow.RefreshIfOpen();
        }

        private static SheetRegisterSettings LoadSettings(Editor ed)
        {
            SheetRegisterSettings settings = BridgeSettings.Load().LoadSheetRegister(out string path, out string? problem);
            if (problem != null)
            {
                ed.WriteMessage($"\nCSD-Bridge: {path} couldn't be read, so the defaults are used: {problem}");
            }

            return settings;
        }

        private static string Problems(ApplyResult result) =>
            result.Problems.Count == 0 ? "" : " Note: " + string.Join("; ", result.Problems) + ".";

        /// <summary>The handle of the layout showing, or null in model space or inside a viewport.</summary>
        private static string? CurrentLayoutHandle(Document doc)
        {
            Database db = doc.Database;
            if (db.TileMode || Convert.ToInt32(CadApp.GetSystemVariable("CVPORT"), CultureInfo.InvariantCulture) != 1)
            {
                return null;
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                string? handle = space.IsLayout && !space.LayoutId.IsNull ? space.LayoutId.Handle.ToString() : null;
                tr.Commit();
                return handle;
            }
        }
    }
}
