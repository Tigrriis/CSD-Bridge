using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Bricscad.ApplicationServices;
using Bricscad.EditorInput;
using CsdBridge.Core.Layers;
using Teigha.DatabaseServices;

namespace CsdBridge.BricsCAD
{
    /// <summary>
    /// AICMDWHEEL: a wheel of the office's most-used commands at the pointer. Pick one and it
    /// runs, as if typed. Objects selected beforehand stay selected, so MOVE, COPY, ROTATE and
    /// the like act on them straight away. No Claude, no API key. AICMDWHEELSETUP edits the list.
    /// </summary>
    internal static class CommandWheelTool
    {
        public static void Run(Document doc, ObjectId[]? preselected)
        {
            Editor ed = doc.Editor;
            CommandWheelSettings settings = AgentRunner.Settings.LoadCommandWheel(out string path, out string? problem);
            if (problem != null)
            {
                ed.WriteMessage($"\nCSD-Bridge: could not read the command wheel file ({problem}).\n");
                return;
            }

            IReadOnlyList<CommandWheelItem> commands = settings.Usable;
            if (commands.Count == 0)
            {
                ed.WriteMessage($"\nCSD-Bridge: no commands are on the wheel yet ({path}). AICMDWHEELSETUP adds them.\n");
                return;
            }

            ObjectId[] ids = preselected ?? new ObjectId[0];
            IReadOnlyList<(int R, int G, int B)> colours = settings.Colours();
            var items = commands.Select((c, i) => new WheelItemState
            {
                Name = c.Command.Trim(),
                Color = System.Drawing.Color.FromArgb(colours[i].R, colours[i].G, colours[i].B),
            }).ToList();
            IReadOnlyList<LayerNameParts> parts = settings.WheelItems();
            string selected = ids.Length == 0 ? "" : ids.Length == 1 ? "  on the selected object" : $"  on the {ids.Length} selected objects";

            var setup = new WheelFormSetup
            {
                Title = "CSD-Bridge command wheel",
                Items = items,
                Build = o => WheelLayout.Build(parts, o),
                ReleaseToPick = settings.ReleaseToPick,
                TextSize = settings.TextSize,
                SplitOver = settings.SplitGroupsOver,
                ItemsWord = "commands",
                Caption = item => $"Run  {CommandWheelSettings.Keystrokes(item.Name).Replace('\n', ' ').Trim()}" + selected,
                IdleCaption = "Pick a command" + (ids.Length > 0 ? $"   ({ids.Length} selected)" : ""),
            };

            int picked;
            using (var wheel = new WheelForm(setup))
            {
                if (wheel.TooBig)
                {
                    ed.WriteMessage("\nCSD-Bridge: some groups have more commands than fit round the wheel on this screen. AICMDWHEELSETUP takes commands off.\n");
                }

                picked = wheel.ShowDialog() == DialogResult.OK ? wheel.PickedIndex : -1;
            }

            if (picked < 0)
            {
                return;
            }

            string keys = CommandWheelSettings.Keystrokes(commands[picked].Command);
            try
            {
                if (ids.Length > 0)
                {
                    ed.SetImpliedSelection(ids); // so the command acts on what was selected
                }

                // Runs once this command has finished, as if typed at the command line.
                doc.SendStringToExecute(keys, true, false, true);
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\nCSD-Bridge: could not run {CommandWheelSettings.CommandName(commands[picked].Command)}: {ex.Message}\n");
            }
        }

        /// <summary>Open the window that edits the wheel's commands.</summary>
        public static void Setup(Document doc)
        {
            CommandWheelSettings settings = AgentRunner.Settings.LoadCommandWheel(out _, out string? problem);
            if (problem != null)
            {
                doc.Editor.WriteMessage($"\nCSD-Bridge: could not read the command wheel file ({problem}). Saving will replace it.\n");
            }

            using (var setup = new CommandWheelSetupForm(settings))
            {
                if (setup.ShowDialog() == DialogResult.OK)
                {
                    doc.Editor.WriteMessage($"\nCSD-Bridge: {setup.SavedCount} command(s) on the wheel, saved to {setup.SavedPath}\n");
                }
            }
        }
    }
}
