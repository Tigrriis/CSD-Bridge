using System;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bricscad.ApplicationServices;
using Bricscad.Ribbon;
using Bricscad.Windows;
using CadApp = Bricscad.ApplicationServices.Application;

namespace CsdBridge.BricsCAD
{
    /// <summary>
    /// Adds a "CSD-Bridge" tab to the BricsCAD ribbon:
    ///   Claude panel:   Chat | Draft | Routines | History (large), New chat / Status / API key (small)
    ///   Sheets panel:   Sheet register | Scale Bars | VP layers (run in the add-in, no Claude call)
    ///   Wheels panel:   Layer wheel | Command wheel (large), Wheel layers / Wheel commands (small)
    ///                   (run in the add-in, no Claude call)
    ///   Long sections panel: Hatch pipes (runs in the add-in, no Claude call)
    /// The ribbon is optional: if it is turned off, the commands still work. BricsCAD
    /// rebuilds the ribbon without add-in tabs when the workspace changes or the Customize
    /// dialog is closed, so the add-in keeps an eye out and puts its tab back; AIRIBBON
    /// does the same by hand.
    ///
    /// BricsCAD exposes its ribbon through ComponentManager.Ribbon. RibbonServices'
    /// RibbonPaletteSet (the AutoCAD route) can be null even while the ribbon shows.
    /// </summary>
    internal static class RibbonSetup
    {
        private const string TabId = "CSDBRIDGE_TAB";
        private static bool _waitingForRibbon;
        private static bool _waitingForIdle;
        private static bool _watchingWorkspace;
        private static bool _watchingForRebuild;
        private static int _lastLooked;

        /// <summary>Called at startup. Adds the tab now, or as soon as the ribbon exists.</summary>
        public static void Initialize()
        {
            try
            {
                if (!_watchingWorkspace)
                {
                    _watchingWorkspace = true;
                    CadApp.SystemVariableChanged += OnSystemVariableChanged;
                }

                // BricsCAD drops the tab whenever it rebuilds the ribbon: keep putting it back.
                if (!_watchingForRebuild)
                {
                    _watchingForRebuild = true;
                    CadApp.Idle += OnIdleLookForTab;
                }

                if (GetRibbon() != null)
                {
                    AddTab();
                    return;
                }

                // Not built yet (e.g. loaded at startup): try again once BricsCAD is idle,
                // and when the ribbon palette is created.
                if (!_waitingForIdle)
                {
                    _waitingForIdle = true;
                    CadApp.Idle += OnFirstIdle;
                }

                if (!_waitingForRibbon)
                {
                    _waitingForRibbon = true;
                    RibbonServices.RibbonPaletteSetCreated += OnRibbonCreated;
                }
            }
            catch (Exception)
            {
                // The ribbon is a convenience; never let it stop the add-in loading.
            }
        }

