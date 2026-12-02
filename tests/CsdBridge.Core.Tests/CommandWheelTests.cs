using System;
using System.IO;
using System.Linq;
using CsdBridge.Core.Layers;
using Xunit;

namespace CsdBridge.Core.Tests
{
    /// <summary>The command wheel (AICMDWHEEL): its list of commands, what gets typed, and how the wheel lays them out.</summary>
    public class CommandWheelTests
    {
        [Theory]
        [InlineData("MOVE", "MOVE\n")]
        [InlineData("  offset ", "offset\n")]
        [InlineData("ZOOM;E", "ZOOM\nE\n")]
        [InlineData("ZOOM;E;", "ZOOM\nE\n")]
        [InlineData("-LAYER;S;0;;", "-LAYER\nS\n0\n\n")]
        [InlineData("^C^CMOVE", "MOVE\n")]
        [InlineData("INSERT;\\", "INSERT\n")]
        [InlineData("TEXT\\", "TEXT")]
        [InlineData("", "")]
        [InlineData("^C^C", "")]
        public void What_is_typed_for_a_command(string command, string keys)
        {
            Assert.Equal(keys, CommandWheelSettings.Keystrokes(command));
        }

        [Fact]
        public void The_command_name_is_the_first_word_typed()
        {
            Assert.Equal("ZOOM", CommandWheelSettings.CommandName("ZOOM;E"));
            Assert.Equal("MOVE", CommandWheelSettings.CommandName("^C^CMOVE"));
        }

        [Fact]
        public void Commands_are_grouped_by_their_group_not_by_dashes_in_their_labels()
        {
            var settings = new CommandWheelSettings();
            settings.Commands.Add(new CommandWheelItem { Group = "Modify", Label = "Move", Command = "MOVE" });
            settings.Commands.Add(new CommandWheelItem { Group = "Modify", Label = "Re-gen - all", Command = "REGENALL" });
            settings.Commands.Add(new CommandWheelItem { Group = "Draw", Label = "", Command = "LINE" });
            settings.Commands.Add(new CommandWheelItem { Label = "Chat", Command = "AIPANEL" });
            settings.Commands.Add(new CommandWheelItem { Group = "Draw", Label = "Nothing to type", Command = " " });

            var items = settings.WheelItems();
            Assert.Equal(4, items.Count); // the row with nothing to type isn't on the wheel
            Assert.Equal("Re-gen - all", items[1].Label);
            Assert.Equal(new[] { "Modify" }, items[1].Terms);
            Assert.Equal("LINE", items[2].Label); // no label: the command
            Assert.Empty(items[3].Terms);

            WheelLayout layout = WheelLayout.Build(items);
            Assert.False(layout.Steps);
            WheelView view = layout.Top;
            Assert.Equal(new[] { "Modify", "Draw" }, view.Parts.Where(p => p.RoundTheRing).Select(p => p.Label));
            Assert.Equal(new[] { "Move", "Re-gen - all", "LINE", "Chat" }, view.Parts.Where(p => p.Kind == WheelPartKind.Layer).Select(p => p.Label));
            Assert.Equal(new[] { 0, 1, 2, 3 }, view.Parts.Where(p => p.Kind == WheelPartKind.Layer).Select(p => p.LayerIndex));
        }

        [Fact]
        public void Two_commands_can_have_the_same_label()
        {
            var settings = new CommandWheelSettings();
            settings.Commands.Add(new CommandWheelItem { Group = "Zoom", Label = "Extents", Command = "ZOOM;E" });
            settings.Commands.Add(new CommandWheelItem { Group = "Regen", Label = "Extents", Command = "REGEN" });

            WheelView view = WheelLayout.Build(settings.WheelItems()).Top;
            var wedges = view.Parts.Where(p => p.Kind == WheelPartKind.Layer).ToList();
            Assert.Equal(2, wedges.Count);
            Assert.NotEqual(wedges[0].Layer, wedges[1].Layer);
        }

        [Fact]
        public void Each_group_has_its_own_colour_unless_a_command_has_one()
        {
            var settings = new CommandWheelSettings();
            settings.Commands.Add(new CommandWheelItem { Group = "Draw", Command = "LINE" });
            settings.Commands.Add(new CommandWheelItem { Group = "Modify", Command = "MOVE" });
            settings.Commands.Add(new CommandWheelItem { Group = "draw", Command = "ARC" });
            settings.Commands.Add(new CommandWheelItem { Group = "Modify", Command = "COPY", Color = "1" });
            settings.Commands.Add(new CommandWheelItem { Group = "Modify", Command = "TRIM", Color = "#3366FF" });
            settings.Commands.Add(new CommandWheelItem { Group = "Modify", Command = "EXTEND", Color = "teal" });

            var colours = settings.Colours();
            Assert.Equal(colours[0], colours[2]);           // the same group, whatever the case
            Assert.NotEqual(colours[0], colours[1]);
            Assert.Equal((255, 0, 0), colours[3]);
            Assert.Equal((0x33, 0x66, 0xFF), colours[4]);
            Assert.Equal(colours[1], colours[5]);           // a colour that can't be read: the group's
            Assert.Contains(settings.Problems(), p => p.Contains("'teal'"));
        }

