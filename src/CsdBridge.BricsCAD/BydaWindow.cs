using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Bricscad.ApplicationServices;
using CsdBridge.Core.Byda;
using CadApp = Bricscad.ApplicationServices.Application;

namespace CsdBridge.BricsCAD
{
    /// <summary>
    /// AIBYDA: the Before You Dig checklist for the active drawing. Lists every asset owner that
    /// should have answered the enquiry (those on the enquiry confirmation, plus the office's
    /// standing list) and whether a response from each is in the responses: BYDA's PDF of them
    /// (which also names the owners, so nothing needs pasting), its zip, or a folder. The banner
    /// says at a glance whether an enquiry is recorded at all, what is outstanding, and whether
    /// the plans have gone out of date.
    ///
    /// The record is a small file (byda-checklist.json) in the drawing's folder or one above it,
    /// so every drawing of the project, and everyone who opens them, sees the same checklist.
    /// Nothing is written to the drawing. No Claude, no API key.
    /// </summary>
    internal sealed class BydaWindow : Form
    {
        private static BydaWindow? _instance;

        private static readonly Color Red = Color.FromArgb(192, 57, 43);
        private static readonly Color Amber = Color.FromArgb(214, 126, 22);
        private static readonly Color Green = Color.FromArgb(34, 150, 70);
        private static readonly Color Grey = Color.FromArgb(120, 125, 135);

        private readonly Panel _banner;
        private readonly Label _headline;
        private readonly Label _detail;
        private readonly ListView _list;
        private readonly ListViewGroup _owners = new ListViewGroup("Asset owners");
        private readonly ListViewGroup _loose = new ListViewGroup("Files not matched to an asset owner (right-click to say who they are from)");
        private readonly ComboBox _appliesTo;
        private readonly Label _status;
        private readonly Button _folder;
        private readonly Button _zip;
        private readonly Button _paste;
        private readonly Button _open;
        private readonly Button _plans;
        private readonly ToolTip _tips = new ToolTip();

        private string? _drawingFolder;          // null: no saved drawing is active
        private BydaChecklistFile? _record;      // null: none saved yet for this drawing
        private string? _unreadableRecord;       // a checklist on file that couldn't be read: never save over or beside it
        private BydaChecklist? _checklist;
        private bool _loading;

        private BydaWindow()
        {
            Name = "CsdBridgeByda"; // BricsCAD remembers size and position by this name
            Text = "CSD-Bridge - Before You Dig checklist";
            Font = new Font("Segoe UI", 9f);
            Size = new Size(900, 520);
            MinimumSize = new Size(620, 320);
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;

            // --- banner
            _headline = new Label { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), ForeColor = Color.White, Location = new Point(12, 8) };
            _detail = new Label { AutoSize = true, ForeColor = Color.White, Location = new Point(13, 34) };
            _banner = new Panel { Dock = DockStyle.Top, Height = 60, BackColor = Grey };
            _banner.Controls.Add(_headline);
            _banner.Controls.Add(_detail);

            // --- the checklist
            _list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                ShowItemToolTips = true,
                BorderStyle = BorderStyle.None,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
            };
            _list.Columns.Add("Status", 130);
            _list.Columns.Add("Asset owner", 220);
            _list.Columns.Add("Assets", 150);
            _list.Columns.Add("Referral ID", 90);
            _list.Columns.Add("Files", 45, HorizontalAlignment.Right);
            _list.Columns.Add("Note", 240);
            _list.Groups.Add(_owners);
            _list.Groups.Add(_loose);
            _list.DoubleClick += (s, e) => OpenSelected();
            _list.Resize += (s, e) => FitNoteColumn();
            var menu = new ContextMenuStrip();
            menu.Opening += (s, e) => BuildMenu(menu, e);
            _list.ContextMenuStrip = menu;