        /// <summary>
        /// Add the tab if it isn't there. With <paramref name="activate"/>, also switch the
        /// ribbon to it (used by AIRIBBON). Returns a message for the command line.
        /// </summary>
        public static string AddTab(bool activate = false)
        {
            try
            {
                RibbonControl? ribbon = GetRibbon();
                if (ribbon == null)
                {
                    return "BricsCAD didn't give the add-in access to the ribbon. If the ribbon is off, turn it on with RIBBON and run AIRIBBON again.";
                }

                RibbonTab? existing = ribbon.FindTab(TabId);
                if (existing != null)
                {
                    existing.IsVisible = true;
                    if (activate)
                    {
                        ribbon.ActiveTab = existing;
                    }

                    return "the CSD-Bridge ribbon tab is already there" + (activate ? " (switched to it)." : ".");
                }

                var source = new RibbonPanelSource { Id = "CSDBRIDGE_PANEL", Name = "Claude", Title = "Claude" };
                source.Items.Add(Button("Chat", "AIPANEL", "Open the Claude chat panel", "chat", large: true));
                source.Items.Add(Button("Draft", "AIDRAFT", "Ask Claude to draw or change something (command line)", "draft", large: true));
                source.Items.Add(Button("Routines", "AIROUTINES", "Saved routines: run, create, edit and share standard procedures", "routines", large: true));
                source.Items.Add(Button("History", "AIHISTORY", "Every request to Claude and what it did", "history", large: true));

                var stack = new RibbonRowPanel();
                stack.Items.Add(Button("New chat", "AIRESET", "Start a new conversation for this drawing", "newchat", large: false));
                stack.Items.Add(new RibbonRowBreak());
                stack.Items.Add(Button("Status", "AISTATUS", "Show the model, API key source and settings", "status", large: false));
                stack.Items.Add(new RibbonRowBreak());
                stack.Items.Add(Button("API key", "AIKEY", "Set or remove the Anthropic API key", "key", large: false));
                source.Items.Add(stack);

                var tab = new RibbonTab { Id = TabId, Name = "CSD-Bridge", Title = "CSD-Bridge" };
                tab.Panels.Add(new RibbonPanel { Source = source });

                var sheets = new RibbonPanelSource { Id = "CSDBRIDGE_SHEETS", Name = "Sheets", Title = "Sheets" };
                sheets.Items.Add(Button("Sheet register", "AISHEETS", "Title block details, revisions and the sheet index for every layout, in place of the title block spreadsheet (no Claude call, no cost)", "sheets", large: true));
                sheets.Items.Add(Button("Scale Bars", "AISCALEBARS", "Add a scale bar to every layout for each viewport scale (no Claude call, no cost)", "scalebar", large: true));
                sheets.Items.Add(Button("VP layers", "AIVPLAYERS", "Show or hide layers in the viewports of many layouts at once: a grid of layers × layouts (no Claude call, no cost)", "vplayers", large: true));
                tab.Panels.Add(new RibbonPanel { Source = sheets });

                var wheels = new RibbonPanelSource { Id = "CSDBRIDGE_LAYERS", Name = "Wheels", Title = "Wheels" };
                wheels.Items.Add(Button("Layer wheel", "AILAYERWHEEL", "A wheel of layers at the pointer: pick one to make it current, or to move the selected objects to it. Give it a keyboard shortcut in CUSTOMIZE (no Claude call, no cost)", "layerwheel", large: true));
                wheels.Items.Add(Button("Command wheel", "AICMDWHEEL", "A wheel of the office's most-used commands at the pointer: pick one and it runs, on the selected objects if any. Give it a keyboard shortcut in CUSTOMIZE (no Claude call, no cost)", "commandwheel", large: true));
                var wheelSetup = new RibbonRowPanel();
                wheelSetup.Items.Add(Button("Wheel layers", "AILAYERWHEELSETUP", "Choose which layers are on the layer wheel", "layerwheelsetup", large: false));
                wheelSetup.Items.Add(new RibbonRowBreak());
                wheelSetup.Items.Add(Button("Wheel commands", "AICMDWHEELSETUP", "Edit the commands on the command wheel", "commandwheelsetup", large: false));
                wheels.Items.Add(wheelSetup);
                tab.Panels.Add(new RibbonPanel { Source = wheels });

                var site = new RibbonPanelSource { Id = "CSDBRIDGE_SITE", Name = "Site", Title = "Site" };
                site.Items.Add(Button("Number parking", "AIPARKNUM", "Number the parking spaces a picked polyline runs through, in order along it: MText at the middle of each closed polyline on the parking layer (no Claude call, no cost)", "parknum", large: true));
                site.Items.Add(Button("Parking setup", "AIPARKSETUP", "The parking space layer, number layer, text height and annotative scale", "parksetup", large: false));
                site.Items.Add(Button("BYDA", "AIBYDA", "Before You Dig checklist: every asset owner expected for this site and whether its response has arrived (no Claude call, no cost)", "byda", large: true));
                tab.Panels.Add(new RibbonPanel { Source = site });

                var longSections = new RibbonPanelSource { Id = "CSDBRIDGE_LONGSECTIONS", Name = "Long sections", Title = "Long sections" };
                longSections.Items.Add(Button("Hatch pipes", "AIPIPEHATCH", "Hatch the sewer and stormwater pipes in every long section layout (no Claude call, no cost)", "pipehatch", large: true));
                tab.Panels.Add(new RibbonPanel { Source = longSections });

                var geotech = new RibbonPanelSource { Id = "CSDBRIDGE_GEOTECH", Name = "Geotech", Title = "Geotech" };
                geotech.Items.Add(Button("Slope section", "AISLOPE", "Cut a section through the existing and design surfaces, build the soil profile from the boreholes and find the critical slip circle (APSoil's analysis; no Claude call, no cost)", "slope", large: true));
                geotech.Items.Add(Button("Borehole", "AIBOREHOLE", "Log a borehole at its location, or edit one (no Claude call, no cost)", "borehole", large: true));
                var geotechSmall = new RibbonRowPanel();
                geotechSmall.Items.Add(Button("Import report", "AIBOREHOLEIMPORT", "Read the boreholes from a geotechnical report PDF with Claude and place them, with their soil units (one Claude call)", "borehole", large: false));
                geotechSmall.Items.Add(new RibbonRowBreak());
                geotechSmall.Items.Add(Button("Slope setup", "AISLOPESETUP", "The surfaces, soil units and analysis settings for this drawing", "slopesetup", large: false));
                geotech.Items.Add(geotechSmall);
                tab.Panels.Add(new RibbonPanel { Source = geotech });
                ribbon.Tabs.Add(tab);
                if (activate)
                {
                    ribbon.ActiveTab = tab;
                }

                return "added the CSD-Bridge ribbon tab" + (activate ? " and switched to it." : ".");
            }
            catch (Exception ex)
            {
                return "could not add the ribbon tab: " + ex.Message;
            }
        }

