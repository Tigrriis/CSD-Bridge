using System;
using System.Collections.Generic;
using System.Linq;
using Bricscad.ApplicationServices;
using CsdBridge.Core.Sheets;
using Teigha.DatabaseServices;
using Teigha.Geometry;

namespace CsdBridge.BricsCAD
{
    /// <summary>A title block insert on a layout, with its register attributes.</summary>
    internal sealed class TitleBlockRef
    {
        public TitleBlockRef(ObjectId id, Dictionary<string, string> attributes, int revisionRows)
        {
            Id = id;
            Attributes = attributes;
            RevisionRows = revisionRows;
        }

        public ObjectId Id { get; }

        /// <summary>Tag (upper case) → text, for every attribute on the insert.</summary>
        public Dictionary<string, string> Attributes { get; }

        public int RevisionRows { get; }
    }

    /// <summary>One paper space layout as read from the drawing.</summary>
    internal sealed class LayoutData
    {
        public LayoutData(ObjectId id, string handle, string name, int tabOrder, List<TitleBlockRef> titleBlocks)
        {
            Id = id;
            Handle = handle;
            Name = name;
            TabOrder = tabOrder;
            TitleBlocks = titleBlocks;
        }

        public ObjectId Id { get; }
        public string Handle { get; }
        public string Name { get; }
        public int TabOrder { get; }

        /// <summary>Usually one; the first has the most register attributes and is the one read.</summary>
        public List<TitleBlockRef> TitleBlocks { get; }

        public TitleBlockRef? Main => TitleBlocks.FirstOrDefault();
    }

    /// <summary>The register and the drawing's layouts, read together and linked.</summary>
    internal sealed class SheetDrawingState
    {
        public SheetDrawingState(Document document, SyncResult sync, Dictionary<string, LayoutData> layouts, bool storedIntact)
        {
            Document = document;
            Sync = sync;
            Layouts = layouts;
            StoredIntact = storedIntact;
        }

        public Document Document { get; }
        public SyncResult Sync { get; }

        /// <summary>By layout handle.</summary>
        public Dictionary<string, LayoutData> Layouts { get; }

        /// <summary>False when a register was found but some of it couldn't be read.</summary>
        public bool StoredIntact { get; }

        public LayoutData? LayoutOf(SheetRow row) =>
            row.Layout != null && Layouts.TryGetValue(row.Layout.Handle, out LayoutData? data) ? data : null;
    }

    /// <summary>What <see cref="SheetRegisterStore.Apply"/> did.</summary>
    internal sealed class ApplyResult
    {
        public int AttributesChanged { get; set; }
        public int TitleBlocksChanged { get; set; }
        public int LayoutsRenamed { get; set; }
        public int IndexRows { get; set; } = -1; // -1: the index wasn't touched
        public List<string> Problems { get; } = new List<string>();
    }

    /// <summary>
    /// Reads and writes the sheet register in a drawing, and puts it on the sheets.
    ///
    /// The register is kept as plain Xrecords (text only) in a dictionary of the drawing's named
    /// objects: CSDBRIDGE_SHEET_REGISTER → PROJECT and one S_&lt;id&gt; per sheet. Nothing in it
    /// needs the add-in: the drawing opens, saves, recovers and round-trips through other CAD
    /// programs with it intact. The title blocks themselves get plain attribute text (no fields,
    /// no reactors), so sheets print correctly wherever they're opened, and if the register were
    /// ever lost it is rebuilt from the title blocks.
    /// </summary>
    internal static class SheetRegisterStore
    {
        public const string DictionaryName = "CSDBRIDGE_SHEET_REGISTER";
        private const string ProjectKey = "PROJECT";
        private const string SheetPrefix = "S_";
        private const int KeyCode = 300;    // DXF "arbitrary text"
        private const int ValueCode = 302;  // a value, in pieces of up to 250 characters

        // ------------------------------------------------------------------ reading