        [Fact]
        public void Rows_with_no_command_are_reported()
        {
            var settings = new CommandWheelSettings();
            settings.Commands.Add(new CommandWheelItem { Label = "Half done" });
            settings.Commands.Add(new CommandWheelItem { Command = "MOVE" });

            Assert.Equal(new[] { "'Half done' has no command, so it isn't on the wheel" }, settings.Problems());
        }

        [Fact]
        public void A_long_list_opens_on_the_groups()
        {
            var settings = new CommandWheelSettings();
            for (int i = 0; i < 80; i++)
            {
                settings.Commands.Add(new CommandWheelItem { Group = i % 2 == 0 ? "Even" : "Odd", Label = "Command " + i, Command = "CMD" + i });
            }

            WheelLayout layout = WheelLayout.Build(settings.WheelItems());
            Assert.True(layout.Steps);
            Assert.Equal(new[] { "Even (40)", "Odd (40)" }, layout.Top.Parts.Select(p => p.Label));
        }

        [Fact]
        public void The_shipped_file_loads_and_fits_on_one_wheel()
        {
            CommandWheelSettings settings = CommandWheelSettings.Load(Path.Combine(AppContext.BaseDirectory, "command-wheel.json"));

            Assert.InRange(settings.Usable.Count, 12, 50);
            Assert.Empty(settings.Problems());
            Assert.True(settings.ReleaseToPick);
            Assert.Contains(settings.Commands, c => c.Command == "MOVE");
            Assert.Contains(settings.Commands, c => c.Command == "OFFSET");

            WheelLayout layout = WheelLayout.Build(settings.WheelItems());
            Assert.False(layout.Steps); // every command one flick away
            Assert.False(layout.TooBig);
            Assert.Equal(new[] { "Draw", "Modify", "View", "Tools" }, layout.Top.Parts.Where(p => p.RoundTheRing).Select(p => p.Label));
        }

        [Fact]
        public void Saving_keeps_the_notes_and_tidies_the_rows()
        {
            string path = Path.Combine(Path.GetTempPath(), "csd-bridge-cmdwheel-" + Guid.NewGuid().ToString("N"), "command-wheel.json");
            try
            {
                var settings = new CommandWheelSettings { TextSize = 11 };
                settings.Commands.Add(new CommandWheelItem { Group = " Modify ", Label = "", Command = " MOVE " });
                settings.Commands.Add(new CommandWheelItem { Group = "", Label = "Unfinished", Command = "" });
                settings.Commands.Add(new CommandWheelItem { Label = "Back", Command = "ZOOM;P", Color = "#00FF00" });
                settings.Save(path);

                string text = File.ReadAllText(path);
                Assert.StartsWith("// CSD-Bridge: the commands on the command wheel", text);
                CommandWheelSettings back = CommandWheelSettings.Load(path);
                Assert.Equal(2, back.Commands.Count); // the row with no command is dropped
                Assert.Equal(("Modify", "MOVE", "MOVE"), (back.Commands[0].Group, back.Commands[0].Label, back.Commands[0].Command));
                Assert.Null(back.Commands[1].Group);
                Assert.Equal("#00FF00", back.Commands[1].Color);
                Assert.Equal(11, back.TextSize);
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
            }
        }

        /// <summary>Set CSD_BRIDGE_WHEEL_OUT to a folder to get a sketch of the shipped command wheel's layout.</summary>
        [Fact]
        public void Sketch_of_the_shipped_wheel()
        {
            string? output = Environment.GetEnvironmentVariable("CSD_BRIDGE_WHEEL_OUT");
            CommandWheelSettings settings = CommandWheelSettings.Load(Path.Combine(AppContext.BaseDirectory, "command-wheel.json"));
            WheelLayout layout = WheelLayout.Build(settings.WheelItems(), new WheelLayoutOptions
            {
                MeasureLeaf = s => s.Length * 8.5 * Rendering.StrokeFont.Advance,
                MeasureGroup = s => s.Length * 10 * Rendering.StrokeFont.Advance,
            });
            if (string.IsNullOrEmpty(output))
            {
                return;
            }

            Directory.CreateDirectory(output!);
            File.WriteAllBytes(Path.Combine(output!, "command-wheel.png"), LayerWheelTests.Sketch(layout, layout.Top, (int)(layout.LargestRadius * 2) + 40, null));
        }

        [Fact]
        public void The_layer_wheel_still_groups_by_layer_name()
        {
            // The layer wheel now goes through the same builder as the command wheel.
            WheelLayout layout = WheelLayout.Build(new[] { "AE CIV PLN - KERB NEW", "AE CIV HTC - CONCRETE NEW" }, 3);
            Assert.Equal("AE CIV", layout.Top.CentreLabel);
            Assert.Equal("AE CIV PLN - KERB NEW", layout.Find("ae civ pln - kerb new")!.Layer);
        }
    }
}
