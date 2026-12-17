# CSD-Bridge architecture

## Why call the API from inside the add-in (instead of MCP)

| | MCP (Claude client drives CAD) | In-process add-in (this project) |
|---|---|---|
| Where the user works | In the Claude app, switching to CAD to look | In BricsCAD: command line or docked panel |
| Interactive input | Hard: the CAD side can't easily prompt mid-turn | Claude can ask the user to pick a point or select objects (`pick_point`, `select_entities`) |
| Undo | Each tool call is a separate change | Whole request runs inside one command, so it is **one UNDO step** |
| Context | Must be fetched over the bridge | Pre-selected objects are passed in automatically |
| Control over prompts, model, tools | Limited to what the client exposes | Full: system prompt, office standards, effort, tool set, logging |
| Deployment | Claude app + MCP server + CAD plugin per seat | One DLL + an API key, or a central gateway |
| Cost model | Claude subscription | Pay per token (API) |

The trade-off: we own the agent loop, the prompt and the error handling. That code is small
(`DraftingAgent.cs`, ~400 lines) and unit-tested.

## Components

```
┌──────────────────────── BricsCAD process ────────────────────────────┐
│                                                                      │
│  Commands, ribbon tab, ChatPalette, HistoryWindow (WinForms)         │
│          │                                  │ queues prompt, then    │
│          ▼                                  │ SendStringToExecute    │
│     AgentRunner ◄───────────────────────────┘                        │
│      │   one DraftingAgent (conversation) per open drawing           │
│      │                                                               │
│      │ main thread                         background thread         │
│      │ ┌──────────────┐  tool calls   ┌─────────────────────────┐    │
│      ├─┤MainThreadPump│◄──────────────┤ DraftingAgent.RunAsync  │────┼──► Claude API
│      │ └──────┬───────┘  results ────►│  (Core, Anthropic SDK)  │    │
│      │        ▼                       └─────────────────────────┘    │
│      │  ToolDispatcher (validate) → BricsCadDrawingHost → DWG        │
└──────────────────────────────────────────────────────────────────────┘
```

- **CsdBridge.Core** has no BricsCAD dependency: the agent loop, tool schemas, input validation,
  and `IDrawingHost`, the operations Claude may perform. It also has an in-memory host
  and DXF writer for the CLI harness and tests. Porting to AutoCAD means writing another
  `IDrawingHost`. The BricsCAD host already uses the AutoCAD-compatible API, so that is mostly a
  namespace swap.
- **CsdBridge.BricsCAD** is the add-in: commands, panel, settings, and the drawing host.
- The vehicle turning path tools that used to live here are now a separate add-in, PointerTurn
  (github.com/Tigrriis/pointerturn). Nothing in CSD-Bridge depends on it.

## Request flow

1. The user runs `AIDRAFT`, or presses Send in the panel. The panel queues the prompt and starts
   the internal command `CSDAI_PALETTE_RUN`, so both paths run **inside a BricsCAD command**.
2. `AgentRunner` adds any pre-selected objects to the prompt as a `<cad_context>` block. It then
   starts `DraftingAgent.RunAsync` on a background thread.
3. Each loop turn: send the conversation to Claude, then echo the assistant reply back into
   history exactly as received. Each `tool_use` block is executed on the main thread.
   All results go back in one user message.
4. The loop ends when Claude replies without tool calls. It also ends on cancel, refusal, an
   API error, or after `max_turns` round trips.
5. The command ends. BricsCAD records everything as one UNDO step.

## Threading model

BricsCAD's API must only be used on the main thread. The HTTP calls must not block it, or
BricsCAD would freeze for the 10-60 s a request can take.

- The agent runs on a thread-pool thread. Every tool call goes through
  `IMainThreadInvoker.InvokeAsync`.
- While the request runs, the command sits in `MainThreadPump.PumpUntil` on the main thread.
  That loop does four things:
  - runs queued tool calls and progress updates
  - calls `Application.DoEvents()` so BricsCAD repaints and the panel's Stop button works
  - polls `HostApplicationServices.Current.UserBreak()` for Esc
- Because tools run inside the command, `Editor.GetPoint` and `GetSelection` work normally.
- **Risk:** `DoEvents` allows re-entrancy. The panel disables Send while busy. Typing other
  commands mid-request is the thing to test.

## Tool design