            // --- buttons
            _folder = new Button { Text = "Responses folder...", AutoSize = true };
            _zip = new Button { Text = "Responses PDF or zip...", AutoSize = true };
            _paste = new Button { Text = "Paste confirmation", AutoSize = true };
            _open = new Button { Text = "Open responses", AutoSize = true };
            _plans = new Button { Text = "Place plans...", AutoSize = true };
            var refresh = new Button { Text = "Refresh", AutoSize = true };
            var copy = new Button { Text = "Copy checklist", AutoSize = true };
            _folder.Click += (s, e) => ChooseFolder();
            _zip.Click += (s, e) => ChooseFile();
            _plans.Click += (s, e) => PlacePlans();
            _paste.Click += (s, e) => PasteConfirmation();
            _open.Click += (s, e) => OpenResponses();
            refresh.Click += (s, e) => Reload();
            copy.Click += (s, e) => CopyChecklist();
            _tips.SetToolTip(_folder, "Choose the folder the Before You Dig responses were saved or extracted to");
            _tips.SetToolTip(_zip, "Choose the responses downloaded from Before You Dig.\nThe PDF is the better of the two: it names every asset owner and says who has answered, so nothing needs pasting.");
            _tips.SetToolTip(_plans, "Attach the plans that carry their own position (TasWater's, the council's, TasNetworks' sheets) to this drawing, where they belong in MGA coordinates");
            _tips.SetToolTip(_paste, "Copy the enquiry confirmation (the email or sheet listing the asset owners notified), then press this.\nThe checklist then shows every owner BYDA referred the enquiry to, including those yet to respond.");
            _tips.SetToolTip(_open, "Open the responses");
            _tips.SetToolTip(refresh, "Read the responses again");
            _tips.SetToolTip(copy, "Copy the checklist as text, e.g. for a design check record");

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6, 6, 6, 0), WrapContents = false };
            buttons.Controls.AddRange(new Control[] { _zip, _folder, _paste, _open, _plans, refresh, copy });

            // --- where the record is kept
            _appliesTo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
            _appliesTo.SelectedIndexChanged += (s, e) => OnAppliesToChanged();
            _tips.SetToolTip(_appliesTo, "The checklist is kept in this folder as " + BydaChecklistFile.FileName + " and is shown for every drawing in it and in the folders below it.\nChoose the project's folder so all of its drawings share one checklist.");
            var where = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6, 2, 6, 2), WrapContents = false };
            where.Controls.Add(new Label { Text = "Checklist for drawings under:", AutoSize = true, Margin = new Padding(3, 7, 4, 0) });
            where.Controls.Add(_appliesTo);

            _status = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = 22, ForeColor = SystemColors.GrayText, Padding = new Padding(9, 2, 6, 0), AutoEllipsis = true };

            // Docked from the last added inwards: banner at the top, status at the very bottom,
            // then the folder row and the buttons above it, and the list in what is left.
            Controls.Add(_list);
            Controls.Add(buttons);
            Controls.Add(where);
            Controls.Add(_status);
            Controls.Add(_banner);

            DocumentCollection docs = CadApp.DocumentManager;
            docs.DocumentActivated += OnDocumentActivated;
            docs.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
            FormClosed += (s, e) =>
            {
                docs.DocumentActivated -= OnDocumentActivated;
                docs.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
                _instance = null;
            };

            Shown += (s, e) => FitNoteColumn();
            Reload();
        }

        public static void ShowWindow()
        {
            if (_instance != null && !_instance.IsDisposed)
            {
                if (!_instance.Visible)
                {
                    _instance.Show();
                }

                if (_instance.WindowState == FormWindowState.Minimized)
                {
                    _instance.WindowState = FormWindowState.Normal;
                }

                _instance.Activate();
                _instance.Reload();
                return;
            }

            _instance = new BydaWindow();
            try
            {
                // Owned by BricsCAD's main window; persist = remember size and position.
                CadApp.ShowModelessDialog(null, _instance, true);
            }
            catch (Exception)
            {
                _instance.Show();
            }
        }

        private void OnDocumentActivated(object? sender, DocumentCollectionEventArgs e)
        {
            if (Visible)
            {
                Reload();
            }
        }

        private void OnDocumentToBeDestroyed(object? sender, DocumentCollectionEventArgs e)
        {
            // Read again once the drawing has gone (the last one closing activates nothing).
            if (Visible && IsHandleCreated)
            {
                BeginInvoke((Action)Reload);
            }
        }

        // ------------------------------------------------------------------ reading

        /// <summary>Find the active drawing's checklist, look in its responses folder, and show the result.</summary>
        private void Reload()
        {
            _loading = true;
            try
            {
                _record = null;
                _unreadableRecord = null;
                _checklist = null;
                _drawingFolder = null;
                string problem = "";

                Document? doc = CadApp.DocumentManager.MdiActiveDocument;
                string? drawing = doc?.Name;
                if (drawing != null && Path.IsPathRooted(drawing) && Directory.Exists(Path.GetDirectoryName(drawing)))
                {
                    _drawingFolder = Path.GetDirectoryName(drawing);
                }

                _appliesTo.Items.Clear();
                bool usable = _drawingFolder != null;
                foreach (Control c in new Control[] { _folder, _zip, _paste, _appliesTo })
                {
                    c.Enabled = usable;
                }

                if (!usable)
                {
                    _list.Items.Clear();
                    _open.Enabled = false;
                    _plans.Enabled = false;
                    SetBanner(Grey, doc == null ? "No drawing is open" : "Save the drawing first",
                        doc == null ? "" : "The checklist is kept in the drawing's folder, so the drawing needs one.");
                    _status.Text = "";
                    return;
                }

                // The record: the nearest byda-checklist.json at or above the drawing's folder.
                string? recordPath = BydaChecklistFile.Find(_drawingFolder!);
                if (recordPath != null)
                {
                    try
                    {
                        _record = BydaChecklistFile.Load(recordPath);
                    }
                    catch (Exception ex)
                    {
                        problem = $"{recordPath} couldn't be read ({ex.Message}). ";
                        _unreadableRecord = recordPath;
                    }
                }

                List<string> folders = BydaChecklistFile.FoldersFor(_drawingFolder!);
                foreach (string f in folders)
                {
                    _appliesTo.Items.Add(f);
                }

                string recordFolder = _record?.Path != null ? Path.GetDirectoryName(_record.Path)! : _drawingFolder!;
                int at = folders.FindIndex(f => string.Equals(f, recordFolder, StringComparison.OrdinalIgnoreCase));
                _appliesTo.SelectedIndex = Math.Max(0, at);

                // The response files.
                List<BydaResponseFile>? files = null;
                string? responses = _record?.ResponsesFullPath;
                if (responses != null)
                {
                    try
                    {
                        if (Directory.Exists(responses) || File.Exists(responses))
                        {
                            files = BydaResponses.List(responses, out bool truncated);
                            if (truncated)
                            {
                                problem += $"Only the first {BydaResponses.MaxFiles} files were read: is this the right folder? ";
                            }
                        }
                        else
                        {
                            problem += $"The responses can't be found at {responses}. ";
                        }
                    }
                    catch (Exception ex)
                    {
                        problem += $"The responses at {responses} couldn't be read ({ex.Message}). ";
                    }
                }

                BydaSettings settings = BridgeSettings.Load().LoadByda(out string? settingsNote);
                if (settingsNote != null)
                {
                    problem += $"Office list not loaded ({settingsNote}). ";
                }

                _checklist = BydaChecklist.Build(settings, _record, files, DateTime.Today);
                _open.Enabled = responses != null;
                _plans.Enabled = files != null && files.Count > 0;
                ShowChecklist(_checklist);

                _status.ForeColor = problem.Length > 0 ? Red : SystemColors.GrayText;
                _status.Text = problem.Length > 0 ? problem.Trim()
                    : responses != null ? "Responses: " + responses
                    : _record != null ? "No responses chosen yet."
                    : "Nothing recorded yet. Choose the responses PDF downloaded from Before You Dig (or the zip, or a folder).";
                _tips.SetToolTip(_status, _status.Text);
            }
            finally
            {
                _loading = false;
            }
        }

        private void ShowChecklist(BydaChecklist list)
        {
            Color colour = list.Overall == BydaOverall.NoEnquiry ? Red
                : list.Overall == BydaOverall.Incomplete || list.Stale ? Amber
                : Green;
            string detail = list.Detail;
            if (list.Overall == BydaOverall.NoEnquiry)
            {
                detail = "No responses and no enquiry confirmation have been recorded for this drawing's folder.";
            }

            SetBanner(colour, list.Headline, detail);

            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (BydaRow row in list.Rows)
            {
                (string text, Color statusColour) = Describe(row.State, list.Overall);
                var item = new ListViewItem(text, _owners) { Tag = row, UseItemStyleForSubItems = false };
                item.ForeColor = statusColour;
                item.Font = new Font(_list.Font, FontStyle.Bold);
                item.SubItems.Add(row.Authority);
                item.SubItems.Add(row.Assets ?? "");
                item.SubItems.Add(row.Sequence ?? "");
                item.SubItems.Add(row.Files.Count == 0 ? "" : row.Files.Count.ToString());
                item.SubItems.Add(row.Note);
                item.ToolTipText = RowTip(row);
                _list.Items.Add(item);
            }

            foreach (BydaResponseFile file in list.Unmatched)
            {
                var item = new ListViewItem("", _loose) { Tag = file };
                item.SubItems.Add(file.RelativePath);
                item.SubItems.Add("");
                item.SubItems.Add("");
                item.SubItems.Add("1");
                item.SubItems.Add("");
                item.ToolTipText = file.RelativePath;
                _list.Items.Add(item);
            }

            _list.EndUpdate();
            FitNoteColumn();
        }

        private static (string, Color) Describe(BydaRowState state, BydaOverall overall)
        {
            switch (state)
            {
                case BydaRowState.Received: return ("✔  Received", Green);
                case BydaRowState.Waiting: return ("●  Waiting", Amber);
                case BydaRowState.NotReferred: return ("▲  Not referred", Red);
                case BydaRowState.NotApplicable: return ("–  Not applicable", Grey);
                default: return ("○  No response", overall == BydaOverall.NoEnquiry ? Grey : Red);
            }
        }

        private static string RowTip(BydaRow row)
        {
            var sb = new StringBuilder(row.Authority);
            if (!string.IsNullOrEmpty(row.Phone))
            {
                sb.Append("\nPhone: ").Append(row.Phone);
            }

            if (!string.IsNullOrEmpty(row.BydaStatus))
            {
                sb.Append("\nBYDA status when the confirmation was copied: ").Append(row.BydaStatus);
            }

            sb.Append(row.Expected ? "\nOn the office's list of owners expected at every site" : "\nNot on the office's list");
            foreach (BydaResponseFile f in row.Files.Take(12))
            {
                sb.Append("\n  ").Append(Label(f));
            }

            if (row.Files.Count > 12)
            {
                sb.Append("\n  ... and ").Append(row.Files.Count - 12).Append(" more");
            }

            return sb.ToString();
        }

        private void SetBanner(Color colour, string headline, string detail)
        {
            _banner.BackColor = colour;
            _headline.Text = headline;
            _detail.Text = detail;
        }

        private void FitNoteColumn()
        {
            if (_list.Columns.Count < 6)
            {
                return;
            }

            int others = 0;
            for (int i = 0; i < 5; i++)
            {
                others += _list.Columns[i].Width;
            }

            _list.Columns[5].Width = Math.Max(160, _list.ClientSize.Width - others - 4);
        }

        // ------------------------------------------------------------------ changing the record

        /// <summary>The record to change: the one on file, or a new one that will be saved in the chosen folder.</summary>
        private BydaChecklistFile Record() => _record ?? new BydaChecklistFile();

        private void Save(BydaChecklistFile record)
        {
            if (_unreadableRecord != null)
            {
                // Saving now would replace it with a blank record, or start a second one that hides it.
                MessageBox.Show(this, $"{_unreadableRecord} couldn't be read, so this change was not saved.\n\nIf someone else is saving it, try again in a moment. Otherwise fix or remove that file first.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Reload();
                return;
            }

            string folder = record.Path != null ? Path.GetDirectoryName(record.Path)!
                : _appliesTo.SelectedItem as string ?? _drawingFolder!;
            try
            {
                record.Save(folder);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"The checklist couldn't be saved in {folder}.\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            Reload();
        }

        private void ChooseFolder()
        {
            if (_drawingFolder == null)
            {
                return;
            }

            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "The folder the Before You Dig responses are in";
                dialog.ShowNewFolderButton = false;
                string? current = _record?.ResponsesFullPath;
                dialog.SelectedPath = current != null && Directory.Exists(current) ? current : _drawingFolder;
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                BydaChecklistFile record = Record();
                SetResponses(record, dialog.SelectedPath);
                Save(record);
            }
        }

        private void ChooseFile()
        {
            if (_drawingFolder == null)
            {
                return;
            }

            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "The Before You Dig responses: the PDF, or the zip";
                dialog.Filter = "Before You Dig responses (*.pdf;*.zip)|*.pdf;*.zip";
                dialog.InitialDirectory = _drawingFolder;
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                if (BydaResponses.IsPdf(dialog.FileName))
                {
                    ChoosePdf(dialog.FileName);
                    return;
                }

                string zip = dialog.FileName;
                string target = Path.Combine(Path.GetDirectoryName(zip)!, Path.GetFileNameWithoutExtension(zip));
                DialogResult answer = MessageBox.Show(this,
                    $"Extract the responses into this folder?\n\n{target}\n\n" +
                    "Yes: extract, and use the folder (files can then be opened from the checklist and plans placed from it; nothing already there is overwritten).\n" +
                    "No: leave the zip as it is and read the list of files from it.",
                    Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Cancel)
                {
                    return;
                }

                string responses = zip;
                if (answer == DialogResult.Yes)
                {
                    try
                    {
                        BydaResponses.Extract(zip, target);
                        responses = target;
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, $"The zip couldn't be extracted, so it will be read where it is.\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }

                BydaChecklistFile record = Record();
                SetResponses(record, responses);
                Save(record);
            }
        }

        /// <summary>
        /// BYDA's PDF of the responses says who the enquiry went to and who has answered, so it
        /// sets the whole checklist: the owners, the job, the dates and the files.
        /// </summary>
        private void ChoosePdf(string path)
        {
            BydaResponsePdf pdf;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                pdf = BydaResponsePdf.ReadCached(path);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"{path} couldn't be read.\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            finally
            {
                Cursor.Current = Cursors.Default;
            }

            BydaChecklistFile record = Record();
            if (pdf.IsCombined)
            {
                record.SetFromPdf(pdf);
            }
            else
            {
                MessageBox.Show(this,
                    "This PDF isn't Before You Dig's PDF of all the responses (it has no list of asset owners), so it is recorded as a single response file.\n\n" +
                    "For the whole checklist, open the enquiry on the BYDA website and download the responses as a PDF.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            SetResponses(record, path);
            Save(record);
        }

        /// <summary>Attach the plans that carry their own position to the active drawing.</summary>
        private void PlacePlans()
        {
            string? responses = _record?.ResponsesFullPath;
            if (responses == null || _record == null || _checklist == null)
            {
                return;
            }

            if (BydaResponses.IsZip(responses))
            {
                MessageBox.Show(this,
                    "Plans can't be attached from inside a zip.\n\nChoose the PDF of the responses instead, or choose the zip again and let it be extracted.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // GDA94 unless this site's plans were last placed in GDA2020: it follows the base survey.
            MgaDatum datum = string.Equals(_record.DrawingDatum, "GDA2020", StringComparison.OrdinalIgnoreCase) ? MgaDatum.Gda2020 : MgaDatum.Gda94;
            IEnumerable<string> owners = _checklist.Rows.Where(r => r.Referred && r.Files.Count > 0).Select(r => r.Authority);
            if (BydaPlansWindow.ShowFor(this, responses, owners, datum) is MgaDatum placed)
            {
                string name = placed == MgaDatum.Gda94 ? "GDA94" : "GDA2020";
                if (!string.Equals(_record.DrawingDatum, name, StringComparison.OrdinalIgnoreCase))
                {
                    _record.DrawingDatum = name;
                    Save(_record);
                }
            }
        }

        /// <summary>Hand assignments are paths within the old responses: they mean nothing in different ones.</summary>
        private static void SetResponses(BydaChecklistFile record, string path)
        {
            if (!string.Equals(record.ResponsesFullPath, path, StringComparison.OrdinalIgnoreCase))
            {
                record.Assigned.Clear();
            }

            record.SetResponses(path);
        }

        private void PasteConfirmation()
        {
            if (_drawingFolder == null)
            {
                return;
            }

            string text;
            try
            {
                text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
            }
            catch (Exception)
            {
                text = "";
            }

            BydaConfirmation confirmation = BydaConfirmation.Parse(text);
            if (confirmation.Referrals.Count == 0)
            {
                MessageBox.Show(this,
                    "No list of asset owners was found on the clipboard.\n\n" +
                    "Open the Before You Dig enquiry confirmation (the email, or the job's page on the BYDA website), " +
                    "select everything including the table of asset owners with their referral IDs, copy it, then press Paste confirmation again.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var summary = new StringBuilder();
            summary.Append(confirmation.JobNumber != null ? $"Job {confirmation.JobNumber}" : "No job number found");
            summary.Append(confirmation.EnquiryDate is DateTime d ? $", dated {d:d MMM yyyy}" : ", no date found");
            summary.Append($"\n\n{confirmation.Referrals.Count} asset owners:\n");
            foreach (BydaReferral r in confirmation.Referrals.Take(25))
            {
                summary.Append($"\n  {r.Sequence}   {r.Authority}{(r.Status != null ? "   (" + r.Status + ")" : "")}");
            }

            if (confirmation.Referrals.Count > 25)
            {
                summary.Append($"\n  ... and {confirmation.Referrals.Count - 25} more");
            }

            bool replacing = _record != null && _record.Referrals.Count > 0;
            summary.Append(replacing ? "\n\nReplace the owners recorded now with these?" : "\n\nIs this the full list on the confirmation?");
            if (MessageBox.Show(this, summary.ToString(), Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            {
                return;
            }

            BydaChecklistFile record = Record();
            record.SetConfirmation(confirmation);
            Save(record);
        }

        /// <summary>The user chose a different folder for the record: move it there.</summary>
        private void OnAppliesToChanged()
        {
            if (_loading || _record?.Path == null || !(_appliesTo.SelectedItem is string folder))
            {
                return; // nothing saved yet: the choice is where the first save goes
            }

            string old = _record.Path;
            if (string.Equals(Path.GetDirectoryName(old), folder, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string target = Path.Combine(folder, BydaChecklistFile.FileName);
            if (File.Exists(target))
            {
                MessageBox.Show(this, $"There is already a checklist in {folder}.\n\nDelete or move that {BydaChecklistFile.FileName} first if this one should replace it.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                Reload();
                return;
            }

            try
            {
                _record.Save(folder);
                File.Delete(old);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"The checklist couldn't be moved to {folder}.\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            Reload();
        }

        // ------------------------------------------------------------------ the rows

        private void BuildMenu(ContextMenuStrip menu, System.ComponentModel.CancelEventArgs e)
        {
            menu.Items.Clear();
            object? tag = _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag : null;
            if (tag is BydaRow row)
            {
                foreach (BydaResponseFile file in row.Files.Take(15))
                {
                    menu.Items.Add("Open " + Label(file), null, (s, a) => OpenFile(file));
                }

                if (row.Files.Count > 0)
                {
                    menu.Items.Add(new ToolStripSeparator());
                }

                if (row.State == BydaRowState.NotApplicable)
                {
                    menu.Items.Add("Applies to this site after all", null, (s, a) => SetNotApplicable(row, null));
                }
                else if (row.Files.Count == 0)
                {
                    menu.Items.Add("Not applicable to this site...", null, (s, a) => AskNotApplicable(row));
                }

                if (_record != null && _record.Assigned.Values.Any(v => string.Equals(v, row.Authority, StringComparison.OrdinalIgnoreCase)))
                {
                    menu.Items.Add("Undo the files assigned to it by hand", null, (s, a) => Unassign(row));
                }
            }
            else if (tag is BydaResponseFile file && _checklist != null)
            {
                menu.Items.Add("Open", null, (s, a) => OpenFile(file));
                var fileFrom = new ToolStripMenuItem("This file is from");
                var folderFrom = new ToolStripMenuItem($"Everything in \"{file.TopFolder}\" is from");
                foreach (BydaRow owner in _checklist.Rows)
                {
                    string name = owner.Authority;
                    fileFrom.DropDownItems.Add(name, null, (s, a) => Assign(file.RelativePath, name));
                    folderFrom.DropDownItems.Add(name, null, (s, a) => Assign(file.TopFolder, name));
                }

                menu.Items.Add(fileFrom);
                if (file.TopFolder.Length > 0)
                {
                    menu.Items.Add(folderFrom);
                }
            }

            e.Cancel = menu.Items.Count == 0;
        }

        private void Assign(string path, string authority)
        {
            BydaChecklistFile record = Record();
            record.Assigned[path] = authority;
            Save(record);
        }

        private void Unassign(BydaRow row)
        {
            BydaChecklistFile record = Record();
            foreach (string key in record.Assigned.Where(p => string.Equals(p.Value, row.Authority, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToList())
            {
                record.Assigned.Remove(key);
            }

            Save(record);
        }

        private void AskNotApplicable(BydaRow row)
        {
            using (var dialog = new Form())
            {
                dialog.Text = row.Authority + " - not applicable";
                dialog.Font = Font;
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.MinimizeBox = dialog.MaximizeBox = false;
                dialog.ShowInTaskbar = false;
                dialog.ClientSize = new Size(440, 118);
                var label = new Label { Text = "Why doesn't it apply to this site? (kept on the checklist for everyone)", AutoSize = true, Location = new Point(12, 12) };
                var reason = new TextBox { Location = new Point(12, 36), Width = 416 };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(272, 78), Width = 75 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(353, 78), Width = 75 };
                dialog.Controls.AddRange(new Control[] { label, reason, ok, cancel });
                dialog.AcceptButton = ok;
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    SetNotApplicable(row, reason.Text.Trim());
                }
            }
        }

        private void SetNotApplicable(BydaRow row, string? reason)
        {
            BydaChecklistFile record = Record();
            if (reason == null)
            {
                record.NotApplicable.Remove(row.Authority);
            }
            else
            {
                record.NotApplicable[row.Authority] = reason;
            }

            Save(record);
        }

        private void OpenSelected()
        {
            object? tag = _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag : null;
            if (tag is BydaResponseFile file)
            {
                OpenFile(file);
            }
            else if (tag is BydaRow row && row.Files.Count > 0)
            {
                OpenFile(row.Files[0]);
            }
        }

        private void OpenFile(BydaResponseFile file)
        {
            string? responses = _record?.ResponsesFullPath;
            if (responses == null)
            {
                return;
            }

            // Inside a zip or the PDF there is no separate file to open: show the zip or the PDF.
            Start(BydaResponses.IsZip(responses) || BydaResponses.IsPdf(responses) ? responses
                : Path.Combine(responses, file.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
        }

        /// <summary>A file's name for the user; for one inside the PDF, with the page it starts on.</summary>
        private static string Label(BydaResponseFile file) =>
            file.FirstPage > 0 ? $"{file.RelativePath} (page {file.FirstPage})" : file.RelativePath;

        private void OpenResponses()
        {
            string? responses = _record?.ResponsesFullPath;
            if (responses != null)
            {
                Start(responses);
            }
        }

        private void Start(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"{path} couldn't be opened.\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void CopyChecklist()
        {
            if (_checklist == null)
            {
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine("Before You Dig checklist - " + DateTime.Today.ToString("d MMM yyyy"));
            sb.AppendLine(_headline.Text);
            if (_detail.Text.Length > 0)
            {
                sb.AppendLine(_detail.Text);
            }

            sb.AppendLine();
            foreach (BydaRow row in _checklist.Rows)
            {
                string state = Describe(row.State, _checklist.Overall).Item1.Substring(3);
                sb.AppendLine($"{state}\t{row.Authority}\t{row.Assets}\t{row.Sequence}\t{row.Files.Count} file(s)\t{row.Note}");
            }

            foreach (BydaResponseFile file in _checklist.Unmatched)
            {
                sb.AppendLine($"Not matched\t{file.RelativePath}");
            }

            try
            {
                Clipboard.SetText(sb.ToString());
                _status.ForeColor = SystemColors.GrayText;
                _status.Text = "Checklist copied.";
            }
            catch (Exception)
            {
                // The clipboard is busy; nothing to copy to.
            }
        }
    }
}
