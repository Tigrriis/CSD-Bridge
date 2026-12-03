using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CsdBridge.Core.Civil;

namespace CsdBridge.Core.Layers
{
    /// <summary>One command on the command wheel.</summary>
    public sealed class CommandWheelItem
    {
        /// <summary>The group it sits in on the wheel ("Modify"). Empty = straight off the middle.</summary>
        [JsonPropertyName("group")]
        public string? Group { get; set; }

        /// <summary>What the wheel shows ("Offset").</summary>
        [JsonPropertyName("label")]
        public string Label { get; set; } = "";

        /// <summary>
        /// What is typed at the command line: a command ("OFFSET"), or several steps with ";" for
        /// Enter ("ZOOM;E"). Enter is added at the end unless the text ends with "\" (leave the
        /// command waiting for input) or already ends with ";".
        /// </summary>
        [JsonPropertyName("command")]
        public string Command { get; set; } = "";

        /// <summary>Its colour on the wheel: a CAD colour number ("30") or "#RRGGBB". Empty = its group's colour.</summary>
        [JsonPropertyName("color")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Color { get; set; }
    }

    /// <summary>
    /// The commands on the AICMDWHEEL wheel. Loaded from command-wheel.json, one file for the
    /// whole office, like the layer wheel's.
    /// </summary>
    public sealed class CommandWheelSettings
    {
        [JsonPropertyName("commands")]
        public List<CommandWheelItem> Commands { get; set; } = new List<CommandWheelItem>();

        /// <summary>Letting go of a key while the pointer is on a command runs it (hold the shortcut, flick, release).</summary>
        [JsonPropertyName("release_to_pick")]
        public bool ReleaseToPick { get; set; } = true;

        /// <summary>Text size in points.</summary>
        [JsonPropertyName("text_size")]
        public double TextSize { get; set; } = 9;

        /// <summary>With too many commands to show at once, a group with more than this is split by the first word of their labels. 0 never splits.</summary>
        [JsonPropertyName("split_groups_over")]
        public int SplitGroupsOver { get; set; } = 40;

        // ------------------------------------------------------------------ the file

        public static CommandWheelSettings Load(string path)
        {
            CommandWheelSettings settings =
                JsonSerializer.Deserialize<CommandWheelSettings>(File.ReadAllText(path), RoadConventions.JsonOptions)
                ?? throw new InvalidDataException($"{path} is empty.");
            settings.Commands = (settings.Commands ?? new List<CommandWheelItem>()).Where(c => c != null).ToList();
            return settings;
        }

        /// <summary>Write the file, with the notes at the top that explain it. Rows with no command are left out.</summary>
        public void Save(string path)
        {
            var options = new JsonSerializerOptions(RoadConventions.JsonOptions) { WriteIndented = true };
            var copy = new CommandWheelSettings
            {
                ReleaseToPick = ReleaseToPick,
                TextSize = TextSize,
                SplitGroupsOver = SplitGroupsOver,
                Commands = Commands
                    .Where(c => !string.IsNullOrWhiteSpace(c.Command))
                    .Select(c => new CommandWheelItem
                    {
                        Group = string.IsNullOrWhiteSpace(c.Group) ? null : c.Group!.Trim(),
                        Label = string.IsNullOrWhiteSpace(c.Label) ? c.Command.Trim() : c.Label.Trim(),
                        Command = c.Command.Trim(),
                        Color = string.IsNullOrWhiteSpace(c.Color) ? null : c.Color!.Trim(),
                    })
                    .ToList(),
            };

            string? folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllText(path, Header + JsonSerializer.Serialize(copy, options) + "\n");
        }

        public const string Header =
            "// CSD-Bridge: the commands on the command wheel (AICMDWHEEL).\n" +
            "//\n" +
            "// AICMDWHEEL opens a wheel of commands at the pointer; pick one and it runs. Objects\n" +
            "// selected beforehand stay selected, so MOVE, COPY and the like work on them straight\n" +
            "// away. AICMDWHEELSETUP edits this list in a window; it can also be edited by hand.\n" +
            "//\n" +
            "// Each command has:\n" +
            "//   group    the ring it sits in (\"Draw\", \"Modify\"...). Leave it out to hang the\n" +
            "//            command straight off the middle.\n" +
            "//   label    what the wheel shows\n" +
            "//   command  what is typed at the command line, then Enter. \";\" is Enter, as in menu\n" +
            "//            macros: \"ZOOM;E\" zooms to extents. End with a backslash (written \"\\\\\" in\n" +
            "//            this file) to leave the command waiting for you instead of pressing\n" +
            "//            Enter.\n" +
            "//   color    optional: a CAD colour number (\"30\") or \"#RRGGBB\". Left out, each group\n" +
            "//            has its own colour.\n" +
            "// They go round the wheel clockwise from the top, in this order. Up to about 50 are\n" +
            "// shown at once; with more, the wheel opens on the groups.\n" +
            "//\n" +
            "// To share one file across the office, put it on a network drive and set\n" +
            "// \"command_wheel_file\" in %APPDATA%\\CsdBridge\\settings.json on each PC (the setup\n" +
            "// window's \"Change file\" button does this).\n";