The general tools (`ToolCatalog`), next to the extension tools for roads, profiles and Civil Site Design:
- **Drawing:** `get_drawing_info`, `list_entities`, `ensure_layers`, `draw_entities`, `modify_entities`
- **User input:** `pick_point`, `select_entities`
- **Exact geometry:** `calculate`, `offset_entities`, `intersect`, `measure`, `points_on_curve`
- **Linework finishing:** `hatch`, `trim_extend`, `fillet`, `join_curves`, `offset_by_chainage`, `analyse_offsets`
- **Annotation:** `edit_annotations`, `dimension_chain`, `label_alignment`, `setout_points`, `view_drawing`
  (multileaders, tables and every dimension type are kinds of `draw_entities`)

- **Exact geometry is computed, never estimated.** LLMs make small arithmetic slips that are
  hard to spot in a drawing. So every derived number goes through a tool:
  - `calculate` is a safe expression parser, with named values that later lines can reuse.
  - Offsets, intersections, lengths, areas, closest points and set-out points come from
    BricsCAD's geometry engine (`GetOffsetCurves`, `IntersectWith`, `GetPointAtDist`, ...).
    The system prompt tells Claude to use these and to feed their exact results into
    `draw_entities`.

  Offsets choose their side from a `side_point`, or from inside/outside for closed shapes. The
  side is found by testing which candidate lies towards the point, so it doesn't depend on
  which way the curve runs. The offline host has its own exact implementation (lines, arcs,
  bulged polylines; mitred offsets for straight-sided polylines), so the tools behave the same
  in the CLI harness and in tests.

- **Constrained surface.** No "run command" or "eval LISP" tool. Everything Claude can do is
  listed in `IDrawingHost`, which keeps behaviour predictable and safe to give to all users.
- **Batching.** `draw_entities` takes up to 500 entities and `modify_entities` up to 200
  operations, and the tool descriptions push Claude to batch. Fewer round trips makes requests
  faster and cheaper.
- **Validate first, then touch the drawing.** `ToolDispatcher` checks the whole batch before
  anything is drawn. If anything is wrong, nothing changes, and Claude gets every problem with
  its exact JSON path (`entities[3].radius must be greater than 0`) so it can fix them all in
  one turn.
- **Per-item results.** Host-level failures, such as a missing block or a locked layer, fail
  only that item. Results come back in order with the new entity handles, which Claude uses
  for later edits.
- **Compact output.** Results are snake_case JSON with nulls omitted and coordinates rounded to
  4 decimals. Listing is capped at 500 entities and reports `truncated`.
- **World coordinates, degrees.** Picked points are converted from UCS to WCS. Colour defaults
  to ByLayer, and missing layers are created.

## Annotation and the view

- **Positions are worked out in Core.** `label_alignment`, `setout_points` and `dimension_chain` compute every
  position on exact lines and arcs (`Path2`) and hand finished entities to `IDrawingHost.CreateEntities`. The
  BricsCAD and offline hosts therefore place things identically, and the placement is unit-tested.
- **Styles are looked up, never created.** An entity names a style (`EntitySpec.Style`); the host resolves it
  before creating anything and fails that item, listing the styles that exist, if it isn't in the drawing.
  Multileader and table styles are read from their dictionaries (`ACAD_MLEADERSTYLE`, `ACAD_TABLESTYLE`), the
  current ones from `CMLEADERSTYLE` / `CTABLESTYLE`.
- **Editing is one host call.** `EditAnnotations` takes the fields to change; `AnnotationEdits.Problem` decides
  which fields fit which kind of object for every host, and an edit that doesn't fit changes nothing.
- **The view is drawn, not captured.** `view_drawing` lists the entities in a window (`EntityQuery.ForView`),
  finds overlapping annotation (`AnnotationClashes`, a separating-axis test on text boxes turned with the
  text), and draws a schematic PNG (`SchematicRenderer`, a small software canvas with its own PNG encoder
  and stroke font, no dependencies). The host supplies each text box: BricsCAD from the real text
  (`GeometricExtents`, MText `ActualWidth`/`ActualHeight`), the offline host from an estimate. A screenshot
  was considered and rejected: it needs the view zoomed, can capture whatever is on top of the drawing
  window, and can't be tested without BricsCAD. The picture goes back as an image block in the
  `tool_result` (`ToolOutcome.Images`).

## Before You Dig checklist

`AIBYDA` answers one question: has every asset owner expected for this site responded? It is deliberately not an
agent tool. A safety checklist should give the same answer every time and cost nothing to open.