        public static SheetDrawingState Read(Document doc, SheetRegisterSettings settings)
        {
            Database db = doc.Database;
            using (doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                SheetRegister stored = ReadRegister(db, tr, out bool intact);
                var layouts = new Dictionary<string, LayoutData>(StringComparer.OrdinalIgnoreCase);
                var infos = new List<LayoutInfo>();
                var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in dict)
                {
                    if (!(tr.GetObject(entry.Value, OpenMode.ForRead) is Layout layout) || layout.ModelType)
                    {
                        continue;
                    }

                    string handle = layout.Handle.ToString();
                    List<TitleBlockRef> blocks = FindTitleBlocks(tr, layout, settings);
                    var data = new LayoutData(layout.ObjectId, handle, layout.LayoutName, layout.TabOrder, blocks);
                    layouts[handle] = data;
                    infos.Add(new LayoutInfo(handle, layout.LayoutName, layout.TabOrder, data.Main?.Attributes));
                }

                tr.Commit();
                SyncResult sync = SheetSync.Sync(stored, infos, settings);
                return new SheetDrawingState(doc, sync, layouts, intact);
            }
        }

        private static SheetRegister ReadRegister(Database db, Transaction tr, out bool intact)
        {
            intact = true;
            var register = new SheetRegister();
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (!nod.Contains(DictionaryName) || !(tr.GetObject(nod.GetAt(DictionaryName), OpenMode.ForRead) is DBDictionary dict))
            {
                return register;
            }

            register.Stored = true;
            var sheets = new List<SheetRecord>();
            foreach (DBDictionaryEntry entry in dict)
            {
                try
                {
                    if (!(tr.GetObject(entry.Value, OpenMode.ForRead) is Xrecord xrec))
                    {
                        continue;
                    }

                    List<KeyValuePair<string, string>> fields = Fields(xrec);
                    if (string.Equals(entry.Key, ProjectKey, StringComparison.OrdinalIgnoreCase))
                    {
                        register.Project = SheetRecordCodec.ProjectFromFields(fields);
                    }
                    else if (entry.Key.StartsWith(SheetPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        sheets.Add(SheetRecordCodec.SheetFromFields(fields));
                    }
                }
                catch (Exception)
                {
                    intact = false; // one unreadable record shouldn't hide the rest
                }
            }

            // Stored order is the order they were saved in (tab order then); keep it for sheets
            // whose layout has gone.
            register.Sheets = sheets.OrderBy(s => s.Extra.TryGetValue("order", out string? o) && int.TryParse(o, out int n) ? n : int.MaxValue).ToList();
            foreach (SheetRecord s in register.Sheets)
            {
                s.Extra.Remove("order");
            }

            return register;
        }

        private static List<KeyValuePair<string, string>> Fields(Xrecord xrec)
        {
            var fields = new List<KeyValuePair<string, string>>();
            ResultBuffer? data = xrec.Data;
            if (data == null)
            {
                return fields;
            }

            string? key = null;
            var value = new List<string>();
            foreach (TypedValue tv in data.AsArray())
            {
                if (tv.TypeCode == KeyCode)
                {
                    if (key != null)
                    {
                        fields.Add(new KeyValuePair<string, string>(key, SheetRecordCodec.Join(value)));
                    }

                    key = tv.Value as string ?? "";
                    value.Clear();
                }
                else if (tv.TypeCode == ValueCode && key != null)
                {
                    value.Add(tv.Value as string ?? "");
                }
            }

            if (key != null)
            {
                fields.Add(new KeyValuePair<string, string>(key, SheetRecordCodec.Join(value)));
            }

            return fields;
        }

        /// <summary>
        /// Block inserts on the layout with at least two attributes the register fills in, the one
        /// with the most first. The sheet index's row block has none, so it never counts.
        /// </summary>
        private static List<TitleBlockRef> FindTitleBlocks(Transaction tr, Layout layout, SheetRegisterSettings settings)
        {
            var found = new List<(int Score, TitleBlockRef Block)>();
            var space = (BlockTableRecord)tr.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                if (!string.Equals(id.ObjectClass.DxfName, "INSERT", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference br) || br.AttributeCollection.Count < 2)
                {
                    continue;
                }

                var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId attId in br.AttributeCollection)
                {
                    if (!attId.IsErased && tr.GetObject(attId, OpenMode.ForRead) is AttributeReference att && !attrs.ContainsKey(att.Tag))
                    {
                        attrs[att.Tag.ToUpperInvariant()] = att.TextString ?? "";
                    }
                }

                int score = attrs.Keys.Count(t => TitleBlockFields.IsRegisterTag(t, settings.Tags));
                if (score >= 2)
                {
                    found.Add((score, new TitleBlockRef(id, attrs, TitleBlockFields.RevisionRows(attrs.Keys, settings.Tags))));
                }
            }