        private static RibbonControl? GetRibbon()
        {
            try
            {
                RibbonControl? ribbon = ComponentManager.Ribbon;
                if (ribbon != null)
                {
                    return ribbon;
                }
            }
            catch (Exception)
            {
                // fall through to the AutoCAD-style route
            }

            try
            {
                return RibbonServices.RibbonPaletteSet?.RibbonControl;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void OnFirstIdle(object? sender, EventArgs e)
        {
            CadApp.Idle -= OnFirstIdle;
            _waitingForIdle = false;
            if (GetRibbon() != null)
            {
                AddTab();
            }
        }

        private static void OnRibbonCreated(object? sender, EventArgs e)
        {
            RibbonServices.RibbonPaletteSetCreated -= OnRibbonCreated;
            _waitingForRibbon = false;
            AddTab();
        }

        /// <summary>
        /// Every few seconds while BricsCAD is idle: if the ribbon is there and the tab isn't
        /// (closing the Customize dialog, reloading a menu and switching workspace all rebuild
        /// the ribbon without it), add it again.
        /// </summary>
        private static void OnIdleLookForTab(object? sender, EventArgs e)
        {
            int now = Environment.TickCount;
            if (unchecked(now - _lastLooked) < 3000)
            {
                return;
            }

            _lastLooked = now;
            try
            {
                RibbonControl? ribbon = GetRibbon();
                if (ribbon != null && ribbon.FindTab(TabId) == null)
                {
                    AddTab();
                }
            }
            catch (Exception)
            {
                // The ribbon is a convenience; try again next time.
            }
        }

        /// <summary>A workspace switch rebuilds the ribbon without our tab; put it back.</summary>
        private static void OnSystemVariableChanged(object? sender, SystemVariableChangedEventArgs e)
        {
            if (string.Equals(e.Name, "WSCURRENT", StringComparison.OrdinalIgnoreCase))
            {
                AddTab();
            }
        }

        private static RibbonButton Button(string text, string command, string toolTip, string icon, bool large)
        {
            var button = new RibbonButton
            {
                Id = "CSDBRIDGE_" + command,
                Name = text,
                Text = text,
                ToolTip = toolTip,
                ShowText = true,
                Size = large ? RibbonItemSize.Large : RibbonItemSize.Standard,
                ButtonStyle = large ? RibbonButtonStyle.LargeWithText : RibbonButtonStyle.SmallWithText,
                CommandHandler = CommandHandler.Instance,
                CommandParameter = command,
            };

            ImageSource? small = LoadIcon(icon, 16);
            ImageSource? big = LoadIcon(icon, 32);
            button.ShowImage = small != null || big != null;
            if (small != null)
            {
                button.Image = small;
            }

            if (big != null)
            {
                button.LargeImage = big;
            }

            return button;
        }

        /// <summary>Icons are embedded PNGs (see tools/icons/make_icons.py).</summary>
        private static ImageSource? LoadIcon(string name, int size)
        {
            try
            {
                Stream? stream = typeof(RibbonSetup).Assembly.GetManifestResourceStream($"CsdBridge.BricsCAD.Resources.{name}_{size}.png");
                if (stream == null)
                {
                    return null;
                }

                using (stream)
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception)
            {
                return null; // text-only button
            }
        }

        /// <summary>Runs a ribbon button's command.</summary>
        private sealed class CommandHandler : ICommand
        {
            public static readonly CommandHandler Instance = new CommandHandler();

            public event EventHandler? CanExecuteChanged
            {
                add { }
                remove { }
            }

            public bool CanExecute(object? parameter) => true;

            public void Execute(object? parameter)
            {
                try
                {
                    // The ribbon passes the clicked button, not its CommandParameter.
                    string? command = parameter as string ?? (parameter as RibbonCommandItem)?.CommandParameter as string;
                    switch (command)
                    {
                        // Windows open directly, so they also work while a request is running.
                        case "AIPANEL":
                            ChatPalette.Show();
                            return;
                        case "AIHISTORY":
                            HistoryWindow.ShowWindow();
                            return;
                        case "AIROUTINES":
                            Routines.RoutinesWindow.ShowWindow();
                            return;
                        case "AIVPLAYERS":
                            ViewportLayersWindow.ShowWindow();
                            return;
                        case "AISHEETS":
                            SheetManagerWindow.ShowWindow();
                            return;
                        case "AIBYDA":
                            BydaWindow.ShowWindow();
                            return;
                        case null:
                            Say($"the ribbon button gave no command ({parameter?.GetType().FullName ?? "nothing"} was passed). Type the command instead.");
                            return;
                        default:
                            Document? doc = CadApp.DocumentManager.MdiActiveDocument;
                            if (doc == null)
                            {
                                return; // no drawing open
                            }

                            doc.SendStringToExecute(command + " ", true, false, true);
                            return;
                    }
                }
                catch (Exception ex)
                {
                    // A failed click shouldn't take anything else down, but say why it did nothing.
                    Say("the ribbon button failed: " + ex.Message);
                }
            }

            private static void Say(string message)
            {
                try
                {
                    CadApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\nCSD-Bridge: " + message + "\n");
                }
                catch (Exception)
                {
                    // Nowhere to report it.
                }
            }
        }
    }
}