- **Rules in Core** (`Core/Byda`): `BydaConfirmation.Parse` reads the table of referrals out of copied confirmation
  text (cells separated by tabs, wide gaps, single spaces, or one per line); `BydaChecklist.Build` combines the
  referrals with the office's standing list and matches response files to owners: by hand assignment, then by
  referral ID in the path, then by name. All of it is unit-tested without BricsCAD.
- **Wrongly showing "Received" is the failure that matters**, so matching is conservative and says how it matched.
  Two referrals that share an office entry (two councils) are told apart by their own names only, and a status of
  "Received" on the confirmation with no file in the folder still counts as waiting.
- **The record is a sidecar file**, `byda-checklist.json`, found by looking in the drawing's folder and up to three
  above it. Writing it into the DWG was rejected: an enquiry belongs to a site, not a drawing, and a project's
  drawings should share one record without each being opened and changed. Nothing is searched downwards, so a slow
  network drive costs a handful of file checks.
- **BYDA's PDF of the responses is the preferred input** (`BydaResponsePdf`, read with PdfPig). BYDA builds it as an
  index page (every owner, its status, the plans' expiry date), then per owner a page naming its files, then the
  files themselves, copied in whole. So one file gives the referrals, who has answered and every plan. Its files are
  presented to the checklist under the folder names BYDA's zip uses (`261100001 TasWater/...`), so the PDF, the zip
  and a folder all go through the same matching. Statuses are tied to owners by page number, not by name, because
  a long name wraps and a page number doesn't.
- **Plans are placed from what the PDF says about itself, never by eye** (`BydaGeoref`, `BydaPlan`):
  - A GeoPDF viewport (`/VP` with a `/GEO` measure) gives the latitude and longitude of the map frame's corners.
    ArcGIS rounds them to five decimals, about a metre, so the fit is tidied: a scale within 1.2% of a round one, or
    of one printed on the page, becomes that scale; a rotation under half a degree becomes none; the frame's centre
    is kept, which averages the rounding out. On real plans two owners' frames then agree within 0.2 m.
  - A TasNetworks detail sheet has no coordinates in the PDF, but its file name is its sheet number, which is the
    AMG66 grid reference of the frame's corner; the frame is always 500 m by 250 m on the same A2 page. A fixed shift
    takes AMG66 to MGA94 (measured on the sheets' own cadastre at two sites, and within a metre of the published
    transformations).
  - `Mga` holds the projection and the GDA94 to GDA2020 seven-parameter shift, checked against PROJ.
- **Placement is a PDF underlay per plan page** (`BydaPlansWindow`), not converted linework: the owner's plan stays
  what the owner issued, legend and warnings included. BricsCAD's size for one PDF point is measured from the new
  underlay's extents rather than assumed, so the scale is right whether or not a version takes drawing units into
  account.
- **A plan with no position of its own is fitted by its property boundaries** (`BydaPlanMatching`,
  `BydaLineMatcher`). Telstra's cable plans carry no coordinates but draw the lot boundaries in red; a GeoPDF plan
  has them on a layer of its own (`Property Boundary`, `Cadastre`), read from the page's marked content. One set of
  lines is slid over the other.
  - Scale and rotation are not searched blind: among the parallel lines of a street that finds false fits. Telstra
    draws on the national Lambert grid (GDA94 / Geoscience Australia Lambert), which predicts both for a site: in
    Tasmania about 6 degrees and 2.5% from the MGA grid. Those, and north-up at round scales, are the guesses; each
    is then adjusted by up to 0.8 degrees and 1.2%, which takes up what the prediction leaves (the real plans fit
    best 0.4 degrees and up to 1.2% from it).
  - Position is found by voting: every pair of points on lines running the same way votes for the shift that would
    bring it together. The few best are scored by precision (the plan's lines that lie on a reference line) and
    recall (the reference's lines that are covered), counted only inside the reference's map frame.
  - A fit is used only when it is convincing: at least 60% precision, 25% recall, and 15% clear of the best fit
    anywhere else. One lot along a street of similar lots, about half the lines still coincide; the right position
    gives two thirds or more on the plans seen. Those figures come from two sites and are the first thing to revisit.
  - It runs when **Place plans** opens, not when the checklist loads, and the answer is kept until a file changes.
  - Not done: NBN's plans, which have no coordinates and are images on the page, with no linework to read.

## Slope stability

`AISLOPE`, `AIBOREHOLE` and `AISLOPESETUP` are deliberately not agent tools: a factor of safety should come out the
same every time and cost nothing.

- **The engine is APSoil's**, ported line for line from as3500design's `slope_engine.py` (`Core/Geotech/SlopeStability`).
  The tests compare circle, factor and the number of circles tried with APSoil's on the ACADS benchmark, so the two
  can't drift apart unnoticed. A fix to one belongs in the other.
- **The soil profile is built in Core** (`SoilSection`): one top-to-bottom order of units from every borehole
  (a topological sort; contradictory holes are refused), each boundary interpolated as a depth below the existing
  surface, fill between the surfaces where the design is higher. Depth rather than level was chosen so thin
  near-surface layers follow the ground between holes; a flat-lying rock surface under a hill is the case where a
  level interpolation would be better.
- **The section drawing is worked out in Core** (`SlopeSectionDrawing`) as entity specs, drawn through the ordinary
  drawing host, so it is unit-tested and needs no BricsCAD code of its own.
- **Storage is plain Xrecords of JSON text**: the set-up in the named objects dictionary (`CSDBRIDGE_GEOTECH`), each
  borehole's log in the extension dictionary of its marker circle (`CSDBRIDGE_BOREHOLE`). The marker is the
  borehole, so moving, copying or erasing it does the obvious thing with no bookkeeping.
- **Levels come from BricsCAD TIN surfaces** through `GroundSampler.Along`, the same reflection-based reading the CSD
  ground sampling uses.

## Routines

A routine is a saved procedure: a name, typed inputs, and Markdown steps for Claude. The design choice
was to build them from a real chat rather than from a typed prompt or by recording the user's clicks: the
chat already holds what the job took (Claude's questions and the user's answers and corrections), and it
says *why* each step happened, which a recording of commands and pick points can't.

- **Files** (`Core/Routines/RoutineFile.cs`): one Markdown file per routine with a small YAML-like header
  (name, description, effort, csd_edit, inputs). The parser handles only that fixed subset, so Core needs
  no YAML package; anything it doesn't know is kept on save. A file without a header is all steps.
- **Library** (`RoutineLibrary`): the user's folder (`%APPDATA%\CsdBridge\routines`) plus an optional
  shared office folder. Names are unique per folder; files are named after the routine. Rename and "Saved
  in" rewrite and move the file; delete moves it to `deleted\`. A save checks the file's write time against
  when it was read, so two people editing an office routine don't silently overwrite each other.
- **Running** (`RoutinePrompt`): the run dialog collects the typed inputs; points and selections are left to
  `pick_point` / `select_entities` during the run. The routine goes in the **user message**, never the
  system prompt, so the cached prefix is untouched. Its steps are sent with their `{{name}}` placeholders and
  the values listed after them, so if the user later asks to update the routine in the same chat, Claude
  still has the original wording. A routine can fix its effort tier; otherwise Auto judges its steps.
- **Writing one** (`RoutineTools`, the `save_routine` tool): when asked to save a chat as a routine, Claude
  calls `save_routine` with the inputs and steps. The tool validates them (bad input names, choices without
  options, `{{name}}` with no matching input go back to Claude to fix) and hands the draft to the host;
  nothing is written. When the request's command ends, the add-in opens the draft in the routine editor
  for the user to check and save. With `replaces`, the draft is an update of a saved routine.
- **UI** (`BricsCAD/Routines/`): the Routines window (list, search, New, Edit, Rename, Duplicate, Delete,
  Run), the editor, and the run dialog. The run dialog remembers each user's last values per routine.

## Model settings and conversation rules

- **Model:** `claude-opus-5-5` by default, with `thinking: adaptive`. The user can switch to
  `claude-sonnet-5-5` or `claude-haiku-5-5` (chat panel or `AIMODEL`; list in
  `src/CsdBridge.Core/Agent/ModelCatalog.cs`). A switch keeps the conversation as it is: the
  API drops thinking blocks the new model can't read (unbilled), and the new model's cache
  starts cold. The one exception is a model without per-message effort taking over a
  conversation that has effort-only system messages; that starts a new conversation instead.
- **Effort per request:** Auto picks Quick (`low`), Normal (`high`) or Thorough (`xhigh`)
  from the request wording, or the user fixes one mode.
  - **How it's sent:** the top-level effort stays at the Normal level. A change is an
    effort-only `role: "system"` message placed right after the user's turn (beta
    `mid-conversation-output-config-2026-07-01`), sent only when the level changes. Earlier
    messages stay byte-identical, so the prompt cache and earlier thinking stay valid.
  - **Older models:** models without per-message effort get a top-level change per request
    instead.
  - **Why not switch models per request:** switching drops the previous model's thinking and
    restarts the per-model cache.
- **Server-side refusal fallback** (`fallbacks: "default"`, beta `server-side-fallback-2026-07-01`)
  is on by default. If a request is declined on policy grounds, Anthropic re-runs it on its
  recommended fallback model. That is unlikely for drafting, but it costs nothing otherwise.
  Turn it off with `server_side_fallback: false`. It is Claude API only, not Bedrock, Vertex AI
  or Foundry. Haiku 5.5 has no server-side fallback, so `fallbacks` isn't sent for it.
- **Append-only history.** The system prompt, office standards and tool list are fixed for a
  conversation's lifetime. Assistant turns, including thinking blocks and their signatures,
  are echoed back exactly. Anything that varies per request, such as the selection, goes into
  the user message. This keeps the prompt cache warm and keeps Claude's earlier reasoning
  valid. Current Opus models reject requests whose earlier turns were edited.
- **Prompt caching:** top-level `cache_control`, so each call re-reads the growing conversation
  from cache. The 5-minute cache expires during long pauses. If users pause often, consider
  the 1-hour TTL.
- **Non-streaming, `max_tokens` 16,000.** Simpler, and fine for tool-call-sized replies. If a
  reply is cut off, its tool calls are not run. Claude is told to resend in smaller batches.
- **Every `tool_use` gets exactly one `tool_result`**, including on cancel. That keeps the
  conversation valid for the next request.

## Security and deployment

- **API key:** `AIKEY` stores the key DPAPI-encrypted per Windows user. The
  `ANTHROPIC_API_KEY` environment variable also works.
- **Firm-wide:** for wider rollout, prefer a small internal gateway (`base_url`) that holds the
  key. It also gives central logging, spend limits and per-user attribution. Then keys never
  sit on drafting PCs.
- **Data sent to Anthropic:**
  - the user's prompt
  - the drawing summaries Claude asks for (layer names, entity geometry and text)
  - the office standards file
  - **not** the DWG file itself
- **Corporate proxy:** .NET's HttpClient uses the Windows system proxy by default.
- **Dependency loading:**
  - **V24/V25 (.NET Framework 4.8):** all add-ins share one AppDomain and ignore the add-in's
    binding redirects. `DependencyResolver` loads the SDK's dependencies from the add-in folder.
  - **V26 (.NET 8):** the `.deps.json` handles this. Core is built for both netstandard2.0 and
    net8.0, because the SDK's two builds differ in a way that would otherwise fail at runtime.

## First things to test in BricsCAD

1. `NETLOAD` succeeds on V25 and on V26, and `AISTATUS` runs. A failure here is dependency
   loading. On V26, check whether BricsCAD isolates add-ins: the SDK ships
   System.Text.Json 10, and .NET 8 itself has 8.
2. `AIDRAFT` with a simple request draws and **one** `U` undoes it.
3. Esc during "thinking" cancels quickly, and the drawing stays usable.
4. `pick_point` from the panel. The first click may only focus the drawing window. If so, add
   a focus call before `GetPoint`.
5. Text alignment, MText formatting, and dimension style/scale look right in the office template.
6. Blocks with attributes (title blocks) insert with values filled.
7. Behaviour on a large drawing (10k+ entities): `list_entities` speed and the `truncated` flag.
8. Annotation (`BricsCadDrawingHost.Annotation.cs`). This file is checked by compiling it against Autodesk's
   AutoCAD .NET reference assemblies with the namespaces swapped, which confirms names and signatures in the
   API BricsCAD mirrors, but not BricsCAD's behaviour. Check in BricsCAD:
   - a multileader: the arrow is at the arrow point, the text is beside the landing point, and there is no
     extra vertex in the leader (BricsCAD wants `SetLastVertex` where AutoCAD wants `AddLastVertex`;
     `AddLeaderLine` handles both)
   - editing a multileader's text, arrow and position
   - a table with and without a title: the top row is merged only with a title, and text heights, column
     widths and row heights are as asked
   - radius, diameter, angular, arc length and ordinate dimensions, and a named dimension style
   - `view_drawing`: text boxes sit on the real text, including rotated and right-aligned text
9. The layer wheel (`AILAYERWHEEL`). Where things go and what the pointer is over come from `WheelLayout` in Core,
   which is unit-tested. The window (`LayerWheelForm`) is one picture handed to Windows with its own transparency
   (`UpdateLayeredWindow`), shown as a modal dialog that holds the mouse so a click anywhere reaches it. It is
   compile-checked against Windows Forms only. Check in BricsCAD:
   - the wheel is centred on the pointer, the drawing shows through around it, and text is sharp at the
     display's scaling
   - with the office file (a long list): a click on a group opens it, PLN opens on its first-word branches, and
     the middle, a right-click and Backspace each go back a step
   - the chips on a group's rim grow into its layers when the pointer is on the group, the fan stays while the
     pointer moves along it, and a layer in it can be picked
   - a click outside and Esc each close it, and BricsCAD has the keyboard again afterwards
   - with a keyboard shortcut: holding the key, moving to a layer and letting go picks it
   - the selection survives a move to another layer, and one `U` takes the move back
   - `'AILAYERWHEEL` in the middle of LINE changes the layer for the next segment

10. The command wheel (`AICMDWHEEL`). It uses the layer wheel's window (`WheelForm`, filled in through
    `WheelFormSetup`) and layout; the commands come from `CommandWheelSettings` in Core. A picked command is passed to
    `SendStringToExecute` after the selection is put back with `SetImpliedSelection`. Check in BricsCAD:
    - a picked command runs, and `ZOOM;E` zooms to extents
    - with objects selected first, MOVE and COPY act on them without asking for a selection
    - the layer wheel still works the same after the window was shared between the two

11. Scale bars (`AISCALEBARS`, `AISCALEBARSETUP`). Which bars a layout gets and where they go are worked out in
    Core (`ScaleBars.Plan`, `ScaleBarSettings`) and unit-tested; the BricsCAD side reads the layout and inserts
    blocks. Check in BricsCAD:
    - with the shipped file, a run gives the same bars in the same places as before
    - a long section sheet with `HORIZONTAL 1:x VERTICAL 1:y` text and a combined block loaded gets the one
      combined bar, and a second run says it is already there
    - `AISCALEBARSETUP`: Bar and Combined read the picked block's name and offer the right pattern; Position and
      Stack save what was picked; the layout's sheet size is named correctly (A1, A3)

12. Sheet register (`AISHEETS`, `AISHEETINDEX`, `AISHEETUPDATE`). The rules live in Core under `Sheets/` and are
    unit-tested: layout names ⇄ number and title (`SheetNaming`), next revision codes and the second title line,
    the title block's attribute values and how they differ from the drawing (`TitleBlockFields`), linking the
    stored register to the layouts by handle, then by name (`SheetSync`), the Xrecord field codec
    (`SheetRecordCodec`) and the spreadsheet's CSV (`SheetCsv`). `SheetRegisterStore` reads and writes the drawing;
    `SheetManagerWindow` and `IssueRevisionDialog` are the UI. Storage is plain Xrecords (key on code 300, value
    in 250-character pieces on code 302) in the named object dictionary entry `CSDBRIDGE_SHEET_REGISTER`, one per
    sheet plus `PROJECT`, so the data survives anything that keeps a DWG's dictionaries, and unknown keys are carried
    through untouched. The window and commands were compiled against stand-in BricsCAD types only. Check in BricsCAD:
    - `LayoutManager.Current.RenameLayout` renames a tab (this call isn't used anywhere else in the add-in yet)
    - each change in the window is one UNDO step, and UNDO is shown in the window afterwards
    - title blocks on a locked layer are updated; centred attributes stay centred
    - the window follows the active drawing, and notices tabs renamed or layouts added while it was open
    - `AISHEETINDEX` puts the rows under the cover sheet's static header, and a second run elsewhere moves them
    - the register is still there after saving with the add-in unloaded and reopening

## Roadmap ideas

- **More tools:** zoom to result, set the current layer, layer states (freeze, off, lock), mirror and stretch,
  layouts and viewports, creating and editing styles.
- **More civil annotation:** level and grade labels from the ground sampling, batter tadpoles, pit and pipe
  labels, linemarking, long section annotation.
- **Preview/accept:** draw into a temporary layer or transaction and let the user accept or
  reject.
- **A real screenshot** as an alternative to the schematic view, for checking linetypes, hatches and block
  graphics. See "Annotation and the view" for why it isn't the default.
- **Streaming:** show Claude's text as it is written.
- **Office knowledge:** standard details and block libraries described in the standards file,
  so "insert our standard pad footing detail" works.
- **Evaluation:** a set of reference prompts plus expected geometry, run through the CLI
  harness, so prompt changes can be measured. Routines are a natural source: the CLI can already run
  one with `--routine` and `--input`.
- **Routines from free text:** list the routine names in the system prompt (fixed per chat) so "do the
  usual profile tidy on MC02" can find the right routine without opening the Routines window.
