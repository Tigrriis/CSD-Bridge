using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CsdBridge.Core.Byda
{
    /// <summary>
    /// The Before You Dig record for the drawings in a folder (byda-checklist.json): where the
    /// responses are, what the enquiry confirmation listed, and what the user has decided by
    /// hand. It sits in the drawing's folder or one above it, so every drawing below that folder
    /// shows the same checklist, and so does everyone who opens them.
    /// </summary>
    public sealed class BydaChecklistFile
    {
        public const string FileName = "byda-checklist.json";

        /// <summary>How many folders above the drawing's own are looked in.</summary>
        public const int LevelsUp = 3;

        /// <summary>The responses: BYDA's combined PDF, its zip, or a folder. Relative to this file's folder when it can be.</summary>
        [JsonPropertyName("responses")]
        public string? Responses { get; set; }

        [JsonPropertyName("job_number")]
        public string? JobNumber { get; set; }

        /// <summary>yyyy-MM-dd.</summary>
        [JsonPropertyName("enquiry_date")]
        public string? EnquiryDate { get; set; }

        /// <summary>yyyy-MM-dd: the day BYDA says the plans stop being current. Only the combined PDF states it.</summary>
        [JsonPropertyName("expiry_date")]
        public string? ExpiryDate { get; set; }

        /// <summary>"GDA94" or "GDA2020": the datum of the drawings' MGA coordinates, as chosen when the plans were last placed. GDA94 when not set.</summary>
        [JsonPropertyName("drawing_datum")]
        public string? DrawingDatum { get; set; }

        /// <summary>The asset owners the confirmation listed.</summary>
        [JsonPropertyName("referrals")]
        public List<BydaReferral> Referrals { get; set; } = new List<BydaReferral>();

        /// <summary>Authority name → why it doesn't apply to this site.</summary>
        [JsonPropertyName("not_applicable")]
        public Dictionary<string, string> NotApplicable { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Response file or folder (relative, forward slashes) → the authority the user says it is from.</summary>
        [JsonPropertyName("assigned")]
        public Dictionary<string, string> Assigned { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Where this was read from or last saved; null for a new one.</summary>
        [JsonIgnore]
        public string? Path { get; private set; }

        public DateTime? EnquiryDateValue =>
            DateTime.TryParseExact(EnquiryDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime d) ? d : (DateTime?)null;

        public DateTime? ExpiryDateValue =>
            DateTime.TryParseExact(ExpiryDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime d) ? d : (DateTime?)null;

        /// <summary>The folders a drawing's checklist may be in: its own folder first, then up to three above.</summary>
        public static List<string> FoldersFor(string drawingFolder)
        {
            var folders = new List<string>();
            DirectoryInfo? dir = new DirectoryInfo(drawingFolder);
            for (int i = 0; i <= LevelsUp && dir != null; i++, dir = dir.Parent)
            {
                // A drive or share root is never one project's folder.
                if (i > 0 && dir.Parent == null)
                {
                    break;
                }

                folders.Add(dir.FullName);
            }

            return folders;
        }

        /// <summary>The checklist file for a drawing in this folder: the nearest one, or null if there is none.</summary>
        public static string? Find(string drawingFolder) =>
            FoldersFor(drawingFolder).Select(f => System.IO.Path.Combine(f, FileName)).FirstOrDefault(File.Exists);

        public static BydaChecklistFile Load(string path)
        {
            BydaChecklistFile file = JsonSerializer.Deserialize<BydaChecklistFile>(File.ReadAllText(path), BydaSettings.JsonOptions)
                ?? throw new InvalidDataException($"{path} is empty.");
            file.Path = path;
            file.Referrals ??= new List<BydaReferral>();
            file.NotApplicable = new Dictionary<string, string>(file.NotApplicable ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            file.Assigned = new Dictionary<string, string>(file.Assigned ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            return file;
        }

        /// <summary>Saves into this folder. The responses path is kept pointing at the same place.</summary>
        public void Save(string folder)
        {
            string? responses = ResponsesFullPath;
            Path = System.IO.Path.Combine(folder, FileName);
            SetResponses(responses);
            File.WriteAllText(Path, JsonSerializer.Serialize(this, BydaSettings.JsonOptions));
        }

        /// <summary>The responses PDF, zip or folder as a full path; null if none is recorded.</summary>
        [JsonIgnore]
        public string? ResponsesFullPath
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Responses))
                {
                    return null;
                }

                string value = Responses!.Replace('/', System.IO.Path.DirectorySeparatorChar).Replace('\\', System.IO.Path.DirectorySeparatorChar);
                if (System.IO.Path.IsPathRooted(value) || Path == null)
                {
                    return value;
                }

                return System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, value));
            }
        }

        /// <summary>
        /// Records where the responses are. Stored relative to the checklist's folder when they are
        /// in it or within two folders above it, so the record survives the project being moved
        /// or opened through a different drive letter.
        /// </summary>
        public void SetResponses(string? fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                Responses = null;
                return;
            }

            Responses = fullPath;
            if (Path == null)
            {
                return;
            }

            string from = System.IO.Path.GetDirectoryName(Path)!;
            string? relative = RelativePath(from, fullPath!);
            if (relative != null)
            {
                Responses = relative;
            }
        }

        public void SetConfirmation(BydaConfirmation confirmation)
        {
            Referrals = confirmation.Referrals.ToList();
            JobNumber = confirmation.JobNumber ?? JobNumber;
            if (confirmation.EnquiryDate is DateTime date)
            {
                EnquiryDate = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// Takes the enquiry from BYDA's combined responses PDF: the owners it was referred to,
        /// the job number and the dates. Replaces what a pasted confirmation gave.
        /// </summary>
        public void SetFromPdf(BydaResponsePdf pdf)
        {
            Referrals = pdf.Referrals();
            JobNumber = pdf.JobNumber ?? JobNumber;
            const string format = "yyyy-MM-dd";
            EnquiryDate = (pdf.EnquiryDate ?? pdf.Created)?.ToString(format, System.Globalization.CultureInfo.InvariantCulture) ?? EnquiryDate;
            ExpiryDate = pdf.ExpiryDate?.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>"..\BYDA\Job 123" from one folder to a path, going up at most two folders; null if further apart.</summary>
        internal static string? RelativePath(string fromFolder, string toPath)
        {
            char sep = System.IO.Path.DirectorySeparatorChar;
            string[] from = System.IO.Path.GetFullPath(fromFolder).TrimEnd(sep).Split(sep);
            string[] to = System.IO.Path.GetFullPath(toPath).TrimEnd(sep).Split(sep);
            StringComparison compare = sep == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            int common = 0;
            while (common < from.Length && common < to.Length && string.Equals(from[common], to[common], compare))
            {
                common++;
            }

            int up = from.Length - common;
            if (common == 0 || up > 2)
            {
                return null;
            }

            var parts = Enumerable.Repeat("..", up).Concat(to.Skip(common)).ToList();
            return parts.Count == 0 ? "." : string.Join(sep.ToString(), parts);
        }
    }

    /// <summary>A file among the responses.</summary>
    public sealed class BydaResponseFile
    {
        public BydaResponseFile(string relativePath, long size, DateTime modified)
        {
            RelativePath = relativePath.Replace('\\', '/');
            Size = size;
            Modified = modified;
        }

        /// <summary>Path within the responses folder or zip, with forward slashes.</summary>
        public string RelativePath { get; }

        /// <summary>For a file inside the combined PDF: the pages it is on. 0 for a file on disk.</summary>
        public int FirstPage { get; set; }

        public int LastPage { get; set; }

        public long Size { get; }
        public DateTime Modified { get; }

        public string Name => RelativePath.Substring(RelativePath.LastIndexOf('/') + 1);

        /// <summary>The top folder the file is in; empty for a file at the top.</summary>
        public string TopFolder => RelativePath.Contains("/") ? RelativePath.Substring(0, RelativePath.IndexOf('/')) : "";
    }

    /// <summary>Reads what is in a responses PDF, zip or folder.</summary>
    public static class BydaResponses
    {
        /// <summary>More files than this and the listing stops: the wrong folder was probably chosen.</summary>
        public const int MaxFiles = 2000;

        public static bool IsZip(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

        public static bool IsPdf(string path) => BydaResponsePdf.IsPdf(path);

        /// <summary>
        /// Every file in the folder (and its subfolders) or zip, in name order. For BYDA's
        /// combined PDF: every asset owner's file inside it, under a folder named for the owner
        /// as the zip names it.
        /// </summary>
        public static List<BydaResponseFile> List(string path, out bool truncated)
        {
            var files = new List<BydaResponseFile>();
            truncated = false;
            if (IsPdf(path))
            {
                BydaResponsePdf pdf = BydaResponsePdf.ReadCached(path);
                if (pdf.IsCombined)
                {
                    return pdf.Files(File.GetLastWriteTime(path));
                }

                // Some other PDF chosen as the responses: it is the one response file.
                var info = new FileInfo(path);
                files.Add(new BydaResponseFile(info.Name, info.Length, info.LastWriteTime));
                return files;
            }

            if (IsZip(path))
            {
                using (ZipArchive zip = ZipFile.OpenRead(path))
                {
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                        {
                            continue; // a folder
                        }

                        if (files.Count >= MaxFiles)
                        {
                            truncated = true;
                            break;
                        }

                        files.Add(new BydaResponseFile(entry.FullName, entry.Length, entry.LastWriteTime.LocalDateTime));
                    }
                }
            }
            else
            {
                string root = System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar);
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    string name = System.IO.Path.GetFileName(file);
                    if (string.Equals(name, BydaChecklistFile.FileName, StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("~$", StringComparison.Ordinal) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (files.Count >= MaxFiles)
                    {
                        truncated = true;
                        break;
                    }

                    var info = new FileInfo(file);
                    files.Add(new BydaResponseFile(file.Substring(root.Length + 1), info.Length, info.LastWriteTime));
                }
            }

            files.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
            return files;
        }

        /// <summary>
        /// Extracts a zip into a folder, keeping each file's date. An entry whose path would land
        /// outside the folder is skipped. Existing files are left as they are. Returns the number
        /// of files written.
        /// </summary>
        public static int Extract(string zipPath, string folder)
        {
            string root = System.IO.Path.GetFullPath(folder).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
            Directory.CreateDirectory(root);
            int written = 0;
            using (ZipArchive zip = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (name.EndsWith("/", StringComparison.Ordinal) || name.Length == 0)
                    {
                        continue;
                    }

                    string target = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, name.Replace('/', System.IO.Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || File.Exists(target))
                    {
                        continue;
                    }

                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                    using (Stream source = entry.Open())
                    using (FileStream output = File.Create(target))
                    {
                        source.CopyTo(output);
                    }

                    try
                    {
                        File.SetLastWriteTime(target, entry.LastWriteTime.LocalDateTime);
                    }
                    catch (Exception)
                    {
                        // The date is a nicety (a zip can carry one Windows won't accept).
                    }

                    written++;
                }
            }

            return written;
        }
    }
}