        // ------------------------------------------------------------------ the wheel

        /// <summary>The commands that can go on the wheel: those with something to type.</summary>
        [JsonIgnore]
        public IReadOnlyList<CommandWheelItem> Usable =>
            Commands.Where(c => !string.IsNullOrWhiteSpace(c.Command)).ToList();

        /// <summary>
        /// The usable commands as the wheel groups them: the group, and the label (the command
        /// itself when there is no label). Each is known by its place in <see cref="Usable"/>,
        /// so two commands may have the same label.
        /// </summary>
        public IReadOnlyList<LayerNameParts> WheelItems() =>
            Usable.Select((c, i) => new LayerNameParts(
                string.IsNullOrWhiteSpace(c.Group) ? Array.Empty<string>() : new[] { c.Group!.Trim() },
                string.IsNullOrWhiteSpace(c.Label) ? c.Command.Trim() : c.Label.Trim(),
                i.ToString(CultureInfo.InvariantCulture)))
            .ToList();

        /// <summary>
        /// What to type at the command line for a command: ";" becomes Enter, a leading "^C^C"
        /// (cancel, in menu macros) is dropped since nothing is running when the wheel closes,
        /// and Enter is added at the end unless the text ends with ";" or "\".
        /// </summary>
        public static string Keystrokes(string command)
        {
            string text = (command ?? "").Trim();
            while (text.StartsWith("^C", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring(2);
            }

            text = text.TrimStart();
            if (text.Length == 0)
            {
                return "";
            }

            bool wait = text.EndsWith("\\", StringComparison.Ordinal);
            if (wait)
            {
                text = text.Substring(0, text.Length - 1);
            }

            var keys = new StringBuilder(text.Replace(';', '\n'));
            if (!wait && keys.Length > 0 && keys[keys.Length - 1] != '\n')
            {
                keys.Append('\n');
            }

            return keys.ToString();
        }

        /// <summary>The first word typed, for messages: "ZOOM" for "ZOOM;E".</summary>
        public static string CommandName(string command)
        {
            string keys = Keystrokes(command);
            int end = keys.IndexOfAny(new[] { '\n', ' ' });
            return (end < 0 ? keys : keys.Substring(0, end)).Trim();
        }

        // ------------------------------------------------------------------ colours

        /// <summary>Colours for the groups, in order; muted so text reads on them.</summary>
        private static readonly (int R, int G, int B)[] GroupColours =
        {
            (70, 130, 215), (225, 140, 50), (60, 165, 105), (150, 100, 210),
            (40, 160, 175), (205, 80, 95), (175, 160, 60), (120, 125, 140),
        };

        /// <summary>
        /// The colour of each usable command: its own if it has one that can be read, else its
        /// group's (each group gets the next colour, in the order the groups first appear).
        /// </summary>
        public IReadOnlyList<(int R, int G, int B)> Colours()
        {
            var groups = new List<string>();
            var colours = new List<(int, int, int)>();
            foreach (CommandWheelItem item in Usable)
            {
                if (TryColour(item.Color, out (int R, int G, int B) own))
                {
                    colours.Add(own);
                    continue;
                }

                string group = (item.Group ?? "").Trim();
                int index = groups.FindIndex(g => string.Equals(g, group, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    groups.Add(group);
                    index = groups.Count - 1;
                }

                colours.Add(GroupColours[index % GroupColours.Length]);
            }

            return colours;
        }

        /// <summary>A colour from a CAD colour number (1 to 255) or "#RRGGBB".</summary>
        public static bool TryColour(string? text, out (int R, int G, int B) colour)
        {
            colour = default;
            string t = (text ?? "").Trim();
            if (t.Length == 0)
            {
                return false;
            }

            if (t.StartsWith("#", StringComparison.Ordinal) && t.Length == 7
                && int.TryParse(t.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            {
                colour = ((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
                return true;
            }

            if (int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out int aci) && aci >= 1 && aci <= 255)
            {
                colour = AciColors.Rgb(aci);
                return true;
            }

            return false;
        }

        // ------------------------------------------------------------------ checks

        /// <summary>What is wrong with the list, one line each: rows with no command, colours that can't be read.</summary>
        public IReadOnlyList<string> Problems()
        {
            var problems = new List<string>();
            for (int i = 0; i < Commands.Count; i++)
            {
                CommandWheelItem c = Commands[i];
                string name = string.IsNullOrWhiteSpace(c.Label) ? $"row {i + 1}" : $"'{c.Label.Trim()}'";
                if (string.IsNullOrWhiteSpace(c.Command))
                {
                    problems.Add($"{name} has no command, so it isn't on the wheel");
                }

                if (!string.IsNullOrWhiteSpace(c.Color) && !TryColour(c.Color, out _))
                {
                    problems.Add($"{name}: colour '{c.Color!.Trim()}' isn't a colour number (1 to 255) or #RRGGBB, so its group's colour is used");
                }
            }

            return problems;
        }
    }
}