            return found.OrderByDescending(f => f.Score).Select(f => f.Block).ToList();
        }

        // ------------------------------------------------------------------ writing

        /// <summary>
        /// Save the register and put it on the drawing, as one change (one UNDO):
        /// rename the layouts in <paramref name="rename"/> to "number title", update every title
        /// block whose text differs, and rebuild the sheet index if it is placed and out of date.
        /// <paramref name="titleBlocks"/> false saves the register only.
        /// </summary>
        public static ApplyResult Apply(SheetDrawingState state, SheetRegister register, SheetRegisterSettings settings,
            ICollection<SheetRecord>? rename = null, bool titleBlocks = true, bool index = true, bool forceIndex = false)
        {
            var result = new ApplyResult();
            Document doc = state.Document;
            Database db = doc.Database;
            List<SheetRow> rows = state.Sync.Rows;

            using (doc.LockDocument())
            {
                if (rename != null && settings.RenameLayouts)
                {
                    RenameLayouts(state, rows, rename, result);
                }

                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    WriteRegister(db, tr, register);

                    if (titleBlocks)
                    {
                        Dictionary<string, string> title2s = SheetNaming.Title2s(rows, settings);
                        foreach (SheetRow row in rows)
                        {
                            LayoutData? layout = state.LayoutOf(row);
                            if (layout == null)
                            {
                                continue;
                            }

                            foreach (TitleBlockRef block in layout.TitleBlocks)
                            {
                                Dictionary<string, string> values = TitleBlockFields.Values(register.Project, row.Sheet, title2s[row.Sheet.Id], block.RevisionRows, settings.Tags);
                                int changed = WriteAttributes(db, tr, block.Id, values);
                                if (changed > 0)
                                {
                                    result.AttributesChanged += changed;
                                    result.TitleBlocksChanged++;
                                }
                            }
                        }
                    }

                    if (index)
                    {
                        try
                        {
                            result.IndexRows = BuildIndex(db, tr, state, register, settings, forceIndex);
                        }
                        catch (Exception ex)
                        {
                            result.Problems.Add("the sheet index wasn't updated: " + ex.Message);
                        }
                    }

                    tr.Commit();
                }
            }

            return result;
        }

        private static void WriteRegister(Database db, Transaction tr, SheetRegister register)
        {
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            DBDictionary dict;
            if (nod.Contains(DictionaryName) && tr.GetObject(nod.GetAt(DictionaryName), OpenMode.ForWrite) is DBDictionary existing)
            {
                dict = existing;
            }
            else
            {
                nod.UpgradeOpen();
                dict = new DBDictionary();
                nod.SetAt(DictionaryName, dict);
                tr.AddNewlyCreatedDBObject(dict, true);
            }

            var wanted = new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.OrdinalIgnoreCase)
            {
                [ProjectKey] = SheetRecordCodec.ToFields(register.Project),
            };
            for (int i = 0; i < register.Sheets.Count; i++)
            {
                SheetRecord sheet = register.Sheets[i];
                List<KeyValuePair<string, string>> fields = SheetRecordCodec.ToFields(sheet);
                fields.Add(new KeyValuePair<string, string>("order", i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                wanted[SheetPrefix + sheet.Id] = fields;
            }

            // Records no longer in the register (a sheet deleted from it) go.
            var stale = new List<ObjectId>();
            foreach (DBDictionaryEntry entry in dict)
            {
                if (!wanted.ContainsKey(entry.Key))
                {
                    stale.Add(entry.Value);
                }
            }

            foreach (ObjectId id in stale)
            {
                tr.GetObject(id, OpenMode.ForWrite).Erase();
            }

            foreach (KeyValuePair<string, List<KeyValuePair<string, string>>> item in wanted)
            {
                ResultBuffer data = ToBuffer(item.Value);
                if (dict.Contains(item.Key) && tr.GetObject(dict.GetAt(item.Key), OpenMode.ForWrite) is Xrecord xrec)
                {
                    xrec.Data = data;
                }
                else
                {
                    var created = new Xrecord { Data = data };
                    dict.SetAt(item.Key, created);
                    tr.AddNewlyCreatedDBObject(created, true);
                }
            }
        }

        private static ResultBuffer ToBuffer(IEnumerable<KeyValuePair<string, string>> fields)
        {
            var values = new List<TypedValue>();
            foreach (KeyValuePair<string, string> f in fields)
            {
                values.Add(new TypedValue(KeyCode, f.Key));
                foreach (string part in SheetRecordCodec.Split(f.Value))
                {
                    values.Add(new TypedValue(ValueCode, part));
                }
            }

            return new ResultBuffer(values.ToArray());
        }

        /// <summary>Set the insert's attributes to the values given (by tag); returns how many changed.</summary>
        private static int WriteAttributes(Database db, Transaction tr, ObjectId insertId, IDictionary<string, string> values)
        {
            if (insertId.IsErased)
            {
                return 0;
            }

            int changed = 0;
            var br = (BlockReference)tr.GetObject(insertId, OpenMode.ForRead);
            foreach (ObjectId attId in br.AttributeCollection)
            {
                if (attId.IsErased || !(tr.GetObject(attId, OpenMode.ForRead) is AttributeReference att))
                {
                    continue;
                }

                if (!values.TryGetValue(att.Tag.ToUpperInvariant(), out string? text) || string.Equals(att.TextString ?? "", text, StringComparison.Ordinal))
                {
                    continue;
                }

                // Title blocks usually sit on a locked layer; that mustn't stop an update.
                att = (AttributeReference)tr.GetObject(attId, OpenMode.ForWrite, false, true);
                att.TextString = text;
                if (att.HorizontalMode != TextHorizontalMode.TextLeft || att.VerticalMode != TextVerticalMode.TextBase)
                {
                    try
                    {
                        att.AdjustAlignment(db); // centred / right-aligned text: work its position out again
                    }
                    catch (Exception)
                    {
                        // The text is set; it lines up on the next regen.
                    }
                }

                changed++;
            }

            return changed;
        }

        /// <summary>Rename the given sheets' layouts to "number title" where they differ.</summary>
        private static void RenameLayouts(SheetDrawingState state, List<SheetRow> rows, ICollection<SheetRecord> sheets, ApplyResult result)
        {
            var taken = new HashSet<string>(state.Layouts.Values.Select(l => l.Name), StringComparer.OrdinalIgnoreCase);
            foreach (SheetRow row in rows.Where(r => sheets.Contains(r.Sheet)))
            {
                LayoutData? layout = state.LayoutOf(row);
                if (layout == null)
                {
                    continue;
                }

                string wanted = SheetNaming.LayoutNameFor(row.Sheet.Number, row.Sheet.Title);
                if (wanted.Length == 0 || string.Equals(wanted, layout.Name, StringComparison.Ordinal))
                {
                    row.Sheet.LayoutName = layout.Name;
                    continue;
                }

                bool caseOnly = string.Equals(wanted, layout.Name, StringComparison.OrdinalIgnoreCase);
                if (!caseOnly && taken.Contains(wanted))
                {
                    result.Problems.Add($"layout \"{layout.Name}\" wasn't renamed: another layout is already called \"{wanted}\"");
                    row.Sheet.LayoutName = layout.Name;
                    continue;
                }

                try
                {
                    LayoutManager.Current.RenameLayout(layout.Name, wanted);
                    taken.Remove(layout.Name);
                    taken.Add(wanted);
                    row.Sheet.LayoutName = wanted;
                    result.LayoutsRenamed++;
                }
                catch (Exception ex)
                {
                    result.Problems.Add($"layout \"{layout.Name}\" couldn't be renamed to \"{wanted}\": {ex.Message}");
                    row.Sheet.LayoutName = layout.Name; // so the old name isn't read back as a rename
                }
            }
        }

        // ------------------------------------------------------------------ sheet index

        /// <summary>
        /// Rebuild the sheet index rows on the layout the project names, if any. Rows already
        /// there that say the same thing in the same place are left alone (no churn in UNDO).
        /// Returns the number of rows, or -1 when no index is placed.
        /// </summary>
        public static int BuildIndex(Database db, Transaction tr, SheetDrawingState state, SheetRegister register, SheetRegisterSettings settings, bool force)
        {
            ProjectInfo project = register.Project;
            if (string.IsNullOrEmpty(project.IndexLayoutHandle) || !state.Layouts.TryGetValue(project.IndexLayoutHandle, out LayoutData? target))
            {
                return -1;
            }

            SheetIndexSettings ix = settings.SheetIndex;
            List<SheetIndexRow> rows = SheetSync.IndexRows(state.Sync.Rows, SheetNaming.Title2s(state.Sync.Rows, settings), settings);
            var layout = (Layout)tr.GetObject(target.Id, OpenMode.ForRead);
            var space = (BlockTableRecord)tr.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
            double x = project.IndexX ?? ix.X, y = project.IndexY ?? ix.Y;
            double rowHeight = ix.RowHeight > 0 ? ix.RowHeight : 20.0 / 3.0;

            List<ObjectId> existing = IndexInserts(tr, space, ix.RowBlock);
            if (!force && SameIndex(tr, existing, rows, x, y - ix.HeaderHeight, rowHeight))
            {
                return rows.Count;
            }

            foreach (ObjectId id in existing)
            {
                tr.GetObject(id, OpenMode.ForWrite, false, true).Erase();
            }

            ObjectId blockId = EnsureRowBlock(db, tr, settings);
            ObjectId layerId = EnsureLayer(db, tr, ix.Layer);
            var block = (BlockTableRecord)tr.GetObject(blockId, OpenMode.ForRead);
            space.UpgradeOpen();
            for (int i = 0; i < rows.Count; i++)
            {
                var br = new BlockReference(new Point3d(x, y - ix.HeaderHeight - i * rowHeight, 0), blockId);
                br.SetDatabaseDefaults(db);
                if (!layerId.IsNull)
                {
                    br.LayerId = layerId;
                }

                space.AppendEntity(br);
                tr.AddNewlyCreatedDBObject(br, true);
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["SI_DWGNO"] = rows[i].Number,
                    ["SI_TITLE"] = rows[i].Title,
                    ["SI_REV"] = rows[i].Rev,
                    ["SI_DATE"] = rows[i].Date,
                };

                foreach (ObjectId id in block)
                {
                    if (tr.GetObject(id, OpenMode.ForRead) is AttributeDefinition ad && !ad.Constant)
                    {
                        var att = new AttributeReference();
                        att.SetAttributeFromBlock(ad, br.BlockTransform);
                        att.TextString = values.TryGetValue(ad.Tag, out string? v) ? v : ad.TextString;
                        if (att.HorizontalMode != TextHorizontalMode.TextLeft || att.VerticalMode != TextVerticalMode.TextBase)
                        {
                            try
                            {
                                att.AdjustAlignment(db);
                            }
                            catch (Exception)
                            {
                                // lines up on the next regen
                            }
                        }

                        br.AttributeCollection.AppendAttribute(att);
                        tr.AddNewlyCreatedDBObject(att, true);
                    }
                }
            }

            return rows.Count;
        }

        /// <summary>Erase the sheet index rows from the layout the project names, and forget the placement.</summary>
        public static int RemoveIndex(SheetDrawingState state, SheetRegister register, SheetRegisterSettings settings)
        {
            Document doc = state.Document;
            int erased = 0;
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                if (state.Layouts.TryGetValue(register.Project.IndexLayoutHandle ?? "", out LayoutData? target))
                {
                    var layout = (Layout)tr.GetObject(target.Id, OpenMode.ForRead);
                    var space = (BlockTableRecord)tr.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
                    foreach (ObjectId id in IndexInserts(tr, space, settings.SheetIndex.RowBlock))
                    {
                        tr.GetObject(id, OpenMode.ForWrite, false, true).Erase();
                        erased++;
                    }
                }

                register.Project.IndexLayoutHandle = "";
                register.Project.IndexX = null;
                register.Project.IndexY = null;
                WriteRegister(doc.Database, tr, register);
                tr.Commit();
            }

            return erased;
        }

        private static List<ObjectId> IndexInserts(Transaction tr, BlockTableRecord space, string blockName)
        {
            var ids = new List<ObjectId>();
            foreach (ObjectId id in space)
            {
                if (string.Equals(id.ObjectClass.DxfName, "INSERT", StringComparison.OrdinalIgnoreCase)
                    && tr.GetObject(id, OpenMode.ForRead) is BlockReference br
                    && string.Equals(ScaleBarTool.BlockName(br, tr), blockName, StringComparison.OrdinalIgnoreCase))
                {
                    ids.Add(id);
                }
            }

            return ids;
        }

        private static bool SameIndex(Transaction tr, List<ObjectId> existing, List<SheetIndexRow> rows, double x, double top, double rowHeight)
        {
            if (existing.Count != rows.Count)
            {
                return false;
            }

            var have = new List<(double Y, double X, Dictionary<string, string> Values)>();
            foreach (ObjectId id in existing)
            {
                var br = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId attId in br.AttributeCollection)
                {
                    if (!attId.IsErased && tr.GetObject(attId, OpenMode.ForRead) is AttributeReference att)
                    {
                        values[att.Tag] = att.TextString ?? "";
                    }
                }

                have.Add((br.Position.Y, br.Position.X, values));
            }

            have = have.OrderByDescending(h => h.Y).ToList();
            for (int i = 0; i < rows.Count; i++)
            {
                (double hy, double hx, Dictionary<string, string> v) = have[i];
                if (Math.Abs(hx - x) > 1e-6 || Math.Abs(hy - (top - i * rowHeight)) > 1e-6)
                {
                    return false;
                }

                string Get(string tag) => v.TryGetValue(tag, out string? s) ? s : "";
                if (Get("SI_DWGNO") != rows[i].Number || Get("SI_TITLE") != rows[i].Title || Get("SI_REV") != rows[i].Rev || Get("SI_DATE") != rows[i].Date)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// The row block, made the first time it's needed (as UpdateSheetIndex.lsp made it):
        /// cell lines and four centred attributes. Once it exists it is never changed, so it can
        /// be restyled with BEDIT.
        /// </summary>
        private static ObjectId EnsureRowBlock(Database db, Transaction tr, SheetRegisterSettings settings)
        {
            SheetIndexSettings ix = settings.SheetIndex;
            var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (table.Has(ix.RowBlock))
            {
                return table[ix.RowBlock];
            }

            List<double> widths = ix.ColumnWidths.Count >= 4 ? ix.ColumnWidths.Take(4).ToList() : new List<double> { 50, 110, 20, 30 };
            double rowHeight = ix.RowHeight > 0 ? ix.RowHeight : 20.0 / 3.0;
            double textHeight = ix.TextHeight > 0 ? ix.TextHeight : 3.5;
            var bounds = new List<double> { 0 };
            foreach (double w in widths)
            {
                bounds.Add(bounds[bounds.Count - 1] + w);
            }

            double width = bounds[bounds.Count - 1];
            var btr = new BlockTableRecord { Name = ix.RowBlock, Origin = Point3d.Origin };
            table.UpgradeOpen();
            ObjectId blockId = table.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);

            void AddLine(Point3d a, Point3d b)
            {
                var line = new Line(a, b);
                line.SetDatabaseDefaults(db);
                line.Layer = "0";
                btr.AppendEntity(line);
                tr.AddNewlyCreatedDBObject(line, true);
            }

            foreach (double bx in bounds)
            {
                AddLine(new Point3d(bx, 0, 0), new Point3d(bx, -rowHeight, 0));
            }

            AddLine(new Point3d(0, 0, 0), new Point3d(width, 0, 0));
            AddLine(new Point3d(0, -rowHeight, 0), new Point3d(width, -rowHeight, 0));

            string[] tags = { "SI_DWGNO", "SI_TITLE", "SI_REV", "SI_DATE" };
            string[] prompts = { "Drawing No.", "Drawing Title", "Revision", "Date" };
            for (int i = 0; i < tags.Length; i++)
            {
                var centre = new Point3d((bounds[i] + bounds[i + 1]) / 2.0, -rowHeight / 2.0, 0);
                var ad = new AttributeDefinition();
                ad.SetDatabaseDefaults(db);
                ad.Layer = "0";
                ad.TextStyleId = db.Textstyle;
                ad.Position = centre;
                ad.Tag = tags[i];
                ad.Prompt = prompts[i];
                ad.TextString = "";
                ad.Height = textHeight;
                ad.HorizontalMode = TextHorizontalMode.TextCenter;
                ad.VerticalMode = TextVerticalMode.TextVerticalMid;
                ad.AlignmentPoint = centre;
                btr.AppendEntity(ad);
                tr.AddNewlyCreatedDBObject(ad, true);
            }

            return blockId;
        }

        private static ObjectId EnsureLayer(Database db, Transaction tr, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return ObjectId.Null;
            }

            var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (layers.Has(name))
            {
                return layers[name];
            }

            var ltr = new LayerTableRecord { Name = name };
            layers.UpgradeOpen();
            ObjectId id = layers.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
            return id;
        }
    }
}
