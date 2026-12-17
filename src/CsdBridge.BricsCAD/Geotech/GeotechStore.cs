using System.Collections.Generic;
using System.Linq;
using CsdBridge.Core.Geotech;
using CsdBridge.Core.Sheets;
using Teigha.DatabaseServices;
using Teigha.Geometry;

namespace CsdBridge.BricsCAD.Geotech
{
    /// <summary>
    /// Where the slope tools keep their data, all of it plain Xrecords of text (JSON in 250-character
    /// pieces), which any DWG reader keeps:
    /// - the drawing's set-up (<see cref="GeotechSettings"/>) in the named objects dictionary;
    /// - each borehole's log on its marker, a circle on GEO-BOREHOLE, in the circle's extension
    ///   dictionary. The marker is the borehole: move, copy or erase it and the log goes with it.
    /// </summary>
    internal static class GeotechStore
    {
        public const string SettingsKey = "CSDBRIDGE_GEOTECH";
        public const string LogKey = "CSDBRIDGE_BOREHOLE";
        private const int TextCode = 302;

        public sealed class Borehole
        {
            public Borehole(ObjectId id, Point3d at, BoreholeLog log)
            {
                Id = id;
                At = at;
                Log = log;
            }

            public ObjectId Id { get; }
            public Point3d At { get; }
            public BoreholeLog Log { get; }
        }

        public static GeotechSettings? ReadSettings(Database db, Transaction tr)
        {
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            string? json = nod.Contains(SettingsKey) ? Text(tr.GetObject(nod.GetAt(SettingsKey), OpenMode.ForRead) as Xrecord) : null;
            return string.IsNullOrWhiteSpace(json) ? null : GeotechSettings.FromJson(json!);
        }

        public static void WriteSettings(Database db, Transaction tr, GeotechSettings settings)
        {
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            Write(tr, nod, SettingsKey, settings.ToJson());
        }

        public static BoreholeLog? ReadLog(Transaction tr, DBObject marker)
        {
            if (marker.ExtensionDictionary.IsNull)
            {
                return null;
            }

            var dict = (DBDictionary)tr.GetObject(marker.ExtensionDictionary, OpenMode.ForRead);
            string? json = dict.Contains(LogKey) ? Text(tr.GetObject(dict.GetAt(LogKey), OpenMode.ForRead) as Xrecord) : null;
            return string.IsNullOrWhiteSpace(json) ? null : BoreholeLog.FromJson(json!);
        }

        /// <summary>The marker must be open for write.</summary>
        public static void WriteLog(Transaction tr, DBObject marker, BoreholeLog log)
        {
            if (marker.ExtensionDictionary.IsNull)
            {
                marker.CreateExtensionDictionary();
            }

            Write(tr, (DBDictionary)tr.GetObject(marker.ExtensionDictionary, OpenMode.ForRead), LogKey, log.ToJson());
        }

        /// <summary>Every borehole marker in model space.</summary>
        public static List<Borehole> Boreholes(Database db, Transaction tr)
        {
            var list = new List<Borehole>();
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            foreach (ObjectId id in ms)
            {
                if (id.ObjectClass.DxfName != "CIRCLE" || !(tr.GetObject(id, OpenMode.ForRead) is Circle c))
                {
                    continue;
                }

                BoreholeLog? log = ReadLog(tr, c);
                if (log != null)
                {
                    list.Add(new Borehole(id, c.Center, log));
                }
            }

            return list;
        }

        /// <summary>Every soil unit named in the drawing's boreholes, in the order first met.</summary>
        public static List<string> LoggedUnits(Database db, Transaction tr) =>
            Boreholes(db, tr).SelectMany(b => b.Log.Layers).Select(l => l.Unit.Trim())
                .Where(u => u.Length > 0).Distinct(System.StringComparer.OrdinalIgnoreCase).ToList();

        private static string? Text(Xrecord? xrec)
        {
            if (xrec?.Data == null)
            {
                return null;
            }

            return SheetRecordCodec.Join(xrec.Data.AsArray().Where(tv => tv.TypeCode == TextCode).Select(tv => tv.Value as string ?? "").ToList());
        }

        private static void Write(Transaction tr, DBDictionary dict, string key, string json)
        {
            var data = new ResultBuffer(SheetRecordCodec.Split(json).Select(p => new TypedValue(TextCode, p)).ToArray());
            if (dict.Contains(key) && tr.GetObject(dict.GetAt(key), OpenMode.ForWrite) is Xrecord xrec)
            {
                xrec.Data = data;
                return;
            }

            dict.UpgradeOpen();
            var created = new Xrecord { Data = data };
            dict.SetAt(key, created);
            tr.AddNewlyCreatedDBObject(created, true);
        }
    }
}
