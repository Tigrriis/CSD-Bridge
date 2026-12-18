# CSD-Bridge

A BricsCAD add-in that lets you ask Claude to draft in the open drawing ("draw a 6 m x 4 m slab
outline on S-CONC with a 2.4 m grid, and dimension it"). The add-in calls the Claude API itself.
There is no MCP server and no Claude desktop app in the loop.

```
BricsCAD ── CSD-Bridge add-in ── Claude API
              │  agent loop + drafting, annotation, geometry and road tools
              └─ draws, edits, asks you to pick points / select objects
```

## What it does

- **AIDRAFT** (command line) or **AIPANEL** (dockable chat panel): describe what you want.
  Both are also on the **CSD-Bridge ribbon tab**.
- **Routines** (ribbon, or `AIROUTINES`): saved, reusable procedures with inputs. Do a job once with
  Claude in the chat, then save the chat as a routine: Claude writes it up with its inputs and steps, and
  you check it before it's saved. Run it later on any drawing by filling in a few values. Routines can be
  shared with the office. See [Routines](#routines).
- **AIHISTORY** opens a history window:
  - every request, across all drawings and days, searchable
  - each one's full detail: what you asked, every step Claude took, its reply, the result and
    token use
  - updates live while a request runs
  - "Run again", "Edit in chat" and "Copy request" buttons
- Claude reads the drawing setup (units, layers, blocks, styles), plans the geometry, then draws it
  in batches: lines, polylines, circles, arcs, text, mtext, multileaders, tables, every dimension type
  (linear, aligned, radius, diameter, angular, arc length, ordinate, and chains or baselines of them),
  and block inserts with attribute values.
- It can edit by handle (move, copy/array, rotate, scale, erase, change layer/colour), and change what
  existing annotation says without redrawing it: text, block attribute values, dimension text,
  multileaders and table cells.
- **Named styles.** Text, dimensions, multileaders and tables can each use any style in the drawing,
  not just the current one. Claude sees each style's text height, arrow size and scale.
- **Annotation along an alignment:** chainage ticks and labels, tangent points and curve radii, and
  set-out points with a coordinate table (see [Annotation](#annotation) below).
- **It checks its own layout.** `view_drawing` gives Claude a picture of the area it worked on and a
  list of labels that overlap, so it can move them before it says it is done.
- **Exact geometry, not mental arithmetic.** Claude decides *what* to do; BricsCAD's own geometry
  engine works out *where*:
  - `calculate` for sums and trigonometry
  - `offset_entities` for cover lines, wall thicknesses and setbacks
  - `intersect` for where things meet, including when extended
  - `measure` for lengths, areas, closest points and distances
  - `points_on_curve` for set-out by divisions, spacing or distances
  - `trim_extend`, `fillet` (e.g. kerb returns) and `join_curves` (closed outlines) for clean finished linework
  - `hatch` by closed outline, by picking a point inside an area, or by explicit outline
  - `offset_by_chainage` for road lines built exactly from an alignment (constant offsets keep true arcs,
    tapers are straight), and `analyse_offsets` to read the offsets and widenings of existing lines
    such as CSD's exported code strings, ignoring the chords between CSD's sample sections
- It can **ask you to click a point or select objects** mid-request, which an external MCP
  client can't do naturally.
- Objects you select *before* asking are passed in as context ("dimension these").
- Conversations are per drawing, so follow-ups work ("make it 300 wider").
- The whole request is **one UNDO step**. Esc or Stop cancels.
- **Civil Site Design.** Claude can drive CSD's dialogs from inside BricsCAD (see
  [Civil Site Design](#civil-site-design) below), and design vertical profiles with exact
  optimisation rather than guessing levels.
- **Layer wheel** (`AILAYERWHEEL`, made for a keyboard shortcut): a wheel of the office's layers at the
  pointer. Pick one to make it current, or to move the selected objects to it. No Claude call. See
  [Layer wheel](#layer-wheel).
- **Command wheel** (`AICMDWHEEL`, also made for a shortcut): the office's most-used commands on a wheel at the
  pointer. Pick one and it runs, on the selected objects if any. See [Command wheel](#command-wheel).
- **Before You Dig checklist** (`AIBYDA`): every asset owner expected for the site against the responses
  that have actually arrived, with a banner that says when no enquiry is recorded at all, read straight from
  the PDF of responses BYDA lets you download. **Place plans** then attaches the owners' plans where they
  belong in the drawing: the ones that carry their own position, and Telstra's, fitted by their property
  boundaries. No Claude call.
  See [Before You Dig checklist](#before-you-dig-checklist).
- Claude can only use these tools. It cannot run arbitrary commands, LISP, scripts or open files.

## Status

This is a working scaffold for exploration, not a finished product.

| Part | State |
|---|---|
| Core (agent loop, tools, validation) | Built and unit-tested: 447 tests, including the full loop run against the real Anthropic SDK with canned API responses |
| BricsCAD add-in, V26 (.NET 8) | Compiles against BricsCAD V26 reference assemblies. **Not yet run inside BricsCAD.** |
| BricsCAD add-in, V24/V25 (.NET Framework 4.8) | Same source. **Not yet compiled** (needs V25's `BrxMgd.dll`/`TD_Mgd.dll` on Windows). |
| Live Claude API | **Not yet called**: the build machine had no API key. Run the CLI harness first (below). |

See [docs/architecture.md](docs/architecture.md) for the design, and "First things to test" there.

## Repository layout

```
src/CsdBridge.Core/        CAD-independent: Claude agent loop, tool schemas, input validation,
                           in-memory drawing + DXF preview (netstandard2.0 + net8.0)
src/CsdBridge.BricsCAD/    The add-in: commands, chat panel, BricsCAD drawing host, settings
  Csd/                     Civil Site Design tools: commands, dialogs, ground sampling
  Geotech/                 Slope section, borehole and slope set-up commands and dialogs
  Routines/                Routines window, editor and run dialog
src/CsdBridge.Core/Civil/  Vertical profile designer (exact optimisation) and checks
src/CsdBridge.Core/Routines/ Routine files, the routines library, run prompts, save_routine
src/CsdBridge.Core/Sheets/ Sheet register: layout naming, revisions, title block values, CSV
src/CsdBridge.Core/Geotech/ Slope stability (APSoil's slip circle engine), soil profile from boreholes, section drawing
src/CsdBridge.Core/Byda/   Before You Dig checklist: responses PDF reader, response matching, the record file, plan positions (MGA), fitting plans by their property boundaries
tools/CsdBridge.Cli/       Try prompts without BricsCAD; writes a DXF preview
tools/icons/               Generates the ribbon icons (Python + Pillow)
tests/CsdBridge.Core.Tests Unit tests (no API key or BricsCAD needed)
install/                   Update script (pull, build, install) and autoload registration
docs/architecture.md       Design notes, threading, caching, risks, roadmap
```

## Quick start

### 1. Try it without BricsCAD (any OS)

Needs the .NET 8 SDK and an Anthropic API key from https://console.anthropic.com. Run these
from the repo folder (`cd CSD-Bridge` after cloning). In Windows PowerShell:

```powershell
$env:ANTHROPIC_API_KEY = "sk-ant-api03-..."
```

(On macOS/Linux: `export ANTHROPIC_API_KEY=sk-ant-api03-...`.)

```bash
dotnet run --project tools/CsdBridge.Cli -- --standards src/CsdBridge.BricsCAD/office-standards.md "Draw a 6000 x 4000 slab outline with grid lines at 2400 centres both ways, labelled, and dimension the overall size"
```

This draws into an in-memory drawing and writes `preview.dxf`; open it in BricsCAD to look.
Run with no prompt for an interactive session. `pick_point` and `select_entities` prompt in
the console. It is the quickest way to tune prompts, tool descriptions and office standards.

To try a routine: `--routine "path\to\Routine.md" --input road=MC01 --input max_grade=7` (defaults fill
the other inputs). With `--routines <folder>`, `--routine` also takes a routine's name, and when you ask
Claude to save a routine it is written straight to that folder (there's no review step in the CLI).

### 2. Build the add-in (Windows, BricsCAD installed)

From the repo folder:

```bash
dotnet build src/CsdBridge.BricsCAD -c Release
```

The build finds the newest BricsCAD under `C:\Program Files\Bricsys` and prints which one it
used. V24/V25 build for .NET Framework 4.8 and V26 onwards for .NET 8. To pick a version, add
`-p:BricsCADVersion=25`. If BricsCAD is installed elsewhere, add
`-p:BricsCADDir="D:\Apps\BricsCAD V25 en_US"`. If it can't find BricsCAD, the build stops
with one message listing the BricsCAD folders it did find.

The output goes to `src/CsdBridge.BricsCAD/bin/Release/V<version>/`. V26 and later need the
x64 .NET 8 Desktop Runtime on the user's machine.

### 3. Load it

1. In BricsCAD: `NETLOAD`, then pick `CsdBridge.BricsCAD.dll` from the output folder.
2. `AIKEY`, then paste your Anthropic API key. It is stored encrypted for your Windows account.
3. `AIPANEL` opens the chat panel, or use `AIDRAFT` on the command line.

To load automatically at startup:
`install\Register-Autoload.ps1 -DllPath <full path to dll> -BricsCADVersion 25`.

### 4. Updating after changes

From the repo folder:

```bash
powershell -ExecutionPolicy Bypass -File install\Update.ps1
```

The script does four things:
- pulls the latest code
- builds for the newest BricsCAD installed (BricsCAD can stay open while it builds)
- if the add-in is in use, asks you to close BricsCAD
- copies the build to `C:\CsdBridge`

Then start BricsCAD again, and `NETLOAD` unless autoload is registered. Useful options:
- `-BricsCADVersion 25` builds for a specific version.
- `-RegisterAutoload` also sets up loading at startup.
- `-InstallDir D:\Tools\CsdBridge` installs somewhere else.
- `-SkipPull` builds what you already have, without pulling.

The update doesn't touch your API key or `settings.json`. If `C:\CsdBridge\office-standards.md`
was edited, the old copy is saved as `office-standards.md.bak`. To keep edits across updates,
make them in `src\CsdBridge.BricsCAD\office-standards.md`, or point `standards_file` at a
shared copy. Changes to `settings.json` or the standards file need no rebuild: just run
`AIRESET`.

### 5. Automatic updates (optional)

```bash
powershell -ExecutionPolicy Bypass -File install\Register-AutoUpdate.ps1
```

This creates a Windows scheduled task, "CSD-Bridge auto-update", that runs `Update.ps1 -Unattended`
when you log in and daily at 07:30 (`-DailyAt 12:30` to change). Each run does one of four things:
- If nothing has changed, it does nothing.
- If BricsCAD has the add-in loaded, it skips and tries again next time.
- Otherwise it builds and installs the update, and BricsCAD uses it from its next start.
- If the build fails, it leaves the installed add-in untouched.

Each run is logged to `%LOCALAPPDATA%\CsdBridge\logs\update.log`. To run it now, use
`Start-ScheduledTask -TaskName 'CSD-Bridge auto-update'`. To turn it off, run the same script
with `-Remove`.

## Commands

| Command | What it does |
|---|---|
| `AIDRAFT` | Ask Claude on the command line. Uses any pre-selected objects as context. |
| `AIPANEL` | Open the chat panel (Enter sends, Shift+Enter for a new line, Stop cancels) |
| `AIROUTINES` | Open the Routines window: run, create, edit, rename, duplicate or delete routines |
| `AIHISTORY` | Open the history window: every request and what Claude did |
| `AIPIPEHATCH` | Hatch the sewer and stormwater pipes in every long section layout. No API key needed; see [Hatching long section pipes](#hatching-long-section-pipes). |
| `AISLOPE` | Slope section: cut the existing and design surfaces along a line, build the soil profile from the boreholes and find the critical slip circle. No API key needed; see [Slope stability and boreholes](#slope-stability-and-boreholes). |
| `AIBOREHOLE` | Log a borehole at its location, or edit one's log. |
| `AIBOREHOLEIMPORT` | Read the boreholes from a geotechnical report PDF with Claude and place them, with their soil units. |
| `AISLOPESETUP` | This drawing's existing and design surfaces, soil units and slope analysis settings. |
| `AIPARKNUM` | Number parking spaces in order along a polyline drawn through them. No API key needed; see [Parking space numbers](#parking-space-numbers). |
| `AIPARKSETUP` | The parking space layer, number layer, text height and annotative scale. |
| `AISHEETS` | The sheet register: title block details, revisions and the sheet index for every layout, in place of the title block spreadsheet. No API key needed; see [Sheet register](#sheet-register). |
| `AISHEETINDEX` | Place, move, rebuild or remove the sheet index (drawing list) on the cover sheet. |
| `AISHEETUPDATE` | Take in new and renamed layouts and write the register to every title block and the sheet index, without opening the window. |
| `AIVPLAYERS` | Grid of layers × layouts: show or hide layers in every viewport of many layouts at once. No API key needed; see [Viewport layers across layouts](#viewport-layers-across-layouts). |
| `AIBYDA` | Before You Dig checklist: every asset owner expected for the site and whether its response has arrived, and the owners' plans placed in the drawing. No API key needed; see [Before You Dig checklist](#before-you-dig-checklist). |
| `AILAYERWHEEL` | A wheel of layers at the pointer: sets the current layer, or the layer of the selected objects. No API key needed; see [Layer wheel](#layer-wheel). |
| `AILAYERWHEELSETUP` | Choose which layers are on the layer wheel. |
| `AICMDWHEEL` | A wheel of the office's most-used commands at the pointer: pick one and it runs. No API key needed; see [Command wheel](#command-wheel). |
| `AICMDWHEELSETUP` | Edit the commands on the command wheel. |
| `AIRIBBON` | Add the CSD-Bridge ribbon tab again, if a workspace change removed it |
| `AISCALEBARS` | Add a scale bar block to every layout for each viewport scale on it. Runs in the add-in, so it doesn't call Claude or cost anything. See [Scale bars](#scale-bars). |
| `AISCALEBARSETUP` | Set up the office's scale bars by picking them in a drawing: the block for each scale, combined horizontal/vertical bars, positions and offsets. |

The **CSD-Bridge ribbon tab** has large Chat, Draft, Routines and History buttons, small New chat,
Status and API key buttons, Sheet register, Scale Bars and VP layers buttons in the Sheets panel, Layer wheel and Command wheel
buttons (with Wheel layers and Wheel commands beside them) in the Wheels panel, a BYDA button in the Site panel, a Hatch pipes button in the Long sections panel and Slope section, Borehole and
Slope setup buttons in the Geotech panel. It's added when the add-in loads. BricsCAD rebuilds the ribbon
without add-in tabs when you close the Customize dialog, reload a menu or switch workspace; the add-in notices
within a few seconds and puts its tab back, and `AIRIBBON` does it at once. If your workspace hides the ribbon, turn
it on with `RIBBON`, then run `AIRIBBON`.

## Settings

`%APPDATA%\CsdBridge\settings.json` is created on first use:

| Key | Default | Notes |
|---|---|---|
| `model` | `claude-opus-5-5` | `claude-opus-5-5`, `claude-sonnet-5-5` or `claude-haiku-5-5`; also set from the chat panel's Model box or `AIMODEL`. Any other Claude model ID works too and is added to the panel's list. |
| `effort_mode` | `auto` | `auto` / `quick` / `normal` / `thorough`. Also set from the chat panel's Effort box or `AIEFFORT`. |
| `effort_quick` | `low` | Effort level for Quick requests (`low` / `medium` / `high` / `xhigh` / `max`). |
| `effort` | `high` | Effort level for Normal requests. |
| `effort_thorough` | `xhigh` | Effort level for Thorough requests. |
| `max_turns` | `30` | Safety limit on model round trips per request |
| `server_side_fallback` | `true` | If Claude declines a request on policy grounds, Anthropic retries it on a fallback model. Claude API only. |
| `standards_file` | *(blank)* | Path to your office standards. Blank uses `office-standards.md` next to the DLL. |
| `office_routines_folder` | *(blank)* | A shared folder of office routines (e.g. on a network drive), listed next to each user's own. Blank = none. |
| `base_url` | *(blank)* | Optional internal gateway URL that holds the API key centrally |
| `csd_mode` | `read` | Civil Site Design tools: `read`, `edit` or `off`. Also set with `AICSD`. |
| `road_drafting_file` | *(blank)* | Road drafting conventions for `draft_road`. Blank uses `road-drafting.json` next to the DLL. |
| `long_section_hatch_file` | *(blank)* | Settings for `AIPIPEHATCH`. Blank uses `long-section-hatch.json` next to the DLL. |
| `layer_wheel_file` | *(blank)* | The layers on the layer wheel. Point it at a file on a network drive to share one list across the office. Blank uses your own `%APPDATA%\CsdBridge\layer-wheel.json` once `AILAYERWHEELSETUP` has saved one, else `layer-wheel.json` next to the DLL. |
| `command_wheel_file` | *(blank)* | The commands on the command wheel. Point it at a file on a network drive to share one list across the office. Blank uses your own `%APPDATA%\CsdBridge\command-wheel.json` once `AICMDWHEELSETUP` has saved one, else `command-wheel.json` next to the DLL. |
| `byda_authorities_file` | *(blank)* | The asset owners `AIBYDA` expects at every site, and how long plans stay current. Point it at a file on a network drive to share one list across the office. Blank uses `byda-authorities.json` next to the DLL. See [Before You Dig checklist](#before-you-dig-checklist). |
| `cache_ttl` | `1h` | How long the prompt cache lives: `1h` suits sessions with pauses; `5m` is cheaper to write. |
| `scale_bar_file` | *(blank)* | The office's scale bar setup for `AISCALEBARS`. Point it at a file on a network drive to share one setup. Blank uses your own `%APPDATA%\CsdBridge\scale-bars.json` once `AISCALEBARSETUP` has saved one, else `scale-bars.json` next to the DLL. See [Scale bars](#scale-bars). |
| `sheet_register_file` | *(blank)* | How the office title block is set up for `AISHEETS`: its attribute tags, the sheet number pattern, statuses, revision descriptions and the sheet index block. Point it at a file on a network drive to share one. Blank uses `sheet-register.json` next to the DLL. See [Sheet register](#sheet-register). |
| `scale_bars` | *(not set)* | The older way to set scale bars up, still honoured: if present it is used instead of the scale bar file. Remove it to use the file. |
| `clear_old_tool_results_after_tokens` | `60000` | Once a chat's input passes this size, the oldest tool results are dropped (the latest 6 are kept). `0` = never. |

## Civil Site Design

With CSD loaded, Claude can work in CSD's dialogs the way you would, but from inside BricsCAD:

| Tool | What it does |
|---|---|
| `csd_commands` | Lists the commands your CSD installation defines (read from its .NET assemblies) and the ribbon buttons behind them (from CSD's menu file in `C:\ProgramData\CSS\ARD\Menu`). Claude uses real names, not guesses. |
| `csd_run_command` | Runs a CSD command to open its dialog, and returns once the dialog is up. If the command asks you to pick something first, Claude tells you. |
| `csd_list_dialogs`, `csd_read_dialog` | Lists the open CSD dialogs and reads their fields, grids (every cell), buttons and menus, plus CSD message boxes and file dialogs. |
| `csd_set_values` | Types values into fields and grid cells the way you would (focus, type, commit), so CSD recalculates. It reads each one back. **Edit mode only.** |
| `csd_press` | Presses buttons and menu items, including the Vertical Grading Editor's commands, and the buttons of CSD's message boxes. In read mode it refuses buttons that change the design (OK, Save, Delete, Adjust, Rebuild...). |
| `csd_read_volumes` | Reads the VGE's cut/fill readout. |
| `csd_help` | Built-in notes on CSD: dialogs and their controls, VGE and grading-grid workflow, design data, templates, volumes, ground levels. |
| `csd_open_vge` | One step to the vertical design: opens the VGE (you pick the road), opens its grading grid, and returns the IP table and volumes. |
| `sample_csd_ground` | Gets existing ground levels along a centreline from a CSD surface. CSD surfaces can't be read directly, so it makes a temporary BricsCAD copy through CSD's Surface Exchange, samples it, then removes the copy and its exchange item. Nothing is left in the drawing (or, in edit mode, it can hide the copy on a frozen layer for reuse). |
| `sample_ground_profile` | Samples a BricsCAD TIN surface that is already in the drawing. |
| `design_vertical_profile`, `evaluate_vertical_profile` | Exact vertical design. Priorities, in order: grades and IP spacing within limits, then as few IPs as possible, then least centreline cut/fill. VC lengths come from a K value. It also checks a design for grade, K, spacing and VC-overlap problems. |
| `csd_write_vc_file` | Writes an IP table to a text file for the VGE's File > Import VC. |

**Safety.** CSD changes are **not** in BricsCAD's UNDO. Claude starts in read mode, so it can look
but not change anything; `AICSD` > Edit turns changes on. In edit mode Claude still reads values
before changing them, reads them back afterwards, and asks before changes you didn't spell out.
Work on a copy of the drawing until you trust it.

A typical request: *"Open the VGE for MC01, sample the ground along the centreline on layer
C-ALIGN, and propose a smoother vertical with fewer IPs: max 8 %, min 0.5 %, K 10, IPs at
least 40 m apart, keep the level at the intersection at ch 52.581."*

## Drafting roads

`draft_road` drafts a CSD road in plan to the office conventions in one step:
- **Centreline:** the exact alignment, with true arcs. The alignment comes from CSD's Align-Lines/Arcs layers if they
  cover the whole road. Otherwise it is rebuilt from the C.L. string: its vertices lie on the alignment, so the
  straights, arcs and tangent points can be worked out exactly. On the C1 sample this matched the drafted centreline to
  the millimetre.
- **Road lines:** kerbs, batters and so on.
- **Areas:** closed outlines between two codes (pavement LEB–REB, footpaths, shoulders), hatched SOLID on the AE CIV HTC
  layers. Each outline is an exact offset of the alignment; CSD's strings only supply the offsets and widenings, so the
  chords between CSD's sample sections never reach the drawing.

The rules live in `road-drafting.json` next to the add-in: which codes become which lines and areas, layers, true
colours and linetype scales. The pavement, centreline and layer styles come from the office's sample drawings. The
kerb, shoulder, footpath and batter rules depend on each job's template codes, so check and edit them. Junctions
between roads aren't trimmed: Claude tidies them with `trim_extend` and `fillet`.

## Annotation

| Tool | What it does |
|---|---|
| `draw_entities` | Besides linework: `mleader` (text with one or more arrowed leaders), `table` (rows of cells, with an optional title), and `radius_`, `diameter_`, `angular_`, `arc_length_` and `ordinate_dimension` next to the linear and aligned ones. Any of them, and text and mtext, can name a `style`. |
| `dimension_chain` | A run of dimensions in one call: a chain (each point to the next) or a baseline (each from the first point, the dimension lines stepping out). |
| `edit_annotations` | Changes existing annotation in place: text, block attribute values (title block fields), dimension text, a multileader's text, arrows or position, table cells, and the style of any of them. |
| `label_alignment` | Chainage ticks and labels at an interval along an alignment, with optional tangent point, start/end and curve radius labels. Positions come from the exact lines and arcs, so a label at CH 150 is at CH 150. |
| `setout_points` | A marker and name at each set-out point and a table of point, easting and northing (plus chainage and offset for points taken from an alignment, and level where given). |
| `view_drawing` | A picture of part of the drawing for Claude to look at, and a list of annotation that overlaps other annotation. |

**Styles.** `get_drawing_info` lists the drawing's text, dimension, multileader and table styles with
their text heights, arrow sizes and overall scales. Claude can only use styles that are in the drawing;
asking for one that isn't fails with the list of those that are. It doesn't create or change styles.

**The view.** The picture is a schematic that the add-in draws itself from the drawing's geometry, not
a screenshot: linework in grey, text in black inside a blue box the size BricsCAD reports for the real
text, dimensions in green, block inserts as purple outlines with their name, over a coordinate grid.
Overlapping labels are boxed in red. Hatches, and anything on layers that are off or frozen, are left
out. Overlaps are worked out from the text boxes turned as the text is turned, so labels along a road
aren't reported just because their upright bounding boxes cross. The size of dimension text is
estimated from its style, so an overlap involving a dimension can be slightly off. Each view costs
roughly 1,000 to 2,000 input tokens.

A typical request: *"Label MC01 every 20 m on AE CIV ANO - ALL PLANS with tangent points and radii,
add a set-out table for the kerb returns here, then check nothing overlaps."*

## Scale bars

`AISCALEBARS` (ribbon: **Sheets > Scale Bars**) goes through every layout and reads the scale of each viewport. For
each scale it inserts the office's scale bar block for it at the office's standard spot. When a layout has more than
one scale, the bars are stacked, the most detailed scale first.

- **Section sheets** (layouts with no viewports, just xref'd sections) take their scales from the scale text in their
  xrefs, such as `SCALES: HORIZONTAL 1:50 VERTICAL 1:20`. Only text that mentions a scale counts, so batter slopes like
  1:4 are ignored, and so is anything marked NOT TO SCALE. Only text that lands on the sheet counts, in case one xref
  holds several sheets. Text on frozen or off layers is skipped.
- **Combined bars** for long sections: where text on a sheet states a horizontal and a vertical scale together and the
  office has a combined block for that pair, the one combined bar is used instead of a bar for each scale. The text can
  be in a section xref, in the title block or on the sheet itself, and both scales must be labelled (`HORIZONTAL` /
  `VERTICAL`, `HORIZ` / `VERT`, or `H` / `V` in text that mentions a scale). With no combined block for the pair, the
  sheet gets separate bars as before.
- The blocks must already be loaded in the drawing. A missing one is listed on the command line and skipped.
- Model units are taken as metres. If `INSUNITS` is millimetres, the millimetre reading is tried first, then metres.
- Run it again after changing viewport scales. Layouts whose bars already match are left alone, so bars you moved by
  hand stay put; other layouts have their old bars replaced. One UNDO reverts the whole run.
- It doesn't call Claude, so it's instant and free.

### Setting scale bars up for an office

Everything about the bars is in one file, `scale-bars.json`. The copy in the repo (next to the DLL once installed)
holds this office's setup: blocks named `Scale Bar {0}`, at (821, 68.5) on layer `AE GEN TBL - SCALE BAR`, stacked
40 mm upward, no combined bars.

`AISCALEBARSETUP` fills the file in from a drawing, so nobody has to type block names or coordinates:

| Option | What it does |
|---|---|
| **Bar** | Pick a scale bar block and say its scale. If the scale is in the name (`SB-500`), it offers to name every scale that way (`SB-{0}`); otherwise that scale alone uses the block. If the bar is on a layout, it offers to take its position, layer, size and rotation as the standard. |
| **Combined** | The same for a bar that shows a horizontal and a vertical scale: pick it and give both scales (`LS 1000-100` becomes `LS {h}-{v}`). |
| **Position** | Pick where the first bar goes, for all bars or only combined ones, on all sheets or only this layout's sheet size. |
| **Stack** | Pick where the first and the second bar go; the difference is the offset between bars, in any direction. |
| **List** | Show what is set up. |
| **File** | Open the file to edit by hand, or use a file somewhere else, such as the office's copy on a network drive. |

What the file holds (the notes at the top of it say the same):

| Key | Meaning |
|---|---|
| `block_name` | The block for a scale; `{0}` is the scale. |
| `blocks` | Blocks named some other way, by scale: `{ "750": "SB 750 metric" }`. |
| `combined_block_name` | The combined block for a horizontal and a vertical scale; `{h}` and `{v}` are the scales. |
| `combined_blocks` | Combined blocks named some other way: `[ { "horizontal": 1000, "vertical": 100, "block": "LS Bar" } ]`. |
| `x`, `y` | Where the first bar goes, in paper millimetres. |
| `stack_offset_x`, `stack_offset_y` | From one bar to the next when a layout has several. |
| `layer`, `scale`, `rotation` | The layer the bars go on, the size they are inserted at, and their rotation in degrees. |
| `positions` | Other places for particular sheets. Each entry can name a `sheet` (`A0` to `A4`, or a size such as `841x594`), a `layout_name_contains`, and `bars` (`single` or `combined`), and gives any of `x`, `y`, `stack_offset_x`, `stack_offset_y`, `layer`, `scale`, `rotation`. The first entry that fits is used; what it leaves out comes from the main settings. Bars sent somewhere else stack there on their own. |

Which file is used: `scale_bar_file` in `settings.json` if set (a shared file); else your own
`%APPDATA%\CsdBridge\scale-bars.json`, which `AISCALEBARSETUP` writes; else the one next to the DLL. To give the
whole office one setup, either put the file in the repo at `src\CsdBridge.BricsCAD\scale-bars.json`, or put it on a
network drive and choose it with **File > Change** on each PC.

**Not yet run inside BricsCAD**: the rules are unit-tested and the commands compile, but the combined bars and
`AISCALEBARSETUP` haven't been run in BricsCAD yet. Check on a copy of a drawing first.

## Routines

A routine is a saved procedure you can run again on any drawing: a name, the **inputs** that change from
job to job (road name, grades, a point to pick), and the **steps** for Claude. Open the list with the
**Routines** button on the ribbon, `AIROUTINES`, or the chat panel's **Routines** menu.

**Making one**
- **From a chat (recommended):** do the job once with Claude in the chat panel, answering its questions and
  correcting it as you go. Then choose **Routines > Save this chat as a routine** (or **New > From the chat in
  this drawing** in the Routines window, or just ask "save this as a routine"). Claude writes it up: values
  that will differ next time become inputs, your corrections become rules, and dead ends are left out. The
  editor opens with the draft; nothing is saved until you press Save.
- **By hand:** **New > Blank routine** in the Routines window.

**Changing one:** select it in the Routines window and use **Edit** (name, description, effort, inputs and
steps, and where it's saved), **Rename** (F2), **Duplicate** (makes your own copy, e.g. of an office routine
you want to change) or **Delete**. Deleted routines go to a `deleted` folder next to them, so they can be
recovered. If a run needed correcting, choose **Save this chat as a routine** afterwards: Claude offers an
update to that routine with the corrections folded in, for you to check and save.

**Running one:** select it and press **Run** (or double-click, or Enter). The run dialog asks for the
inputs, starting from the values you used last time (**Reset to defaults** goes back). Points and objects are
picked in the drawing: select objects before pressing Run, or Claude asks when it needs them. Tick
**Start a new chat** when the drawing's chat is long or about something else. The run then works like any
other request: progress in the chat panel, one UNDO step, a line in History (marked with the routine's
name), and follow-ups in the chat afterwards.

**Inputs** have a name used in the steps as `{{name}}`, and a type:

| Type | Asked for |
|---|---|
| Text, Number, Choice, Yes/No | In the run dialog. Numbers are checked; choices are picked from a list. |
| Point (pick) | In the drawing: Claude asks you to pick it when it needs it. |
| Objects (select) | In the drawing: the objects selected before the run, or Claude asks. |

Each input can have a label, a default, a unit (`%`, `m`), a hint, and be required.

**Where they're kept**
- **My routines:** `%APPDATA%\CsdBridge\routines`, yours only. The first time you open Routines it gets an
  example, "Smooth vertical profile", to look at and copy.
- **Office routines:** set `office_routines_folder` in `settings.json` to a shared folder (e.g. a network
  drive; in JSON, double the backslashes: `"office_routines_folder": "S:\\CAD\\CSD-Bridge routines"`), then
  run `AIRESET`. Everyone with the same setting sees the same routines. In the editor, **Saved in**
  moves a routine between the two. If someone else saved a routine after you opened it, you're asked before
  your save replaces theirs.

Each routine is a Markdown file named after it, readable in any text editor. A plain text file without the
header also works: it is all steps, named after the file.

```markdown
---
name: Smooth vertical profile
description: Propose a smoother vertical for a CSD road with fewer IPs
effort: thorough
inputs:
  - name: road
    label: Road
    type: text
    required: true
  - name: max_grade
    label: Max grade
    type: number
    default: 8
    unit: "%"
  - name: side
    type: choice
    options: [Left, Right, Both]
---

1. Open the Vertical Grading Editor for {{road}} with csd_open_vge ...
```

Types in the file are `text`, `number`, `choice`, `yesno`, `point` and `selection`; `effort` is `quick`,
`normal` or `thorough` (leave it out to use the chat panel's Effort setting); `csd_edit: true` marks a
routine that changes Civil Site Design values, and the run dialog warns if CSD edits are off.

Routines don't give Claude any new powers: it has the same tools as in the chat, and CSD changes still need
`AICSD` Edit.

## Vehicle turning paths

The vehicle tools (`AITURN`, `AITURNSOLVE`, `AITURNINOUT`, `AITURNEDIT` and `AICLEARANCE`, and Claude's
`draw_turn_path` and `check_ground_clearance` tools) are no longer part of CSD-Bridge. They are now
**PointerTurn**, a BricsCAD add-in of its own that needs no API key:
[github.com/Tigrriis/pointerturn](https://github.com/Tigrriis/pointerturn).

- The commands there are `PTPATH`, `PTSOLVE`, `PTINOUT`, `PTEDIT` and `PTCLEARANCE`.
- Turning paths already drawn with CSD-Bridge can be edited with PointerTurn's `PTEDIT`.
- Defaults saved from the `AITURN` dialog (`%APPDATA%\CsdBridge\turn-paths.json`) are picked up by
  PointerTurn until it saves its own. CSD-Bridge no longer reads that file, or `turn_paths_file` in
  `settings.json`.
- The two add-ins are separate and are meant to be loaded side by side. That has not been tried in
  BricsCAD yet.
- Claude can no longer draw or check turning paths.

## Hatching long section pipes

`AIPIPEHATCH` (ribbon: **Hatch pipes**) hatches the pipes of Civil Site Design long sections. It doesn't use Claude,
so it is instant and free.

- It works on every layout with "long section" in its name (**All**, the default), or on the layout you are in
  (**Current**). **Remove** takes its hatches out again.
- In each layout it reads the long section xref in paper space and finds the pipe runs by shape: two parallel lines on
  one layer, one above the other, between the same two chainages. Pit walls, ground lines and the data band don't
  match. Frozen and switched-off layers are ignored.
- Only the section's own pipe is hatched: runs whose two ends sit on a structure's vertical line. Crossing and nearby
  pipes that CSD plots on the section start or stop between structures, so they are left out (and counted in the
  command's report). `"main_pipe_only": false` in `long-section-hatch.json` hatches every pipe found.
- All the runs of a long section get one SOLID hatch in the layout, behind the xref, on
  `AE CIV DET - STORMWATER PIPE NEW` or `AE CIV DET - SEWER PIPE NEW` (created if missing).
- Sewer or stormwater comes from the layout name, then the xref's name, the pipe layer names, then the labels in the
  section (e.g. `900Ø CORRUTECH SW SN8`). If none of those says, the command asks.
- The hatch can't follow the xref. After CSD updates a long section, run `AIPIPEHATCH` again: it replaces the hatches
  it made earlier and leaves hatches you drew yourself alone. The whole run is one UNDO step.

The command lists, per layout, how many runs it hatched and which xref layers the pipe lines were on. If it ever picks
up something that isn't a pipe, put those layer names in `pipe_layers` in `long-section-hatch.json` (next to the DLL),
which also holds the layout name test, the hatch layers and the keywords for each service.

## Slope stability and boreholes

APSoil's slope stability analysis (pointer.tools/slope) inside BricsCAD, on the drawing's own surfaces and boreholes.
It doesn't use Claude, so it is free. Ribbon: the **Geotech** panel.

1. **`AISLOPESETUP`, once per drawing.** Choose the existing and design surfaces (BricsCAD TIN surfaces: from Civil
   Site Design, make copies with Surfaces tab > BricsCAD Surfaces), and give each soil unit its effective strength:
   unit weight, saturated unit weight, c', φ', and whether it is rock (a slip can't pass through it). Units the
   boreholes name but that have no strength yet are listed, shaded, for you to fill in. Also here: the fill unit (what
   goes between the existing and design surfaces where the design is higher), Bishop or Fellenius, the target factor
   of safety, a seismic kh, how far from the section line a borehole may be and still be used (30 m), and the level
   spacing along the line (0.5 m). It is all kept in the drawing, so nobody is asked again and each job has its own.
2. **`AIBOREHOLE`** logs a borehole: pick where it is, then enter its name, layers top to bottom (unit and the depth
   it goes down to, from the ground at the hole), and the groundwater depth if any was met. It is drawn as a circle
   and its name on `GEO-BOREHOLE`; the log is stored on the circle, so moving or copying the circle moves or copies
   the borehole. `AIBOREHOLE` **Edit** opens a borehole's log again.
   **`AIBOREHOLEIMPORT`** (or `AIBOREHOLE` **Import**; ribbon: **Import report**) does this for a whole report: choose
   the PDF and Claude reads the logs and the location table (one request, a minute or two, Esc cancels). It lists
   what it found, asks for the layer (remembered), and places each hole at the report's easting and northing (or its
   latitude and longitude, converted to MGA), as a point, the marker circle and its name. Holes the report gives no
   position for are picked on screen; holes already in the drawing (same name) are skipped. Claude names the units
   so the same material has the same name in every hole, splitting rock by weathering, and each new unit is added to
   the set-up with **default strengths** from its USCS group (CH, CL, SM, ...; the weaker of a dual symbol) or, for
   rock, its type and weathering (extremely and highly weathered rock is treated as soil). Units already in the
   set-up keep their strengths. The defaults are typical drained values on the low side, for a first look only:
   replace them with the report's parameters in `AISLOPESETUP`, and check each log with `AIBOREHOLE` **Edit**.
   The drawing must be in the report's grid; a hole that lands more than 2 km from the drawing is reported.
   The PDF goes to Anthropic (up to 30 MB); a long report may be cut short, which the command says.
3. **`AISLOPE`** picks a line or polyline as the section line, or draws one (**Draw**), takes the levels of both
   surfaces along it, builds the soil profile, runs the analysis on the design surface, and draws the section at the
   point you pick: strata hatched, the existing and design surfaces, groundwater, the boreholes with their layers,
   the critical slip circle (green if it passes, red if not) with its factor of safety, a chainage and level frame,
   and a note of the result and the soil strengths. The section is drawn true scale; one UNDO takes it back. With no
   design surface set, it analyses the existing ground.

How the soil profile is built between boreholes:

- The units are put in one order, top to bottom, that agrees with every borehole near the line. A unit a borehole
  didn't meet has no thickness there, so it wedges out towards that hole. Boreholes that log two units in opposite
  orders are refused: a unit at two levels needs two names ("Clay" and "Clay 2").
- Each boundary is interpolated as a **depth below the existing surface**, straight between boreholes and constant past
  the end ones, so thin layers such as topsoil follow the ground between the holes. Below the end of a hole the last
  unit logged carries on down. Groundwater is interpolated the same way, from the holes that met it, and kept
  below the design surface (in a cut it seeps out of the face rather than standing above it).
- Where the design is above the existing surface, the fill unit fills the gap.

The analysis is APSoil's (`slope_engine.py` in as3500design), ported line for line: the same circle search and the
same answers. The tests check the port against APSoil's own results on the ACADS benchmark to six decimals, so a
change to one should be made to the other. Like APSoil it doesn't model non-circular surfaces, tension cracks,
reinforcement or partial factors, and it runs on the surfaces' levels only: surcharges aren't added in BricsCAD yet.

**Not yet run inside BricsCAD.** The engine, the profile and the drawing are unit-tested; the commands and dialogs
were compiled against stand-ins for BricsCAD. Check: the surfaces' levels along a section match CSD's, a borehole's
log survives save and reopen, and the drawn section sits where you picked.

## Parking space numbers

Draw a polyline through the parking spaces in the order you want them numbered, run `AIPARKNUM` (ribbon:
CSD-Bridge > Site > Number parking), pick the line and give the first number. Every closed polyline on the
parking space layer that the line crosses gets an MText number at its middle (its area centroid), counting
up along the line from where it starts. Running it again replaces the numbers already inside those spaces,
so to renumber, draw a new line and run it again. One UNDO takes a run back.

`AIPARKSETUP` (or `Setup` at the first prompt) sets:

- **Parking space layer**: the layer the spaces are drawn on.
- **Number layer**: where the numbers go (made if missing).
- **Text height on the sheet (mm)** and **Annotative scale** (from the drawing's scale list, e.g. `1:200`):
  the numbers are that height when plotted at that scale.
- **Annotative text**: on makes the numbers annotative at that scale; off makes plain text sized for it.
- **Prefix**: put before each number, e.g. `P` gives P1, P2...
- **Level on the layout**: on keeps the numbers level on the sheet (square to the current view, so run it
  in the twisted viewport or rotated plan view the sheet uses). Off runs each number along its space's
  long side, turned by the direction the line was drawn: numbers read as from the middle of a loop drawn
  anticlockwise, so a row drawn left to right reads down its bays and one drawn right to left reads up them.

The choices are kept in your `settings.json` (`parking_numbers`), so they apply to every drawing.

## Sheet register

`AISHEETS` (ribbon: **Sheets > Sheet register**) replaces the title block spreadsheet ("Title Block Register.csv",
UpdateTitleblock.lsp and UpdateSheetIndex.lsp) with a window inside BricsCAD. It doesn't use Claude.

**Layout of the window**, so nothing needs scrolling sideways:

- **Project** across the top, entered once: client, project number and title, address, status, and the designed /
  drawn / checked names. Every sheet uses these; the names can be changed per sheet, the status can't: it is the
  project's, on every sheet.
- **Sheets** on the left, one row per layout in tab order: an include tick, number, title, second title line, current
  revision and date, and a note when something needs a look (*new*, *title block differs*, *duplicate no.*,
  *no title block*, *layout deleted*). Number and title can be typed straight into the list.
- **The selected sheet** on the right: number, titles, its own names (blank uses the project's, shown in grey), and
  its whole revision history, oldest first. Select several rows to set names on all of them.

**Linked to the layouts both ways.** A layout called `C20-01 LAYOUT AND GRADING PLAN` is sheet `C20-01`, titled
`LAYOUT AND GRADING PLAN`. Change the number or title in the window and the tab is renamed; rename the tab and the
sheet follows. New layouts appear by themselves (filled in from their title block if they have one); a deleted layout's
row stays, greyed, with its history until you remove it (right-click), and links up again if a layout of that name is
made. Untick layouts that aren't issued (working sheets, sketches): they leave the sheet index and the CSV, but their
title blocks are still kept up to date.

**Revisions.** **Issue revision...** adds a revision to many sheets at once: tick the sheets (the included ones are
ticked to start with), choose a description and a date, and each sheet gets its next code, or one code for all of them
(that defaults to the first of the status's series, C1 say). Pick another **Project status** in the dialog to change it for
the whole project as you issue; the line under it says what that does to the series before you commit. The title block's revision table (`ISSUE_0..ISSUE_4` and so on) shows the latest revisions, as many rows as the
block has, and `SHEET_REV` / `SHEET_DATE` the current one.

The project status picks the series of every new revision, on any sheet (`revision_series` in `sheet-register.json`):

| Status | Series |
|---|---|
| PRELIMINARY | P1, P2, P3... |
| DEVELOPMENT APPROVAL | D1, D2... |
| BUILDING APPROVAL | C1, C2... (shared with FOR CONSTRUCTION) |
| TENDER | T1, T2... |
| FOR CONSTRUCTION | C1, C2... |

So with the project at DEVELOPMENT APPROVAL, a new revision on any sheet is a D revision. A sheet at P5 issued with
the project status changed to TENDER gets T1, the next tender issue T2, and a sheet added
later at tender starts at T1, not P1. Going back to PRELIMINARY carries on from the sheet's latest P revision (P6). A
status not in the list carries on from the current revision (D2 → D3). BUILDING APPROVAL and FOR CONSTRUCTION share
the C series: a sheet issued C1 for building approval goes out C2 for construction.

**Each series has its own history.** The revision lists, the title blocks' revision tables, the sheet index and the
CSV show only the current series. Change the project from DEVELOPMENT APPROVAL to BUILDING APPROVAL and every
sheet's list starts empty, ready for C1. The D history isn't deleted: it is kept in the drawing and comes back if the
status goes back to DEVELOPMENT APPROVAL. A status with no series keeps the list showing. A drawing from before
series is sorted by revision code the first time it is opened: P revisions go to the P history and so on, and
codes of no series (A, B) stay with the current one. The dialog shows "P5 → T1" for
each sheet before you issue, and "The same revision on all" overrides it.
**Add P5** on the right does one sheet; edit or delete history rows in the list. **Date today** (also on the
right-click menu) changes the current revision's date to today, for a revision made earlier and only issued now; it
works on every selected sheet. **Clear revisions...** on the right-click menu empties the current series' list of the
selected sheets, after asking; the other series' history is kept, and UNDO takes it back.

Drawings from the first version of the register may have kept a status per sheet. That is dropped when the drawing is
opened, and those title blocks show *title block differs* until the next change or **Update title blocks** puts the
project status on them.

**Second title line.** Worked out as the spreadsheet did: `OVERALL` for a sheet numbered `...00`, `SHEET 1 OF 2` when
several included sheets share a title, otherwise blank. Untick **auto** to type your own.

**Sheet index.** `AISHEETINDEX` (or **Sheet index...** in the window): on the cover sheet, pick the top-left of the
static header. One `ARETE-SHEETINDEX-ROW` insert per included sheet goes below it (the block is made the first time,
as UpdateSheetIndex.lsp made it; restyle it with BEDIT and use **Rebuild**). From then on it updates itself whenever
the register changes. **Remove** takes it away.

**Every change is written straight away** to the drawing and the title blocks, one UNDO step each. The window stays
open beside the drawing, follows the drawing you switch to and re-reads it after each command, so a title block edited
by hand (ATTEDIT) shows as *title block differs*: right-click to put the register back on it or to take its values in.

**Bringing a project across.** Open a drawing whose title blocks are filled in and the register is read from them, so
there's nothing to enter. To bring the spreadsheet's revision history and titles across, use **Import CSV...** with the
project's `Title Block Register.csv` (only that drawing's rows are used when the CSV lists several drawings).
**Export CSV...** writes the same format back, for UpdateTitleblock.lsp or anyone still using the spreadsheet.

**Where it is kept, and why it doesn't disappear.** The register is stored in the drawing itself, in plain Xrecords in
the named object dictionary (`CSDBRIDGE_SHEET_REGISTER`): no custom objects, no fields, no external file. Plain
Xrecords are kept by every DWG program, so they survive saving without the add-in loaded, in safe mode, in another CAD
program, to an older DWG version, `AUDIT`, `RECOVER` and eTransmit. The title block attributes always hold plain text,
so the drawing prints the same with or without the add-in. If the register is ever lost (say the layouts were copied
into a new drawing), it is read back from the title blocks the next time the window opens, with the latest revisions
the blocks show. Values a newer
version of the add-in stores are kept by older ones.

**Office settings** are in `sheet-register.json` next to the DLL (or the file `sheet_register_file` names): the title
block's attribute tags (defaults match the office title block and the spreadsheet), the sheet number pattern, whether
tabs are renamed, the date format, statuses and revision descriptions offered, and the sheet index block, layer and
spacing. `AISTATUS` shows which file is used.

**Not yet run inside BricsCAD**: the register rules (naming, revisions, second title lines, title block values, CSV
import and export, linking to layouts) are unit-tested, and the window was checked to compile, but not against
BricsCAD's own libraries, and it hasn't been opened in BricsCAD yet. Try it on a copy of a project first: that
renaming a sheet renames its tab, that each change is one UNDO step, and that the sheet index lines up with the cover
sheet's static header.

## Viewport layers across layouts

`AIVPLAYERS` (ribbon: **VP layers**) opens a window with the drawing's layers down the side and its layouts across the
top. It doesn't use Claude. Each cell shows how that layer shows in that layout's viewports:

| Cell | Meaning |
|---|---|
| ● green | shown in every viewport on the layout |
| ○ grey | frozen in every viewport on the layout (VP freeze) |
| ◐ orange | frozen in some of the layout's viewports |
| – | the layout has no viewports |

- **Select** like a spreadsheet: drag across cells, Ctrl-click to add, Shift-click for a range. Click a layout's name to
  select its whole column, or a layer's name for its whole row (Ctrl/Shift work there too). Ctrl+A selects everything.
- **Show in viewports** thaws the selected layers in every viewport of the selected layouts; **Hide in viewports**
  freezes them. Space, a double-click or the right-click menu toggles (from the cell you started on: shown → hide,
  otherwise → show). Viewports already right are left alone, and viewports on locked layers are changed too.
- **Filters**: type in the Layers or Layouts box. Plain text matches anywhere in the name, `*` and `?` are wildcards,
  commas separate several, and `~` in front leaves names out, e.g. `sewer, storm, ~*TEXT*`. Untick **Xref layers** to
  hide `xref|layer` names.
- Layers that are off or frozen in the whole drawing are greyed and marked: no viewport shows them until they are turned
  on in the layer manager.
- The window stays open beside the drawing, follows the drawing you switch to, and re-reads it when you come back to it
  (or press Refresh). Each Show/Hide should be one UNDO step.

**Not yet run inside BricsCAD**: the grid rules are unit-tested and the window compiles, but it hasn't been opened in
BricsCAD yet. Check on a copy of a drawing first: that the paper space viewport is never counted as a layout's viewport,
and that UNDO takes back a Show/Hide in one step.

## Before You Dig checklist

`AIBYDA` (ribbon: **BYDA**) opens a checklist of the asset owners that should have answered a Before You Dig Australia
enquiry for the site, and whether a response from each has arrived. It doesn't use Claude, and the checklist writes
nothing to the drawing.

**The quick way:** on the BYDA website, open the enquiry and download the responses **as a PDF**. In `AIBYDA` press
**Responses PDF or zip...** and choose it. That one file fills in the whole checklist: the owners the enquiry was
referred to, who has answered, the job number, and the day the plans expire. Download it again later (over the old
one, or choose the new one) and the checklist follows.

The banner across the top is the answer at a glance:

| Banner | Meaning |
|---|---|
| Red: *No Before You Dig enquiry is recorded for this drawing* | No responses and no confirmation have been recorded |
| Amber: *Waiting on 2 of 7 authorities* | Some expected owners have no response yet |
| Amber: *All responses received, but the plans expired on 31 Dec 2026* | Complete, but past the expiry date on BYDA's PDF: lodge a new enquiry |
| Amber: *All responses received, but the enquiry is 45 days old* | The same, when there is no PDF to give the date: older than `valid_days` (30) |
| Green: *All 7 responses received* | Every expected owner has a response or is marked not applicable |

**Who is expected** comes from two lists, combined:

- **The enquiry**: the owners BYDA referred it to. BYDA's PDF of the responses names them. Without the PDF, copy the
  confirmation (the email, or the job's page on the BYDA website, including the table of asset owners and referral
  IDs) and press **Paste confirmation**; the window shows what it read and asks before saving it.
- **The office's standing list** in `byda-authorities.json`: owners expected at every site. One that BYDA did *not*
  refer the enquiry to still shows, as **Not referred**, so it gets asked directly or marked not applicable rather
  than forgotten. Not every asset owner is a BYDA member.

**What has arrived** is read from the responses: BYDA's PDF, its zip (**Responses PDF or zip...** offers to extract
it next to the zip), or a folder (**Responses folder...**). The PDF and the zip hold the same files; the PDF also
says who hasn't answered yet, which a zip can't. Each file is tied to an owner by the referral ID in its name or
folder, else by the owner's name; the Note column says which. Files that match nobody are listed at the bottom:
right-click one to say who it, or its whole folder, is from.

| Status | Meaning |
|---|---|
| ✔ Received | At least one response file is there |
| ● Waiting | Referred to, no file yet (also when BYDA showed "Received" but no file is in the responses) |
| ▲ Not referred | On the office's list, not one of the owners the enquiry went to |
| ○ No response | No enquiry recorded and no file found for this owner |
| – Not applicable | Marked by hand, with a reason (right-click) |

- Double-click a row to open its response; right-click for all of its files (for the PDF, with the page each starts on).
- **Copy checklist** puts the list on the clipboard as text, e.g. for a design check record.
- **The record is a file, not part of the drawing**: `byda-checklist.json`, kept in the drawing's folder or up to
  three folders above it (**Checklist for drawings under**). Put it in the project's folder and every drawing of the
  project, opened by anyone, shows the same checklist. The responses path is stored relative to it where possible, so
  it survives a different drive letter.
- The window stays open beside the drawing and follows the drawing you switch to.

### Placing the plans

Most owners' plans say where they are, and Telstra's can be fitted to one that does. **Place plans...** lists every
plan whose position could be worked out, and attaches the ones left ticked to the active drawing as PDF underlays in
model space: at their true position in MGA coordinates, at their true scale, each on a layer named for its owner
(`BYDA-TasWater`). Running it again moves a plan already attached back into place rather than attaching it twice.

| Plans | How the position is known | Expect it within |
|---|---|---|
| TasWater, councils (plans made with ArcGIS; any owner whose PDF carries coordinates) | The PDF page states the latitude and longitude of its map frame | About 1 m |
| TasNetworks distribution detail sheets | The sheet number (`5-51-23404560`) is the grid reference of the sheet's corner, and every sheet covers 500 m by 250 m | About 3 m: an older grid, and older property boundaries |
| Telstra cable plans | Nothing in the PDF says. Its property boundaries (the red lines) are fitted to the boundaries on a plan that does say: TasWater's or the council's | A few metres. The window gives the share of its boundaries that fit within 0.75 m: about two thirds on the plans tried |
| NBN, Look Up and Live | Not stated in the PDF. NBN's plans are pictures on the page, with no lines to fit by | Not placed: attach by hand (`PDFATTACH`, then `ALIGN` to property corners). The window names them so they aren't forgotten |

- **Drawing coordinates**: the owners' plans are in GDA94. Say which datum the drawing is in, which follows the base
  survey: **MGA94** (the default) or **MGA2020**, for which the plans are shifted the 1.5 m between the two. The
  choice is remembered with the checklist.
- **How a Telstra plan is fitted**: Telstra draws its plans on the national Lambert grid, not MGA, so on an MGA
  drawing a "1:1,000" plan in Tasmania measures about 1:975 and sits turned about 6 degrees. That scale and rotation
  are worked out for the site, adjusted a little to suit the plan, and the position is the one that puts the most of
  its boundaries onto the other plan's. The fit is only used when it is clearly better than any other position: along
  a street of identical lots a plan fits one lot along nearly as well, and then it is left for you to attach by hand.
  It takes a second or two per plan the first time the window opens. A second page drawn over the same background
  (Telstra's "Mains Cable Plan") goes where the first went.
- **Drawing units**: metres or millimetres, taken from the drawing's insertion units when they are set.
- **A drawing that isn't in MGA coordinates**: the window warns when the drawing's own linework is more than 2 km from
  where the plans belong. Placing them anyway is still worth it: they are correct relative to each other, so select
  them all and `ALIGN` once, with two matching property corners, and every plan lands together.
- The PDF must stay where it is: an underlay is a link to the file, like an xref.

A placed plan is a guide to what to look for, not a survey. Check each against the property boundaries before
relying on it, a fitted Telstra plan above all: its background is older and looser than the cadastre it is fitted
to (on one of the plans tried, lots on one side of the site sat several metres out while the other side fitted),
and Telstra's own warning is that its plans are "indicative only".

**Tried on two real enquiries' PDFs and zips, not yet run inside BricsCAD.** The reading of BYDA's PDF, the positions,
the fitting and the checklist rules are unit-tested, and on the real responses the positions agree with each other
(TasWater's and the council's frames within 0.2 m; TasNetworks' sheets overlaying TasWater's property boundaries;
both sites' Telstra plans fitted, with their boundaries drawn over TasWater's to check). Two sites is not many: the
figures that decide whether a fit is good enough are set from them, and may need adjusting as more plans are seen.
The two windows only compile here, against stand-ins for BricsCAD: attaching the underlays in particular is
untested, so try **Place plans** on a copy of a drawing first and check the scale by measuring something on a placed
plan. The owners in `byda-authorities.json` are a starting list for a Tasmanian office: edit it to suit.

A checklist is only as good as what it is given: it shows that a file arrived, not that the plans in it were read,
and it is no substitute for the Before You Dig process itself.

## Layer wheel

`AILAYERWHEEL` (ribbon: **Layers > Layer wheel**) opens a wheel of layers centred on the pointer. It doesn't use
Claude.

- **Nothing selected**: the layer you pick becomes the current layer.
- **Objects selected**: they move to the layer you pick, as one UNDO step, and stay selected. Objects on locked layers
  are left alone.
- Click a layer to pick it. Esc or a click outside the wheel closes it without changing anything.
- Each layer is a wedge in its layer colour, and the wedges fill the wheel with no gaps, so anywhere in a wedge picks
  it. The line under the wheel says what a click will do.

**Groups come from the layer names.** Everything in front of the dash is the grouping, one level per word, up to
three: `AE CIV PLN - KERB NEW` sits under AE, then CIV, then PLN, and shows as `KERB NEW`. A level with only one choice
is folded into the middle, so if every layer on the wheel starts `AE CIV`, the middle reads AE CIV and the groups are
PLN, HTC, LNE and so on. A layer with no dash hangs straight off the middle.

**A long list goes a step at a time.** Up to about 50 layers are all shown at once, with the groups as rings round
the middle. With more, as in the office file, the wheel opens on the groups only (ANO, DET, HTC, LNE, MOD, PLN, SEC),
each with its number of layers:

1. Click a group and the wheel shows the layers in it.
2. A group with more than 40 layers is first split by the first word of the layer names, so PLN opens on BOUNDARY,
   BUILDING, ROAD, SEWER, STORMWATER, WATER and so on, and a click on SEWER shows the 22 sewer layers. Layers that share
   their first word with no other (LINEMARKING) are there to pick straight away. Change the 40 with `split_groups_over`
   in the file; 0 never splits.
3. Click the middle, right-click or press Backspace to go back a step. The middle shows where you are (AE CIV PLN SEWER).

**Layers without the click.** A group that holds only layers (DET at the top; SEWER, ROAD and the rest inside PLN)
has a chip of each layer's colour round its rim. Move onto the group and the chips grow into its layers, fanned out
beyond the rim with their names: move out to one and click it. The fan stays open while the pointer is out among the
layers, and closes when it comes back onto another group. A click on the group itself still opens it as its own wheel.

**The same wheel in every drawing.** The layers come from one file, `layer-wheel.json`, not from the drawing, so each
layer is always in the same place. Layers the open drawing doesn't have are greyed out and can't be picked. The current
layer has a white outline, and so does the group it is in; frozen and off layers are dimmed (a frozen layer can't be
made current).

**Choosing the layers.** `AILAYERWHEELSETUP` (ribbon: **Wheel layers**) lists the open drawing's layers; tick the ones
to show and Save. Layers already on the wheel keep their place, and new ones go at the end of their group. To reorder,
edit the `layers` list in the file: it runs clockwise from the top.

**One file for the office.** The repo ships `layer-wheel.json` (next to the DLL once installed) with the office's
AE CIV layers; edit that copy in the repo and everyone gets it at their next update. Saving from the setup
window writes your own copy in `%APPDATA%\CsdBridge`, which is used instead. To share a file on a network drive, press
**Change file** in the setup window on each PC and pick it (this sets `layer_wheel_file` in `settings.json`).

**Keyboard shortcut.** In BricsCAD run `CUSTOMIZE`, open the **Keyboard** tab, right-click and choose **Append
shortcut**, choose **Create new tool**, give it the command `'AILAYERWHEEL`, and press the keys for it. The apostrophe
lets it also run in the middle of another command, such as LINE. Don't put `^c^c` in front, as BricsCAD's own tools
have: that cancels the selection before the wheel sees it. The **Mouse** tab does the same for a mouse button. When
the layer is in view (a short list, a group's layers fanned out, or after opening its group), you can also hold the
key, move to the layer and let go: releasing a key while the pointer is on a layer picks it. Set `"release_to_pick": false` in `layer-wheel.json` if
that gets in the way.

**Not yet run inside BricsCAD**: the grouping and layout are unit-tested and the windows compile, but the wheel hasn't
been opened in BricsCAD yet. Check first that it appears at the pointer with see-through edges, that a click on a
group opens it and the middle goes back, and that a click outside closes it.

## Command wheel

`AICMDWHEEL` (ribbon: **Wheels > Command wheel**) opens a wheel of commands at the pointer, built the same way as the
layer wheel. It doesn't use Claude.

- Pick a command and it runs, as if you had typed it. Esc or a click outside closes the wheel without running anything.
- Objects you selected first stay selected, so MOVE, COPY, ROTATE, MATCHPROP and the like act on them straight away.
- With a keyboard shortcut you can hold the key, move to a command and let go to run it, as on the layer wheel.
- It can't be used in the middle of another command: the command it runs is typed once the wheel has closed. (The
  layer wheel can, with `'AILAYERWHEEL`.)

The shipped list has 29 commands in four groups, all on one wheel:

| Group | Commands |
|---|---|
| Draw | Line, Polyline, Circle, Arc, Hatch, Text (MTEXT), Leader (MLEADER), Dimension (DIMLINEAR) |
| Modify | Move, Copy, Rotate, Offset, Trim, Extend, Fillet, Mirror, Stretch, Join, Match props |
| View | Zoom extents, Zoom previous, Isolate layer, Unisolate, Layer off, Regen |
| Tools | Distance, List, Layer wheel, Claude chat |

**Changing the list.** `AICMDWHEELSETUP` (ribbon: **Wheel commands**) opens the list as a table. Each row has a group
(the ring it sits in), a label (what the wheel shows), the command (what is typed), and an optional colour (a colour
number or `#RRGGBB`; empty uses the group's colour). Rows go round the wheel clockwise from the top; Move up and Move
down reorder them. In the command, `;` is Enter, as in menu macros (`ZOOM;E`), and Enter is added at the end; end with
`\` to leave the command waiting for you instead. Up to about 50 commands show on one wheel; with more, it opens on
the groups, as the layer wheel does.

**One file for the office**, as for the layer wheel: `command-wheel.json` in the repo (next to the DLL once installed)
is the office default; saving from the setup window writes your own copy in `%APPDATA%\CsdBridge`; **Change file**
points this PC at a shared one (`command_wheel_file` in `settings.json`).

**Keyboard shortcut.** As for the layer wheel: `CUSTOMIZE`, **Keyboard** tab, **Append shortcut**, **Create new
tool**, command `AICMDWHEEL` (no apostrophe this time, and no `^c^c`, which would clear the selection).

**Not yet run inside BricsCAD**: the list, grouping and layout are unit-tested and the windows compile, but the
command wheel hasn't been opened in BricsCAD yet. Check that a picked command runs, and that a selection made first is
still selected for it.

## Saving work between chats

- **Drawing notes:** Claude saves short facts about each drawing (its roads, alignment handles, start chainages, surface
  names, what's drafted) with `save_drawing_note`. They are kept in `%LOCALAPPDATA%\CsdBridge\notes` and given to Claude
  at the start of each new chat on that drawing, so it doesn't work them out again.
- **Office standards:** `office-standards.md` now holds the office's civil layer standard, hatch and drafting rules, and
  CSD naming (NS = existing ground, BM = design). The common CSD commands are built into Claude's instructions, so it
  doesn't have to look them up.
- **Smaller replies from the drawing:** the drawing summary leaves out xref layers and folds CSD's many string layers into
  one list of roads and their codes. Coordinates are rounded to the millimetre.

## Effort

Effort sets how hard Claude thinks before acting. Lower effort is faster and cheaper; higher
effort is more careful. It stays the same model throughout, so the conversation and its cache
carry on.

| Mode | Used for | Default level |
|---|---|---|
| **Quick** | Simple edits ("move these 200 right", "delete the old grid") and questions about the drawing | `low` |
| **Normal** | Ordinary drafting ("draw a 6000 x 4000 slab with a 2400 grid and dimension it") | `high` |
| **Thorough** | Big or multi-step jobs: layouts, plans, sections, schedules, or three or more steps | `xhigh` |
| **Auto** (default) | Picks one of the above from the wording of each request | |

The chosen effort shows on the command line when a request starts, and in the History window.
Auto uses simple word rules (`src/CsdBridge.Core/Agent/EffortPolicy.cs`), so it costs nothing
and is easy to tune. To try the rules without BricsCAD, use `--effort auto` in the CLI harness.

## Model

The chat panel's **Model** box (or `AIMODEL`) picks which Claude model answers:

| Model | Notes |
|---|---|
| **Opus 5.5** (default) | Most capable; slowest and most expensive |
| **Sonnet 5.5** | Faster and cheaper |
| **Haiku 5.5** | Fastest and cheapest. Has no server-side refusal fallback, so a declined request stays declined. |

A change applies from your next message and is remembered in `settings.json`. The drawing's
conversation carries on with the new model. Two things to know when comparing models:

- The new model doesn't see the previous model's thinking (the API drops it, at no charge),
  only the visible conversation. For a fair comparison, press **New chat** first.
- The prompt cache is per model, so the first request after a switch pays to cache the
  conversation again. Compare token use from the second request on.

The model shows when each request starts, in the summary line after it, and in the History window.

## Office standards

`office-standards.md` is added to Claude's instructions on every request: layers, colours,
lineweights, text heights, dimension conventions. **The shipped file is an example; replace it
with your real standards.** To share one file across the office, put it on a network drive and
point `standards_file` at it.

## Cost and logs

Each request is several API calls, one per round of tool use. The system prompt
and tool definitions are prompt-cached, so repeat calls mostly pay the cheap cache-read rate.
The command line and panel show token usage after every request, with an estimated cost in
US dollars ("about US$0.12"). The history window (`AIHISTORY`) shows each request's usage and
cost, and today's totals.

The estimate uses the Claude API's list prices for each model, kept in
`src/CsdBridge.Core/Agent/ModelPricing.cs` (checked November 2026; compare them with
claude.com/pricing now and then). Cache reads and writes are priced at their own rates, and
Haiku 5.5's higher price for prompts over 100,000 tokens is applied per request. It doesn't
know about gateway pricing (`base_url`), US-only inference or account discounts, so treat it
as a guide and your Anthropic Console bill as the real figure. Models not in the table show
tokens only. Every request is saved to
`%LOCALAPPDATA%\CsdBridge\logs\` as one line of JSON in a file per day (`yyyy-MM-dd.jsonl`).
Use those numbers rather than estimates when deciding on effort level or model.

## Troubleshooting

| Error | Fix |
|---|---|
| `MSB1009: Project file does not exist` | Run the command from the repo folder (`cd CSD-Bridge`). |
| `NU1100: Unable to resolve 'Anthropic'` | NuGet can't reach nuget.org. The repo's `nuget.config` adds it as a source. If the error persists, run `dotnet nuget enable source nuget.org`. If it still fails, your network is probably blocking `api.nuget.org`: ask IT to allow it, or for the office package feed or proxy address. |
| `The Anthropic API key was rejected` | Create a key at https://console.anthropic.com (API Keys). Keys start with `sk-ant-api03-`. |
