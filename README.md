# vTools  ·  v26.12.17.940

vTools is a native Rhino 8 and Rhino 9 command suite for precision curve and surface editing, fabrication layout, unrolling and matching, alignment, annotation, selection, and object management.

## Host-Isolated Installation

The installed DLLs, settings, logs and companion files live directly in bin/Release/Rhino8/net7.0-windows, bin/Release/Rhino8/net10.0-windows and bin/Release/Rhino9/net10.0-windows. Rhino 8 variants reference the Rhino 8 SDK; Rhino 9 references Rhino 9. There is no separate deployment directory or post-build copying step. Debug outputs and compiler caches remain separate by host/runtime.

For existing installations, Register.ps1 -Register validates the locally enabled DLLs, restores the per-user startup registration request, and updates plug-in/toolbar paths silently. Use -IncludeMachine as an administrator to repair existing machine-wide entries too. Previous values are backed up under backups/registration. Run registration from ordinary Windows PowerShell or from Rhino, not a Codex Windows sandbox: its registry view can differ from Rhino, so sandbox writes are refused. Confirm discovery after a normal Rhino restart; an in-process test does not verify desktop startup. Subsequent builds update the same registered files. Existing configuration values are preserved while missing defaults are added; existing toolbars are never overwritten. Close Rhino before updating a locked Release DLL, run build.ps1 once, then reopen Rhino. Use Debug for verification while Release is in use. The global material database and Rhino-native settings remain in their existing stores.

build.ps1 is a standalone Release build without Git operations; -Rebuild forces compilation when C#-derived versions are unchanged. Publishing current Release outputs runs metadata-only targets without recompiling loaded runtime variants. When compilation is required and an output is locked, the build exits successfully with a warning and preserves the pending message. Publishing remains an explicit user action. GitHub version-tag workflows validate the selected Release DLLs and package host ZIPs with repository defaults, help, toolbars and notices. They never ship installed profiles or logs, and retries add only missing assets without overwriting published files.
## What this project includes

- Rhino plug-in entry point: vToolsPlugIn
- Native commands (81):
  - [vAlign](#valign-flow) *(26.8.20.807)* — rotates selected objects in World XY by aligning a hovered target curve to a clicked stationary reference, with faded live preview and optional separation distance
  - [vBiminiParts](#vbiminiparts-flow) *(26.5.21.1827)* — builds facings, main and secondary pockets, and center references for one or more bimini cover sections; pipe size configures pocket depths
  - [vCenter](#vcenter-flow) *(26.8.12.1742)* — places a point at the combined bounding-box center, weighted mass center, or equal-weight object center of an editable geometry selection
  - [vChamfer](#vchamfer-flow) *(26.5.7.723)* — adds a chamfer line perpendicular to the middle curve at an equidistant gap; places the chamfer where the gap between two diverging curves equals the specified length
  - [vCommandFailSound](#vcommandfailsound-flow) *(26.7.23.045)* — configures and toggles an audible notification when a Rhino command ends with any result other than Success or Cancel
  - [vCleanup](#vcleanup-flow) *(26.8.20.1740)* — simplifies scoped curves, finds covered overlaps, and identifies or deletes protected short segments and control-point candidates
  - [vCurveToSpline](#vcurvetospline-flow) *(26.4.24.934)* — converts selected curves to interpolated splines with join modes, smooth/kink control, and optional in-place replacement
  - [vDiamonds](#vdiamonds-flow) *(26.5.14.928)* — draws an argyle diamond pattern with optional bounding rectangle and size/count labels; supports BySize centering mode
  - [vDir](#vdir-flow) *(26.8.24.1747)* — flips one face, every face in a polysurface, or faces pointing opposite to a clicked reference face
  - [vDupBorder](#vdupborder-flow) *(26.8.13.829)* — duplicates whole-object or selected-face borders onto a chosen layer while carrying source groups, with optional source removal and grouping for ungrouped inputs
  - [vDupEdge](#vdupedge-flow) *(26.8.13.829)* — duplicates selected Brep, mesh, extrusion, or SubD edges onto a chosen layer while carrying source groups and optionally grouping ungrouped inputs
  - [vExportDXF](#vexportdxf-flow) *(26.9.29.1802)* — exports selected objects or the document as DXF with Rhino's current export scheme, group blocks, and optional cleanup
  - [vExportPatternSmith](#vexportpatternsmith-flow) *(26.11.13.1442)* — exports prepared parts and vNest table layouts directly as PatternSmith projects, with automatic material/table settings
  - [vImportPatternSmith](#vimportpatternsmith-flow) *(26.11.19.1548)* — opens PatternSmith projects as Rhino parts and editable vNest tables
  - [vCopyToPatternSmith](#vcopytopatternsmith-flow) *(26.11.24.1601)* — prepares Rhino parts and loose geometry for Ctrl+V in PatternSmith 11
  - [vPasteFromPatternSmith](#vpastefrompatternsmith-flow) *(26.11.24.1601)* — pastes PatternSmith workspace patterns into Rhino
  - [vFacing](#vfacing-flow) *(26.5.29.1333)* — builds a four-piece closed facing boundary from a base curve and two side curves by offsetting the base inward by a specified size; collects inside objects and places the result with a DynamicDraw preview
  - [vFilterExec](#vfilterexec-flow) *(26.7.30.1223)* — runs a command with a temporary selection filter, optional current layer, and optional surface locks
  - [vFitBox](#vfitbox-flow) *(26.4.24.934)* — finds the minimum bounding box for selected objects by optimizing rotation angle
  - [vFPS](#vfps-flow) *(26.7.30.1041)* — toggles a per-viewport FPS overlay measured from short active-view rendering samples
  - [vGrain](#vgrain-flow) *(26.11.21.1910)* — places a movable, label-aware grain guide inside an automatically detected part perimeter
  - [vGroup](#vgroup-flow) *(26.5.27.1300)* — groups selected objects by closed curve, surface, polysurface, or face boundaries; each boundary is grouped with the objects inside it
  - [vGroupsManager](#vgroupsmanager-flow) *(26.8.27.839)* — manages document groups in a modeless sortable tree with actual text values, selection-distinct highlighting, optional automatic selection, membership editing, renaming, ungrouping, and empty-group cleanup
  - [vHelp](#vhelp-flow) *(26.8.26.2013)* — opens the bundled vTools command index with short descriptions and links to complete help for every command
  - [vHistory](#vhistory-flow) *(26.12.10.1040)* - highlights the Rhino History inputs and dependents of picked objects without changing the drawing
  - [vIsolate](#visolate-flow) *(26.7.22.1515)* — keeps selected objects visible while hiding every other visible normal object, optionally in a named Rhino hide set
  - [vJoin](#vjoin-flow) *(26.7.30.2016)* — joins selected objects, optionally joining copies while preserving the originals
  - [vLine](#vline-flow) *(26.4.27.2125)* — draws lines with chain modes, native construction modes at either endpoint, automatic angle constraint, and length constraints
  - [vLength](#vlength-flow) *(26.11.2.1005)* - places rounded decimal or fractional curve-length text with a cursor-side tangent-aligned preview
  - [vLineLength](#vlinelength-flow) *(26.4.27.2125)* — resizes an open curve to a target total, additive, or subtractive length
  - [vMatch](#vmatch-flow) *(26.7.1.1535)* — click near an edge-mate dot produced by [vUnrollSrf](#vunrollsrf-flow) to align the neighbouring flat part; Auto mode assembles a whole BFS selection with optional randomisation
  - [vMaterialManager](#vmaterialmanager-flow) *(26.11.3.1540)* - organizes and edits the global material library shared by vNest
  - [vMiddleCurve](#vmiddlecurve-flow) *(26.4.27.2243)* — creates an interpolated curve equidistant between two selected curves; inherits their shared group when both belong to one
  - [vMirror](#vmirror-flow) *(26.8.20.703)* — mirrors selected objects across two-point, three-point, CPlane-axis, or planar-object planes, with persistent copying and text-flipping options
  - [vNest](#vnest-flow) *(26.10.6.1920)* - manages grain-aware planar part nesting across fixed-size tables with a modeless part editor and automatic re-nesting
  - [vNotches](#vnotches-flow) *(26.6.1.1529)* — places perpendicular notch marks along one or more selected curves at clicked positions; connected curves can be selected as a joined chain; a floating panel controls notch type, dimensions, optional label, per-curve side/reverse settings, and a multiple-notch batch adder with live hover preview
  - [vOffset](#voffset-flow) *(26.4.27.2243)* — runs built-in [`Offset`](https://docs.mcneel.com/rhino/8/help/en-us/commands/offset.htm) continuously and can trim or extend new offsets to curves touching the source endpoints
  - [vObjectToCPlane](#vobjecttocplane-flow) *(26.11.20.1403)* - places selected objects face down on the active construction plane with live snapping and optional copies
  - [vOrient2pt](#vorient2pt-flow) *(26.4.24.934)* — orients objects from a source two-point frame to a target two-point frame
  - [vOrient3pt](#vorient3pt-flow) *(26.4.24.934)* — orients objects from a source three-point frame to a target three-point frame; intermediate points are optional (Enter at src2 = 1-point translate, Enter at src3 = 2-point orient)
  - [vOutline](#voutline-flow) *(26.10.16.1549)* — creates native silhouettes, grouped per source part with source-based names and configurable output layers
  - [vOverlaps](#voverlaps-flow) *(26.7.3.2104)* — selects covered or partially overlapping curves and highlights coincident edge intervals belonging to overlapping surface or polysurface faces
  - [vPart](#vpart-flow) *(26.5.18.1742)* — captures a closed perimeter from selected curves (gaps are bridged automatically), collects all visible objects inside the perimeter (curves trimmed at the boundary; other types included whole), and lets the user place the resulting Part with a full preview
  - [vPartSplit](#vpartsplit-flow) *(26.10.6.1739)* - splits a selected planar part into individually grouped material-width copies with per-part seam allowance and adjustable nominal-cut previews
  - [vPerpendicularTo](#vperpendicularto-flow) *(26.5.5.757)* — rotates curve A about its nearest endpoint so it is perpendicular to curve B in the active CPlane
  - [vPointAlongCurve](#vpointalongcurve-flow) *(26.10.2.1206)* - places a point at a chosen arc-length distance from a curve position, with snapped cursor-driven direction and live preview
  - [vPointNormalToSurface](#vpointnormaltosurface-flow) *(26.4.27.2109)* — places points projected onto the closest surface normal evaluation point
  - [vPrint](#vprint-flow) *(26.12.11.1314)* — lays out selected parts and enlarged notch labels on a single printable sheet
  - [vProjectToSurface](#vprojecttosurface-flow) *(26.7.16.1432)* — projects selected curves and points onto one or more target surfaces or polysurfaces with live preview; overhanging curve portions are clipped away
  - [vPointTrace](#vpointtrace-flow) *(26.4.30.1044)* — maps arc-length positions from a source curve onto a destination curve: pick points along the source and a corresponding point is placed on the destination at the same proportional arc-length position
  - [vRectangle](#vrectangle-flow) *(26.4.27.2259)* — creates an axis-aligned rectangle polyline from width/height inputs driven by numeric value or selected curve lengths
  - [vReGroup](#vregroup-flow) *(26.8.3.845)* — dissolves all existing groups (including nested sub-groups) on the selected objects and collects them into one new group
  - [vScallop](#vscallop-flow) *(26.4.27.2125)* — creates an arc scallop between two points or along a selected line
  - [vSeam](#vseam-flow) *(26.10.30.1940)* - adds outward whole-part or kink-edge seam allowances with automatic caps, neighbor joins and point-distance chamfers
  - [vSelGroup](#vselgroup-flow) *(26.10.13.1820)* - transparently selects, adds or deselects an innermost group within a parent group, with hover highlighting
  - [vSelSame](#vselsame-flow) *(26.10.19.1316)* - selects objects by relevant geometry, attributes, part names and nesting properties, with checked-criteria previews
  - [vSettings](#vsettings-flow) *(26.10.30.1647)* - edits saved command options and advanced appearance, timing and tolerance defaults in the loaded plug-in profile
  - [vSetPt](#vsetpt-flow) *(26.5.28.1145)* — previews and aligns preselected edit-point or control-point grips, or cursor-nearest endpoints, using Rhino's [SetPt](https://docs.mcneel.com/rhino/8/help/en-us/commands/setpt.htm) command
  - [vShade](#vshade-flow) *(26.9.28.1022)* — repeatedly creates identified Reference-layer angle bisectors and perpendicular shade lines, with optional non-crossing connected boundaries
  - [vSlice](#vslice-flow) *(26.11.20.1403)* - splits selected curves, surfaces, solids and meshes at an unbounded plane picked from a face or three points
  - [vSmooth](#vsmooth-flow) *(26.8.4.0)* — adjusts a selected curve so it transitions smoothly (G1) into one or two connected neighbours by eliminating kinks at shared endpoints; per-end StrengthStart/StrengthEnd, Copy, and Join options
  - [vShow](#vshow-flow) *(26.7.22.1818)* — shows one named hidden-object set, or all named sets, without cancelling the command already in progress
  - [vSplit](#vsplit-flow) *(26.7.9.1647)* — interactively splits selected curves at picked real point markers with distinct add/remove colors and shapes plus point snapping
  - [vSplitAtCorners](#vsplitatcorners-flow) *(26.4.27.2125)* — splits curves at detected corners with interactive per-corner toggle preview
  - [vSweep2](#vsweep2-flow) *(26.12.2.1244)* - runs native Sweep2 and can reverse the output normal without breaking History
  - [vSweep2Migrate](#vsweep2migrate-flow) *(26.12.7.2141)* - transfers History from the old Sweep2 flip plug-in to vTools without changing direction
  - [vTangent](#vtangent-flow) *(26.5.5.757)* — moves a curve rigidly so one or both endpoints align tangentially to selected driver curves
  - [vTextAligned](#vtextaligned-flow) *(26.4.27.2125)* — places or repositions annotation text aligned and offset along a selected curve
  - [vTextFlip](#vtextflip-flow) *(26.4.27.2125)* — flips or rotates annotation text while preserving dimension and leader lines
  - [vTitle](#vtitle-flow) *(26.7.1.1755)* — places or edits a titled annotation text box with optional bounding rectangle; hover to highlight, click existing to edit
  - [vToggleAxes](#vtoggleaxes-flow) *(26.6.22.1811)* — toggles visible viewport axes (grid/construction axes plus display-mode Z axis)
  - [vToggleControlPoints](#vtogglecontrolpoints-flow) *(26.7.13.1046)* — toggles selected objects between edit points on the curve and off-curve control points
  - [vToggleLinkedGrips](#vtogglelinkedgrips-flow) *(26.12.16.1952)* — keeps coincident control points on separate curves together after a grip edit
  - [vTogglePerpGumball](#vtoggleperpgumball-flow) *(26.4.24.1712)* — toggles a monitor that auto-orients the gumball perpendicular to selected grips
  - [vToggleView](#vtoggleview-flow) *(26.10.1.1632)* — toggles perspective/CPlane plan or projection, or activates a standard view with optional tab creation without interrupting another command
  - [vTrim](#vtrim-flow) *(26.4.24.1633)* — trims and extends curves with auto-cutter detection and join of extensions
  - [vTrimOff](#vtrimoff-flow) *(26.5.18.849)* — trims selected curves to the outer boundary of the enclosed region they collectively form; protruding ends are removed automatically
  - [vUnrollSrf](#vunrollsrf-flow) *(26.5.19.1918)* — unrolls selected surfaces through native [UnrollSrfUV](https://docs.mcneel.com/rhino/8/help/en-us/commands/unrollsrf.htm#unrollsrfuv) by default, or [UnrollSrf](https://docs.mcneel.com/rhino/8/help/en-us/commands/unrollsrf.htm) with UV disabled; reruns preserve labels, shared-edge markers, part identities and prior flat placement
  - [vUzip](#vuzip-flow) *(26.4.24.934)* — full U-zip workflow in one command: selects three U-shape arm curves, computes the inward-offset center curve with fillet, and optionally produces glass, vis, and parts output with label and tail settings
  - [vUzipCenter](#vuzipcenter-flow) *(26.5.1.1903)* — offsets a U-shape's three curves inward, fillets the inside corners, and produces a single joined open curve
  - [vUzipParts](#vuzipparts-flow) *(26.5.8.1249)* — creates U-zip parts from a center curve into labeled reference, plot, and cut output groups
- Shared command configuration file: vTools.config.json
- Runtime command diagnostics in `vTools.log` beside the loaded DLL
- Rhino's main window title shows `*` after the document name while the active document has unsaved changes, for example `Drawing.3dm* - Rhino 8`. The marker clears when Rhino marks the document saved or switches to a clean document. It is on by default in Windows Rhino. To disable it, search for **Show Unsaved Document Marker** in **vSettings > Advanced defaults**, apply the change, and restart Rhino.
- Automatic history-break highlighting uses orange shading with a dark magenta outline for affected objects, including temporary copies of deleted history outputs. Rhino's own history warning remains unchanged. Highlights remain visible while the native modal warning is open, even if Rhino has already ended the command, and clear after the warning is accepted or canceled. Undo/Redo, document changes, or two Esc presses also clear them. This follows Rhino's broken-history warning setting; turn off **History Highlight > Enabled** in vSettings and click **Apply** to disable the monitor without restarting Rhino.
- Direct curve, join, slice, and orientation edits that can break History ask for confirmation before changing the drawing. **Cancel** skips the proposed edit or batch; copying without changing the originals does not prompt. The confirmation follows Rhino's broken-history warning setting.
- Run `Toolbar\SyncToolbarIcons.ps1` with Rhino closed after changing toolbar artwork or adding commands; it refreshes matching icons and adds missing vTools buttons, macros, icons and required flyouts in all existing Release toolbar variants (Rhino 8 .NET 7, Rhino 8 .NET 10 and Rhino 9 .NET 10), plus registered toolbar files and Rhino's default UI files. Discovery includes inactive runtimes; `-TargetRui` limits synchronization to explicitly supplied files. Existing button order, custom macros and unrelated toolbars are preserved. Each changed RUI is backed up before replacement; repeated runs do not duplicate buttons.

## Requirements

- Rhino installations for the enabled variants (Rhino 9 WIP also works for Rhino 9)
- .NET SDK 10.0+; the .NET 7 targeting pack is needed only if its build is enabled
- Windows

## Build

From this folder:

```powershell
.\build.ps1
```

This standalone Release build does not require Git and never commits or pushes.
Local builds, including direct project builds and Debug verification while Release
is in use, build only Rhino 8 / .NET 10. Standalone builds check only that DLL for
currency, locks and installation validity. Other existing variants are not removed
or unregistered. Use [Build.Options.props](Build.Options.props) to configure the
publish option and Release DLL unlock behavior.

Rhino 8 and Rhino 9 builds compile and embed host-specific native components for Sweep2 History and curved-outline fitting.
Building from source requires the matching Rhino C/C++ SDK, Visual Studio C++
Build Tools with v142, and Windows SDK 19041 for Rhino 8 or 22621 for Rhino 9.
Installing a built vTools DLL does not require those tools or a separate
Rhino plug-in. vTools loads the helper from its local cache and checks the host version.

Automatic curved-outline fits in vPartSplit, vShade Split, vBiminiParts, and vNest use the embedded helper for exact bounds. The search still skips angles that cannot improve the fit and measures retained angles with the same Rhino geometry operations and tolerances. If the helper is unavailable, fitting uses RhinoCommon as before.

Repository maintainers can use `.\build.ps1 -Publish` to sign and push the
version commit and publish the GitHub release. Publishing builds and validates
both Rhino 8 runtime variants and, by default, Rhino 9 when needed. Set
`PublishRhino9Net10` to `false` in `Build.Options.props` to publish only the two
Rhino 8 variants. Publishing does not change local build targets or registrations.
When all Release DLLs already match the source-derived version and are current with
the C# and applicable Sweep2 build inputs, publishing reuses them without recompiling,
including while Rhino has the DLL loaded.

Build behavior:

1. When compilation is needed and an enabled Release DLL is locked, the build waits by default. Close Rhino or the app using the DLL and the build resumes without a prompt. Press Ctrl+C to cancel. Set `WaitForReleaseDllUnlock` to `false` in Build.Options.props to restore manual retry in an interactive terminal or skip the locked build in a noninteractive terminal. Run `.\build.ps1 -NoRetry` to skip without waiting or prompting for one invocation.
2. Existing output directories for the enabled variants are restored if compilation fails, so a failed build cannot remove the last working Release files.
3. After every successful Release build, a timestamped backup snapshot is created automatically.
4. When `-Publish` finds a changed release DLL, the signed commit and version tag are pushed. GitHub packages the selected DLLs, per-host ZIPs and toolbar `.rui` file.
5. The build script highlights each completed Rhino and .NET variant in green as it finishes. Variants skipped because their outputs are already current do not show a completion line.

## Output

Each enabled variant writes `vTools.dll`, settings, toolbar and help to its own folder:

- Rhino 8 / .NET 10: `bin/Release/Rhino8/net10.0-windows/`
- Rhino 8 / .NET 7: `bin/Release/Rhino8/net7.0-windows/`
- Rhino 9 / .NET 10: `bin/Release/Rhino9/net10.0-windows/`
- Automatic backups: `bin/Release/backups/YY.MM.DD.HHMMSS/Rhino<major>/<target-framework>/`

## Command help

Open Rhino's Command Help panel and enable Auto-Update. While a vTools command is active,
the panel follows it to that command's bundled offline topic; F1 opens the same topic.
The help document is generated from the command flows below as needed and is also
embedded in the DLL for installations that do not include the separate HTML file. Topics
use Rhino's current help palette and follow the official command-help Steps and
Command-line options structure. Each topic links to a generated `vHelp` index containing
all commands, their short descriptions, and links to their complete topics. References to
other commands become help links only when a context-specific Markdown link is authored in
this README; native command links point to the matching official Rhino help. Numbered command steps continue across embedded option
lists instead of restarting at one. Edit
`Help/vToolsHelp.template.html` for layout and style;
the sample topic in that template can be previewed directly. Edit the README command flows
for generated help content. The build generates one shared `Help/vToolsHelp.html` for all
Rhino variants when the README, template, or generator changes, or when the output is missing.
Both the build script and direct builds reuse the same cache. The build script copies changed
or missing help to existing Debug and Release output folders before
checking whether DLL compilation can be skipped. A newer external help file takes priority
over the embedded fallback, so help-only edits do not require a new DLL.

## Rhino usage

All command options persist by default unless stated otherwise.

Native commands (81): [vAlign](#valign-flow), [vBiminiParts](#vbiminiparts-flow), [vCenter](#vcenter-flow), [vChamfer](#vchamfer-flow), [vCommandFailSound](#vcommandfailsound-flow), [vCleanup](#vcleanup-flow), [vCurveToSpline](#vcurvetospline-flow), [vDiamonds](#vdiamonds-flow), [vDir](#vdir-flow), [vDupBorder](#vdupborder-flow), [vDupEdge](#vdupedge-flow), [vExportDXF](#vexportdxf-flow), [vExportPatternSmith](#vexportpatternsmith-flow), [vImportPatternSmith](#vimportpatternsmith-flow), [vCopyToPatternSmith](#vcopytopatternsmith-flow), [vPasteFromPatternSmith](#vpastefrompatternsmith-flow), [vFacing](#vfacing-flow), [vFilterExec](#vfilterexec-flow), [vFitBox](#vfitbox-flow), [vFPS](#vfps-flow), [vGrain](#vgrain-flow), [vGroup](#vgroup-flow), [vGroupsManager](#vgroupsmanager-flow), [vHelp](#vhelp-flow), [vHistory](#vhistory-flow), [vIsolate](#visolate-flow), [vJoin](#vjoin-flow), [vLine](#vline-flow), [vLength](#vlength-flow), [vLineLength](#vlinelength-flow), [vMatch](#vmatch-flow), [vMaterialManager](#vmaterialmanager-flow), [vMiddleCurve](#vmiddlecurve-flow), [vMirror](#vmirror-flow), [vNest](#vnest-flow), [vNotches](#vnotches-flow), [vOffset](#voffset-flow), [vObjectToCPlane](#vobjecttocplane-flow), [vOrient2pt](#vorient2pt-flow), [vOrient3pt](#vorient3pt-flow), [vOutline](#voutline-flow), [vOverlaps](#voverlaps-flow), [vPart](#vpart-flow), [vPartSplit](#vpartsplit-flow), [vPerpendicularTo](#vperpendicularto-flow), [vPointAlongCurve](#vpointalongcurve-flow), [vPointNormalToSurface](#vpointnormaltosurface-flow), [vPrint](#vprint-flow), [vProjectToSurface](#vprojecttosurface-flow), [vPointTrace](#vpointtrace-flow), [vRectangle](#vrectangle-flow), [vReGroup](#vregroup-flow), [vScallop](#vscallop-flow), [vSeam](#vseam-flow), [vSelGroup](#vselgroup-flow), [vSelSame](#vselsame-flow), [vSettings](#vsettings-flow), [vSetPt](#vsetpt-flow), [vShade](#vshade-flow), [vSlice](#vslice-flow), [vSmooth](#vsmooth-flow), [vShow](#vshow-flow), [vSplit](#vsplit-flow), [vSplitAtCorners](#vsplitatcorners-flow), [vSweep2](#vsweep2-flow), [vSweep2Migrate](#vsweep2migrate-flow), [vTangent](#vtangent-flow), [vTextAligned](#vtextaligned-flow), [vTextFlip](#vtextflip-flow), [vTitle](#vtitle-flow), [vToggleAxes](#vtoggleaxes-flow), [vToggleControlPoints](#vtogglecontrolpoints-flow), [vToggleLinkedGrips](#vtogglelinkedgrips-flow), [vTogglePerpGumball](#vtoggleperpgumball-flow), [vToggleView](#vtoggleview-flow), [vTrim](#vtrim-flow), [vTrimOff](#vtrimoff-flow), [vUnrollSrf](#vunrollsrf-flow), [vUzip](#vuzip-flow), [vUzipCenter](#vuzipcenter-flow), [vUzipParts](#vuzipparts-flow).

1. Load the plug-in assembly in Rhino.
1. Run one of the native commands.

### Command-line recall

On Windows, while no command is running, press **Up** to recall older commands from the current session and **Down** to move toward newer ones. By default these keys replace Up/Down nudging in the viewport and focus the command entry when they insert a recalled command. Pressing Down past the newest entry restores whatever you had typed before browsing. At either limit, or with no history, further Up/Down presses leave the text and drawing unchanged. Recalled commands are editable and do not run until you press Enter. Hidden and internal commands are excluded. Left/Right, modified arrows, active command prompts, and other text fields keep their normal behavior.

Typed history keeps the submitted starting line, including `_`, `'`, `!`, or `-` prefixes and options on that line. When Rhino clears the entry before recall can read it, the matching command echo preserves the prefixes Rhino reports. An explicitly entered transparent command such as `'_Zoom` can be recalled even when it was started inside another command; ordinary prompt answers are not recorded. Typing an alias such as `SWE` recalls `SWE`, not the commands it expands to. [vFilterExec](#vfilterexec-flow) also supplies the invoking alias directly when Rhino does not expose the original keystrokes. Internal native calls, deferred tool restarts, and Repeat setup do not add recall entries or hide the original command. Commands without a submitted line, a matching echo, or a known invoking alias appear by name.

Recall is enabled by default and remembers up to 100 commands per session. In [vSettings](#vsettings-flow), choose **Command Line** under advanced defaults to disable recall, change the limit (1 to 1,000 commands), or enable **Require command-line focus** (off by default). Turning on focus-only recall leaves viewport nudging to Rhino. With focus-only recall off, a hidden command pane leaves Up/Down reserved for recall, but there is no command entry to display the text until the pane is visible.

Recall does not intercept Up/Down during commands, script runs or Rhino pickers. While vNest is open for the active drawing, the viewport arrows stay available for part movement and the usual Rhino controls. Explicitly focusing the idle command line still enables recall.

### vAlign flow

1. Preselect objects or run `vAlign` and select the objects to rotate. Group members are treated as one movable object.
1. Click the stationary reference curve or surface/polysurface edge near the end that should receive the target, or press Enter to use World Ortho. Kinks of 30 degrees or more are independently selectable segments.
1. Hover a target curve or edge within the movable selection. The target is highlighted and the complete transformed result previews faded. With a reference, a thin line connects the picked points and moving the cursor across the target controls the rotation/offset side; hold Shift or Ctrl to reverse that side. Click any stationary curve or edge during this stage to replace the reference, including clicking the current reference near its other end. Without a reference, the target aligns vertically by default and horizontally while Shift or Ctrl is held, with cursor side choosing the direction. Click the target to apply the preview.
1. Alignment uses World XY rotation around World Z, independent of the active view. Open curves match the clicked ends so the objects are not inadvertently reversed.

Options:

- `Distance`: a non-negative separation from a selected reference edge. Cursor side controls the destination side. Enter `None` to rotate in place around the selected objects' center of mass without translating them. Accepted changes, including `None`, persist between runs and Rhino sessions even if the command is later canceled. Distance is ignored in reference-free World Ortho mode.
- `Loop`: `Yes` by default. After each alignment, selection is cleared and the command asks for objects, a reference, and a target again. Preselection is accepted only for the first cycle. `No` finishes after one alignment. Press Esc to finish the loop; completed alignments remain.
- `SaveDefaults`: `Yes` by default. Set `No` before entering temporary `Distance` or `Loop` values, including in a macro. Temporary choices last for this run and do not change saved defaults; this toggle resets to `Yes` at the next run. Switching back to `Yes` saves the current choices.

### vBiminiParts flow

Pocket and facing details still use the exact Rhino curve checks. Curves whose projected bounds are outside a pocket or trimming strip are skipped before intersection testing. Detail scans log one timing and count summary per piece instead of writing a log entry for every fragment. The pocket clearance search uses the embedded Rhino C++ helper to skip samples outside the seam's padded bounds and stops as soon as one sample violates the clearance. It uses the same sampling, exact closest-point checks and placement rules, and falls back to RhinoCommon when the helper cannot complete the search.

1. Select one or more grouped covers, closed curves, or sets of connected boundary edges. Press Enter to confirm, or preselect the covers before running the command. Each closed section is processed separately; grouped details remain available for its generated pieces.
1. The command reads linked `vSeam` boundaries without re-offsetting them, keeping chamfers and per-edge allowances. Older boundaries can be recovered by joining connected curves. If an existing boundary cannot be recovered as a closed loop, the command stops without changing it. Only when there is no existing outline to reuse does a PLOT selection offset outward or a CUT1 selection offset inward. Both boundaries are broken into top/bottom/left/right segments for the generated parts.
1. **Stage 2 — Main pockets**: click each desired seam or finished top/bottom edge across all sections, then press Enter. Each section allows at most one pocket on each of its two eligible sides.
1. **Stage 3 — Secondary pockets**: click the remaining outward-bulging edges, then press Enter. With multiple selected cover sections, clicking an inward-bulging edge looks for its outward mate on another selected section. vBiminiParts uses paired unroll edge markers first. Without a usable pair, it checks finished length and shape, allowing small differences between separately flattened edges when their finished lengths agree. It highlights the edge it will use and transfers the clicked position. If the match is ambiguous or already used, click an available outward edge directly. Straight edges cannot take a secondary pocket. Picking the seam or finished edge consumes the same side. For both pocket types, a straight guide spanning the opposing edges near their midpoints always supplies the center, regardless of where you click. Without a qualifying guide, click where you want the center.
1. Before generating secondary pockets, proposed lengths are compared with the previous secondary-pocket length stored in the Rhino document. When they differ, the command asks whether to reuse the previous length once per distinct proposal. A successfully created secondary pocket updates the stored value.
1. Output is built automatically:

    - **Facing parts** (port and starboard sides) with interior objects collected. The inset follows the original side edge without offsetting the corner chamfers into a hook, then trims to the original end caps. vNest identifies these parts and any split pieces as facings.
    - **Main pocket outline** — closed filleted rectangle trimmed to the boundary.
    - **Secondary pocket outline(s)** — closed filleted shapes with seam clearance and offset finish end lines that reach the cut outline.
    - **Center reference line** through all pocket center points on the original cover. Center guides stay on the cover even when moved to another layer. An existing untagged straight guide spanning both cover centers is also excluded from the copies, independently of the part split lines.

1. Output layers: `PLOT` (finished curve segments), `CUT1` (seam and pocket outlines), `Reference` (center points and center line).

Generated facings and pockets link their matching `CUT1` allowances to their own `PLOT` finished curves as `vSeam` allowances. A facing's inset edge stops at its sew lines and is linked to the facing with zero allowance, which Properties+ displays when that edge is selected. The adjoining cut allowance owns the cap segments that close the perimeter. The command keeps the authored cut if the finished curves do not establish both inset ends. The original cover and pocket fold marks are unchanged. Split pieces retain their own sew-curve links. Copied notches and labels are linked to the new piece when their original source or finished-curve station can be matched unambiguously.

To change that inset later, select the inset's finished curve and edit **Width** in Properties+ with **Whole part** off. A positive width makes the original edge the sew line; `0` makes it the cut edge again. A seam set entirely to zero stays editable, so entering a positive width on a selected edge restores its allowance even when no offset curve remains. vSeam rebuilds the adjoining caps and keeps the other widths. With **Whole part** on, a positive width still leaves zero-width insets at zero.
1. Standalone generated curves inherit the selected boundary curves' groups. Facing and pocket parts, including split pieces, have their own groups and inherit the cover's assigned vNest material without copying its placement or copy count.
1. For multiple sections, when the selected layouts and generated pieces need more room, lower cover sections move straight down in World Y with their details and generated pieces. Hidden group members and linked notches move with the cover without becoming visible or affecting clearance, including normal objects on disabled layers or sublayers. Sections with enough room stay in place. Locked or shared geometry that cannot move as a complete section prevents automatic spacing; the command reports it. The command's Undo restores generation and spacing together.

For side facings only, press Enter without selecting a curve at both pocket prompts.

Options:

- `PipeSize`: selects a pipe size group which sets `MainPktDepth`, `SecPktDepth`, and optional `ExtraRect` dimensions. All groups are configurable in `vTools.config.json` under `vBiminiParts`.
- `MaterialWidth`: usable fabric width in inches (default 60), measured along the long edge of each facing or pocket for crosswise cutting. The bimini body is unaffected.
- `Split`: off by default. When enabled, an oversized facing or pocket is split into separately grouped cut pieces with sew lines and the configured seam allowance included in the width check. If a valid cut cannot be made, the command reports it and leaves the part unsplit.
- `PocketSizeTolerance`: maximum permitted overage in inches (default 3) for shortening a secondary pocket with Split enabled. Within that tolerance, the pocket is shortened to fit the actual material width without rounding down to a zipper size. Zero disables shortening. If a shortened outline cannot fit, the original pocket is split.
- `Reinforcements`: on by default. For every main pocket, adds a 6 × 5 in **MAIN ZIP** blank. For every secondary pocket, adds a 3 × 3 in **SEC ZIP** blank and a 9 × 7 in **SEC REINF SALVAGE** blank. The rectangles stay closed on `CUT1`. MAIN ZIP and SEC REINF SALVAGE also have a separate vertical `CUT1` center line. Labels use `Reference` and fit one word per line inside each blank. The blanks are arranged edge to edge, in one row per type with no gap between rows, below the finished layout. Each remains its own reinforcement part and inherits its pocket's material, including the material preset if assigned.
- `Binding` and `Flap`: off by default, remembered, and available at the same prompts as Material Width. Each strip is **Material Width + 1 inch** long. Set **Binding Width Inches** (default 1.5) and **Flap Width Inches** (default 3) in **vSettings > Advanced defaults > vBiminiParts**; these apply on the next run. Binding count rounds up from each finished main pocket's inner zipper edge, then adds one strip for each completed secondary pocket on the same material. Secondary pockets do not add flap strips. Flap count rounds up from each main pocket's outer edge, then doubles for two sets. Width splitting a pocket does not change the count. Each type and material gets one grouped part below the covers and reinforcements. The binding and flap stacks sit side by side for each material, with vertical CUT1 lines, shared cuts between strips, and horizontal Reference lines closing the ends. Each stack has one editable **BINDING** or **FLAP** label on the Reference layer, sized to and centered on the full stack; it may cross the internal cuts. The stacks are marked **Overcut** for vNest.

For each secondary pocket created, the command line reports its finished fold-to-fold length in inches and whether it was shortened for material width. If it was shortened, the line also reports the reduction and the material width.
- `Grain`: on by default. Adds a centered GRAIN line to each generated facing or pocket, including each split piece. A main-pocket guide follows the long edge of the tightest rotated rectangle around that piece's cut outline, including when the piece is angled in the drawing. The rectangle is not added to the drawing. Facings and secondary pockets keep their existing grain direction. Reinforcement blanks get a vertical GRAIN guide beside the label, clear of the center cut line. The shared vGrain fit keeps new guides inside the cut and clear of labels or holes. Existing guides are not duplicated.

Material fit and Grain options are available at every selection and confirmation prompt. They are remembered and can also be changed in `vSettings`.

The cover's center guide, center points, and secondary fold reference points stay on the cover; they are not copied into pockets. The guide can meet the finished edge, the cut edge, or one of each, even when it extends outside the cover. New Reference points join the cover's existing group, if it has one. Each secondary pocket adds editable, unlabeled C notches on the cover's cut line. A notch at the same fold station is reused even if it is slightly shifted along the edge (up to 1/16 inch); manually created notches take precedence over generated ones. A successful rerun removes only redundant or obsolete generated fold notches linked to the current cover. The Reference points remain even if a C notch cannot be placed. When a split crosses a pocket's labeled center notch, the generated pocket pieces omit that copied notch and carry its label on both new seam allowances. The original notch and label stay in place.
Regenerating a pocket replaces the generated source pocket without deleting cover references or copies already placed on nest tables.

### vCenter flow

1. Preselect geometry or select it after running `vCenter`; add or remove individual objects before pressing Enter, with group selection matching [vFitBox](#vfitbox-flow).
1. A point preview updates as the selection changes.
1. Set `Method` from the option list or type `BoundingBox`, `Mass`, or `Objects` directly. The selected method is saved immediately.
1. Press Enter to place a normal Rhino point on the current layer while preserving the source selection.

Methods:

- `BoundingBox`: center of the combined world-coordinate bounding box.
- `Mass`: volume-weighted center for solids, otherwise area-weighted center, curve-length-weighted center, or the available point/fallback center.
- `Objects`: equal-weight average of each selected object's natural volume, area, length, point, or bounding-box center.

### vChamfer flow

1. Pick **curve 1** — near the corner of the two diverging curves. For one closed curve, pick it near the corner to chamfer; the closest G1 kink is used and the second-curve prompt is skipped.
1. For open curves, pick **curve 2** near the same corner.
Options:

    - `Length`: the desired chamfer line length — the perpendicular (equidistant) gap between both curves at the chamfer point. The chamfer is placed where the equidistant gap equals this value, with the line perpendicular to the middle curve.
    - `Trim`: `Yes` trims both curves to the chamfer endpoints; `No` only adds the line.
    - `Join` *(Trim=Yes only)*: `Yes` joins trimmed curves and the chamfer line into a single polycurve.

1. Optional — pick a **reference point** to reposition the chamfer: click anywhere near the curves. The chamfer moves to the arc position where the chamfer line's midpoint is exactly `Length` units away from the click (toward the corner). Press `ClearPoint` to revert to the gap-based placement.
1. Press Enter to apply.

Notes:
- Open-curve corner detection uses the closest endpoint pair. Closed-curve detection uses the G1 corner closest to the cursor and rebuilds the same object around the chamfer. Extension stubs (toward a virtual corner) are shown in the preview when `Trim=Yes` and the cut falls inside the extension zone.
- All options persist to `vTools.config.json` under `vChamfer`.

### vCommandFailSound flow

1. Press Enter when configuration is complete.

Options:

- `Enabled`: turns failure monitoring on or off and saves the state immediately.
- `Sound`: selects the system default, Asterisk, Exclamation, Hand, Question, or a custom audio file.
- `AudioFile`: opens a file picker and selects `Custom` automatically.
- `Preview`: plays the current choice without changing the watcher state.

While enabled, the selected sound plays whenever a Rhino command ends with any result other than `Success` or `Cancel`. Sound choices persist immediately in the shared `vTools.config.json`, and the watcher detaches automatically when the plug-in shuts down.
Failure monitoring is enabled by default when the plug-in loads.

### vCleanup flow

Shared overlap detection ignores nest table frames, dividers and label decorations, without excluding the parts inside those tables. Empty native overlap intervals and coverage projections that collapse to one point are not counted as overlapping sections, so cleanup and export use the same findings.

Choose `OrphanPartData` at the selection prompt to run data-only cleanup without simplifying, deleting or selecting geometry. It scans saved part settings, custom fields and display names, then reports the number of orphaned part records and entries. Choose `Delete` to remove them or `Cancel` to leave them untouched. Active groups, existing boundary objects, unknown keys and records referenced by placed nesting output are retained, including hidden and locked objects and block-definition contents. Undo restores the removed entries. This action is never run automatically by normal cleanup or export optimization.

1. Preselect curves or add/remove individual curves at the command prompt. Press Enter with no curve selection to process every curve object in the document.
1. Press Enter after selection to approve and run cleanup.
1. Enabled processing runs in order: [SimplifyCrv](https://docs.mcneel.com/rhino/8/help/en-us/commands/simplifycrv.htm)-compatible curve simplification, shared [vOverlaps](#voverlaps-flow) detection, then short segment and adjacent control-point analysis. Open-curve endpoints remain protected.
1. Review the surviving highlighted, selected, or named-selection findings.

Options:

- `Threshold`: maximum short-geometry length in model units; the default is `0.02`.
- `HighlightShort`: highlights surviving short findings in magenta and overlaps in cyan until the next `vCleanup` run. Highlights follow completed drawing edits, disappear when repaired, and return if Undo restores the issue.
- `Preselect`: selects surviving `Short`, `Overlaps`, `All`, or `No` findings after deletion.
- `AutoDelete`: deletes `Short`, `Overlaps`, `All`, or `No` findings. Any deleting mode runs `SimplifyCrv` once more afterward when simplification is enabled.
- `SimplifyCrv`: runs Rhino-compatible curve simplification before analysis and, when deleting findings, once more afterward.
- `Overlaps`: runs shared [vOverlaps](#voverlaps-flow) detection before the short-geometry scan.
- `OverlapSegments`: when `Yes` (the default), splits the chosen source of a partial overlap and selects or deletes only its exact overlapping piece; `No` targets the chosen whole source curve. This setting is shared with `vOverlaps`.

With `AutoDelete=No`, results are saved as the document named selections `vCleanup Short geometry` and `vCleanup Overlaps`. All settings persist.

`vCleanup`, `vExportDXF`, and `vExportPatternSmith` use the same finding display: magenta for short geometry, cyan for overlaps, with a contrasting outline. Curves that become subpixel at distant zoom levels receive a fixed-screen-size cue. Existing cleanup color/size preferences are shared; outline and minimum-cue settings are available in `vSettings` under `CleanupFindingDisplay`.

Starting any of these commands clears previous cleanup/export highlights. In `vExportPatternSmith`, **Highlight findings** keeps overlap and short-geometry highlights visible if you close the export window without exporting, including after a failed or canceled export. A successful project export clears those highlights. The deletion preview closes with the export window. Press Esc three times quickly to dismiss cleanup highlights and stop live tracking. A single Esc still performs Rhino's normal cancellation. The maximum time between presses is configurable in `vSettings` under `CleanupFindingDisplay`.
In the PatternSmith export window, **Ignore** dismisses the current findings review with one click and continues preparation without deleting the flagged geometry. Changing source geometry or cleanup settings can trigger a fresh review.

### vExportPatternSmith flow

Request preparation indexes the member objects of selected vNest tables once. Export keeps the existing table ownership, cutting-side checks, and geometry conversion rules.

Enable **Native seams and notches** on the **Preparation** tab to export linked allowances and supported notches as editable PatternSmith effects. The default is off. Imported seam end styles are reused when they reproduce the prepared path. Closed outside seam chains run counterclockwise in the stored pattern, including patterns used for mirrored nest copies. Export adjusts the seam side when a curve reverses and can retry a finer sew-line fit without relaxing the cut tolerance. It accepts a native effect only if the generated cut and notch paths still match. When a native effect cannot match the unthinned prepared geometry on its mapped tools, its curves are exported instead. This option does not modify the Rhino drawing or change DXF export.

**Seam edge tolerance (in)** allows a larger deviation on the generated cut edge of an editable allowance. The default, zero, uses the drawing's absolute tolerance. It does not relax sew-line or notch checks, including on a tool shared with the sew line. This option is also in [vSettings](#vsettings-flow) under **vExportPatternSmith**.

**V / Castle notch treatment** controls the segment of the export edge between the two notch ends, including Open V and external profiles. **Keep edge** leaves the segment in place; **Move edge to split layer** relocates it and exports notches as curves; **Trim edge** (default) removes the segment so the cut follows the notch. Slit and T notches have no segment to treat. The saved `notch_trim` values in `vSettings` are still `No`, `Split`, and `Trim`.

Enable **Prioritize thinning over editable seams** to use the prepared, thinned curves instead of native editable allowances when exporting affected splines with **Max error (in)** above zero. Notches in the same allowance export as prepared paths; independent native notches can remain editable. The option is off by default, is available in `vSettings`, and does not bypass the Element perimeter check or its unthinned retry.

All newly exported or copied geometry patterns can be nested in PatternSmith, including a single line, open cut paths, and Overcut strips merged into a project. Labels and previews remain non-nestable. Open paths use a Box footprint and keep their actual curves and any existing table placement without adding closing cuts. Patterns already in a merge destination keep their saved settings.

The export window stays open until export succeeds. It shows the current stage, progress, elapsed time and estimated time remaining; Cancel or Esc stops the native writer without replacing the destination. The Preparation tab contains PS-only grain, origin, notch, curve, text and cleanup controls. These saved choices are independent of vExportDXF, vCleanup and vOverlaps. Export copies are prepared only after Export is clicked. Each table's vNest Gap is exported as project-local Copy spacing, and tables follow natural table-name order. Catalog defaults and part positions remain unchanged. Custom IDs use the short `c0000`-`c9999` namespace, persist globally and are checked for collisions. New and merged projects embed a transparent 640 x 400 PNG preview, matching PatternSmith's size and fitting the entire exported workspace, including unplaced original parts, without stretching.

Tables mapped to the same PatternSmith material share the first matching project material when their widths and vNest gaps each differ by at most 0.0156 inch. This avoids duplicate IDs caused by tiny measurement differences without moving any parts. Larger differences create separate variants on a fresh export. Merge keeps existing material entries and can reuse a different roll width if the incoming copies fit and the other settings match.
The thumbnail fits the visible drawing into the frame with a four-pixel border on its limiting axis. It keeps the workspace proportions, so wide or tall layouts can leave more space on the other axis. Regular font glyphs are filled in their mapped tool colors, preserving holes in letters and numbers. Native single-stroke lettering remains stroked. This affects only the PNG, not the editable text or exported tool paths.

`vExportPatternSmith` writes a native `.project` file directly from the same temporary export parts prepared by `vExportDXF`. Select the desired vNest tables or parts, run the command, and choose the destination filename. With no selection, it selects all placed vNest tables in the visible, unlocked export scope and exports them without loose parts. If that scope contains no tables, it exports the whole visible, unlocked drawing without selecting it. Select loose parts explicitly to include them when tables are present.

The command reuses saved `vExportDXF` preparation settings for grain removal, notch trim/split/join, non-cutting endpoint trim, optional cleanup, curve explosion, multiline text, and part grouping. Use `-vExportPatternSmith` to change those shared export options for a run. Source objects, selection, temporary layers, and document save state follow the existing export restoration behavior. DXF export schemes and an intermediate DXF file are not required.

When PatternSmith reports geometry outside a derived cut perimeter, vTools checks flagged non-cutting paths against the actual cut loop. Paths confirmed inside or touching the edge within the 0.002-inch comparison tolerance export unchanged, with existing nest placements preserved. The same check accepts a known slit notch that touches the edge and points into the part without crossing another edge. When that check passes but PatternSmith still uses a rectangular footprint, project export retries the Element outline in PatternSmith's native counterclockwise order. It uses the result only if validation passes and the paths, tools, and positions are preserved; it does not reverse contours with editable seam or notch effects. For a blocking finding, the export window names the part and highlights the corresponding Rhino objects when their sources are known. Inspect them in the drawing without changing selection. The highlight clears when the window closes; a failed check does not clip the objects, change their tools, or replace the destination file.

After a perimeter failure that allows Box fallback, **Retry with Box** tries the export with a rectangular nesting footprint for only the affected parts. It does not change saved settings. Under **Preparation**, **Use Box if Element perimeter fails** enables that behavior by default for later project exports; it is initially off. Other parts keep their Element perimeters. No rectangle is sent to the cutter; the prepared paths and existing nest placements stay unchanged. Review the reported part names before cutting, especially if a path actually extends beyond the cut. Existing open-cut handling and clipboard transfers are unchanged.

If spline thinning makes a part fail the Element check, project export automatically retries that part with unthinned splines before considering Box. Other parts still use **Max error (in)**, and the saved setting does not change. The same checks for geometry outside the cut still apply.

For a rejected straight inward cut notch, **Native seams and notches** lets project export try an editable Internal slit after making the cut perimeter counterclockwise. The generated slit must match the prepared cut within the document tolerance and at most 0.0005 inches at each endpoint. It must also keep matching after another direction check. Otherwise, the exporter leaves the prepared notch in place or uses the separately enabled inward-move option.

**Preparation > Seams and notches > Move edge notches inward** is off by default. If the above checks cannot keep one or more verified straight inward cut notches on the edge, try moving those notches together in 0.001-inch steps, up to **Max inward move (in)** (0.020 inches by default; zero disables moving). Only accept a move when the entire part passes with the same cut outline. The notches retain their length, direction, and tool, but leave a gap at the edge. If no trial passes, keep the original notch positions and the usual perimeter behavior. The export status reports the number moved and command history records the distance. Neither Rhino geometry nor DXF exports or clipboard transfers change.

Background preparation and later exports reuse verified native spline fits, including whole paths that needed several joined sections. Changing only material or tool mappings still reuses those fits. Geometry and tolerance changes require a new fit, and every export still validates its final perimeters.
The material catalog loads while Rhino collects the export mapping data. Export reuses a prepared project only when the complete native request still matches; it checks the prepared data directly and does not serialize it again to compare it.
Long chains of cut curves are joined faster for native perimeter checks and the project preview. The join tolerance, rejection of ambiguous connections, and exported outline are unchanged.
When enabled, the table thumbnails next to the exported table information are generated with less temporary geometry processing. Their content, clipping to the table, and the actual nests are unchanged.

When parts belong to vNest tables, each table becomes a native PatternSmith nest at its vNest width and length. If a nest has Overcut parts below the material's zero line, PatternSmith export shifts every copy up together until the lowest geometry is at zero. Relative placements, material dimensions, Rhino geometry, and workspace positions stay unchanged. By default, workspace patterns follow the table arrangement and compact table-information headers become Reference-only workspace patterns, never cutting copies. Names use saved part names or vNest's main-label rules, excluding notch labels. Table frames follow moved, rotated, and uniformly scaled vNest output; inconsistent frame transforms are rejected. Loose parts export in an unpopulated default nest.

Enable **Original workspace layout** under **Preparation** to position linked patterns where their originals sit in Rhino, in the original orientation. For parts with equal-length edges, the exporter checks the whole part, including interior marks, before choosing the original placement. Matching copies share one workspace pattern even when placed multiple times; native nest positions, rotations and flips stay unchanged. Copies without a verifiable source pose, edited geometry, or competing material or cutting-side assignments can require separate patterns. In both layouts, table information is stacked beside the parts with matching label and frame sizes based on the largest labels. Adjust the gaps between those labels using `OriginalWorkspaceHeaderGapInches` in `vSettings` (default 2 inches). The original-layout option is off by default, is remembered for later exports, and does not change clipboard transfers.

In either workspace layout, PatternSmith project export includes visible vTitle headings above the exported parts and their frames. It matches linked originals for selected vNest tables and uses the selected placed parts when the originals are unavailable. Explicitly selected titles are included with their frames. Titles use editable native text in their Rhino font, with a fitted frame. The exporter keeps title geometry separate from parts and prefers individual Rhino part groups to enclosing workspace groups. Title frames are exported but excluded from cleanup findings and the deletion preview, even if they share an edge with a part or another title. Cleanup still checks part curves. Group each part with its own marks before exporting an overlapping arrangement; the exporter does not guess ownership for ungrouped geometry that fits several outlines. Workspace positions do not determine whether a grouped, closed part has an Element perimeter.

Table-information labels align the table name and material on the left and right-align the part count in a separate middle column, with extra space before the dimensions. The labels use slightly larger text and the same proportional frame padding as the material summary. In both places, material names use a consistent font size; long names widen the frame instead of shrinking the text. Yardage and the complete size (for example, `34 5/16 x 58`) are right-aligned. The size is one editable text object with no separate separator or decimal-alignment column. New exports through either exporter use the measured occupied dimensions when the placed table is available, rather than rounding its old label text again. PatternSmith merge and import recognize both fractional and older decimal dimensions. Nest geometry and material width are unchanged.

Projects with placed nest copies include a framed, editable material summary above the table-information labels, with a gap below it. Each row shows the material, yards, feet + inches, inches, and placed part count. The smaller column headers sit above the values with extra spacing, and adjacent material rows are spaced apart. Totals include the occupied length and vNest's allowance on each used table and exclude unused roll tails and unplaced parts. The inches column rounds up to 1/16 inch and reduces fractions (for example, `36 1/8`). The feet + inches column rounds up to a whole inch (for example, `3' 1`), and yards round up to a tenth by default. `MaterialUsageYardsDecimals` in vSettings still controls the summary's yard precision from 0 to 3. Merging refreshes the summary and restacks recognized exported labels for the combined project. The summary is workspace-only and is not sent to the cutter or clipboard.

Lengths convert from document units to inches. Smooth sections export together as native splines even when Rhino stores them as several cubic spans. The exporter reuses the original spline fit points when they reproduce the curve; otherwise it fits a spline within the document tolerance. If a whole path fails the fit, the exporter tries smaller native spline sections with the exact joins preserved and no thinning. It reports affected parts and stops without replacing the file if the sections still cannot be verified. `Max error (in)` defaults to `0.010`, retains endpoints and checks thinning against the original; zero disables thinning. For native effects, a sharp corner may need a separate fitted span. Dense spans can be thinned one region at a time, keeping the points needed to reproduce the sew line, generated cut edge, and notch. When reshaping a sew line shifts its stored notch station, the exporter can recover the notch from its drawn location, but only if the regenerated strokes agree. `Bezier` retains cubic control points for exchange where possible, but PatternSmith may refit them before cutting. Use `NativeSpline` for cutting workflows. Both choices are saved and available in `vSettings`. Standalone lines, polylines, circles, arcs, text and points retain native representations. Invalid closed cutting outlines or outside internals are reported with the part/entity reason.

Spline verification reuses the same sampled path for all point checks in a batch, reducing repeated work in project export and clipboard conversion without changing the distance tolerance.

The Materials tab shows each Rhino material's mapped PatternSmith name, folder and ID in a persistent overview. Its expandable library tree preserves nested and empty folders, prioritizes Artful, supports search, and reveals the current mapped leaf when selecting a Rhino material. Choosing a folder never changes the assignment; choosing a material changes only the selected mapping. Stale saved mappings require review. Custom project materials receive random colors that remain remembered between exports. Every nonheader part receives its native material-ID constraint, not just a copy inside a material nest. The **Layers map** tab retains editable process/tool-slot assignments. With **Remove grain** enabled, grain-only rows remain visible but disabled. Unresolved mappings for exported layers stop export before the destination is replaced.

On the **Appearance** tab, set **Pattern fill**, **Quota fill**, and **Copy fill** independently. Each can use the mapped material color, a custom color with opacity, or no fill. **Stripes** switches a fill between solid and slanted stripes. By default all three use the same mapped material color, with stripes on Quota only. Choices are saved for future exports and are also available in `vSettings`. The embedded PNG shows the workspace: Pattern fill on the original patterns, switching to Quota fill when placed copies meet quota and Quota fill is enabled. Copy fill applies to the nested copies in PatternSmith, not the workspace PNG. Parts without a material, open cut paths, and table-information labels stay unfilled in the PNG. Fill changes do not alter tool colors, geometry, or nesting, and do not restart curve conversion. On merge, the preview uses each pattern's saved settings; the current choices apply only to newly exported parts. Clipboard transfers are unchanged.

On **Plot / Cut**, set project overrides for reordering, common lines, material-edge cuts, perimeters last, internal-notch order, and element reversal. Checked enables the named option, unchecked disables it, and a dash inherits PatternSmith's global option (the default for each). Project defaults are remembered in Rhino and available in `vSettings`. Open **Table overrides** to see each table's part layout next to its name. Each preview fits its own occupied parts to the same height and starts flush with the left, top, and bottom edges. Very wide layouts are compressed horizontally to fit, and the selected preview stays visible when the list closes. Set **Plot Table Preview Width** and **Plot Table Preview Height** under **vSettings > Advanced defaults > vExportPatternSmith** to change the displayed frame in Plot / Cut and vNest's **Choose Tables** (360 x 100 logical pixels by default). Hovering over a row highlights its table's outer frame in Rhino without selecting it or changing overrides. Moving off the row or closing the list restores the selected table's highlight. Changes apply to the current export without changing the drawing or Rhino selection. **Use project** inherits the project's setting or, if unset there, PatternSmith's global setting. Requires a PatternSmith Fixer version that supports per-table Plot Options.

New and overwritten projects write explicit overrides in the current PatternSmith Fixer XML format. Merge keeps the destination's project defaults and existing tables' overrides, and attaches incoming overrides to the new native tables, even when names match. Old JSON-only settings are ignored and omitted from the output. These controls do not change geometry, PatternSmith's global settings, or clipboard transfers.

Material lookup queries the already-running PatternSmith library server without launching it or writing catalog data. If unavailable, it reads the configured current `.library` file directly, then the PS10 library from `Material.library.preferences`, all read-only. `vSettings` exposes the server host, explicit library paths, limits and timeouts. `Artful` is the configurable preferred group; other groups remain available. Confirm each mapping or choose `Project material only`. Saved catalog mappings include their source, material name and group, and explicit project-only choices remain remembered. Existing catalog IDs, colors, spacing, speed, cost and power settings are retained, while project-local templates keep each vNest width without changing part positions. Catalog choices currently support solid roll materials; hides, stripes and plaids are not silently converted to plain rolls.

Use **Export to** beside the filename to choose **PatternSmith 10 + 11** for files opened in both versions. This uses editable PatternSmith stroke text for titles, table labels, and material summaries; the older saved **PatternSmith 10** choice switches to this mode automatically. For editable regular fonts, choose **PatternSmith 11** (the default for new settings) or explicitly select **PatternSmith 10 only**. PS10 draws PS11 regular fonts oversized, and PS11 can draw PS10 regular fonts too small. The choice is remembered and can also be set in vSettings. On merge, the shared target restyles rebuilt vTools table labels but leaves fonts in other existing workspace patterns untouched. PS10-only merges convert verified points-based font caches already present in the project, preserving the absolute glyphs, text, and part placements.

Table headers use Arial Regular in the version-specific targets, with the original capitalization. Change the family with `TableLabelFontFamily` in vSettings. The header frame fits the exported glyphs, and importing a project back into Rhino keeps labels editable. Part labels retain the existing PatternSmith stroke font. Mirrored labels export as curves because editable PatternSmith text cannot store a reflection. Entity/tool combinations unsupported by PatternSmith use its DXF-import fallback to Reference. PatternSmith automatic re-nesting is disabled for exported parts until vNest grain constraints are mapped; explicit table placements remain available.

Narrow tables use the same readable header scale: the whole header, including its frame, grows together if its largest
text is below `MinimumTableLabelTextHeightInches` in vSettings (default 7.5 inches; zero keeps the source size). Larger
headers are never shrunk, and merging never resizes headers already in the destination.

Clicking **Export** checks the destination immediately. If a project already exists, choose **Overwrite**,
**Merge**, or **Cancel** before waiting for preparation. Cancel leaves the export window open so you can change the
filename. Merge edits the existing project XML. Overwrite replaces geometry and table settings but carries
forward project-level extension attributes, including saved PatternSmith Toolbox tool remaps. The six explicit
Plot / Cut options still come from the export dialog. Save Toolbox changes in PatternSmith before exporting.
If a file appears at a previously unused destination during export, it is left untouched.

After a successful interactive export, choose **Open File**, **Open Folder**, or **Close**. **Open File** uses the
PatternSmith Fixer launcher when found through its running tray or registered startup task and PatternSmith is not already running.
Otherwise it uses the Windows file association. Check **Remember this choice** to use that action automatically for future exports,
or remember **Close** to finish silently. Pressing Esc or closing the window with X does not remember a choice.
Change **After Export** under `vSettings` > `vExportPatternSmith`; choose **Ask** to restore the prompt.
Scripted exports, cancelled exports, and clipboard copies do not show the prompt or open anything.

When choosing **Merge**, equivalent materials reuse their existing project entry. If matching solid rolls differ only
in width, the new nests reuse the existing width when their placed copies fit within its edges. Nest lengths,
placements and the existing material settings stay unchanged. Non-fitting copies or different spacing keep the
incoming material variant; existing entries are not deleted or consolidated.

The compatibility writer uses installed PatternSmith 10.2.17.873 model libraries in an isolated hidden .NET Framework helper; the Rhino process never loads those vendor assemblies. Its source remains in the command's `PATTERNSMITH_BUILDER` section, while the binary belongs under `Resources/PatternSmith`, not `Commands`. Builds regenerate it deterministically when the matching SDK is installed; otherwise the source-hash check rejects a stale precompiled resource. Project validation uses constructors and plain XML, never vendor deserialization that could import into the workstation library. Live PatternSmith opening remains the final integration check.

### vCopyToPatternSmith flow

Select Rhino parts or loose geometry and run `vCopyToPatternSmith` to review preparation settings and tool and material mappings before copying. Run `-vCopyToPatternSmith` to use the saved settings without opening the window. **Ctrl+V** in PatternSmith 11 places patterns in the workspace or curves and labels in the open pattern editor. Objects without a valid cutting perimeter paste as non-nestable workspace patterns or as loose editor geometry. No project file or separate PatternSmith plug-in is needed. A catalog material ID can be reused when it exists in the destination project. Custom material definitions and placed nests require project export.

With cleanup set to **Ask**, a copy without the settings window highlights overlaps and short findings and stops. Repeat the same copy within 15 seconds to keep the findings, or use `vCopyToPatternSmith` to review them. The retry window can be changed or disabled in `vSettings`.

With the matching PatternSmith fixer build, you can also use ordinary Rhino **Ctrl+C**, then **Ctrl+V** in the PatternSmith workspace or editor. Keep Rhino open while pasting. Conversion starts on Paste; subsequent pastes can reuse the result while the clipboard is unchanged. With cleanup set to **Ask**, the PatternSmith review offers **Ignore**, **Delete** when cleanup can remove findings from the transfer, or **Cancel**. Delete changes only the pasted result; the Rhino drawing and Windows clipboard are not changed. Paste limits the time spent trying optional editable seam and notch fits. Unverified effects keep their prepared curves; if the conversion itself times out, PatternSmith reports it without pasting anything. Disable the local paste service in `vSettings` under `vCopyToPatternSmith`.

### vPasteFromPatternSmith flow

Select patterns in the PatternSmith 11 workspace or elements in its pattern editor and press **Ctrl+C**. In Rhino, press **Ctrl+V** in an idle viewport or run `-vPasteFromPatternSmith` to paste without opening settings. By default the pasted selection is centered at the cursor on the viewport's construction plane. The new objects are selected. Workspace patterns stay grouped as parts; editor elements paste as loose curves, text, and points.

Run `vPasteFromPatternSmith` to review layer and material mappings or choose **Pick point** for a preview that follows the cursor and supports object snaps. Esc cancels without adding geometry. The default placement mode and Ctrl+V integration are available in vSettings. The standard Ctrl+V shortcut still does native paste for other clipboard formats; custom bindings are left alone. Use `vImportPatternSmith` for complete nests.

**Paste background image** is on by default. Workspace patterns with an available local background paste it as an embedded picture on the PatternSmith Background layer, even when the background is hidden in PatternSmith. Turn it off in the paste window or vSettings to paste geometry only.

Pasted native splines, allowances, and notches use the same reconstruction as [project import](#vimportpatternsmith-flow). If PatternSmith sends an editable font label with a zero height, paste recovers its size from the saved glyph geometry and keeps the label editable.

Each populated table's workspace label includes a preview panel to its right by default. The panel matches the label box height and uses vNest's **Table Display Length Inches** and **Table Display Width Inches** proportions (315 x 60 inches by default). A zero setting uses the largest exported nest dimension in that direction. Material and parts share one scale, anchored just inside the bottom-left corner with a small inset so preview lines stay clear of the frame. Narrower rolls leave space above, shorter nests leave space to the right, and oversized nests scale down uniformly to fit. Main labels follow their orientation in the actual nest, including half-turns and flipped copies, instead of being turned upright independently. The panel uses only Reference geometry and adds no cutter paths. Merging rebuilds linked previews from the merged nests. Turn off **Preparation > Workspace > Include table previews** to keep only the labels. This remembered choice does not restart curve conversion or disable the embedded project thumbnail.

Exported table labels show the last occupied section above the part count, using vNest's **Sections** grid start and spacing. The first section is 0. A part ending exactly at a divider does not count the next section. The count is rebuilt from the placed copies on merge and is independent of the preview option.

During generation and export, you can switch tabs and scroll the exporter panes. While the file is being written, the settings used for that export are locked. Disabled dropdown values and swatches appear dimmed.

### vImportPatternSmith flow

Use `vImportPatternSmith`, Rhino **File > Open** or **File > Import**, or drop a PatternSmith `.project` into Rhino and choose the appropriate file action. For interactive opens, vFileTypeTemplate runs first so its layers are available in the mapping dialog, then the new drawing uses PatternSmith's native inches. The template's physical absolute tolerance is preserved. Import uses the current drawing's units without applying a template. In **Materials map** and **Layers map**, edit each destination directly on its row. The layer chooser uses the standard vTools dropdown with layer swatches and full paths. Unmapped project materials stay document-local; importing never changes either global material library.

Opening a project maximizes the Top model viewport and zooms to fit the complete drawing. Importing into an existing drawing leaves its view unchanged.

Table-info frames expand to fit the existing editable labels without changing their font or height. If a resized frame has insufficient clearance from nearby objects, the frame and its labels move together. Ordinary part geometry and layout are unchanged.

Choose **Contents** in the import window. **Parts only** imports the workspace without creating tables. **Nests only** imports native nests and their copies without the workspace. **Unnested parts + nests** (default) imports the nests and only workspace patterns not used in any nest. **All** imports both the workspace patterns and the native nests, including both versions of nested parts. The importer remembers the last successful interactive choice and the **Include empty nests** preference; both are also available under `vImportPatternSmith` in vSettings and used for scripted imports.

Nested copies retain their table-local positions, rotations and mirrors. A matching table-information label supplies each imported vNest header. When workspace parts are also imported, available table labels are retained in the workspace with them. **Nests only** does not add separate label frames. Projects without native nests are not converted into guessed tables. Editable vNest tables are stacked in one column per imported material, in their saved order within each column. Table dimensions and copy gaps remain unchanged, and the layout uses vNest's table spacing. Empty nests are skipped unless requested. Import converts inches to the document's units and maintains editable text and exact lines/arcs/Béziers. If an entity cannot be read or reproduced, the importer reports it and stops before writing a partial drawing.

Native PatternSmith splines and their smooth generated allowances become editable Rhino NURBS curves instead of separate cubic spans. Moving a control point does not create a kink at a formerly smooth span boundary; real corners are retained. Rhino uses fewer control points when a smaller fit stays within the drawing tolerance. Imported allowances and supported notches stay linked to their sew curves, including a notch's distance or percentage mode. When the native decoder is unavailable, standalone splines can be rebuilt from their saved fit points and are reported; native effects that cannot be reproduced stop import.

### vExportDXF flow

1. Select objects before starting, or leave nothing selected to export all normal visible, unlocked objects.
1. `vExportDXF` prepares the export using its saved choices before asking for a filename. Use `-vExportDXF` to change `NotchTrim`, `NotchSplitLayer`, `NotchJoin`, `EndTrim`, `Explode`, `TextBreak`, `RemoveGrain`, `Optimize`, or `CleanupAction` for one run; `SaveDefaults=Yes` keeps those choices for later exports. Optimization processes temporary copies of part geometry only, excluding nest table borders, labels, and label frames without excluding them from the DXF. Cleanup findings highlight the corresponding original objects; simplification, overlap deletion and short-geometry removal never change originals.
1. Choose the DXF path. Selected geometry is moved to the origin in the DXF only; document objects stay in place. Groups become DXF blocks, Rhino's current DXF scheme is used, and the previous selection is restored.
1. Nest table wrapper groups and material-table outlines are omitted from the DXF, preserving individual part groups instead of bundling an entire table into one block. Renamed tables are identified by stable metadata; older generated nest tables are also recognized. Table labels export in their own label-sized framed block, without the material rectangle or combined table outline. The label block moves outward to the left by 5 inches, converted to document units, in the DXF only; parts retain their positions. The rows use fresh vTitle-style text and centre insertion anchors; tagged table MTEXT attachment codes are corrected to middle-centre without changing other DXF bytes or other text. Unnamed groups receive block names; failed block creation reports an error instead of exporting group members loose. Source groups and document membership are unchanged.

The DXF is written to a temporary file first, then copied over the chosen destination in place without renaming or replacing an existing file. Native temporary-path save messages and extra blank lines are suppressed; warnings, errors and the final destination summary remain visible.

Export preserves the document's incoming modified/save state and removes unused layers created only for export. Temporary objects, blocks and export-path/preferences bookkeeping do not create a save reminder or replace the preceding Undo action. Already-unsaved documents stay unsaved; detected changes to actual document contents still mark the document modified.

Unresolved export-cleanup highlights stay on the originals and track subsequent drawing edits. Short findings show only the affected segment or control span. Moving geometry updates its warnings; repairing or deleting the issue clears them, and Undo can restore them. Rechecking never changes geometry, selection or the document save state. The next export replaces the retained feedback.

Options:

- `NotchTrim`: `No` keeps touched curves as drawn; `Split` moves the between-leg piece to `NotchSplitLayer`; `Trim` (default) omits that piece from the DXF. Only temporary export copies are changed.
- `NotchSplitLayer`: destination layer for split sections; default is `Reference`. Previously saved export `NotchTrimLayer` values are still read.
- `Explode`: `No` preserves curve structure; `SplitAtCorners` separates curves at tangent discontinuities, retaining smooth joins; `Full` separates all polycurve/polyline components, including nested components. Default is `No`. Runs after notch splitting/trimming and joining. Only temporary export curves change; group blocks, text, annotations and other geometry stay intact.
- `NotchJoin`: `Yes` by default joins matched V/U notch geometry to touched line or polyline sections in the DXF copy after `Split` or `Trim`, only when the notch and all touched sections share a layer. The between-leg piece stays separate in `Split` mode. Branching notches or source curves with conflicting layers or groups remain unjoined. `No` exports the notch components separately.
- `Optimize`: `Yes` by default runs the configured [vCleanup](#vcleanup-flow) detection and simplification routines on temporary export copies, after notch/end trimming and before curve explosion; `No` skips cleanup. Original geometry, groups and history remain unchanged, including on cancellation or failure.
- `CleanupAction`: `Ask` by default highlights remaining overlaps and short geometry on the originals and offers `Delete` or `Ignore`. `Delete` removes findings from export copies only and rechecks within the same export; `Ignore` continues without deleting or splitting findings. Unresolved findings use the shared live cleanup display until fixed, dismissed with triple Esc, replaced by another cleanup/export run, or the document closes. These export choices are independent of vCleanup's own `AutoDelete` setting. `SaveDefaults=Yes` saves this action globally; otherwise it applies only to this run. Escape cancels review without changing originals.
- `TextBreak`: `Yes` by default splits multiline text into separate single-line text objects in the DXF, including text in exported group blocks. Line placement, text styles, layers, and object metadata are preserved; document text is unchanged. Blank rows remain spacing rather than empty objects. `No` keeps multiline text intact.
- `SaveDefaults`: `No` uses these choices only for the current export; `Yes` saves them for this document and future documents.
- `RemoveGrain`: `Yes` by default omits open curves named GRAIN or on a GRAIN leaf layer, case-insensitively and ignoring surrounding spaces, before export cleanup and block preparation. `No` includes the guides. Original geometry and groups stay unchanged.
- `MoveOrigin`: `Yes` by default translates export copies to the world origin for selected-object and whole-document exports. `No` preserves drawing coordinates. Like other scripted export options, the change is temporary unless `SaveDefaults=Yes`.
- `EndTrim`: default `0.02` drawing units; `0` disables. Shortens each end of an open non-cutting curve that touches its part's outer cutting outline within document tolerance. Runs on temporary copies before curve explosion, leaving ordinary interior joins intact. Closed curves, notch components, table decorations and cutting-layer curves are unchanged. Cutting layers use the case-insensitive `CUT` leaf-layer prefix (configurable in `vSettings`). Curves too short for the requested trim remain unchanged with a warning. Available in `-vExportDXF` and `vSettings`; `SaveDefaults=Yes` retains the distance.

[vNotches](#vnotches-flow) has its own independent notch-contact settings for changes made while placing notches.

### vCurveToSpline flow

1. Select source curves (preselect or postselect is supported). If all selected curves form one connected end-to-end chain they are automatically joined and treated as a single input.
1. Confirm to create interpolated curve output and select results.

Options:

- `Join`: `None` creates one spline per selected curve; `Connected` creates one spline per connected curve island; `All` creates one spline through all selected curves.
- `IgnoreShortEnds` (default `Yes`): before joining, omit short returns at the free ends of open curves from both the preview and the spline. By default a return is at most 1.5 inches long (converted to model units) and turns within 20 degrees of perpendicular. In `Connected` and `All`, a separate straight return touching just one longer selected curve also qualifies. Closed curves, shared interior corners and selected point anchors are preserved. Set `No` to include the ends again. The toggle is remembered; adjust **Short End Length Inches** and **Short End Angle Tolerance Degrees** in `vSettings` for the next run.
- `Smooth`: `Yes` blends all control points of a joined group into one smooth spline; `No` converts each segment to its own spline and joins them into a kink-preserving polycurve. It has no effect when `Join=None`.
- `SmoothClose`: `Yes` makes closed outputs smooth; `No` closes with an explicit seam point and leaves a kink.
- `ReplaceOriginal`: `Yes` deletes inputs after creating spline output; `No` keeps them.

Closed source curves and closed joined chains are created as closed splines.

### vDiamonds flow

1. Run `vDiamonds` to open the Diamonds window. The preview updates as you edit.
1. Enter the diamond width and height as decimals or fractions. The arrow buttons and Up/Down keys adjust dimensions by 1/16 model unit and counts by half a diamond. Choose **Count** for columns and rows or **Box** for an overall width and height. Box mode can center the grid in the exact box or round the box up to whole or half diamonds.
1. Choose **None**, **Above**, or **Inside** for the label. Inside centers the fitted rows within a narrow inset. The rows use the visible glyph size for spacing. The cut boundary draws above the plot lines, and labels draw above both. Labels show the diamond size, counts, and box size, with compact fractions. Enter **Additional text** to add a centered heading above the label dimensions, with extra space below it. The field starts blank each time you open the window.
1. Check the diamond size and box size in fractions below the label options. Click the bottom-left corner in the drawing to place the first group and enable **Add**. After placement, the live preview advances to the next **Add** position to the right at the same Y, with a gap of one current diamond width. Choose **Add** or press Enter in the Diamonds window to place it there. Moving the cursor in the drawing returns the preview to the cursor for manual placement. The last placement is saved with the Rhino project and restored when you reopen the command or the saved file. Click a new location to start a new row. Choose **Done** or press Enter in the viewport to finish. The window appears on the Windows taskbar and restores its last position and size. While open, the standard Ctrl+Z and Ctrl+Y or Ctrl+Shift+Z shortcuts step through the placements made in the current run.

The scripted command still offers independent size and count labels, a boundary toggle, and both inside alignments. `Fit` aligns to the lower inset. `FitAll` centers the rows vertically. Output layers are `PLOT` for diamond lines, `CUT1` for the boundary, and `Reference` for labels.

vDiamonds labels use Rhino's **Middle Center** alignment. Running vDiamonds updates previously generated bottom-left labels to Middle Center in place.

PatternSmith export and copy assign vDiamonds labels to the purple Reference preset when it remaps to the non-plotting Reference tool. If that preset is unavailable, the labels use the stock Reference tool.

### vDir flow

1. Preselected individual Brep, extrusion, or mesh faces flip immediately when `vDir` starts. Otherwise, hover a surface, polysurface, extrusion, mesh, or SubD face to preview the active operation, then click to apply it immediately. The hovered reference face is orange; additional faces affected by `FlipAll` or `SameDirection` are cyan.
1. From `SingleFace`, Shift temporarily applies `FlipAll` and Ctrl applies `SameDirection`. From either multi-face mode, Shift temporarily applies `SingleFace`, while Ctrl applies the other multi-face mode. Ctrl takes precedence when both modifiers are held; the hover preview and cursor prompt update immediately when a modifier changes.
1. Ctrl+Z and Ctrl+Y undo or redo one click while keeping `vDir` active. After the command ends, Rhino retains the same per-click undo records.
1. The clicked geometry is not left selected. Continue clicking faces and press Enter or Esc when finished. Each click creates one object replacement and one undo record.
1. Direction changes preserve shape, trims, attributes, groups, and object placement. An extrusion becomes its equivalent Brep when an individual face direction is changed because Rhino does not store independent extrusion-face orientation.
1. On Rhino 8 or 9, click an open, single-face Sweep2 with live History to reverse it in place. Use `FlipAll` for a multi-face sweep. Flipping it back restores native Sweep2 History ownership. The flip verifies that live downstream History objects still reference the same sweep and ignores stale links that no longer belong to an object. Rhino's History Update setting controls dependent replay. Partial edits of these sweeps are refused, as are sweeps with missing inputs or multiple outputs. Other kinds of History keep their existing warning behavior.

Options:

- `SingleFace`: flips only the clicked Brep, extrusion, or mesh face. Rhino does not support independently reversing one SubD face.
- `FlipAll`: reverses every face in a surface, polysurface, extrusion, or mesh, and reverses the complete SubD through Rhino's native whole-SubD orientation operation.
- `SameDirection`: keeps the clicked face as the reference and propagates coherent orientation across shared Brep or mesh edges, reversing only connected faces that disagree. SubD face orientation is inherently unified already.

The active mode persists and supports direct command-line macros such as `_-vDir _FlipAll`.

### vDupBorder flow

1. Preselect or select open surfaces, polysurfaces, meshes, SubDs, hatches, or individual Brep/mesh/SubD faces. Group selection is disabled so sources are chosen individually.
1. The command duplicates each whole-object border; selected Brep faces produce individual face borders, while selected mesh or SubD face sets produce their combined outer boundary.
1. Existing source groups are always applied to every resulting curve.

Options:

- `GroupIfNone`: when `Yes`, an ungrouped source and all curves created from it are placed into a new group.
- `RemoveSource`: deletes each source only after its border curves were created successfully.
- `Layer`: uses the shared searchable picker. `*Current*` follows the current document layer; a named choice persists by full path. `-vDupBorder` accepts the layer directly.

### vDupEdge flow

1. Preselect or select Brep, extrusion, mesh, or SubD edge subobjects. Normal Rhino multi-edge and double-click chain selection remains available.
1. Each duplicated curve inherits every group assigned to its source object.

Options:

- `GroupIfNone`: when `Yes`, an ungrouped source and all edges duplicated from it are placed into a new group.
- `Layer`: uses the shared searchable picker. `*Current*` follows the current document layer; a named choice persists by full path. `-vDupEdge` accepts the layer directly.

### vFacing flow

1. Select the facing curves (base + two sides). Multiple curves per role are supported. An optional chamfer piece may also be included.

   Role assignment rules:
   - Three curves are assigned geometrically. Three intentional layer groups retain their existing multi-curve role grouping.
   - With more than three curves on one layer or across other layer arrangements, a connected open chain is analyzed automatically before asking for sides. The two end chains become the sides; smooth end segments stay together, and the intervening curves, including short chamfers, form the base. Actual connections use model tolerance rather than a broad proximity snap. Source layers are retained. Ambiguous or disconnected selections retain the manual-side fallback.
   - A single closed curve — the command splits it at corners (≥30°), highlights the pieces, and prompts you to click the base edge.
   - If automatic chain detection is unavailable for four layer groups, the existing layer-based chamfer merge remains a fallback.

1. The command builds the four-piece boundary: base, offset front (at `Size` distance inward), and two trimmed side segments. All visible objects inside the closed boundary are collected automatically, clipping crossing curves to the facing. Containment stays at the source elevation even when the active CPlane origin is elsewhere, preserving internal side curves.
1. A DynamicDraw preview follows the cursor. Pick the placement point to commit.
1. All output objects are placed as new geometry at the picked location and added to a single Rhino group. Originals are not deleted.

Options:

- `Size`: offset distance from the base curve to the inner facing edge. Persists to `vTools.config.json` under `vFacing`.

### vFilterExec flow

1. Enter the command to execute.
1. Choose one filter or enter a comma-separated combination.
1. The command runs with that filter and optional temporary current layer. The chosen layer and any locked parent layers are unlocked for the command. The previous filter, current layer, and layer lock states are restored when it finishes, is canceled, or fails.

Options:

- `Layer`: available at both prompts and reads its value from the command line, without opening a layer picker. Enter an existing visible, editable layer, including a nested layer by its full path. Locked layers and their locked parents are temporarily unlocked; their original locking behavior is restored afterward. Hidden and reference layers cannot be used. The default `*Current*`, `.` or `*` leaves the current layer unchanged. Layer choices apply only to this launch and its repeats; a new run defaults to `*Current*`.
- `LockSurfaces`: available at both prompts. `Yes` temporarily locks editable top-level surfaces, polysurfaces, and extrusions and turns off Rhino's **Snap to locked objects**. Use `All` to keep the other object types available for ordinary snaps. When the command finishes or is canceled, only the locks added by `vFilterExec` and the temporary snap setting are restored. Surfaces stay visible but aren't selectable while locked. Previously locked objects also won't snap while the option is active. Geometry inside blocks and reference files is not modified. Defaults to `No`; change `DefaultLockSurfaces` in `vSettings` and restart Rhino to change the default.

Notes:

- `vFilterExec` is transparent and finishes its delegated command within the original invocation. Rhino's [Repeat](https://docs.mcneel.com/rhino/8/help/en-us/commands/repeat.htm) retains the alias or toolbar macro, including its filter and layer inputs. A standalone alias such as `SWE` typed at another command's prompt is registered again after completion without executing the delegated operation twice. Registration queues the actual alias outside any enclosing command, retaining its one-shot suppression until that queued invocation consumes its arguments. Before queuing, registration is abandoned if another repeatable command starts, the document changes, or the alias definition changes; compound macros are not replayed. Automatic non-repeatable help/gumball updates do not cancel registration. No internal repeat helper is executed during registration. Each invocation restores the layer that was current before it started.
- If Rhino switches panel tabs while the filter is active, the previously selected tabs are restored when the command finishes, is canceled, or fails. Panels closed or moved during the command are left alone.
- Aliases and toolbar macros can use `! _vFilterExec _Layer "Reference" #_Line Curves` or `! _vFilterExec _Layer "Surface" #_Sweep2 Curve`; a leading hyphen is optional. Use `All` instead of `Curves` to allow every object type. Existing macros such as `! _vFilterExec #_Sweep2 Curve` remain valid.
- To draw a line without snapping to surface edges, use `! _vFilterExec _LockSurfaces=_Yes #_Line All`. Repeat retains this choice. The surface appearance follows Rhino's **Display Modes > Objects > Locked objects** settings; the command does not change them.

Filters: `All`, `Points`, `PointClouds`, `Curves`, `Surfaces`, `Polysurfaces`, `Meshes`, `SubDs`, `Extrusions`, `Annotations`, `Hatches`, `Blocks`, `Lights`, `Grips`, `Edges`, `Faces`, and `Vertices`. Singular forms and aliases such as `Text`, `Dimensions`, `ControlPoints`, and `Instances` are accepted. Combine filters with `,`, `+`, `|`, or `;`.

### vFitBox flow

An unchanged selection reuses its live preview. Straight lines and small polylines use their exact vertices during the search. Supported curves, surfaces, polysurfaces and meshes batch exact bounds in the embedded C++ helper; other objects and failed native measurements use RhinoCommon. Candidate angles and the final box keep the existing accurate fit checks.
Large point sets skip redundant comparisons when checking whether the selection is planar. The first sample within each tolerance group and the final fit checks stay the same.

Ctrl+Shift-select joined-curve segments to fit only those segments. The live box and dimensions ignore the unselected portions. With Rotate enabled, only the selected segments rotate and detach; unselected runs remain in place. Without rotation, the joined curve is unchanged.

Text labels contribute their actual glyph outlines, resolved document style and display scale to the fit instead of oversized or misaligned detached text boxes. Labels remain editable text in the drawing; text that genuinely extends outside the part is still included.

1. Select objects to fit.
Options:

    - `AngleStep`: sampling step in degrees and accepts direct numeric input during object picking.
    - `Rotate`: applies final rotation to both fit box and selected objects, keeps the longest in-plane side horizontal, and prefers the equivalent orientation that avoids unnecessary 180-degree flips.
    - `Fit`: `Height` (default) or `Area` searches for a fitted orientation. `Ortho` keeps the box edges parallel to the active viewport's CPlane axes, without any orientation search. `AngleStep` and `Rotate` have no effect in Ortho; the source objects stay in place. The selected fit mode is remembered.

1. Confirm selection to generate the fit result.

    - Flat fits create a closed polyline and report two footprint dimensions.
    - Non-flat fits create a polysurface and report `3D: width x depth x height`. Ortho reports dimensions in CPlane axis order, omitting the collapsed axis for a flat rectangle.

### vFPS flow

1. The command toggles the viewport FPS overlay (`ON`/`OFF`).
1. Each viewport keeps its own rolling frame-rate measurement, displayed as a rounded integer in a fixed three-digit field.
1. While a mouse button is held, the active viewport is sampled continuously so very slow pan, orbit, or zoom movement still reports rendering throughput. No redraws are forced while the mouse is idle; naturally frequent redraw sequences can still update the measurement.
1. The enabled state is saved immediately in `vTools.config.json` and restored when the plugin loads.

### vGrain flow

1. Click an edge or label of the part. Grouped parts and unambiguous same-layer perimeter chains are detected automatically. The part's visible geometry is highlighted in cyan (the shared object highlight color) until you place or cancel the guide.
1. Pick a curve or segment to use the tangent at the point nearest your click, projected onto the part plane. Different points on a curved reference can give different angles. Choose **TwoPoints** to use the direction between two picked locations instead. The reference can be outside the part.
1. The preview starts near the part center. Move it inside the perimeter, then click or press Enter to place. The guide is at most two inches long and shortens to avoid the boundary, holes and labels. A single existing grain guide is updated instead of duplicated.
1. Pick another part, or press Enter or Esc to finish.

Grain placement skips hole intersections that cannot reach the guide line and reuses the last scan when the cursor moves along that same line. Boundary, hole, and label clearance checks are unchanged. This also applies to grain guides generated by other commands.

### vGroup flow

Large selections measure each source curve once and look up nearby endpoints instead of rescanning the full selection for every chain link. The embedded Rhino C++ component batches measurements for lines, arcs, and polylines; other curves use RhinoCommon. Chain direction, endpoint tolerance, and tie order are unchanged.

Boundary discovery skips pairs whose bounds cannot intersect. Exact intersection and containment checks still use the existing grouping tolerances.

1. Select objects to group — include boundary curves, surfaces, polysurfaces, or individual faces together with any objects to be placed inside groups.
1. Rhino's status bar shows the current stage, elapsed time, and completed counts where available while finding boundaries and creating groups. Changing **Tolerance** starts a fresh boundary scan. The meter clears before confirmation and when processing ends.
1. Touching selected faces are joined into one boundary patch. Their shared edges are omitted and only the patch's naked perimeter contributes to boundary detection.
1. The command finds all closed polygon boundaries formed by the selected curves and generated face perimeters:

    - All curves are split at their mutual intersection points.
    - Segments with dead-end endpoints (degree-1 nodes) are removed by visiting affected endpoints until the closed-cycle core remains. Large selections look up nearby endpoints without scanning every earlier one; the join tolerance and boundary results stay the same.
    - Each connected component is solved separately with Rhino's planar-region tracing, so junctions and unrelated parts do not change which closed boundaries are found. Small depth variations within the boundary tolerance are projected for boundary calculations only, leaving all selected geometry unchanged. Endpoint joining handles gaps within the boundary tolerance.

1. For each closed boundary, all selected objects whose representative point falls inside it are collected. Original curves that defined the boundary (e.g. crossing lines whose midpoint lies outside the inner polygon) are included via source-curve tracking.
1. Outer outlines appear progressively as boundaries are found. The completed preview shows only the retained grouping boundaries, not their nested inner outlines. Small depth differences within the boundary tolerance do not create another outline for the same part; distinct parts remain separate. Boundaries with identical member sets create only one group.
1. Each retained boundary and its interior objects are added to a Rhino group (minimum 2 members required).
1. Existing part groups are reused where possible, retaining their material, nesting settings, custom fields and display name. Grouping an ungrouped part transfers boundary-keyed data to the group. Flattening conflicting part records asks which part's complete data to keep; Cancel leaves all groups unchanged. Previous vGroup results outside the selection are not dissolved.

### vGroupsManager flow

1. A modeless tree opens with every document group and its current object count. The Rhino document remains interactive while the window is open. Expand a group to list each member using vObjectPropertiesPlus terminology; text objects show their actual text value instead of `Annotation`. Changing the Rhino document selection selects a complete group row when all of its members are selected; partial group selections use the matching object rows and expand their groups. Tree selection remains strongly visible with a slightly less saturated version of the active color while focus is in Rhino.
1. Enable `Show children groups` to view any strictly contained group under its smallest containing group, then expand it to see its objects or further subgroups. The hierarchy is inferred from group membership, not names or command metadata. Equal groups and partially overlapping groups are not nested inside one another; ambiguous equal-size parents are resolved consistently. Objects represented by children are not repeated directly under their parent. Uncovered parent members remain visible. The option persists and defaults to the original flat view; changing views preserves tree/document selection and expands ancestors needed to show selected children.
1. Click either column header to sort groups by name or object count. Select one group and click `Rename`, or double-click its row.
1. Select any mix of group and individual-object rows with standard Ctrl/Shift selection. Their object union receives a cyan outlined temporary highlight that remains distinct from Rhino's yellow selected-object display.
1. Click `Select` to replace the document selection with the highlighted union. The unlabeled checkbox at the front of the button performs that selection whenever tree selection changes, is accessible even when no tree row is highlighted, is disabled by default, and persists immediately. Disabling it clears objects selected automatically while preserving unrelated manual selection. Closing the manager clears only its temporary highlights and leaves the document selection unchanged.
1. `Add` adds the currently selected Rhino objects to the groups represented by highlighted tree rows, expands the destination, and scrolls the first new member into view. `Remove` removes highlighted member rows directly; for highlighted group rows it removes the currently selected Rhino objects from those groups. When removed rows disappear, the nearest surviving row becomes selected. Each action creates one Rhino undo record.
1. `Ungroup` dissolves the selected group rows, `Ungroup Singles` dissolves every one-object group, and `Purge Empty` deletes every empty group. Each action creates one Rhino undo record and refreshes the tree while preserving its sort and expanded groups.

### vHelp flow

1. The bundled vTools command index opens in Rhino's Help panel.
1. Select a command name to open its complete description, workflow, options, and related-command links.

### vHistory flow

1. Run `vHistory`. If objects are already selected, their links are shown immediately. Otherwise, click an object.
1. Visible upstream inputs are cyan and visible downstream dependents are orange by default. The trace follows each chain across multiple History steps and ignores deleted or detached dependents. The command line counts linked objects, including hidden ones, without unhiding them.
1. Click another object to replace the highlights. Press Enter or Esc to clear the highlights and exit. The command preserves the drawing and existing selection.

### vIsolate flow

1. In one selection stage, add or remove the objects to keep visible, type an optional set name such as `A`, and press Enter to confirm. Preselection remains editable; prompted selection includes whole groups and excludes subobjects. The pending name is displayed by the `Name` option and can be removed with `ClearName`. A name can also be supplied directly, such as `vIsolate "A"`.
1. Every other visible, unlocked normal object is hidden natively and the isolated objects remain selected. Named isolation records active set membership; blank input clears any prior membership and uses Rhino's ordinary unnamed hide behavior, matching Rhino's [Isolate](https://docs.mcneel.com/rhino/8/help/en-us/commands/isolate.htm).
1. `vIsolate` is transparent and can run without cancelling the command already in progress. When nested inside another command, it restores the selection that existed before isolation.
1. The packaged `vTools` toolbar and tab contain a blue/grey `vIsolate / vShow` flyout linked to the `vIsolate` toolbar. That toolbar contains the general `vIsolate / vShow` button, named `vIsolate A` through `vIsolate E` buttons, and the combined built-in [Isolate](https://docs.mcneel.com/rhino/8/help/en-us/commands/isolate.htm) / [Show](https://docs.mcneel.com/rhino/8/help/en-us/commands/show.htm) button. Named buttons isolate into the matching set on left-click and use transparent [vShow](#vshow-flow) to restore that set on right-click; the built-in button uses `!_Isolate` and `!_Show`.

### vJoin flow

1. Preselect at least two joinable objects, or run `vJoin` and select curves, surfaces, polysurfaces, extrusions, meshes, or SubDs.
1. Press Enter to confirm a preselection. `vJoin` can run transparently inside another command.
1. On success, the command reports the input and output geometry counts and types, plus whether originals or copies were joined.

Options:

- `Copy`: `No` joins the selected originals; `Yes` joins in-place copies and preserves the originals.
- `Layer`: `Source` inherits the first compatible input object's layer; `Current` places joined output on Rhino's current layer.

Both settings persist immediately.

### vLine flow

1. Pick the start point.
Options (Start point):

    - `Mode`: chain behavior for subsequent segments.
      - `Single`: create one segment and finish.
      - `Multiple`: after each segment, pick a fresh start point.
      - `Chained`: each next segment starts at the previous end point.
      - `Polyline`: build/update one polyline as you add vertices.
    - `BothSides`: creates a symmetric line centered on the picked start point.
    - `Normal`: starts on a selected curve or surface and follows its normal.
    - `Angled`: defines a reference direction and rotates it by the entered CPlane angle.
    - `Vertical`: starts a line constrained to the active CPlane Z-axis.
    - `FourPoint`: defines the direction with two points, then picks the line start.
    - `Bisector`: starts at an angle vertex and follows the bisector of two picked sides.
    - `Extension`: starts at the selected end of a curve and follows its tangent.
    - `Parallel`: defines the direction with two points, then picks the line start.
    - `Perpendicular` and `Tangent`: pick the first curve, keep it feedback-highlighted without selecting it, and defer the exact start point until the end constraint is known.
    - `BiTangent`: hover-clicks two curves and previews the candidate tangent line while hovering the second curve. Confirmation creates that exact displayed solution rather than switching branches when Rhino snaps to another point. A changed source or picked edge invalidates the cached solution.
    - `3Point`: pick two line-end constraints, then a curve or point the line must cross in 3D. Use `Point` at any pick to lock an exact point instead of a curve. The last curve is highlighted on hover and valid line solutions preview before clicking. For a fixed endpoint, sliding endpoint curve, and crossing curve, intersections are solved from a temporary point-to-curve surface and reused while hovering. The final crossing must lie on the line segment within document tolerance. Creates one line and ends the command.
    - `Layer`: opens the shared searchable layer selector with `*Current*` as the first item. Choosing `*Current*` follows the document's current layer dynamically; choosing another layer stores its full path. `-vLine` accepts the layer name or full path directly instead. The choice persists. If Rhino's current layer is changed outside this option while vLine is running, that layer overrides the target for the rest of the current command without changing the saved choice.
    - Reference geometry is display-highlighted without changing Rhino object or subobject selection; existing preselection is preserved.

1. Pick the end point.
Options (End point):

    - `3Point`: after a regular fixed start point, keep that point and pick the sliding endpoint curve and 3D crossing curve. Available for an unconstrained single line.
    - `Normal`, `Angled`, `Vertical`, `FourPoint`, `Bisector`, `Perpendicular`, `Tangent`, `Extension`, and `Parallel`: remain available where compatible with the start definition; incompatible constructions and controls are hidden. `Vertical` constrains the endpoint along the active CPlane Z-axis. A direction-defining mode is offered once per line. Endpoint constraints such as `Perpendicular`, `Tangent`, and `ProjectTo` preserve an existing start direction such as `Extension` and solve only where both constraints are geometrically compatible.
    - `Extension` continues outward when the selected curve already ends at the current chained start; otherwise it uses the selected curve end as the target anchor.
    - When a constraint pair has multiple valid positions, the branch nearest the first curve click remains stable; the endpoint click chooses among solutions on that branch.
    - Native Perp and Tangent object snaps are solved jointly with a tangent/perpendicular curve start, rather than moving the start after snapping the end. Straight planar targets use an exact perpendicular projection. Joint native-snap solutions retain their curve contacts and 3D-angle checks; incompatible fixed starts are rejected. `ConstraintSpace=CPlane` (default) solves and validates explicit endpoint Perpendicular/Tangent, PerpNear/TanNear and Auto directions in the active CPlane; `3D` uses full spatial directions. The option is available at both point prompts and is remembered. Explicit endpoint modes do not require the endpoint to touch the reference, allowing extended-segment solutions and length-limited lines shown in the preview. Every displayed candidate is validated before drawing; clicking commits that exact line and its reference instead of re-solving it. Changing options clears the old candidate.
    - Curve-constrained previews show a short white tangent bar and center point at each solved endpoint.
    - `Perpendicular`: solve against the hovered curve and use the valid perpendicular point nearest the cursor.
    - `Tangent`: solve against the hovered curve and use the valid tangent point nearest the cursor.
    - `PerpNear`: solve perpendicular against the nearest curve or surface/polysurface edge.
    - `TanNear`: solve against the nearest curve or surface/polysurface edge and use the valid tangent point nearest the cursor.
    - `Auto`: choose perpendicular/tangent solution using `Priority`.
    - `FromPoint`: for a perpendicular-from-curve start, picks and locks an exact starting point on the source curve; run it again to change that point.
    - `FromFirstPoint`: for a perpendicular- or tangent-from-curve start, locks the start to the initially clicked point instead of allowing the solver to move it along the first curve.
    - `ProjectTo`: picks a curve, surface, polysurface, or mesh and constrains the endpoint to its nearest projected point.
    - `Priority`: auto-mode choice policy.
      - `Closest`: whichever solution is closer to cursor.
      - `PerpFirst`: prefer perpendicular when available.
      - `TanFirst`: prefer tangent when available.
      - `KeepCurrent`: keep previous auto choice when possible.
    - `PersistConstraint`: keeps current constraint mode (`Perp`/`Tangent`/etc.) for following segments.
    - `Length`: forces segment length from start point. Not persistent across sessions.
    - `Angle`: angle value; setting this automatically activates the angle constraint for the current invocation. Not persistent across sessions.
    - `AngleRef`: `Absolute` uses CPlane X-axis; `Relative` uses previous segment direction.
    - `Mode`, `BothSides`, and `Layer`: also available while placing the end point.
    - Direct numerical input sets the segment length without leaving the active construction mode.
    - A hidden target layer is reported at the cursor and command line; the line is still created on that layer.

### vLength flow

1. Run `vLength` and select a curve, or preselect one curve. The source is highlighted without changing its geometry.
1. Move the cursor to position the length label. The label follows the nearest point and local tangent of the curve; crossing the curve changes the label side. The complete curve's length is measured in document model units, not projected length.
1. Click to add the previewed annotation on the current layer, inheriting the source curve's groups. Text explicitly uses Center/Middle justification and insertion alignment, independent of the current dimension style, so exported labels retain the proper anchor. Enter or Esc cancels placement without adding text. Rhino Undo removes a completed label.

Options, available during curve selection and placement:

- `Offset`: nonnegative gap from the local curve tangent to the visible text bounds; default `0.2` model units. Zero places the label against the tangent, rather than letting its position follow the cursor freely.
- `Size`: positive text height in model units; default `0.25`, independent of annotation scale.
- `Rounding`: positive rounding increment, such as `0.0625` for sixteenths. The option and input prompt show `1/16` with Fraction on, or `0.0625` with it off. `Default` uses the document's distance-display precision: decimal places with Fraction off, or its corresponding power-of-two denominator with Fraction on. This changes the displayed number only, not the measured curve length.
- `Fraction`: `On` by default, showing reduced mixed fractions such as `12 3/8`; `Off` shows decimal values.
- `Rotate`: turns the label another 90 degrees relative to the local tangent each time, cycling through 0, 90, 180 and 270 degrees. Zero follows the curve like notch labels.

Options persist between runs. Placement always uses the same text and geometry as its live preview.

### vLineLength flow

1. Click an open curve near the end you want to drive.
1. Drag a box around open-curve endpoints to preview and resize several ends at once; release to apply. Only ends inside the box are affected, not curves that merely cross it. If both ends of a curve are inside, the end closest to the box center moves. Box-selected ends move directly in Total, Add and Subtract modes; single-click Total shortening retains its existing opposite-end behavior. Hidden, locked and closed curves are excluded. One local undo reverses the entire box edit.
Options:

    - `Length`: target value used by current mode.
    - `ExtendMode`: extension style when target requires growth.
      - `Smooth`: smooth extension.
      - `Line`: straight-line extension.
    - `Mode`: how `Length` is interpreted.
      - `Total`: resulting full curve length.
      - `Add`: add value to current length.
      - `Subtract`: subtract value from current length.

Hidden keywords while editing:

- `total`, `add`, `subtract`: set mode directly.
- `add/subtract`: toggle between add and subtract.

### vMatch flow

Auto Match reuses group membership and boundary curves until a part moves. Overlap checks skip distant faces using their bounds and retain the same exact geometry tests, progress counts, and live highlights.

Completed overlap scans record timings in `vTools.log` for candidate setup, face preparation, sample generation, projection, and planar intersection. The Boolean timing is part of the planar timing, not an additional stage. Strictly planar, parallel faces with separated outer boundary envelopes skip the Boolean call. Close contacts and unsupported boundaries still get the original exact checks.

1. Click near an **edge-mate dot** (placed by [vUnrollSrf](#vunrollsrf-flow)) on a flat unrolled part. The neighbouring part snaps so its mating edge aligns with the selected edge at the configured gap distance, with the parts placed on opposite sides of the matched edges to avoid overlap. Auto assembly retains each transformed part's live dot positions and orientation while traversing the remaining matches.
Options:

    - `Distance`: gap between matched edges.
    - `Auto`: starts with the parts preselected before vMatch. Click or box-select to add parts without holding Shift; hold Ctrl to deselect. Press Enter to confirm the entire batch. Selection and option changes do not require picking the original parts again. If no other part can be matched, the batch remains editable.
    - `Overlaps`: check all part groups with edge-mate dots, including parts not moved during this run. The status bar shows candidate face pairs checked and elapsed time while you keep working. The final overlap count appears in the command line.
    - `StartFrom` *(Auto only)*: `Pick`, the default, prompts for a middle part after the batch is confirmed. Click a part from that batch, shown in cyan, to keep it fixed as the magenta middle and begin matching. Esc at the middle prompt returns to the same batch. Matching proceeds outwards in alternating waves. The side axis comes from the middle part's most widely separated matching dots. `Random` skips the middle prompt and chooses the starting part randomly. Previous RandStart settings are read automatically. Moved parts appear progressively, with rapid display updates coalesced to avoid repeated full-scene redraws. Auto reports how many parts matched, clears the cyan and magenta previews, and returns to ordinary matching. Orange overlap warnings remain independent.
    - `RandNext` *(Auto only)*: randomise the order of BFS neighbours only with `StartFrom=Random`. Ignored with `StartFrom=Pick`.

Options persist to `vTools.config.json` under `vMatch`.

Notes:

- Cyan and magenta part highlights shade the surfaces only. Curves, labels, and dots keep their normal display, except for the specific edge and dots being used as matching cues.
- While matching manually, Ctrl+Z undoes a move and Ctrl+Y or Ctrl+Shift+Z redoes it. These shortcuts do not appear in the command options.
- Surfaces that share area are highlighted in orange with a dark outline as each overlap is found, without waiting for the whole search. Overlap checks after matching, Auto assembly, undo/redo, and document moves run on geometry copies in the background. If the drawing changes, outdated highlights are cleared and the check updates for the new positions. Ending the command clears the highlights and cancels pending checks. Unrelated parts are not included unless included by `Overlaps`; touching edges alone do not count as overlapping surfaces.
- Visible and hidden matching dots are included without changing their visibility. If the same mate ID occurs more than once, the closest matching dot on another part is used. Auto considers only selected parts that have not already been placed; duplicate dots on the source part are ignored.

### vMiddleCurve flow

Middle-curve sampling reuses each first closest-point result and measures the source curves once for normal-line generation. Sampling, solver tolerance, and curve output are unchanged.

1. Select exactly 2 curves (preselect supported — press Enter to confirm).
1. The command aligns curve directions and seams automatically, then creates an interpolated curve equidistant between the two inputs.
1. Sample density is chosen adaptively and refined until the middle curve error is within tolerance.
1. If both input curves belong to the same Rhino group, the new middle curve (and any connector lines) is added to that group.

### vMirror flow

1. Preselect objects or run `vMirror`, select the objects to mirror, and press Enter. Rhino groups are expanded so every grouped member participates.
1. Pick the start of the mirror axis in the active CPlane, or choose a plane/directional option that defines the mirror immediately.
1. For a picked axis, pick its end while the mirrored result previews. The final preview remains visible until Rhino finishes the mirror and text post-processing, then the mirrored objects are selected.

With **Copy=Yes**, vMirror carries the material, saved nesting settings, custom Part Data and display name to each verified mirrored part. Rhino's native Mirror copies these records too. Select a complete group, or an ungrouped boundary with saved Part Data. Point marks (such as hidden reinforcement points) that Rhino doesn't mirror don't block the transfer; missing curves or ambiguous group matches do. The copy gets its own records, so changing its material does not change the source.

Options:

- `3Point`: define a three-dimensional mirror plane with three points; a live rectangle displays the picked plane.
- `XAxis` / `YAxis` / `ZAxis`: use the corresponding active-CPlane axis or plane through the CPlane origin.
- `Object`: use a selected planar surface or polysurface face as the mirror plane.
- `Horizontal` / `Vertical`: immediately mirror in place across the corresponding active-CPlane axis through the selected objects' bounding-box center.
- `Left` / `Right` / `Top` / `Bottom`: mirror directly to that side of the selection in the active CPlane.
- `Distance`: gap between the original and directional mirrored bounding boxes for `Left`, `Right`, `Top`, and `Bottom`.
- `Copy`: `Yes` preserves the source objects; `No` mirrors the originals.
- `FlipText`: keeps mirrored annotations readable while preserving geometry and placement. Ordinary text and leaders follow their mirrored in-plane frame. Dimensions using Rhino's `Horizontal` text-angle mode retain their native mirrored position and angle while being corrected to read right-side-up; aligned dimension text follows its mirrored annotation frame.
- `SwapText`: applies the configured bidirectional replacements to mirrored vTitle text.
- `EditTextReplacements`: opens the persistent replacement-rule editor used by `SwapText`.

`Copy`, `FlipText`, `SwapText`, `Distance`, and replacement rules persist between runs.

### vMaterialManager flow

1. Run `vMaterialManager` without selecting drawing objects. It opens the global library shared by all drawings and Rhino versions.
   Use **Map PS...** to choose an existing vNest preset for each selected PatternSmith material, initially showing Artful. Existing names, dimensions, gaps and grain rules stay unchanged. Unmatched materials start unchecked; select **Create new preset** explicitly to import PS width and copy spacing in document units. Inch-quote differences such as `Sunbrella 60` / `Sunbrella 60"` suggest the existing preset instead of creating a duplicate. Catalog links are saved with each preset and reused by native export. **Apply mappings** stages the changes; **Save All** applies them globally. Server and read-only current/PS10 library fallbacks remain available.
1. Edit material names, Width, Gap, Grain mode, Obey grain, Deviation and 180 reversal directly in the list. Clicking an editable cell in a selected row keeps the current batch selected, including while the Grain menu is open. Click a Grain mode (including **Auto**) to apply it to that batch; names are edited one at a time. Ctrl and Shift still change the selection. Click column headings to sort, or search by material name.
1. The **Material settings** pane stays open below the list, separate from **Save All** and **Close**. Its fields and actions are disabled when nothing is selected. Select one or more rows to edit their dimensions, grain settings, or table layout overrides. Blank number fields and **Keep current** leave existing values alone. **Use global** removes a layout override. To set one, choose **Override** and enter the number, or choose a value directly for Free rotation or Allow Flip. A field's reset icon clears only that pending edit.
1. The pane follows the selection. Pending edits stay with the exact rows they were entered for, and reappear when you select those same rows again. **Apply** stages the current selection's edits, **Cancel** discards them, and **Save All** validates pending edits and writes the entire library.
1. The **Status** column names changed fields and its tooltip shows the saved and staged values. With one or more materials selected, choose a staged change from **Unsaved changes** and click its reset icon to restore just that field. New materials use their initial values as the reset baseline. For a PatternSmith mapping, the link and its swatch reset together.
1. Use New Material, Duplicate, Delete and Revert to organize presets. Save All commits the displayed library, including existing unsaved material drafts. Reload rereads the library; Close leaves saved materials unchanged unless Save All was used.

Material pickers use the same styling in vNest, the PatternSmith mapping dialogs, vSettings, and Properties+. PatternSmith-linked presets use the configured catalog color and show their folder and ID on hover. Dropdowns show the installed PatternSmith application icon (or `PS` if the program is unavailable) next to linked materials, including the selected value. The vNest Tables list offers a material dropdown instead of requiring a typed name.

Material lists and pickers show swatches for known PatternSmith catalog, imported project, and saved custom material colors. Properties+ gets a resolved color snapshot in the background from the same catalog cache so opening its dropdown does not trigger a lookup. Swatches are shown in the mapping dialogs and material controls; they do not change the exported workspace or cutting appearance. Materials whose colors are not available show no swatch.

Notes:

- Width and Gap use the same document-unit values as vNest; Deviation is in degrees. Grain choices and defaults use the same shared validation as nesting.
- Renaming or deleting a library preset does not rename drawing parts or change already placed tables. They retain their stored material data. Deleted names are not silently restored by automatic drawing recovery; an explicit Save As may recreate one.
- Changes in another window or Rhino process are detected before saving; reload to resolve a conflict instead of overwriting newer data. Saved changes refresh open vNest material lists after any active operation finishes.

### vNest flow

Properties+ can read large part selections incrementally using the same vNest part and group rules. Changing selection can interrupt the read without publishing a partial list. This requires no setting and does not change the nesting command.

When resolving originals for older tables without saved source links, vNest builds each captured footprint once per lookup and reuses its name, length, and area. The existing matching tolerances and footprint repair rules are unchanged.

**Overcut** automatically places marked parts side by side from the left edge of their material table, with no gap between them. The through-cuts start 1/2 inch below the bottom edge and reach 1 inch past the top. vNest stretches only the nested copy, without changing its source or using a grain guide. When placed stacks share a full-height straight cut, the left stack keeps the cutting edge and the right stack keeps a non-cut Reference edge to close its boundary. Overlap cleanup ignores that intentional Reference edge, and PatternSmith will not cut it even if its layer is mapped to a cutting tool. Ordinary parts still use the material gap and can use the full material width, including the bottom edge. The option is off for ordinary parts and enabled automatically for new vBiminiParts binding and flap stacks.

vNest packs bimini pockets and skinny parts before fitting the reinforcement blanks. During reservation, the progress bar shows how many priority parts the engine has placed, and new nests show validated reservations in the viewport as they arrive. Existing table edits retain their placed view until a complete replacement is available. The blanks stay on the bottom edge and use available gaps, including cutouts under other parts, instead of reserving the front of the table. Adjacent bimini reinforcement blanks have zero gap between them; the material's normal part gap still applies between a blank and any other part. It prefers spaces that do not extend the occupied length and only opens another table if no existing bottom edge can fit the blank. A separate packing check can relax the front placement to avoid an extra table or fit more pieces. Manually fixed positions are respected.

For a material with Overcut parts, vNest reserves the stacks at the left and searches the remaining area and any additional tables together at the full stock width. It does not freeze the first table before packing the next one. Other materials still use their normal Fit Width settings.

Turn on **Separate Overcuts** next to the search controls to keep Overcut parts on dedicated tables. It is remembered and off by default. Overcuts still share their left-edge cuts with each other; regular parts nest on their own tables using the normal Fit Width. Use **Re-nest Selected Tables** to split an existing mixed table; a re-nest confined to one table does not replace it with a partial layout.

Choose **Engine** at the bottom of vNest, or set it in **vSettings**.
**PackingSolver** and **Sparrow** run in bundled local workers with no network
connection or Python installation required. Both use vNest's allowed part
orientations and clearance checks. PackingSolver can choose mirrored poses and
pack around fixed copies. Sparrow searches a strip and fits its layout onto
the available tables. It hands off to PackingSolver when it cannot fit the
allowed stock, or when fixed parts or optional mirroring require it.
**Both engines** searches the same material job in parallel within the same
time budget. Both engines use the same Fit width limit and keep the layout that fits more copies first,
then minimizes roll length. When length and table count tie, the smaller occupied width wins. Fit width
widens only as far as an individual part or fixed position requires. A combination of parts cannot widen it.
Without a narrower
preference, vNest also tries narrower single-table layouts when parts
could fit on one table and the search budget allows it. Width trials do not
change the saved material or Fit width. Unpinned tables are aligned to lower-left ruler zero even
in preview. A completed search also slides movable parts toward the
lower-left ruler zero, including during table editing, without changing
rotations or violating the gap. The `Zero consolidation milliseconds`
setting in vSettings controls this finishing pass (default 150 ms; 0
disables it). Sparrow searches one allowed handedness per copy while PackingSolver
can try both. Jobs with fixed parts use PackingSolver alone. On a single
table, a first fit around fixed parts is followed by a roll-length search
within the same budget. vNest corrects
small differences between sampled and exact curve bounds at the stock edges
before checking the layout, without moving fixed parts or reducing the gap.
The status reports fallback when it occurs. Changing the engine during a run
applies on the next Nest, and Stop keeps the best checked layout. Old Built-in
preferences fall back to PackingSolver. The built-in and offline learning
options are no longer available.

Double-click a placed table in the drawing or on its Properties+ Nest Tables row to open it for editing in vNest. Properties+ can also rename a placed table without opening the editor. The drawing label and saved name update together with Rhino Undo.

Placed tables show mint fills on mirrored parts and orange fills on parts with overlaps or insufficient clearance, including when a saved drawing opens with nothing selected. They use the nest editor's unselected halo and narrow-part visibility settings. Cut and seam curves keep their original colors. These are viewport overlays only; nothing is added to the drawing or export. In **vSettings**, turn off **Show Placed Part Warnings** to limit them to the nest editor.

To make independent copies, open **Edit Placed Tables**, select one or more rows in **Tables**, and click **Duplicate**. The copies go below the existing stack with new names. They keep the placed geometry and saved table settings without re-nesting. Rhino Undo removes the duplicate batch.

Select one or more rows in **Tables** and choose **Plot / Cut...** to open the cutting overrides in the lower pane. **Apply** saves them without re-nesting or moving parts; **Cancel** or changing the table selection dismisses unapplied edits. Each option defaults to **Use project**; use **On** or **Off** to override it. With multiple tables selected, **Keep each value** leaves a mixed option unchanged. Preview tables save their overrides when placed; edits to placed tables are saved with Rhino Undo/Redo. Properties+ opens the same editor from **Nest Tables**.

With the drawing focused during vNest, **Delete** removes selected unplaced preview copies only, preserving original drawing objects and the requested copy counts for the next Nest. Preview deletion supports Undo/Redo. In placed-table editing, Delete retains the existing Exclude Parts behavior for the next Nest; it does not delete placed geometry. Delete inside an editable text field keeps its normal text-editing behavior.

Placed copies preserve vNotches matching sets, labels and source-curve references across tables. Matching copy numbers are linked within the new nest; originals, other copy numbers and separate nest sessions stay independent. New notch metadata uses the actual physical curve GUIDs, signed arc-length ranges and a distance/percentage station. Positions and tangents are resolved from those curves rather than stored world-coordinate hints; native moves, rotations and curve reparameterization do not require rewriting the reference. Nesting remaps references to each copy while retaining source lineage separately. For older notches and nests, **Repair Nest Links** verifies identities and original/copy geometry, repairs copied associations and upgrades verified metadata to the current version without moving or replacing geometry. It can recover consistently translated historical source hints after a unique geometry match, including converted tables. The repair supports Undo/Redo and reports unverified records left unchanged. Missing, locked or ambiguous sources remain unchanged; legacy notches without historical pairing data can be upgraded but are never paired by label text.

1. Preselected planar curve-based parts are added as soon as the window opens, including when command-line settings are supplied first. If every part has the same assigned material, vNest selects that preset when opening with a selection or when adding the first parts to an empty window. Mixed assignments or unassigned parts keep the current preset. Running vNest again adds the current preselection to an existing window without replacing its members. Click parts in the drawing, including edges, canonical interiors or preview copies, to add them without holding Shift; plain clicks retain the existing list and Ctrl-click removes the clicked part. Each added or clicked part becomes the active row and scrolls into view. Blank clicks retain the current selection; ordinary window/crossing selection also adds to existing membership, while Ctrl-drag retains native deselection behavior. An incomplete boundary pick does not clear valid nest members. There is no command-line selection stage or Enter confirmation, and the full-width list follows document selection. Only active parts receive perimeter feedback; inactive originals retain their native colors. Grouped parts remain separate; disjoint ungrouped boundaries are recognized as separate parts. Large Reference-layer text supplies part names where available.
1. Review the material tables and part list in the modeless window. Active valid parts use yellow or blue fills, distinct from Rhino's native selection; internal curves and labels retain their original colors. Invalid parts receive contrasting red or orange fills with specific reasons in Status. Adding or removing parts retains surviving preview placements and table positions; new parts remain Pending until Nest runs again. Delete removes selected list rows from the nest without deleting source objects. The list follows current queued, trial, placed and skipped states and trial table/rotation values. Include or exclude parts, and edit each part's grain reference, rotation preset or custom increment, actual angle, table, and X/Y position. Edited positions become Fixed; manually edited angles override automatic presets and are retained by ordinary source-part Nest. Fresh combined table re-nesting releases table-local positions and angles.
1. Copies requests individually nested copies while retaining one source-settings row; each preview and output copy is independently positioned and grouped. The list shows already nested copies of the requested total, including placed tables and this preview; `3 of 1` is valid and never deletes extra copies. Strict subtracts copies already placed for the same source identity and material: requesting three with two already placed nests one more. Working tables are not counted against their own re-nest. Strict is remembered with the part in the saved drawing. Fixed captures the first copy's displayed table, position, angle and flip, or uses the entered values if the part has no placement yet. Further copies pack automatically. In the Parts list, Shift-click selects a range in the current sort order, and Ctrl-click toggles individual rows. Click a checkbox in a selected row to apply its new value to all selected rows without deselecting them. For shared editor fields, unequal numbers and presets show `<varies>`, and mixed checkboxes are indeterminate. Table and X/Y remain single-part controls. Per-field reset overlays restore defaults, and Reset restores selected parts to one copy, automatic placement, detected grain and global options without changing originals. Place keeps the window open and opens the newly placed tables for immediate editing; Cancel becomes Close. Finishing table editing returns to the original source list without restoring the already placed preview.
1. Selection updates capture only newly added or incomplete parts, retaining unchanged rows, settings and preview copies. Plain clicks are handled before Rhino clears the accumulated selection, so adding a part does not deselect and restore every earlier object. Window/crossing drags retain native picking. Highlight changes and clicked-row focus are batched into one scene redraw; diagnostic click timings separate selection restoration, synchronization, focus and redraw work from nesting time.
1. The Tables tab lists editable table names, material, part-copy count, occupied length x occupied width, and occupied material in yards. Occupied width is the span between the outermost part edges across the roll, excluding empty side margins; material width still controls capacity and label sizing. Dimensional precision is separate from yardage precision. Centered label rows show material name first, then table name, number of part copies, occupied length x occupied width and yardage, in a tab at the table's top-left corner. Counts include every nested copy, not table decorations. The tab and table perimeter form one closed polyline without internal dividing edges; the outline and annotations belong to the table group. Each nested part retains its own child group. DXF export omits the table outline and exports a label-sized framed block alongside the separate part blocks. Changing a table name updates its label without restarting nesting. Packing settings changes during nesting restart the search while retaining the previous preview; Stop stops without restarting. Table decorations are ignored when adding existing nested parts back to the list.
1. Table headers use Rhino Text Height of 4.5 inches for the name, material, occupied dimensions, and yardage,
   and 3.5 inches for part counts and solver statistics. The heights are independent of the roll width and model-space
   annotation scaling. Change them with `TableLabelHeightFraction` and `TableHeaderSecondaryTextScale` in `vSettings`.
   Placed headers refresh when opened for editing. The saved frame does not shrink, and expands only as needed to fit the text.
1. Nesting reuses bounded geometry caches between runs, skips rotations only when their best possible placement cannot improve the score, and retains exact outline/clearance collision checks. Diagnostic profiles report pair calculations, anchor operations, collision work and cache reuse. Focus/rounding events that leave displayed settings unchanged do not invalidate a run; actual changes retain the prior preview until re-nesting, with Place disabled for a stale layout.
1. Press Nest to pack the included parts. The same button changes to Stop while searching; Stop retains the best valid layout, including already packed parts during the first pass. The progress bar shows current-stage and total percentages, with live elapsed time in the total track and no remaining-time estimate. After Nest, Nest Table or Stop, the final time is also printed in command history and remains visible through selection and manual edits until the next nesting run or Clear Nest. Changing settings during a search, including Compact Extra and table settings, does not interrupt or restart it: the settings scope and progress bar show "settings not applied", changed part rows are marked, and edited controls explain their pending state in tooltips. Press Nest again to apply those edits; the completed preview retains the settings used for its search. Throttled viewport previews show accepted placements settled toward the bottom of each table where they clear neighboring parts. Stop and Skip Fabric retain that alignment. Settling preserves fixed positions, part gaps, Fit width and material usage. The best complete collision-free layout is retained when searching finishes. The status tooltip reports placement tests, completed layouts and accepted improvements. Press Nest after changing inputs; there is no Auto checkbox. Add Selected remains available alongside automatic picking and preselection. Remove Parts removes selected input rows without deleting geometry. Clear Nest clears only the layout while retaining inputs. Additional material tables are created automatically. Placed-part count and total consumed material take priority over table count; equal-yield placements favor skinny parts at the left end, then prefer the bottom edge of each horizontal table.
1. Use Location to move the entire preview with snapping. The vNest window stays visible, with its controls disabled while Rhino is picking the point. Before nesting, an empty table follows the cursor by its bottom-left corner; its accepted location is retained when parts are added. Enter accepts the displayed position; Esc restores the previous position. Place commits the accepted preview without rebuilding document selection, creating separately grouped part copies and table outlines in one undo record and retaining the original parts. Close discards the preview without creating geometry or clearing document selection.

Options:

- `Width`: each material table's width in document units; default `60`. Before placing, change Width and click **Nest**
  to run again at the new width without clearing the preview. A layout from the old width cannot win the new search,
  including when the width was changed during the previous search. New-nest Width edits are ready for the next run
  immediately; saving and refreshing the list wait for a short pause (default 0.25 s, configurable in `vSettings`).
- `Fit width`: limits the width used for automatic nesting, in document units. Use `0` (default) for the full roll.
  Set it in **Layout defaults** or override it in **Table layout** for
  selected tables. Changing it applies on the next **Nest**.
  For example, use Width `62` and Fit width `38` to pack within the bottom 38 inches from ruler zero.
  A part that needs 42 inches can still be nested, but the job only widens to 42 inches. If the combination
  does not fit, vNest uses another table when allowed or reports that it cannot fit in the allotted table.
  Curved parts that touch the width limit can use worker-only numerical room; accepted layouts still pass the exact width and part gap checks.
  A Fit width above `62` is allowed and extends above the roll; the field
  gets an amber border without shifting the input, and the usual out-of-bounds diagnostics still apply to overhanging parts. When editing
  multiple tables, the border warns if any selected table exceeds its material width. The table still draws and
  exports at 62 inches. Manual positioning still uses the actual width. Fit width is stored on placed Rhino tables
  and may be saved with a material preset, but does not change the width in PatternSmith exports.
- Hover over a setting or its label to see what it controls. Editable list column headers also have tooltips.
- Settings groups start at the top. Labels are right-aligned beside their controls. Numeric fields and dropdowns match the standard button height, and selected dropdown text is centered vertically. Selected part keeps compact columns sized to each group's labels.
- Temporary table labels draw above fills and highlights, independently of document annotation display. If a header update fails during a search, the last valid header stays visible.
- Editing the physical Width or Length of a selected table keeps its parts at the same distances from the lower-left
  ruler zero. Parts are translated with that corner, not scaled, rotated, or re-nested. The header keeps its height.
  If a smaller table leaves any part outside the boundary, vNest reports it so you can move the part or re-nest.
- `Length`: each material table's length in document units; default `315`.
- **Material layout overrides:** with a named material selected, edit **Table length**, **Fit width**, **Compact extra**, **Free rotation**, **Step**, and **Allow Flip** unchecked to change the global defaults. Check a box to edit that value for the selected material instead, then click **Save** to store it in the preset. Unchecking restores the global value without changing it. **Step** takes effect only for **Custom** rotation, but can be saved independently. Unsaved overrides are retained as material drafts, and older presets without overrides inherit the global values. **Custom** and `vSettings` also edit the global defaults. **Search Time** remains global. Edit selected tables to apply values to those tables only.
- **Materials in use:** a dot marks materials assigned to included parts or already used by a preview or placed table in the current vNest session. The dot is independent of the PatternSmith icon and remains visible when selected.
- The **Layout defaults** override checkboxes have their own column. Numeric inputs and dropdowns share a size across Material, Layout, Selected part, and Search; the existing-value picker fits beside a mixed value within the same width.
- Saved materials and unsaved material drafts share one per-user database at `%APPDATA%\vTools\materials.json`, across drawings, Rhino versions and plug-in installations. Existing installation-local presets migrate automatically without overwriting materials already in the shared library; part assignments remain in the drawing.
- The table label has a closing divider along its right edge. Existing tables acquire it when opened for editing. DXF export omits this divider and the table perimeter, exporting the label in its own separate closed box.
- `Gap`: minimum distance between part outlines in document units; default `0` allows touching. Remembered between runs and available in the window and command-line settings. Applied to initial packing, refinement and fixed placements; does not add a table-edge margin or change source/copy outlines.
- `Compact extra`: maximum extra occupied length per table, in document units, for straightening long strips into narrow bottom-aligned lanes. Default `0` keeps strict minimum usage. It can be overridden by material or edited for selected tables. Trials preserve allowed rotations, fixed parts, clearances and table membership.
- Inches, Feet and Yards independently toggle ruler and cursor-label rows. Label bounds stay outside the ticks. In vSettings, **Table Spacing Inches** is the only setting for clearance between new table frames (default 25 inches; zero fits the ruler labels automatically). An older **Table Gap** value is converted from the current drawing's units once, unless **Table Spacing Inches** already has a saved value. Existing tables do not move. `RulerTickSizeInches` and `RulerLabelSizeInches` accept fixed physical-inch sizes; zero retains automatic screen sizing. Automatic ticks target 6 pixels at each inch and 12 pixels at each foot, subject to available ruler space. The **Ruler Minor Pixels** and **Ruler Major Pixels** advanced settings apply after restarting Rhino. Rulers remain preview-only and are not exported.
- Display checkboxes sit on the right of the cursor status bar. `Grid` cycles through Off, Yards (primary spacing), and Sections (alternate starting offset and spacing). Its label changes without moving adjacent controls. Existing grid settings are retained. The button beside the Material dropdown opens Material Manager without running a proxy command.
- In `vSettings`, select vNest and search Grid to change `TableGridInches` (Yards spacing, default 36), `AlternateTableGridInches` (Sections spacing, default 48.1875) and `AlternateTableGridStartInches` (Sections start, default 39.875). Values are physical inches, independent of document units. Advanced-default changes take effect after restarting Rhino.
- `Material`: top dropdown of globally saved named presets containing Width and Gap in document units, Grain mode, Obey grain, Grain deviation in degrees and Grain turn/reversal. Older presets retain their previously inherited saved grain settings on migration; presets without deviation use zero. `Save As...` creates a new preset; `Save` overwrites the selected preset. Modified presets show `* (unsaved)` and retain their separate working values when switching presets, closing the window or restarting Rhino, without overwriting saved presets or asking to save/discard them. Reopening preserves the last preset name and its unsaved edits rather than showing Custom. Material-field reset icons appear only when different from that preset and restore its saved values. Place uses the current values without overwriting material presets. Per-part Material supports batch edits and a Default choice that follows the top material. Each material is packed independently into its own tables using its width, spacing and grain rules; explicit per-part overrides take precedence, regardless of the currently selected top material. Free rotation settings remain separate from material grain rules.
- If an original part has no saved settings under its current identity, vNest can read an unambiguous material assignment from its former boundary or verified vSeam source. This does not require regrouping, and an explicitly saved Default still follows the top material.
- `Grain`: supplies a grain direction. `Auto` uses a detected or user-specified guide; parts without guides use free rotation. `Force` asks for missing guides when Obey grain is enabled. `On` uses a guide if present, otherwise the part's source-plane up/down axis. `Off` ignores guides. The longest open curve named GRAIN or on a GRAIN leaf layer is preferred, case-insensitively and ignoring surrounding spaces. Polylines use their longest segment; other curved guides use the middle tangent. Lifted guides are projected only for direction measurement, without changing original geometry. Pick Grain, Draw, or the selected part's Grain angle field can specify a direction.
- `ObeyGrain`: `Yes` by default constrains specified grain to up/down across material width, using the deviation allowance and Grain turn rather than free rotation. Each part can enable or disable Obey grain independently. Disabling it preserves the guide but enables full free-rotation choices. Manually entered or fixed angles must still satisfy enabled grain constraints; invalid parts are skipped, not silently rotated or placed.
- `Rotation`: global free-rotation presets for parts not obeying a specified grain: `NoRotation` preserves source angle, `AnyRotation` searches any angle (the default for new settings), `45` offers eight source-relative orientations, `90` four, `180` two, and `Custom` uses `RotationStep`. Existing saved choices are retained. These are increments, not maximum deviations. For grain-constrained parts the selected-part Rotation dropdown instead offers `No reversal` or `Allow 180 reversal`, plus Default to inherit its material's Grain turn. No reversal still aligns grain initially and permits its deviation allowance; it does not preserve an arbitrary source angle.
- `RotationStep`: custom increment in degrees, `0.1` through `360`, enabled when Custom is selected; default `45`. Only discrete custom orientations are searched. Use Any rotation for continuous-angle refinement.
- Small material jobs with up to eight copies retain a broader set of free-rotation alternatives, limited by outline complexity, so useful interlocking angles are not discarded solely for having a larger individual bounding box. Larger jobs retain the normal bounded search; fixed/manual angles and grain constraints remain unchanged.
- Re-nesting starts from the current layout when it still fits and the packing constraints are unchanged. Changing a part's Fixed state or another packing constraint, such as table gap, starts a fresh search for the affected parts. Only accepted improvements appear during the search; the live header shows their used size and yardage, and parts draw in front of the table frames. Fixed copies stay on their original table at the same position and rotation, with a configurable blue fill and halo when unselected.
- The header and **Used size** column round occupied dimensions up at their displayed precision: by default, one decimal for length and up to three for width. For example, a length of `6.329` displays as `6.4`. This does not change the geometry or yardage.
- Sparse, similarly shaped profiles also get staggered-stack trials, including alternating partial stacks from different profile families. They compare actual long-axis outline sections and fit exact member outlines together rather than packing each stack's bounding box. They never invent a mirrored pose: handedness, grain and flip permissions still apply. Only complete, collision-checked improvements replace the best existing layout.
- Unplaced table borders are blue by default, both during nesting and after the result is ready, regardless of part selection. The preview color is configurable in vSettings.
- Solver-produced table headers show the engine, attempts on the same set of part copies, cumulative elapsed time, and when the retained layout was found within its run. If the winning attempt was the second or later, its number follows the best time. A counted stopped attempt adds its elapsed time to the total without replacing the winning layout's time. The drawing retains this information; DXF and PatternSmith exports omit it. Older tables may not have a recorded winning attempt number.
- Mark parts as **Facing** or **Reinforcement** in the **Cutting** section, then enable **Facings and reinforcements first**. Material and cutting-side jobs with marked copies start first. New tables stay in that job order as other jobs finish. Within equally efficient layouts vNest prefers more marked copies on each job's first compatible table and lower X positions for those copies. Fixed parts and existing table frames are preserved. New vFacing parts are marked automatically; existing parts can be marked in vNest or Properties+.
- New nests put **Pink** materials first and **Soft** materials second so their smaller pieces can be cut before the main fabric. In `vSettings` under **Advanced defaults > vNest**, search for `MaterialCutPriority` to change the comma-separated cutting order or clear it. Names match case-insensitively on whole words or phrases, so `Pink 63` and `WeatherMax soft down` match the defaults. Facing and reinforcement priority still breaks ties between material jobs. Existing placed tables are not moved or renumbered.
- Unselected facing, reinforcement, and face-down marks are translucent fills behind the cut and seam lines, in previews and on placed tables. They follow the projected part outline at every zoom, without a minimum pixel width. Selection and collision highlights keep their visibility cues.
- Cutting-contour sampling validates the full boundary extent and area before nesting. Invalid polycurves with closed internal subsegments are sampled segment by segment on temporary geometry; an incomplete fragment is never accepted as the part footprint. Original drawing curves remain unchanged. Placed-table startup logs separate frame, capture, footprint, row-preparation and display timings, and refreshes frame highlights after label migration.
- Repeating Nest also tries a shuffled processing order without changing the list, fixed anchors or skinny-part priority. The current best valid layout is retained when the new trial is worse.
- Shift-click preview copies or use window/crossing boxes to select a manual-edit group. Shift-box adds and Ctrl-box removes copies; unmodified empty clicks clear the active selection without removing input parts. Picking a part in the drawing scrolls its list row into view. Dragging, Alt-drag rotation and arrow keys transform the selection rigidly around one shared pivot, including copies of the same source. Alt+Shift rotation moves the entire group clear of obstacles without rearranging its members. Each completed gesture is one undo/redo action. Tables with differing orientations cannot be combined into one manual-edit group.
- `GrainDeviation`: global allowance in degrees either side of permitted grain-aligned directions, `0` through `90`, default `0`; remembered between runs. Each part's Deviation uses this value when Default is checked, or its own allowance otherwise. Grain-constrained parts cannot exceed it even if the free-rotation preset is Any. Mouse rotation can use the allowed deviation, and changing it keeps the current preview manually editable; a stale preview still requires Nest before placement. Unconstrained parts ignore this allowance. Pick Grain offers Pick Curve or Draw Grain; drawn guides appear in the preview.
- `Allow180Turn`: `Yes` by default offers both grain-aligned directions; `No` permits only the forward direction. Both obey GrainDeviation. The window calls these `Allow 180 reversal` and `No reversal`. Each part can override this through its constrained Rotation dropdown. This setting does not restrict unconstrained rotation presets. Mirroring is controlled separately by Flip and must also satisfy enabled grain constraints.
- Tables always stack vertically. There is no Stack option; tables retain their horizontal orientation and use their individual material widths.
- Newly nested tables display at **315 x 60 inches** (length x width) by default. Set **Table Display Length Inches** and **Table Display Width Inches** under **vSettings > Advanced defaults > vNest** to change this on the next run. Set either dimension to `0` to match the largest stock in that direction across the batch. Wider or longer stock still draws at full size, and long header labels can widen the outer header frame.
- The inner frame, rulers, and cursor arrows follow the displayed edge. Cursor arrows clear the frame stroke on selected tables while staying aligned with their guides. New tables reserve equal ruler space above and below the inner frame. Both horizontal rulers fit their labels within that space, using tighter tick-to-text spacing or omitting secondary unit rows at tight zoom levels. They keep the first enabled unit when only one row fits. The default label height is 2.25 inches, or 11 pixels when automatic font sizing is selected. Existing placed tables are not resized. Gray marks the area outside the configured Table length and Width or Fit width, allowing for a part that required extra width. This is not a measure of actual material consumption. Ruler zero, packing limits, and cutting exports are unchanged.
- The **Tables** list shows each current layout beside the table name, including temporary nests, with the material name and swatch centered vertically in each row. **Choose Tables** shows the thumbnails for placed tables. Both use the same preview dimensions as PatternSmith export and leave a 3-pixel gap between thumbnails without adding padding inside them. Hover over a row or a table dropdown (including the part destination and re-nest settings) to highlight its frame without checking or selecting it.
- New and replacement table frames, dividers and labels receive persistent display order below part geometry, without changing Z. Opening older tables for editing refreshes this ordering. The inner material frame draws one full stroke width outward on each side to separate it from parts on the edge. Ruler ticks, cursor arrows, and their labels sit outward too, with extra clearance for thicker ticks. They still point to the same ruler coordinates; the cursor guides and model boundary remain in place.
- Location remembers the label-box corner in the drawing. After placing, the next nest begins below the last stack with the configured table spacing. The checkbox in the parts-list inclusion header includes or excludes all inputs, showing an indeterminate state when mixed. Fit rejection details report length x width for allowed rotations, the unrestricted minimum fit-box, and the material table, without relaxing rotation or grain rules.
- Unchecked parts are omitted when re-nesting unplaced tables. When editing placed tables, unchecked copies stay
  where they are as fixed obstacles. The status bar shows the number of listed part rows and the number selected,
  independently of the inclusion checkboxes. Material, layout, selected-part controls and search settings have
  separate labeled groups.
- Inclusion checkboxes control only the next Nest run. Unchecking a part does not hide its current preview or placed copies, prevent picking/editing it, or suppress its selected-part gap guide. Re-nesting existing tables holds unchecked copies at their current position and angle as fixed obstacles, without changing their saved Fixed setting; a new nest excludes unchecked input parts. Selecting a list row or clicking a nested copy synchronizes the list and highlights the original in strong foreground cyan. The current copy keeps its yellow/blue focus color (fuchsia/violet when flipped); other copies of the same source use lime fill, including copies outside the working tables. Matching uses stored source identity, never the displayed name. Source and matching-copy fill opacity are configurable under vNest in vSettings. Normal curves and labels are not thickened or recolored in the document.
- Placed copies, viewport previews, and part thumbnails preserve the original draw order within each part. **Update from Original** can synchronize draw order on existing linked copies.
- During placed-table editing, selecting a part scopes the existing material and numeric controls to its table, even when several tables are open. Select multiple rows in the Tables tab to edit those tables together and see mixed values. Collision warnings use each layout's own table dimensions and gaps, independently of editor selection, and refresh when those rules change. Unselected problem parts are orange; selected problems are rose with manager focus and red with viewport focus, without losing their warning reason.
- `Flip`: allow mirrored parts during nesting; default `No`. Allow Flip enables automatic mirrored alternatives. The selected-part Flipped control fixes its handedness; Auto Rotation restores automatic rotation and flip choices. Mirroring is across material grain, so grain alignment is preserved, and copied annotation text remains readable.
- `Show gap`: three-state checkbox cycling unchecked (off), indeterminate (selected parts), checked (all parts), then off. The command-line `ShowGap` values remain `Off`, `Selected`, and `All`. Default off; the chosen mode is remembered, including migration of older checkbox settings. Guides use one-pixel curves at each material's full Gap distance and reuse cached geometry. Convex corners use circular clearance arcs rather than extended miters, and collisions use exact minimum edge/corner distances. Existing short clearances can improve or slide without weakening another side's gap. The guide follows manual movement/rotation and gap edits without changing document or exported geometry. Stronger cached fills distinguish unflipped focus (yellow/blue), flipped focus (fuchsia/violet), unselected flipped parts (mint), original sources (cyan), and invalid parts (red/orange). Curves and labels retain their original colors. The rotation pivot is hidden when the drawing loses focus, and thin table frames draw behind parts.
- Preview-only rulers run outside all four edges of every preview and placed table, regardless of focus, with inch ticks and longer foot ticks. Zoomed-out views suppress unreadable tick/label clutter. The UI status bar reports cursor X/Y in inches from the focused table's bottom-left corner: X increases rightward and Y upward, with values clamped at zero outside the table. A cursor outside the table is still tracked while aligned with either axis; matching ruler arrows show each in-range coordinate in the enabled units. The optional Grid draws cross-roll lines over the parts on preview and placed tables, using the active Yards or Sections settings. The grid mode is remembered between runs. Rulers, grid and cursor arrows never become drawing objects or enter exports.
- Cursor arrows keep the ruler's existing zoom behavior and use a cached, pixel-aligned halo that stays centered as the pointer moves. With **Ortho lines** enabled, the arrows and guides share the same endpoint at the material edge. Guide lines stay behind objects, while arrows and their readouts draw over the frame so their tips remain visible. This applies to the vNest preview and selected placed tables.
- Unplaced table headers use a darker background at 85% of the normal fill's RGB brightness, with the same opacity. Change `Temporary table header brightness` in `vSettings`. Header text, borders, placed tables, and exports are unchanged.
- Table fills and the inner material frame stay behind drawing objects, including when a placed table is selected in the drawing. The outer selection outline and header remain visible at zoomed-out scales. Temporary frames and rulers are drawn before the preview parts, and temporary header labels are drawn over the header fill so they stay visible while locating, nesting or reviewing a finished layout. Selected tables keep their header lettering in normal colors, and Edit Placed Tables leaves saved lettering visible, replacing only labels that change during the live search. Starting vNest with tables selected keeps their selection highlight and rulers visible until the editor has loaded them. When switching edited tables, the previous table keeps its normal frame while the new table loads. Part highlights remain separate from the table backdrop.
- In parallel model views outside vNest, selected tables skip off-screen material frames and reuse frame overlap checks while panning at the same zoom and view angle. Rulers, headers, and part colors are unchanged. Perspective views and print output continue to check the current projection.
- Manual dragging and rotation reuse exact source-curve bounds and the gesture's collision scene. Swept movement rejects unreachable obstacles before inspecting their edges; intermediate rotation collision checks and full perimeter accuracy are retained. Cached geometry is invalidated when the source shape changes.
- Nest is disabled without included parts. Drawing geometry changes refresh the affected part's cached outline, gap and highlight without resetting its settings; re-nest before placing a preview whose source geometry changed.
- For grouped parts with an outer perimeter made of connected edges, vNest joins those edges in memory before identifying enclosed curves. Closed plot details stay with the same part instead of becoming separate nest entries, and notch marks are not used to join the boundary. The drawing geometry is unchanged.
- Cutting footprints retain concave boundaries when small joining gaps or protruding cutting details can be enclosed within eight document tolerances. Repairs affect temporary nesting geometry only, not the original curves. Larger unresolved defects retain the conservative fallback instead of allowing cutting geometry outside the collision footprint. Table metadata records this footprint behavior as nesting algorithm revision 4.
- Table labels reserve a stable minimum frame for `888.888 x 888.888` dimensions, expanding for long material/table names rather than resizing with usage. Opening placed tables for editing refreshes outdated text alignment, size and row placement together with the frame, with Undo/Redo. When a placed header needs more room, its frame and background extend to the right without shrinking the text or moving the material boundary, rulers, or parts. Renaming a placed table updates its drawing label, combined frame, group and persistent name together, with Undo/Redo. Current tables use amber frame feedback and other working tables green, distinct from part fills, including when several placed tables are edited together. Alt+arrow rotation also works while the parts list or manager background has focus; input fields retain their normal editing keys, and the viewport pivot stays hidden with manager focus.
- While editing placed tables, all part contents stay in the cached drawing path even when focus changes or no row is selected. Focus controls the temporary overlays, not part visibility; closing table editing returns the existing objects to native drawing.
- Selecting a placed table keeps its frames and contents visible while focus or loading highlights update. Outside vNest, frame-only selection keeps supported part objects in their original colors; native drag feedback and unsupported display types remain visible through Rhino's normal draw path.
- Selected and edited table headers keep their saved background color beneath the labels. The background uses the header boundary directly, and the labels are drawn in a final text pass. Normal placed-table drawing remains available during selection and loading; saved annotations and exports are unchanged.
- `SearchTime`: global refinement budget in seconds shared across the complete Nest action, independent of material; default `30`, range `0` through `3600`. Zero skips alternative-layout searches. Larger values allow more joint layout and pair searches. Initial packing and final validation/consolidation are additional; native polygon operations may overrun the soft budget. Cancellation is checked between operations. Remembered between runs, never stored with a material or table recipe.

Notes:

- Tables run horizontally, with Length along CPlane X and Width along CPlane Y. Rotation values remain relative to the original parts, so changing table orientation does not silently turn grain-locked parts.
- Pick Grain accepts any curve belonging to the part, regardless of layer; its tangent at the clicked point defines grain. Choose Draw to enter two snapped points instead. Drawn guides remain visible on originals and nested preview copies, without adding source document objects. Place adds the drawn guide on GRAIN to each part copy, replacing older grain markers in copies only; source geometry and selection remain unchanged. Resetting detected grain clears the drawn guide. Customized per-part settings are highlighted in the list and marked with a star, including after nesting; automatic placement coordinates/angles alone are not marked customized.
- Workers pack sampled cutting outlines, not label extents or bounding boxes. vNest independently checks returned poses, boundaries and clearance before accepting a layout. It prefers more placed parts, then less consumed material and fewer tables. Both searches are heuristic, not guarantees of optimality.
- Material consumption is the sum of occupied lengths plus two inches of allowance per used table, converted to document units. Under `vSettings` > `vNest`, set **Yardage decimals** (0 to 3) and **Round yardage up**. The default rounds up to the next tenth of a yard after summing. These preferences apply to the footer, material totals and table-label yardage, not dimensions or ruler readings. Empty tables and unused tails are excluded. Unknown/custom document units show n/a.
- Fine-tune a completed nest before Place: drag a preview part, edit Angle/X/Y, or hold Alt plus the primary mouse button to rotate it. Alt immediately shows fixed pivot cues; moving the mouse with Alt alone does not rotate. Alt+Shift rotation moves parts to the nearest permitted position when an obstacle would block the angle, returning toward the original pivot when space becomes available. Ctrl bypasses both part collisions and table boundaries during movement/rotation; Ctrl+arrow moves one document unit freely. Enabled grain/deviation rules still apply. Ordinary arrow keys move to first full-outline contact or a table edge, keeping the configured gap and checking the complete swept perimeter. Dragging stops at contact without sliding/reversing while the cursor remains outside. Ctrl+Z undoes a completed manual edit; Ctrl+Y or Ctrl+Shift+Z redoes it in the window or drawing. Each drag/rotation is one edit; changed inputs/settings or a new Nest clears local preview history. Empty-space drags still window-select; Ctrl-click on originals still removes membership. Manual placements remain fixed during the next Nest. Pick individual preview copies independently. Esc or right-click cancels an active gesture. Preview edits do not move the source originals.
- An arrow press can clear an existing overlap by moving to the first gap-valid position in that direction. It still stops at unrelated obstacles and table boundaries; if no clear position is reachable, the part stays in place.
- Drag a part row into a same-material table to move its existing copy or place an available unplaced copy, with live preview. Invalid drops cancel without changing the layout; completed drops use the manual-edit Undo history.
- Previews toggles source-colored thumbnails in the Part column and a larger image beside the selected-part controls. Rows grow while previews are enabled and return to compact height when disabled. Images include internal curves, labels and drawn grain. Already matched thumbnails appear immediately. New rows check for reusable images or generate small thumbnails during idle time, with visible rows first. The larger image is rendered on first selection and reused for unchanged parts. The preference is global display data, not material data; image dimensions and appearance are also available in vSettings.
- Place accepts valid partial results, leaving skipped and unplaced originals untouched. During a search it first stops cleanly, then places the accepted snapshot. Settings edited during that search remain marked not applied and do not prevent placing the result produced with the earlier settings.
- Preselecting table frames resolves and adds their original source parts automatically. New tables store persistent source-object/group references. Older tables use a unique label/outline-length/area match; ambiguous or deleted originals are reported rather than guessed.
- Use Edit Placed Tables, or begin dragging inside an existing placed part when there is no unplaced preview, to fine-tune already placed tables. Clicking a placed part while an unplaced preview exists uses normal part selection; it never switches editing modes or replaces the preview. The explicit Edit Placed Tables button temporarily switches to their physical copies; finishing table editing restores the original preview. Angle/X/Y, dragging, pivot rotation and arrow movement immediately replace the existing drawing geometry without duplicating objects or changing their IDs. Each completed edit is a Rhino undo record; local and native Undo/Redo stay synchronized. Table usage metadata and dimension/yardage labels refresh when edits finish. Closing keeps the immediate edits.
- In Tables, select one or more rows and use Nest Table(s) or Re-nest Selected Tables to pool their current parts by material and start a fresh combined nest. Parts can move between the selected same-material tables, and surplus frames are removed or additional frames created as needed. Different materials stay separate. If selected same-material tables have different recipes, choose **Settings from** in the lower pane and click **Use Settings** for each differing material group. **Cancel** stops preparation without replacing any tables. Fixed parts and individual overrides are respected. Stopping or failing without a complete replacement retains the previous layout; unselected tables retain their geometry and positions. Re-nest Each Table Separately keeps the former one-table-at-a-time behavior. Placed changes, table-count changes and labels participate in native Undo/Redo.
- Table settings reuse the main controls above the list, with the current scope identified above them. Selecting tables applies edits to all selected tables; working tables remain editable from Parts without a second settings panel or shifting the layout. Mixed numeric values show `<varies>` and a compact existing-value dropdown, and mixed checkboxes are indeterminate. Batch settings changes are one undo step and do not overwrite material presets. Table name, Material, Width, Length and Gap are editable in list cells; supported part settings are editable in the Parts cells too, with sortable columns. Placed-table settings persist on the frame when the drawing is saved. Choose Tables opens a checked list of placed tables; checking or unchecking changes the editing set without deleting tables. Nest on working tables pools their current parts by material as a fresh nest, releasing previous table-local positions and angles while retaining grain and rotation rules; selected Tables rows restrict the operation. Importing preselected tables defers original-source capture until table editing ends. Table frames remain thin. Part status identifies overlapping neighbors, insufficient gaps with actual/required distance, and which table edge is exceeded; touching table edges is allowed, and repaired-footprint padding alone does not trigger a boundary warning. Active good parts use yellow/blue when unflipped and fuchsia/violet when flipped, depending on viewport focus. Bad-part red/orange overrides these states. Fills preserve original curve colors.
- Ctrl-drag transfers preview or placed parts into another working table of the same material, including rigid multi-part selections; world position and cursor grab point are preserved and placed objects change parent table groups without duplication. Mouse-event modifiers drive transfer detection, and releasing Ctrl after transfer keeps the destination table. Ctrl still bypasses obstacles and table edges.
- Total and per-material yardage are available before Place: the Materials tab and total-yardage tooltip update with the preview, and completing Nest or pressing Stop prints an aligned material breakdown in command history for the retained layout.
- The Grain guide column shows Detected, Set, None or Source axis. Drag column headers to rearrange the Parts, Tables and Materials lists; sorting remains attached to the moved column. Blank-space clicks retain the list without starting Rhino's window picker; deliberate drags perform window/crossing selection and Ctrl-drags remove parts.
- Parts columns within the viewport render on opening vNest and after toggling thumbnails. Use the horizontal scrollbar to reach columns beyond the viewport.
- Finished part thumbnails and updated gap statuses are applied in batches to reduce Parts-list refreshes. An off-screen thumbnail appears when its row scrolls into view.
- Click column headers in the Parts, Tables or Materials list to sort ascending; click again for descending. Numeric fields sort numerically, and missing values remain last. Selection, edits, highlights and table identity survive sorting. Sorting is display-only and does not change packing input order.
- Oversized parts, conflicting fixed placements, or parts with no permitted rotation are skipped and highlighted only when active. Place creates only successfully nested parts; the status lists the skipped count. The automatic table safety limit is 128.
- Alt+Left/Up rotates active parts counterclockwise; Alt+Right/Down rotates clockwise. Free parts turn 45 degrees with swept collision checks; grain-constrained parts use a discrete 180-degree reversal only when their grain rules permit it. Rotate and horizontal/vertical mirror icons provide the same actions. Shift+Left/Right mirrors horizontally; Shift+Up/Down mirrors vertically, retaining readable annotation text. Mirrored copies show a screen-upright mirror watermark inside their actual outline, matching the Flipped column symbol. Their mint/fuchsia/violet fills distinguish unselected, focused and unfocused states at every zoom. Both Flipped checkboxes update preview or edited-table geometry immediately, support undo/redo and obey grain rules. These explicit values override collisions, like numeric pose edits. The preview-only mark and tint never change labels or exports. Alt+Shift+arrow recovers around obstacles at the final angle with a bounded search; Ctrl bypasses collisions and table limits, but not grain rules. A blocked or timed-out action leaves the layout unchanged. Each completed action supports hidden undo/redo. Plain arrows move to first contact, snapping view directions within 0.05 degrees of the table axes to avoid tangential sticking. Deliberately diagonal views retain diagonal movement. If an existing gap is too small and an arrow would reduce it further, that keypress instead backs the part up to the required gap when a safe reverse move fits.
- Ctrl+Shift+arrow jumps in that direction to first outline contact or the table edge, ignoring the configured part gap without crossing other parts or the table boundary. This does not change Gap or suppress clearance warnings. Ctrl+arrow retains its one-unit free-movement step. Use Ctrl-click on a mirror button to force mirroring past obstacles. Held arrow keys do not buffer repeated moves; releasing the arrow or changing its modifiers discards pending auto-repeat movement.
- Blocked mouse drags can align to an exact nearby part contact within two screen pixels, allowing a correctly oriented part to re-enter a zero-clearance slot after rotation or re-grabbing. Both the small alignment correction and the continued move use full-outline swept collision checks; this does not allow overlap or relax the configured Gap.
- New nesting layouts are preview-only until Place. Their original objects and groups are not changed. Existing-table edit mode instead updates placed copies immediately with Rhino undo. Nest copies preserve source layers and belong to individual part groups and their table group; table outlines use Reference.
- Table label tabs align with each material table's top-left corner in preview and placed output. The tab and material frame remain one closed outline; all four rows remain centered within the tab. Clear Nest removes the layout and its manual placement overrides while retaining the input parts and reusable settings; Remove Parts removes selected input rows. Manual placement angles belong to the nest copies, not their reusable source parts. The Angle reset updates the visible copy to its automatic grain-compatible reference and clears the manual-angle override. The close action reads Cancel when tables are previewed but not placed. Pick Grain, Auto Rotation and Reset Part are disabled without selected parts. Per-part Rotation is separate from Angle and Step; Step is available only for Custom rotation on unconstrained parts.
- New table names continue after the highest existing `tableN` name in the drawing, across command runs and saved-document sessions. Editing existing tables retains their names; custom names are not renumbered.
- Location attaches the top-left corner of the first label box to the cursor, with snapping, both for an existing nest and the empty-table preview. Enter keeps the preview position; Escape restores the previous location. Two stacked progress tracks retain the original combined status-bar height: the top shows the current stage and its percentage; the bottom shows total progress across materials, weighted by part-copy count. These are work percentages, not a time estimate. Part-list columns show effective material, angle, copies, grain mode/angle, obey-grain state, deviation, rotation mode/step, flipping and coordinates; scroll horizontally for the extra settings.
- Selecting a row in Materials highlights all of that material's preview tables. Customized part rows retain their amber tint only when unselected; selected rows use distinct active or inactive selection fills even when the window loses focus. Preview label glyph measurements are cached within the window, and diagnostics report part/pose counts and geometry timings separately for every material batch.
- Closing an unplaced nest asks whether to discard the preview; Cancel keeps the window, parts and preview intact. A normal Windows Rhino-close request asks before document teardown, so Cancel also keeps Rhino open. Committed shutdown/document-close cleanup does not show a second, uncancellable prompt or write to the closing document. Material drafts are retained automatically without a save/discard prompt. Place commits directly without close confirmation.
- Re-nesting unchanged parts and settings retains the previous accepted layout unless a new result places more parts, uses less total occupied material, or uses fewer tables at equal usage. Location and grain pickers restore vNest as Rhino's repeat-command target.
- Per-part custom settings are saved in the document: copies, inclusion, material, grain guide and overrides, rotation, flipping and fixed placement. Grouped parts use the part group's persistent identity; ungrouped parts use their boundary object. Moving a detail into another group does not carry conflicting settings onto that group. Drawn grain guides follow rigid movement of their part. Reset Part removes its saved customizations. Save the Rhino document to retain these settings after reopening; named material recipes are included as a fallback when the global preset is missing. Placed copies retain their material and rule overrides, with one copy and automatic placement rather than inheriting the source's entire copy count or old table coordinates.
- Properties+ can edit saved nesting settings, independent custom fields and display-only part names. Renaming leaves drawing labels and group names unchanged. An open nest reloads external edits; placed copies retain custom fields and display names, and failed placement removes newly created part records. Placed table borders record exact occupied length and nested-copy count for Properties+ table and material summaries.
- **Ortho lines** draws two dotted, table-aligned guides through the cursor inside the material area. The checkbox is off by default and shared between the vNest editor and Properties+; it does not change the grid, arrows, or exported geometry.
- **Usage lines** are independent, bright dotted guides at the farthest occupied length and width. They follow the temporary layout and are available on placed tables. On mixed tables, both guides and the reported occupied width ignore Overcut parts; on Overcut-only tables, those parts count. Reported roll length and yardage always include all parts. The guides are never exported.
- Outside vNest, vTools automatically draws rulers and tracks cursor coordinates for selected placed tables, including legacy frames. Properties+ controls ticks, stationary sizes, units, grid and cursor visibility through vTools' saved settings; the display does not depend on the panel remaining open. Existing Properties+ ruler preferences migrate once without overwriting saved vTools choices. In the default mode, deselection clears the rulers; an open vNest window uses its own rulers without duplication.
- In **Edit Placed Tables**, the Parts **Status** column automatically flags changes to tracked originals. Right-click selected parts and choose **Update from Original**, or right-click selected tables and choose **Update from Originals**. Verified updates keep the placed position, angle, and flip and are undoable. Updates that would cross a table edge, overlap another part, or violate the part gap leave the existing copy in place and show the reason. New placements record these links. Older placements, unavailable originals, and independently edited copies or changes that cannot be matched safely (such as adding or removing members) need re-nesting. Detection is automatic while editing tables; geometry is not replaced until you request it.
- Enable **All visible tables** in the Properties+ table controls, or search for **All Visible Tables** under vNest in vSettings (`selectedRulerAllVisibleTables`), to keep placed-table rulers visible without selecting the tables. It is off by default. This mode uses the same ruler and grid settings, skips off-screen tables and unreadable ticks, and shows cursor guides and coordinates only inside the hovered table. Nothing is added to the drawing or exported.
- Properties+ uses vNest's part discovery and material recipes when available. Original-part edits go to the same group or boundary record that vNest reads, without moving geometry or updating existing placed copies.
- vNest joins cutting-layer edges before using other curves to find the outline. A closed plot box inside the part remains a detail; omitting an interior mark from the selection does not lose an unambiguous group material assignment.
- During placed-table editing, click a table already in the list to focus it without changing or reloading the editing set. The viewport focus does not clear a multi-row selection in Tables. Clicking a table outside the list replaces the set; Shift-click adds that table instead. Ctrl-click a table frame, header, ruler or empty interior to remove it from the list. Clicking a working part retains normal selection, including Ctrl-click to deselect a part and Ctrl-drag for unrestricted movement. Removing the last table finishes editing. Changing the set leaves placed tables and their applied edits in the drawing.
- The cutting outline must be planar. Lifted or other off-plane detail curves are retained in their original geometry and moved with the part; they do not invalidate the whole list. Reference-layer decoration is not used as the cutting outline when a closed non-reference perimeter exists.
- The [Clipper2](https://github.com/AngusJohnson/Clipper2) polygon engine is embedded in the plug-in for geometry checks; no separate geometry DLL needs to be installed.

### vNotches flow

**External Vee** and **External Castle** point away from the sew curve while keeping their bases on the offset edge. They can be used in Add and Edit modes. PatternSmith imports preserve these external types and whether the station uses distance or percentage.

With nothing preselected, vNotches asks for source curves. Confirm selected curves to enter **Add** mode, press Enter with no curves to open **Edit**, or press Esc to cancel. A preselected notch opens Edit directly. Click an existing notch to replace the edit selection; Shift-click adds another matched set and Ctrl-click deselects it without deleting geometry. Matching original and nested notches are automatically included, together with their complete linked source curves. Stored provenance identifies newer nests; older copies require a unique source-inventory and geometry verification. Assigned source curves are highlighted separately. Edit loads the active notch's settings, including the value and prefix of its attached label. Picking an unlabeled notch unchecks **Label** and shows the next-label defaults. Picking alone changes no objects; changes to the fields apply to the selection immediately. Turn on **Apply Next** to reuse the current settings on each notch you pick; changes still apply immediately to the current selection. Click **Apply Next** again or press Esc to stop reusing those settings. **Edit / Add Mode** switches workflows; switching to Add with no source curves opens the curve picker. Multiple is disabled while editing. **Pairs** associates selected existing notches, **Select Matches** selects mates in the drawing, and **Unlink** separates the edited physical notch and its original/nested counterparts from the matched set.

In Edit mode, use **Associate source curves** to repair a notch manually. Pick the replacement curves or sections in the drawing and press Enter to load them into the curve list. Consecutive picks that meet are linked initially. Drag to reorder sequences, reverse rows, or change the links between rows. **Select** lets you replace the picks while reviewing. Press Enter again or click **Apply** to associate all listed rows with the active notch and its labels, without moving them. Separate groups stay separate, and an identical section from a matched notch is not listed twice. The command line confirms the save or explains why the draft could not be applied. Curves and sections may be linked across gaps; the notch stays on one verified run and prefers its existing run if it is still in the list. An ambiguous source is left unchanged. Esc or clicking the active Associate icon cancels the draft. The committed edit supports Undo/Redo.

Newly placed or reassociated notches retain the full ordered linked curve list, including sections that share a parent curve or lie on the other side of a gap. Edit shows these sections even when the selected notch can only move along one connected run. Older notches that only saved the active run can be updated with **Associate source curves**. With a notch active in Edit, press Delete to remove its matched notch strokes and their labels, including verified copies. Other stations and source curves stay intact. Undo and Redo restore or remove the set as one edit.

Once a notch has a verified source, its location is stored as distance or percentage along the assigned curve or linked run, not as a world-space point. Existing drawings retain their legacy recovery data until the notch is bound or updated; use **Associate source curves** if an old link cannot be verified.

In Add mode, click a linked row's checkbox to toggle its whole sequence. Ctrl-click the checkbox to skip or restore just that curve for Multiple placement. The curve stays linked and still counts toward spacing; preview and placement skip its notches and labels. Single-notch placement is unchanged.

When a notch preview is too small to read at the current zoom, a small outlined cyan dot marks its location in both single and Multiple previews. The dot disappears as you zoom in. **Placement Preview Marker Pixels** in vSettings controls its radius (default 2 screen pixels; 0 disables it). The setting takes effect the next time you run vNotches and does not change the placed geometry.

**Match Notch Endpoints** is available only in vSettings and is on by default. Single and Multiple placement skip notches and their labels at an open curve end unless the other included curves also reach an open end at that station. Interior notches still place, and a station beyond a shorter curve does not count as reaching its end. Joined interior corners, a single included curve, and label-only placement are unchanged. Turn the setting off to allow unmatched ends. Changes take effect the next time you run vNotches.

In Edit mode, check **Label** to add a label to the selected notch and its matches; uncheck it to remove their labels without removing the notch. Changes to label size, layer, side, and offsets apply without changing the label text or notch strokes. Press Enter or leave the field to commit typed label text. Adding a label to an unlabeled match set advances the shared suffix once; the selected notch still displays the value it received. Editing existing labels and adding prefix-only labels do not advance the sequence. Empty text and prefix or a size at or below document tolerance is rejected.

Drag an existing notch to move its matched set and release to place it. Clicking without dragging only selects. The cursor stays free for Rhino object snaps; Alt temporarily disables snapping. Notches slide along their assigned curves, with a thin dotted guide connecting the notch to the cursor. Double-click remains available for click-to-place movement. Distance or percentage relationships and attached labels are retained. Esc cancels without changing the drawing. The cursor may move arbitrarily far from the source; movement stops at the matched set's allowable ends instead of disappearing. Local Undo/Redo includes moves, property edits and pairing changes. Existing-notch **Highlight** is enabled by default in Edit mode, with small fixed screen-size cues when zoomed out; green identifies the active notch. Orange warns that a legacy or copied notch lacks reliable pairing data: no matching partners are guessed. Highlight colors and cue size are available in vSettings.

Placing at an existing notch's position on the same source curve updates its geometry and metadata instead of adding a duplicate. Matching is within document tolerance and respects the curve station. New partners join the existing matching set; joining existing sets preserves all partners. With labels enabled, the current value and prefix replace all labels in the resulting match, retaining existing partner-label positions and sizes. Undo/Redo restores the old output and matching data. Locked affected output prevents the edit rather than creating an overlapping replacement.

In **Add** mode, hold Ctrl and hover over a notch or text label to highlight the removal targets in red, then click to remove them. In **Edit** mode, Ctrl-click only deselects. Removing a notch removes its matched strokes and attached labels together. Removing a label removes the matching labels without removing the notches. The relationship survives saving and reopening the drawing. Older notches without a match ID remove their own component set and directly linked labels. Source curves, unrelated group members and duplicates carrying copied match metadata are not pulled into another notch's removal. Ctrl-click on empty space does not place a new notch. Local Undo/Redo restores or removes the whole matched set, and changing side/reverse does not recreate deliberately removed components.

Use Ctrl+Shift to select individual polycurve or polyline sections, including multiple sections from the same parent. Joins that turn by less than 1 degree are kept in the same selectable section by default. In vSettings, set **Section Kink Angle Degrees** to change that threshold, or set it to 0 to use Rhino's original segments. It takes effect the next time you run vNotches. The drawing curves are not split. Sections have independent row identities, Side, Reverse, and Both sides settings; touching selections can still link into a chain. The parent curve supplies group membership and source metadata. The Select button supports adding and removing sections as well as whole curves. Compact length columns align single-curve lengths with linked totals; each total spans and is centered across its linked rows. Individual linked-curve lengths and differences have separate aligned columns.

Numeric fields, label text, and layer selectors show an inline reset icon only when their value differs from the built-in default. The icon restores that field without covering the spinner or dropdown arrows.

Connected runs inside a linked sequence retain their junction kinks even when another linked curve is separated by a gap. A notch snapped to a kink uses the middle orientation of the two touching curves; gaps are never bridged for placement.

1. Select one or more open or closed curves (preselect supported; press Enter to confirm). If all selected curves form one connected end-to-end chain, they are automatically joined and treated as a single curve with kinks preserved at segment junctions. For grouped curves, the outermost containing boundary in the part group determines the notch side: an inner curve (typically PLOT) faces toward the outer boundary (typically CUT1), while a curve already on that boundary faces inward. Smaller usable part groups take priority over enclosing assembly groups. Without a usable group boundary, newly selected curves use the inward side when they are closed or form an unambiguous closed boundary with visible curves at the same elevation, including endpoint connections and intersections. Each linked source segment is evaluated in its own direction. Open or ambiguous boundaries retain the existing side; Side remains manually adjustable and is preserved during reordering, linking, and reselection in the current session. At the start/end boundary between disconnected linked curves, the physical curve under the cursor owns the placement. Preview, confirmation and later rebuilds retain that ownership without requiring a direction change.
1. A floating **Notches** panel opens. Click positions along the curve(s) to place notches.
1. Use the disclosure chevron in each group header to collapse or restore the Notch, Multiple, and Label settings.
1. Numeric controls and readouts display at most three decimal places without unnecessary trailing zeroes.
Options (Notch group):

    - The `Notch` header checkbox controls notch geometry output. Notch and Label can both be enabled, but the command keeps at least one enabled.
    - `Type`: five checkbox-sized vector buttons select `I`, `V`, open `\/`, flat-capped `U`, or upside-down `T`, in that order. The icons and active highlight update from the current Width and Length values.
    - `Layer`: target layer for notch geometry, using the same packed-ARGB swatches as vObjectPropertiesPlus.
    - `Length`, `Width`, and `Offset`: compact numeric steppers; width controls `V`, `\/`, and `U` arm separation and the `T` crossbar.
    - `External` makes V and Castle notches point outward. In Edit mode it flips selected V and Castle profiles and their matched copies in place, without moving the mouth endpoints or labels. Rhino always shows the full cut curve; set `NotchTrim` in DXF or PatternSmith export to trim output copies. Native PatternSmith inline notches import as editable profiles on an unbroken cut edge.
    - Created notch curves are named `NOTCH` and carry `notches.db.*` user-string attributes describing their source curve, placement, dimensions, side, label settings, and layers. The disconnected `\/` legs and branched `T` stem/crossbar are grouped component curves tracked as one notch.

Options (Label group):

    - The `Label` header checkbox controls label output. The remaining label settings stay editable whether output is enabled or not.
    - The adjacent text fields contain a fixed prefix on the left and the label value on the right. Both fit three wide letters plus their reset control; the value keeps that width while the prefix expands with the panel. Prefix text is remembered and is placed farther from the notch, keeping the value nearest on either label side. Trailing prefix whitespace stays between the prefix and value when their order reverses. Preview and output use the same layout. Existing placements keep their own prefix during side changes and Undo/Redo. The next-label icon scans existing document notch labels, including hidden and locked labels, and sets the value after the highest used label without incorporating the fixed prefix. When multiple numeric, alphabetic, or prefixed mixed value sequences exist, choose one from the icon's dropdown. Numeric padding is preserved and alphabetic values continue from `Z` to `AA`; unrelated document text is ignored.
    - If the drawing has no notch labels, the next-label icon restarts the current sequence at `1` or `A`, preserving the prefix and any zero padding. If the value is blank, it uses the configured default sequence.
    - Use the stacked arrows on the label value, or Up/Down while that field has focus, to step its numeric or alphabetic suffix. The prefix is unchanged. Existing leading zeros are kept, and Down stops at zero or `A`. Up from an empty field starts at the default value. Stepping changes the field without placing or editing notches.
    - A nonempty value automatically increments its trailing numeric or alphabetic suffix after each placement; there is no separate label Auto checkbox. An empty value creates a fixed prefix-only label without advancing, while both fields empty produce no label. Numeric values that read as a different number upside-down receive a trailing dot in previews and output; the dot does not affect numbering or next-unused scans.
    - `Side`: checked prefers labels toward the curve start; unchecked prefers away from it.
    - `Layer`: target layer for label text, using the same packed-ARGB swatches as vObjectPropertiesPlus.
    - `Size`: manual label text height. `Auto` computes height proportionally from notch geometry; the adjacent percentage stepper scales the auto-computed height. When `Auto` is checked the manual size field is disabled; when unchecked the percentage stepper is disabled.
    - `Offset X` / `Offset Y`: numeric steppers for label position relative to the notch point (along-curve and across-curve). Label `Side` remembers the direction relative to the curve start: checked prefers toward the start, unchecked away from it, regardless of automatic notch-side changes. Both-side labels use the same along-curve preference.

Options (Multiple group):

    - `Start offset` / `End offset`: numeric steppers for the distances from each curve's respective ends to the first and last notch.
    - `Auto`: uses curvature-aware spacing. Every enabled curve contributes to one shared curvature envelope, so turns occurring at different positions on different curves all add density at their corresponding stations. Curve kinks are preferred station candidates, use the middle kink orientation, and replace nearby regular stations. The adjacent unlabeled integer control sets sensitivity in fine whole-number steps: zero produces uniform maximum-distance spacing, while larger values make tangent changes reduce spacing more strongly. `Distance` becomes the maximum gap, and one sampled turn transition cannot create clustered duplicate stations. Existing notches placed in the current session exclude candidates within one local neighboring-station spacing, measured along each curve. If any enabled curve rejects a station for this proximity, that station is skipped on all enabled curves so matched notches remain paired. Unchecking Auto restores the Number or Distance mode that was selected before Auto and immediately recalculates the inactive companion value.
    - `Number`: numeric stepper for the total number of notches; minimum is 1. When `Number=1` a single notch is placed at the start offset position only.
    - `Distance`: editable numeric stepper with a `1.0` button increment. Changing `Number` evenly distributes the fixed start/end span. In regular Distance mode it is the minimum repeated spacing; in Auto mode it is the maximum allowed spacing. Absolute stations use the shortest enabled curve as their distance base while curvature contributions remain combined from every enabled curve.
    - `Add`: creates the previewed notch batch. Each proposed station is checked against existing notches and skipped only when occupied or too close, without stopping later stations. Number/Auto use a notch-width proximity check capped at half the local station spacing; Distance retains its requested minimum spacing. Its inset `Separate` checkbox applies Number, Distance, or Auto spacing independently to every physical segment in a linked sequence, then maps the expanded station count across companion curves. For example, `Number=3` on a linked pair creates three notches per segment and six on an accompanying single curve. With `Auto` and `Separate` both on, a linked curve that would otherwise be empty gets one interior notch where there is a valid matching station. Existing notches count toward coverage; excluded curves and stations blocked by offsets or clearance are not forced.
    - `Label each`, next to Add, is off by default. With Label enabled, turn it on to label the first added notch on each physical segment and its matches. Matching notches share a value; a companion curve may receive another label when its mate reaches a new segment. The value advances once per labeled station. When unchecked, only the first added station is labeled. This setting is also available in vSettings.

Options (Other panel controls):

    - `Percent`: display and place by relative curve position. When disabled, the control is highlighted if selected sequence lengths differ by more than 1/16 inch.
    - `Group`: group an ungrouped source curve with its notch and label outputs. Notches and labels always inherit every existing group of the source segment they land on, whether Group is enabled or not.
    - `Select`: return to individual-curve selection without selecting groups or ending the command. Its inset checkbox defaults unchecked: unchecked selection replaces the current curve set; checked selection keeps the current curves so others can be added or removed. The setting is saved immediately. Existing placed notches remain in the document. Replacement curves inherit Side by sequence, retained curves preserve their source-specific Side and oriented start, and explicitly clicking another end intentionally defines a new start.
    - Per-curve row — use the grip at the left to reorder the list. Dragging any linked row moves the whole sequence, including its length badge, before or after other sequences without moving drawing geometry. Use the link buttons to separate a row before moving it on its own. The grip highlights when the row or corresponding viewport curve is hovered; curve IDs are not displayed. Side and Reverse use compact borderless arrow controls. The smaller icon after Reverse toggles Both sides for that source curve, duplicating both notch geometry and label text; in a linked chain, the segment containing the placement point supplies this setting. The paired components share one placement for preview and undo. The command-line `BothSides` option toggles the curve under the cursor. Length badge columns size uniformly to their longest displayed value; single-curve lengths share the left-aligned linked-total column, and linked totals span only their own rows. The longest and shortest sequences also show transparent-background green `(+difference)` and red `(-difference)` superscripts after the applicable length.
    - Distance info: **From start**, **From end**, **From previous** show arc-length values rounded to three decimal places.
    - **Undo** / **Redo** buttons: step backward or forward through placements.

1. Created notch components are named `Notch`; created text objects are named `NotchLabel` and carry the same source, placement, geometry, layer, tangent, and label metadata as their matching notch, plus label and paired-notch identifiers.
1. Notch, label, multiple-placement, layer, Percent, and Group settings are saved in the Rhino document and override global settings when that document is reopened. Window and selection preferences remain global.
1. Press Enter to finish and keep all placed notches. Press Esc to cancel and remove them.

The floating panel adds scrollbars when resized below its content size.

Options persist to `vTools.config.json` under the `vNotches` section.

### vOffset flow

1. Select one source curve, or preselect it before starting the command.
1. Pick the offset side while previewing the final result.
1. The selected curve and settings are passed to Rhino's built-in [Offset](https://docs.mcneel.com/rhino/8/help/en-us/commands/offset.htm) command when the side is accepted.
1. After each completed offset, selection is cleared and `vOffset` starts again automatically.
1. Press Escape to exit the loop.
1. Press Enter to repeat `vOffset` for a new loop.

Options (available during source and side selection):

- `Distance`: fixed offset distance when `ThroughPoint=No`.
- `Loose`: passes Rhino's loose offset mode through to the final offset.
- `Corner`: selects `None`, `Sharp`, `Round`, `Smooth`, or `Chamfer` corner handling.
- `ThroughPoint`: uses the picked side point to determine offset distance instead of `Distance`.
- `Trim`: previews and commits the trimmed Rhino offset when enabled.
- `Tolerance`: calculation tolerance in model units.
- `BothSides`: previews and creates offsets on both sides of the source.
- `InCPlane`: offsets in the active CPlane when enabled; otherwise uses the curve plane.
- `Cap`: selects `None`, `Flat`, or `Round` end caps.
- `OutputLayer`: `Current` uses Rhino's current layer; `Input` uses the source curve layer.
- `Group`: `Auto` adds output only to existing source groups and leaves ungrouped sources ungrouped; `Yes` creates a separate group containing only that source and its outputs; `No` leaves grouping unchanged. With `DeleteSource=Yes`, a newly created group contains only the outputs.
- `AutoTrim`: checks each open source endpoint independently. When the endpoint touches another curve, the new offset is trimmed if it crosses that curve, left unchanged if already touching, or extended when it falls short.
- `DeleteSource`: `No` by default retains the original; `Yes` deletes it only after all offset curves are created successfully. Cancellation or failed output preserves the original, and undo restores it together with removing the offset.

The options retain native order so existing hotkeys remain stable. `Group`, `AutoTrim`, and the other command settings persist; group changes share the offset undo record.

### vObjectToCPlane flow

1. Select or preselect the objects to orient.
2. Pick the visible surface or polysurface face to put down. Only faces on the selected objects highlight and can be picked. The side you click faces down. Curved faces use the tangent plane at the pick point. Choose `ThreePoints` to define the plane and its X direction instead.
3. Move the shaded preview and click to place it. Rhino object snaps work during placement. The picked face point (or first of the three points) is the placement anchor.

Options:

- `Copy`: available at every step. Yes places copies without moving the originals; No moves the originals.

### vOrient2pt flow

Select whole objects or Ctrl+Shift-select joined-curve segments. Only selected segments are oriented; unselected runs remain at their original positions. With Copy enabled, only the selected segments are copied and the original joined curve is unchanged. Both orient commands retain contiguous runs and original object properties. When a whole group is oriented or copied, its members on off layers go with it without changing layer visibility. Locked and reference geometry remain protected.

1. Select objects to orient.
1. Pick source first point.
1. Pick target first point.
1. Pick source second point.
1. Pick target second point.

Options:

- `Copy`: creates an oriented copy when enabled; otherwise transforms the selected originals.

### vOrient3pt flow

Supports the same whole-object and joined-curve-segment selection as vOrient2pt, including segment-only copies.

1. Select objects to orient.
1. Pick source first point.
1. Pick target first point.
1. Pick source second point, or press Enter for 1-point orient (translation only).
1. Pick target second point, or press Enter to use source second point.
1. Pick source third point, or press Enter for 2-point orient.
1. Pick target third point, or press Enter to use source third point.

Options:

- `Copy`: creates an oriented copy when enabled; otherwise transforms the selected originals.

### vOutline flow

1. Select surfaces, polysurfaces, extrusions or meshes; preselection is supported. Press Enter to create native Silhouette curves from the active view.
2. `Parts=Yes` (default) creates one output group per source object, keeping its outer and inner silhouettes together. `Parts=No` groups all output together.
3. Group names use the source object's name when available, otherwise `Outline`. Existing group names receive a numbered suffix.
4. `Layer=Current` (default) uses the current layer; `Inherit` uses each source's layer. The layer picker also accepts a specific document layer. Sources are never modified.
5. `InternalEdges=No` (default) excludes interior edges; `Yes` requests them from native Silhouette. Options persist between runs.
6. `Flatten=Yes` projects the output onto the active construction plane. `Cleanup=Yes` simplifies curves and removes covered or partially overlapping segments at document tolerance. `Join=Yes` joins touching output curves within each source part. These three options default to `No`; processing runs in that order before grouping, without modifying sources.
7. Silhouettes are computed directly without native command chatter or rewriting command history. One progress prompt shows the completed source count, percentage and current source name; errors and the final result remain in history. Single output curves are left ungrouped, including when joining produces one curve.

### vOverlaps flow

Surface overlap searches in vOverlaps and vMatch skip disjoint face bounds and avoid projecting samples that cannot reach the other face. Area creation reuses each face's sample, plane and area data across pairs. The exact overlap tolerances and planar Boolean fallback are unchanged.

Curve overlap checks in vOverlaps, vCleanup, and export preparation batch coverage samples for lines, arcs, and polyline segments through the embedded Rhino C++ component. Exact intersections, tangent tests, and reported spans use the same rules. Splines, checks near the distance tolerance, and hosts without the native component use the RhinoCommon path.

The shared curve scan indexes candidates by bounds and prepares endpoint connections only when it finds an overlap. The curve-pair count reports pairs tested for overlap; tolerances, reported spans, and the choice of which curve to trim are unchanged.

Nest table frames, dividers and label decorations are excluded by the shared detector, including when it is called from cleanup, outline and export workflows. Part curves remain eligible.

1. Optionally preselect curves, surfaces, polysurfaces, or individual face subobjects; if none, press Enter at the prompt to scan all visible curves and Brep faces in the document.
1. Press Enter to run: covered, duplicate, and partially overlapping curves are selected, while only coincident edge intervals belonging to overlapping face pairs receive the shared cyan-and-black overlap highlight.

Options:

- `Tolerance`: proximity threshold used for overlap detection; the default is `0.001` model units.
- `OverlapSegments`: splits partial findings and selects only their exact overlapping pieces when enabled; the default is `Yes`. Disable it to select the chosen whole source curve instead.

Behavior:
- **Same-path duplicates**: both curves follow the same path and have the same length. The oldest (lowest runtime serial number) is kept unselected as the original; all others are selected.
- **Covered curves**: a shorter curve lies entirely on top of a longer one. The shorter (covered) curve is selected.
- **Partial curve overlaps**: curves share a length-bearing interval but neither fully covers the other. The source with fewer endpoints connected to other visible document curves is chosen, even when only the overlapping pair was selected for analysis; equal endpoint connectivity chooses the newer Rhino object. With `OverlapSegments=Yes`, that source is partitioned at the exact overlap boundaries and only the overlapping piece is selected or deleted; its original ID remains on the longest non-overlapping remainder, and all pieces retain the source attributes and groups.
- **Compound curves**: polycurve and polyline components are compared automatically; there is no separate detection mode to configure.
- Curve overlap checks require matching tangent directions and actual progress along the shared path. Angled V-notch tips and tiny fragments that merely touch a neighboring endpoint are not overlaps just because they lie within distance tolerance. Real duplicate notches and coincident legs remain detectable. The shared `OverlapDirectionToleranceDegrees` advanced default in vSettings is 0.5 degrees; cleanup and export cleanup use the same detector.
- **Overlapping faces**: planar trimmed regions are compared by shared area; coincident curved faces use bidirectional interior checks. Faces that only touch at an edge are ignored, and only edge intervals shared by detected face pairs are highlighted.

Option persists to `vTools.config.json` under `vOverlaps`.

### vPart flow

Interactive vPart returns to the current selection mode after each part. At the first prompt, switch **Select** from **Curves** (the default) to **Parts** to label existing grouped planar parts. Click any member of a part's group, such as a label or detail curve, to go straight to label confirmation without copying the part. This works even when **Label** is off, since that option controls newly created parts. The selection mode is remembered and available in vSettings. Press Enter with nothing selected or Esc to finish. In Curves mode, a single picked open edge can resolve its connected perimeter automatically; for ambiguous boundaries or dividers, select the curves explicitly. Confirming work on an existing part restores missing saved data from its boundary or contained subgroups before flattening them. It keeps the main part group, any shared groups and data already saved on the part.

New parts have their own Part Data, read by vNest and Properties+. If the source has saved material, reusable nesting settings, custom fields or a display-name override, the new part can inherit them without changing the source or retaining its table position, fixed state or manual placement angle. Without a source material, the new part uses Default. Where older records disagree on missing data, choose which source to keep. Undo and Redo include the saved data.

During label confirmation, the Rhino prompt shows the mouse shortcuts for moving, resizing and rotating the label. Delete skips a new label or removes the existing one. Enable **Grain** to place a movable grain guide after the label step, or after placing the part if **Label** is off. The option is remembered and uses the already detected perimeter.

While labeling an existing part, its visible geometry is outlined using the shared object highlight style (cyan by default). Text keeps its normal appearance, and the highlight clears when you return to part selection or exit.

Preselect an existing grouped planar part to label it in place instead of collecting and copying it. The current primary label is offered for editing, or the remembered text if no label exists. When several notes share a layer with part curves, they are left alone: vPart looks for a marked primary label or a clear candidate on a dedicated label layer, and adds a new label when none is clear. Reinforcement, notch, length and matching seam labels are excluded. Confirmation does not change the part geometry, existing layer colors, material or custom data; Esc leaves the part unchanged. The existing label retains its placement and styling until edited and is hidden only in the preview to avoid duplicates. Preselected ungrouped output containing a named PartLabel is also recognized.

Enable **Label** to enter a remembered label after placing the part. Spaces are accepted. **LabelLayer** (Reference by default) and **LabelSize** (1 model unit) persist between runs. New labels start at the center of the part's area, or at a nearby interior point if that center falls outside the outline. Use **Center** to recenter an existing label. Drag from anywhere in the viewport to move the label, hold Alt and move to rotate, or hold Shift and move vertically to resize in whole model units. Releasing a drag keeps the preview active; Enter or a separate click confirms. **Text** edits the wording without resetting placement, rotation, or size. **LabelLayer** changes only the label's layer. Esc skips only the label, retaining the placed part. Group=Yes includes the label in the part group.

Set **LabelValue** to choose the current value for the next part. **AdvanceLabel** is off by default. Turn it on to advance the numeric or alphabetic suffix after successfully labeling an unlabeled part (for example, `PORT 009` to `PORT 010`, or `Z` to `AA`). Skipping or removing a label, canceling, or editing an existing label does not consume the next value. The value and toggle are also available in vSettings, independent of vNotches.

During confirmation, click editable text in the part to make it the label. Its wording is offered for editing, and it keeps its position, size, rotation, and layer until changed. Confirming reuses the picked object rather than adding another label. Protected annotations such as notch and reinforcement labels are not candidates.

1. Select the outer perimeter curves or individual polycurve segments (preselect or postselect; a single closed curve is also valid). Distinct selected segments from the same parent curve are kept separately; unselected segments inside the Part retain their original layer.
1. When a selected perimeter contains selected open dividing curves, click the perimeter on the side to keep. The perimeter may be a closed curve or assembled from separate curves or selected segments. The part is the region between the divider curves and that clicked outer section; the outer section away from the click is trimmed from the copy. Interior divider ends that stop short can extend to the selected perimeter. Without an explicit perimeter-side pick, the largest-boundary behavior is retained.
1. The command joins the selected curves into a closed loop.  If endpoints do not quite meet (gaps ≤ 200× model tolerance), straight-line bridge segments are inserted automatically.
1. All visible objects inside the closed perimeter are collected automatically (excluding the selected perimeter curves). Curves that cross the perimeter are split; only the inside segments are kept. With `Cleanup=Yes`, eligible straight interior lines on the generated perimeter's effective layer are omitted unless they are named or metadata-tagged notch geometry. Non-curve objects (text, dots, points, etc.) are included whole when their representative point falls inside.
1. A full DynamicDraw preview of the Part (perimeter + inside objects) follows the cursor. The perimeter uses its selected output-layer color; interior objects use their original layer colors. Changing Rhino's current layer during placement changes the perimeter destination without changing the previewed geometry or rerunning cleanup on that layer. Choosing the command's `Layer` option explicitly rebuilds the cleanup preview.
1. Pick the placement point to commit.  The Part is added as new objects at that location; originals are not deleted.
1. Press Esc to cancel without adding anything.

Options (available during both curve selection and placement):

- `Group`: when `Yes` (the default for new settings), all output objects are placed into a single Rhino group and their Part Data belongs to that group. When `No`, the geometry stays ungrouped and the data belongs to the boundary. Existing saved preferences are retained.
- `JoinPerimeter`: when `Yes`, perimeter segments are joined into a single curve instead of being kept as individual segments.
- `Cleanup`: when `Yes`, omits eligible straight interior pieces only when they are on the generated perimeter's effective layer. In `Layer=*Source*` mode, Cleanup runs only when the perimeter uses one source layer; with multiple source layers it is skipped and reported during placement. Notch geometry and curves on unrelated layers are preserved.
- `Layer`: chooses the output layer for perimeter segments and gap bridges. `*Current*` follows Rhino's current layer for that command session; `*Source*` preserves each split perimeter segment's source layer, while joined output and bridges use the first actual boundary source layer. In scripted input, `.` selects `*Current*`, and `Source` or `*Source*` selects source layers.

### vPartSplit flow

1. Select one or more curve-based planar parts and their details. Preselected parts start the split preview immediately; without preselection, select parts and press Enter. The outer boundary can be one closed curve or several connected curves; text, dimensions, dots, and points can accompany the selected curves. Each selected part is split independently.
1. Review the split proposals. Orange lines on the originals show nominal cuts without seam allowance. Where a finished PLOT/seam boundary exists, split endpoints follow that boundary, including its corners, rather than the outer allowance edge. Copies retain the original allowances and receive the configured allowance along each new split. Drag the middle of a cut to slide it. Click either endpoint, move the cursor to preview the cut pivoting around its opposite end, then click the destination with object snapping. Hold Shift to align the cut to the nearest construction-plane axis while keeping the opposite end fixed. Esc cancels the endpoint move and restores its previous preview; invalid destinations stay active and show a red cue. Ctrl-click an orange split to remove it. Moving, adding or deleting splits may leave oversized pieces without rejecting the edit. At final placement, pieces that still exceed Width require confirmation: CreateAnyway creates the preview as shown; BackToSplits (the default) or Esc returns to editing without creating objects or advancing labels. Crossing or otherwise invalid split geometry remains blocked. Neighboring regions update incrementally while unchanged part previews and internal curves remain cached. Use AddSplit and click inside a source part to insert an automatically aligned cross-cut; each resulting piece becomes a separate grouped output part. The complete option set remains available during review, AddSplit, endpoint destination and final placement; changing an option during an endpoint move cancels that temporary move before applying the setting.
1. Press Enter to place the ghosted copies. Width, Seam, SeamType, Notches, Label, StartLabel, Mode, Layout, Distance, Direction, AddSplit and Auto remain available during placement. Click to place, or press Enter to accept the displayed location. Esc cancels without changing the original parts or advancing labels.

Options:

- `Width`: material width in document units, default `60`. Automatic planning fits the complete cutting outline, including allowance at every common seam, across this width. Oversized manual results require confirmation before creation.
- `Seam`: distance from a piece's sew line to its own cut edge, default `0.5` document units. Zero adds no allowance. Width must exceed the total overlap.
- `SeamType`: `Regular` (default) sews on the original split and extends each cut edge by the full Seam. `Overlap` extends each cut edge by half Seam and places each sew line on the other piece's cut edge. With Seam=`0.5`, the total overlap is `1.0` for Regular and `0.5` for Overlap. Changing SeamType keeps existing cut positions. The choice is saved separately for vPartSplit and vShade and is available in vSettings.
- `Notches`: `Yes` by default, independently of Label. Adds paired straight slit (I) notches at vNotches' saved start/end clearances, regardless of its selected notch type. If the clear span exceeds 40 inches, adds at least one intermediate pair and enough equal intervals to keep long-seam spacing between 20 and 48 inches. These distances are converted to document units; very short seams whose clearances meet receive one central pair. Regular uses the split's Seam allowance as before. Overlap measures the stations along the original split and starts each slit directly on its own cut edge with no extra offset. Notches=No retains one midpoint label pair per seam when Label=Yes. The threshold and spacing limits are available in vSettings.
- `Label`: `No` by default; `Yes` labels the first matching notch pair per split within the seam allowance on both mating parts, plus matching labels on both sides of the retained original's Reference split. Uses the shared vNotches layout, sequence value, size, layer and label offsets, without inheriting the vNotches label prefix. Corresponding labels face opposite ways and use the same reversible-number display markers. With zero Seam, labels sit inside the finished edge. The shared sequence advances once per labeled split only after complete placement succeeds; previews, cancellation and failed output consume no labels. Labels and notches store vNotches match-set metadata and actual committed curve references, so matched removal and label updates recognize the corresponding copies and source references. Changes refresh an open vNotches panel, and seam labels participate in its next-unused-label scan.
- `StartLabel`: enter the first seam label at any selection, adjustment or placement prompt. Updates the shared vNotches next-label value; the preview starts at that text and advances once per physical matching position when auto-advance is enabled.
- `Mode`: automatic planning searches cut positions in both fit-box directions. With Auto=MinimumSplits, it tries fewer fitting pieces before accepting more. It refines maximal fitting intervals continuously from both ends, so useful cuts are not restricted to grid stations. For MinimumSplits, `Even` then balances physical lengths; `MaxWidth` favors efficient fitted material use and the requested filling direction. In MinimumMaterial, fabric length takes precedence over these cut-spacing preferences. Every candidate includes seam allowance and is checked using its fitted orientation, not its unrotated cut-frame height. Local side-tangent cross-cuts remain the fallback when a fitted strip plan cannot preserve the source boundary. Cut positions and angles can be edited independently; crossing cuts and incomplete coverage are rejected without changing the last valid preview.
- `Layout`: `Original` preserves each source part's alignment and spreads its pieces perpendicular to their cut lines; `Horizontal` uses vFitBox's shared planar minimum-area search on each actual cutting outline, constrained by material Width. The widest fitting box side goes across the material, and copies advance side by side along CPlane X with the specified Distance clearance. Fitted rotations are cached and reused by preview and output; dragging retains the previous fitting direction for fast previews, then refines changed pieces after release. Multiple source families are placed separately in the batch layout.
- `Distance`: clear distance between neighboring final cut edges in document units; default `1`. The same distance applies to both layout modes. Original layout checks actual cut outlines for corner-ending splits and increases their separation when band spacing would leave an overlap or insufficient clearance. Changing Layout or Distance retains manually adjusted cuts.
- `AddSplit`: click inside a source part to add an automatic cross-cut following its local sides. The preview shows the candidate line before confirmation. Existing cuts are retained; duplicate or crossing cuts are rejected, while oversized results remain editable and require confirmation at final placement. Each new piece includes its seam allowance, sew line and optional paired labels, and is grouped separately. Drag the new line or click its endpoint and destination to adjust it.
- `FollowCurves`: off by default. Toggle it on in split review or placement and pick two opposite side curves in the active part's plane. Click a side of a joined outline to use its nearest segment. The part replans immediately, and subsequent Auto runs use the same guides. Both guides stay highlighted and the command prompt shows `Planning guided splits...` until the fit finishes. Each cut gets its own angle from the local guide tangents: square to parallel sides and as even as possible on tapered or curved sides. Drag the line to slide it, or pick an endpoint and snap to a destination on the finished or outer cutting edge. The cut passes through that snap while its angle and opposite end adjust to the guides; a free pick projects to the finished edge. Shift Ortho applies only with FollowCurves off. With SyncSplits on, confirming a move keeps the chosen cut and, if needed, moves, adds or removes other guided cuts to fit Width. If no guided layout fits, the prior preview stays; the planner does not substitute parallel cuts. The guides apply only to that part for the current run; toggle off to replan without them or toggle off and on to pick different guides.
- `Auto`: choose `MinimumSplits` (default) to use the fewest cuts, or `MinimumMaterial` to shorten the fitted roll length, including seam allowances and Distance between pieces. Equal lengths favor fewer splits. Choosing a goal reuses each part's current plan when its settings and cuts are unchanged. Changes to the goal, planning settings, or manually edited cuts trigger a new plan for the affected parts. Independent fits run in parallel with the same accuracy checks. Set `Fit Workers` to `1` in vSettings advanced defaults to use serial fitting.
- `Direction`: In MaxWidth mode, `Start` and `End` fill from the chosen end, `Inward` favors outer bands, and `Outward` fills from the center and leaves a remainder at both ends when they fit without adding parts. Even mode still prioritizes balanced lengths. Part chooses which selected source Direction controls; Auto retains each source's direction. Side-by-side copies and part numbering follow the chosen order without mirroring; Original layout retains the parts' original relative alignment.

Automatic fits, including `vShade` Split, log one timing summary per searched direction in `vTools.log`. It records elapsed time, clipping and fitting work, and separates candidate panel construction from clipping details such as notches, labels, and reference curves. Details are built only after a candidate passes the area and width checks, and must still succeed before the layout is previewed. Clipping and fitting work can overlap across workers, so those totals can exceed elapsed time. MinimumMaterial reuses the exact measurements of candidate strips it already clipped while checking width, without changing the final geometry checks.

Notes:

- Source split-line previews reach the original outer cut perimeter. When moving an endpoint, dragging a corner-ending cut, or dragging with SyncSplits on, the guide follows the cursor and the copied pieces update after confirmation. At a dart tip or another near-tangent contact, the split keeps the picked sew line. Its allowance follows the offset split to the first outer-edge crossing, without cutting through a separate lobe, when that preserves both pieces. Curved boundaries remain curved, and interior curve details are clipped to each piece's cutting outline rather than being closed artificially or dropped from the allowance.
- Split endpoints have visible screen-sized handles and an independent picking radius. Endpoint hits take priority over line bodies, and the opposite end is chosen from that screen hit rather than an unrelated object snap. Destination picking keeps object snaps but disables native Ortho, Tab direction locking and Ctrl elevator constraints; the endpoint follows the clicked position on the finished boundary. Final confirmation uses that exact boundary point rather than a nearby cached preview position. Handle size and pick radii are available in vSettings.
- Before placement, Ctrl+Z undoes a confirmed split move, and Ctrl+Y or Ctrl+Shift+Z redoes it. These shortcuts do not appear in the command options. If SyncSplits adjusted neighboring cuts, they are restored together. Canceled and unchanged moves do not enter history. Replanning or adding/removing cuts clears movement history for that part only.
- `SyncSplits`: when enabled, the moved split stays at the chosen position. Other splits are moved, added or removed as needed to keep every piece within Width, including allowance. The last valid layout stays visible if that position cannot be made to fit. When disabled, moving a split does not change the others.
- Originals are retained. Each output part has its own group and preserves source detail layers. Its cutting perimeter uses the original outer-boundary layer. Each new PLOT sew line extends to the copy's outer cutting perimeter. The Reference lines on the originals reach their outer cut perimeter and are grouped with their source parts.
- Each split piece links its cutting perimeter to its own retained finished edges and new sew lines, not to the original part. Existing per-edge allowances are carried forward when the complete finished boundary can be matched; otherwise the exact drawn perimeter is kept without an editable width profile. Separate allowances retained intact in a piece keep their own links. This also applies to vShade Split.
- `TrimFinishedLines` is on by default and also available in vSettings. It divides original finished curves, including joined seam curves, at their intersections with the split. The copies do not repeat those curves in the new allowance. Turn it off to keep the previous trimming behavior.
- In vSettings, `vPartSplit > Extend New Sew Lines To Cut` is on by default. Turn it off to stop new sew lines where they meet the original finished edge. This works independently of Trim Finished Lines. Regular and Overlap keep their respective sew-line positions. Neither option changes the cut outline, notches, or source reference lines. Both also apply to vShade Split.
- Grouped annotations, dots and points are retained once, with the containing or nearest split piece, including labels positioned outside the source outline. In vSettings, `vPartSplit > Trim To Sew Line` defaults to None (other details stop at the cut edge). All trims other inner curves to the new sew line, except notches. With Trim Finished Lines off, Seam trims the original seam perimeter to the new sew line and All applies to it as well.
- Split copies inherit reusable vNest settings, including material, copies, cutting side, rotation rules and grain direction. They start without the source part's pin or table position.
- Width, Seam, Label, Mode, Layout, Distance, and the last selected Direction are remembered in the shared configuration. Label style and sequence use the existing vNotches global/document settings. `AutoFitStations` in vSettings controls the initial fitted-width search resolution (default 16, range 4-64). `AutoFitRefinementPasses` limits continuous position refinement per piece and direction (default 20, range 1-40), stopping sooner at document tolerance. Higher values inspect more cut positions at additional planning cost. This bounded search is not a guarantee of a globally minimal part count. The underlying clipping utilities are also used by [vShade](#vshade-flow).

### vPerpendicularTo flow

1. Pick **curve A** — the curve to rotate.
1. Pick **curve B** — the reference curve (not moved).

Behavior:

- The nearest endpoint pair between A and B is found automatically.
- Curve A is rotated about its near endpoint in the active CPlane by the angle needed to make it perpendicular to B's tangent at B's near endpoint.
- Of the two possible perpendicular directions, the one requiring the smaller rotation is chosen.

### vPointAlongCurve flow

Places one point on an open or closed 3D curve at an arc-length distance from a picked starting position.

1. Select a curve, or preselect one before starting.
1. Pick the starting position on that curve. Object snapping is available.
1. Move the cursor toward the desired direction. A live point preview follows the chosen side; click to place it. Snapping remains available when choosing direction.

Options (available at every stage):

- `Distance`: non-negative distance along the curve in document units. Type a number directly at any prompt, or use the option. Zero places the point at the starting position. The value persists in `vTools.config.json`.
- `Project`: what to do beyond an open curve's ends. `Skip` (default) omits out-of-range points; `End` uses the endpoint and displays the actual distance in the preview and command output; `Straight` continues the end tangent; `Smooth` follows a smooth curve extension at the requested arc length. This option also persists and is available at every stage.

Notes:

- Direction always chooses the valid distance point closest to the cursor in the active viewport, whether snapped or not. On a closed curve, distances can wrap around the seam.
- With `Project=Skip`, the other direction is used if only one side has enough length. If neither direction fits, reduce Distance or change Project. Other Project modes never modify the source curve; only the point is created.
- The point uses the current layer and inherits the source curve's groups.
- Macro example: `! _vPointAlongCurve _Distance 5 _Pause _Pause _Pause`. A direct initial number can replace `_Distance 5`.

### vPointNormalToSurface flow

1. Select a target surface or polysurface face.
1. Pick points in space.
1. A point is placed on the closest evaluated surface location (normal evaluation point), with live preview from picked point to on-surface point.
1. Press Enter to finish.

### vPrint flow

1. Run `vPrint` to open a separate taskbar preview. It follows the current selection in the drawing: select or deselect parts normally, and clear the selection to empty the sheet. Running `vPrint` again in the same drawing brings the preview forward. Parts keep their orientation and scale relative to one another. Parts in World XY keep their top-view directions regardless of the active construction plane; other parallel parts use one shared orientation.
1. The preview stays centered above the settings and print buttons as the window resizes. Roll the mouse wheel over the preview to zoom toward the cursor. Hold the middle mouse button and drag to pan when zoomed in, or double-click with the left button to fit the sheet again. These controls don't change the printed sheet. The window remembers its size and position and stays on a visible screen if the monitor layout changes. Turn off **Notch labels** to hide the notch numbers and leaders on screen and in print without changing the layout. Part names and titles remain visible; notch labels start on when a new window opens.
1. **Seam gap** targets a small opening between nearby straight mating edges (0.22 inches on paper by default). Parts shift slightly in the print layout only, without introducing overlaps. Set it to zero to keep their exact original arrangement. **Label gap X** and **Label gap Y** (both 0.06 inches by default) affect only label spacing. **Sideways if needed** is on by default and rotates individual labels only when horizontal text does not fit in the available space. No drawing objects are moved or added.
1. A notch label still prints when its mate isn't selected or its match is ambiguous. Repeated fragments of the same caption within one printed leader width on a part count as one station before matching. Identical captions at the same location on the sheet print once, even across different parts. Distinct identifiers and separate notch locations are retained. For a verified pair, vPrint first tries a single number in the gap without leaders. If the two notches need pointers, it tries one horizontal number with two short leaders before repeating the number. It tries the inside of a neighboring part at tight seams and the midpoint of wider gaps (up to 1.12 inches between notches on paper). If neither narrow strip can hold a label, it checks nearby openings using the actual 7 pt letter shapes. It tries horizontal text on either side before turning it sideways. Close corners can separate two numbers along their own edges. At the bottom of the sheet, a horizontal label near a lower corner can use the space below its part, with a short leader. Leaders do not cross one another and avoid running along outlines. A last-resort dashed leader may cross an outline but still cannot cross a leader. If no noncrossing route or readable inline position is available, the status bar names the unplaced label. Explicit notch links take priority over the printed text, and ambiguous or unmatched numbers are not paired by proximity. Selected `vTitle` text keeps its original line breaks and is centered as a block inside its frame.
1. The **Page Setup** controls below the preview let you choose a printer, one of its supported paper sizes, the orientation, and four margins in inches. **Auto** is the default: it uses the orientation that fits the current selection at the largest scale within the printable area. Once the selection bounds are known, the correctly oriented sheet appears while the layout is prepared. An activity bar beside the status reports when the preview is being prepared, without estimating a percentage. Choose **Portrait** or **Landscape** to override Auto. The preview updates in place and uses US Letter when no printer is available.
1. **Print** sends one copy of the displayed sheet through Rhino's print engine without opening another print window. The preview closes automatically when Rhino accepts the job. If printing fails, it stays open and shows the error in the status bar so you can retry. Rhino removes the temporary layout and vector artwork after submission. Native printing requires an editable document; the source parts aren't changed. A virtual printer may still require its own file destination.
1. The preview and color print use black for part outlines, the original Rhino display colors for interior curves on the `Plot` layer, dark navy for other details and titles, red for notch labels and blue for leaders and their dots. Seam labels start at 11 pt and can shrink to 7 pt to fit missing labels, share a number or avoid leaders. If a label still cannot fit, vPrint can shift it along its own edge or try repositioning a nearby caption. It keeps the change only if both labels still fit and no leaders cross. Turning off **Sideways if needed** keeps the sheet scale and font size; existing horizontal labels stay put unless they need to make room for another label. Multiword labels can wrap near the paper margin. Larger paper provides more space on especially crowded sheets. The command never splits the layout across sheets.

For separate labels, vPrint searches closely along the outside of each exposed edge before placing a label inside. A clear outside label stays outside even when its mate must go inside.

Curves, Rhino text and point marks print from parts with closed planar outlines. Cut boundaries print bold. Grain guides and identified sew lines that follow the cut perimeter are omitted; interior plot details stay visible. Other annotation types are reported if omitted. This is a scaled assembly print, not a full-size cutting template.

When copied parts still carry older object IDs, vPrint can recover a complete mate pair from its distinct saved notch members without editing the drawing. It does not mix originals with copies or choose among ambiguous duplicate members. If the preview cannot place some labels, the status bar reports the count and lists up to four identifiers.

### vProjectToSurface flow

The preview reuses projections and display bounds for unchanged selected objects. Point projection skips targets only when their bounds put them beyond the current best result, including its tie allowance. Curve pulls still consider every selected face.

1. Select one or more target surfaces or polysurfaces.
1. Select curves and point objects to project; the projected result previews while the selection changes.
1. Projected point objects and curve pieces are created on the target and selected; curve pieces use the current layer and source objects are left unchanged.

Behavior:
- Curves are pulled to every selected brep face by closest-point projection.
- Portions of a curve that do not touch the trimmed target face are skipped, so curves longer than the surface produce only the projected touching spans.
- `Split=Yes` (default) keeps projected curves separate at each target face, including faces within the same polysurface. Touching pieces on an individual face can still join. Set `Split=No` to join touching pieces across faces.
- Split is available while selecting targets or sources. The preview updates when it changes, and the choice is remembered. You can also change the setting in `vSettings`. Point projections are unchanged.

### vPointTrace flow

1. Click the source curve near the end you want to treat as the start.
1. Click the destination curve near the end you want to treat as the start.
1. Source and destination curves are highlighted but left unselected.
1. Pick points constrained to the source curve; a corresponding point is added on the destination at the same arc-length fraction.
1. A green dot previews the destination point while moving along the source.
1. Press Enter to finish.

### vRectangle flow

1. The command starts directly at bottom-left placement using the stored width and height. If curves are preselected, their total length replaces the width automatically.
1. Type `width x height` during placement to update both dimensions in model units. Use `x` as the size separator. Decimals, fractions, and mixed fractions work, for example `12.5x6`, `3/4x1/2`, or `10-1/2x4+3/4`. Quote entries with spaces, such as `"10 1/2 x 4 3/4"`.
1. Enter one, two, or three construction-plane coordinates to place the corner directly; a single value is treated as `(value, 0, 0)`.
1. Pick the bottom-left corner. Press Enter to reuse the previous bottom-right position.
1. Live preview shows the rectangle and optional dimension label while moving the cursor.

Options:

- `Width`: changes the current rectangle width while picking the corner.
- `Height`: changes the current rectangle height while picking the corner.
- `Layer`: places the rectangle on the selected layer; `*Current*`, `.` or `*` follows Rhino's current layer.
- `Label`: adds a centered `width x height` annotation on the `Reference` layer, formatted with the document's fractional or decimal settings, fitted inside the rectangle with 10% padding on every side, and grouped with the rectangle.

### vReGroup flow

1. Preselect or select objects in any combination of groups and sub-groups.
1. Existing part data is captured before memberships change. If several parts have different data, choose which part's material, nesting settings, custom fields and display name the combined part should keep; Cancel leaves the drawing unchanged.
1. The chosen part group is reused when all its members are included. Otherwise an exact existing group is reused or a new group is created, and the chosen data is transferred to its persistent identity. Other selected memberships are flattened and groups left empty are deleted. Groups and data outside the selection remain untouched.

### vScallop flow

1. Select a line, or press Enter to pick two points.
1. Pick side point to define bulge direction.
Options:

    - `Size`: scallop bulge distance.
    - `Free`: when `Yes`, bulge is measured from midpoint to picked side point; when `No`, uses fixed `Size`.
    - `DeleteOriginal`: when selecting an existing line input, remove that original line after creating the scallop arc.

### vSelGroup flow

1. Run `vSelGroup`, including during another command without a leading `!`.
1. Hover an object to highlight its innermost group, without selecting its parent or sibling groups. Standalone groups can also be picked.
1. Click to apply the selection immediately and continue picking groups. Mode stays active between clicks. An empty click leaves selection unchanged and continues picking.
1. Press Enter or Esc to finish and return to the previous command. Selections already applied are retained; exiting before a valid pick leaves selection unchanged.

Options:

- `Mode=Select`: replace the current selection with the clicked group (default).
- `Mode=Add`: add the clicked group without clearing other selections. Shift-click also adds.
- `Mode=Deselect`: remove only the clicked group's members from selection. Ctrl-click also removes.
- Hidden and locked members remain untouched. Group memberships and geometry are never changed.

### vSelSame flow

1. Run `vSelSame` with or without preselection. Preselected objects supply reference values; Pick Reference changes the reference objects without losing edited filters. Properties+ offers the same command through its SelSame icon when vTools is available.
1. Check relevant geometry, layer, object name, display color, individual attributes, part name, vNest settings and custom fields. Add Filter offers supported properties even when they are absent from the reference, plus arbitrary Attribute User Text, Geometry User Text and Part Custom Field keys.
1. Tolerance controls absolute dimension matching in model units and refreshes the preview immediately. It initially follows document absolute tolerance, remembers custom values, and resets to the default with its inline reset icon. Zero permits only numerical roundoff. Counts, IDs, text and angular comparisons keep their own matching rules.
1. Each value field offers a checklist with Select All and Clear. Edit Values or the row's ellipsis button lets you add, remove or type values; custom-field keys are editable too. The minus button removes a condition. These changes edit search filters only, never object data.
1. Checked criteria combine in a single live preview. Pan and zoom remain available in the Rhino viewport while the filter window is open. Unchanged criteria must match the same reference object; explicitly edited criteria match any of their enabled values independently of the old reference. Unchecked and hovered rows do not affect highlighting.
1. Select replaces the selection with visible, unlocked matches. Add to Selection retains existing selections. Cancel leaves the selection unchanged.

Part names use saved display-name overrides or drawing labels, preferring Reference-layer labels and excluding notch labels and table decorations. A group with one unambiguous part label remains identifiable even when its outline is segmented or slightly nonplanar. Part name remains available for typed input without a recognized reference; missing names do not match it. Group membership and derived names are cached per command run without rebuilding Boolean part regions for each candidate. Matching does not modify geometry, groups, labels, or saved part settings.

### vSeam flow

Direct curve picks skip the drawing-wide search. Picking inside a part or dragging a selection box builds the search on demand and reuses the projected group bounds until the view changes. The next pick uses the updated drawing after edits or undo. Box selections redraw once after the batch is applied.

In **Part** mode, a positive allowance keeps identified zero-width edges on a mixed-width part at zero. To add width to one of those edges, choose **Edge** instead. On older grouped copies with a missing seam root or identical stale cap/chamfer tags, vSeam looks for one open PLOT chain ending on the closed CUT1 perimeter. The shorter connecting run of one or more CUT1 curves stays at zero allowance. Only straight end caps are trimmed; inset PLOT details and whole-edge notch positions are preserved. If all the old cuts were incorrectly tagged as corners, linked notches follow the new cut using their actual contact with the old one.

If a previous rebuild left slit notches behind on an exploded copy, reapply the desired **Seam** in **Part** mode. vSeam can recover them and their linked labels when all the sew curves share one missing original, every edge has a slit at the same recorded old offset, and the current uniform cut is on the same side at each station. An isolated interior mark is not enough to trigger this recovery.

Properties+ can pause seam discovery between allowance owners on large selections. No setting is required; edits still resolve the current drawing links before applying.

Seam validation measures each allowance section's bounds once before checking section pairs. Exact intersection checks, corner handling, and History behavior are unchanged.

For an open planar curve or a single end-connected chain, click the side for the allowance, use **FlipSide**, or press Enter to accept the preview. Closed boundaries still offset outward.

Resizing an existing allowance checks for notches linked to both the cut edge and the finished curves that own the seam. It matches an offset notch at its original sew-line station even when the new cut is split into different curves. The label keeps its along-curve and perpendicular offsets; resizing does not center or regenerate the text. Stale copies on other parts and notches actually on the sew line stay in place. The association and distance/percent mode are kept. If the new cut cannot be matched safely, the previous allowance is kept. This applies to width changes, not to removing an allowance.

Choose **Edit**, or start vSeam with linked curves preselected. Select one or more finished or allowance curves and press Enter. Change **Seam**, **Chamfer**, **ChamferAngle**, **Layer**, or **FlipSide**, leaving other settings alone. **Scope=Selected** changes widths on the picked edges; use **Scope=Part** for the entire boundary. **Detach** leaves the allowance in the drawing without following the source, **Reattach** rebuilds it from the saved source, and **Remove** deletes the allowance without deleting its finished curve. The **Seam** section in Properties+ uses the same actions and can also enable an allowance on selected planar curves.

Linked allowances follow source edits on completion. Curves added or moved to a seam source's endpoint join the allowance when they form a single unbranched boundary. New sections inherit the adjacent width, and sections with saved widths keep their own. When linked curves move apart, each connected piece keeps its own allowance. **Split**, **vSplit**, and **vSplitAtCorners** transfer linked allowances to the retained sections so they can move independently. **Join** and **vJoin** with **Copy=No** reconnect linked allowances to joined source curves and recalculate them where needed. For Rhino's native Split and Join, select the sew curves as inputs. The vTools commands leave generated allowances out of the geometry edit when the corresponding sew curves are edited too, and update both in the same undo step. **Copy=Yes** leaves the original links intact without linking the joined copies back to the original allowances. A failed rebuild keeps the last valid allowance and reports the conflict.

When Rhino's **Join** combines sew curves from the same allowance without changing their path, the existing cut curves stay in place and are relinked to the joined boundary. Linked notches and labels retain their stations on their original sections of the joined curve. Rhino **Copy** and Gumball copies made by translating or rotating a complete part retain independent allowance and notch links. Copy the sew curves and their outputs together; missing or ambiguous members are not linked back to the original part. For an older translated copy with broken seam links, select the copy before running vSeam, or select it in Edit mode. vSeam restores the seam links when all source and allowance curves can be matched to the unchanged original. The repair does not move either part. When applying a seam edit to a grouped part, vSeam ignores cut curves from other groups. On a copy that still has a valid saved profile, it can replace short linked remnants and unlinked generated cut curves in the same group when their allowance matches that profile. This does not apply to ordinary Rhino clipboard copies.

Hovering a part or edge previews its complete proposed cutting geometry in the output layer color, including caps, joins and chamfers. Box selection previews every affected part/edge. Only the exact allowances being replaced by the current preview are temporarily hidden. Suppression and the replacement preview update together during rapid hover changes. Moving to another part restores the previous display, and clicking clears the preview before updating the document. You can still click an allowance at its original location while its replacement is previewed. A click commits the cached preview for the clicked target rather than recalculating a different result. Saved allowance assignments keep that same boundary even when the source group contains multiple closed regions. Option changes refresh the preview at the current pointer location. Preselection keeps its immediate-apply behavior. Temporary boundary joining uses 2.1 times document absolute tolerance, matching Rhino's default curve joining, without modifying source curves or relaxing offset accuracy. Unmatched endpoints beyond that joining tolerance are marked red when hovering an incomplete boundary.

Suspected finished-boundary crossings are checked again at tighter precision so close dart sides can meet at their tip without being treated as crossing. A confirmed crossing or overlap still blocks the edit, and red markers show where it occurs.

In Edge mode, connected sections with a turn below **Kink Angle Degrees** in vSettings form one selectable edge, including at joins between separate source curves. The default is 1 degree; setting it to 0 keeps source junctions independently selectable. The source curves are not joined or changed by previewing an edge. The threshold and other vSeam advanced settings take effect when vSeam next runs.

1. Set **Seam** (0.5 model units by default), **Type=Part/Edge**, **Layer** (CUT1 by default), **Chamfer=Yes/No**, and **ChamferAngle** (70 degrees by default) while choosing parts. Part and Edge remember separate seam sizes; switching Type restores its last size. A number can be typed directly, including zero. **Part/P** and **Edge/E** are hidden typed shortcuts for Type and work in macros without opening its list.
2. In Part mode, click anywhere inside the finished outline, including empty space or a label, or click a boundary curve. In Edge mode, click the desired section between kinks; only that edge is highlighted. Drag a box to apply the seam to multiple parts or edges: left-to-right selects enclosed geometry, while right-to-left also selects geometry crossing the box. Text and marked label outlines are not independent boundaries. A boundary can be one closed curve or multiple open curves touching at their ends. Detection prefers grouped PLOT curves and previously converted zero-seam edges; if those alone do not close, it includes end-connected source curves from other layers or the explicit preselection, without adding disconnected comparison offsets. Nearby source and seam curves do not open an object-choice popup. Each click or box selection applies immediately, and the command stays ready for another selection.
3. For positive Seam, finished geometry is retained. Isolated ends are capped perpendicular to the finished edge. Neighbor allowances meet by trimming their exact curves and extending ends along tangent lines, avoiding curled smooth extrapolations, with a perpendicular step for tangent-continuous edges using different allowances. Convex corners whose interior angle is at or below **ChamferAngle** are chamfered at the seam distance from the original finished corner; larger angles are left unchamfered, and unequal seams use the larger distance. The angle setting persists between runs.
   When an acute dart's allowance cannot be built, the cutting envelope bridges its mouth with one straight line between the adjacent side offsets. Darts that offset normally retain their allowance shape. The original PLOT dart stays intact, and saved per-edge allowances still include both dart flanks for later rebuilding.
4. **Seam=0** converts the original finished curve to the cutting layer without adding a coincident duplicate. An individual joined-curve section is detached first, leaving the exact remainder on its original layer. Converted edges remain identifiable as part of the finished boundary; assigning a positive seam later returns them to their original finished layer. Zero also supports a standalone planar open curve.
5. Output remains grouped with its source part. Subsequent edits replace existing allowances rather than adding duplicates, including source-object replacements that retain seam metadata. A stale geometry profile does not discard the part's allowance ownership. Edge mode can recover a uniform saved allowance after section lengths/counts change, without first rebuilding in Part mode; ambiguous mixed profiles and manually edited envelopes still require Part mode rather than guessing. Ambiguous copies sharing a group are rejected instead of replacing another part's seam. Invalid results and failed source conversions restore the prior geometry. While the command remains active, Ctrl+Z undoes one successful click and Ctrl+Y or Ctrl+Shift+Z redoes it, restoring source splits, layers, allowance geometry, groups and metadata together. A new successful click clears the local redo history. Enter or Esc at selection ends the command; normal Rhino Undo then applies to the command as a whole.

### vSettings flow

1. Run `vSettings`, choose a command or shared service, and search by setting name or description. Use uppercase **AND** to require both terms (`ruler AND color`) or **OR** to match either (`facing OR reinforcement`). AND takes precedence over OR. Use quotes to match a literal phrase, including words such as `"AND"`. The selected command and **Modified only** filter still apply.
2. **Command options** edits existing command preferences, including values omitted from command prompts. **Advanced defaults** exposes registered factory values for behavior, appearance, timing, sampling and tolerances. Setting tooltips put each explained state or choice on its own line, show the built-in default, and indicate when a change takes effect on the next command run or after restarting Rhino. Internal identifiers and platform message codes are not editable.
3. Edit values directly in the list. Hex color fields show an editable code and a clickable color swatch, and their built-in defaults have read-only swatches. RGB-only settings keep six digits; opacity-aware settings keep eight. For layer settings, select an existing layer with the picker or type a custom name or full path. Editing a layer setting does not create a layer in the drawing. Structured options use a JSON editor. Customized commands and options have an asterisk and yellow highlighting; unsaved edits are orange, while selected rows retain selection colors.
4. Use **Reset Value**, the reset overlay or **Reset Command** to restore built-in values. Apply saves changes without closing; Cancel/close offers to save or discard pending edits.
5. Open **Settings** at the bottom for **Import** or **Export**. Apply pending changes before exporting them. Import reads an exported JSON file or a `vTools.config.json` file, validates settings this version knows, and stages them for review. Settings absent from the file and unrecognized keys are left alone. Click **Apply** to save the import.
6. vSettings remembers the search, modified-only filter, mode, sort order, selected command and setting, and scroll positions. The search field shows a clear icon whenever it contains text, including immediately after restoring a saved search. Clearing it keeps the selected command and **Modified only** filter. This editor state stays with Rhino's user settings and is not part of the exported profile.

Most saved options take effect the next time the command reads them. vSeam, vGroup, and vSettings advanced settings take effect on next use, as does the vNotches section kink threshold. History-monitor timing and its Enabled setting take effect on Apply. Advanced values held by other startup-only monitors or cached fields still require a restart; Apply reports when changed settings need one. Existing document-local overrides and material/part settings take precedence where those commands support them. Imported settings do not alter the drawing. Profile changes are written to the loaded DLL's `vTools.config.json`, preserving unrelated options and rejecting conflicting concurrent edits.

Under **Advanced defaults**, select **vSettings** and enable **Feet and inches** to show decimal feet as whole feet and decimal inches in vTools distance readouts and labels, for example `123' 4.567`. It is off by default. vNest table dimensions, table ruler readouts (including Properties+), and PatternSmith material usage have a separate production format: inches round up to 1/16 inch, feet to the next whole inch in mixed notation, and yards round up to a tenth by default. Rhino table labels and the individual PatternSmith 10 and 11 export targets use compact raised numerators and lowered denominators in regular fonts. The shared target uses plain fractions such as `36 1/16` because its built-in stroke font lacks compact glyphs. Metric table dimensions retain their numeric formats. Placed table headers refresh when opened for editing. Rounding affects the displayed text only; rulers, editable inputs, layout, and cutting geometry use the original measurements.

Synced material records and PatternSmith mapping records are not listed or edited by vSettings, including its Import and Export. The library stays in `vMaterialManager`, and layer and material mappings stay in the PatternSmith export dialog. Dropdowns for assigning a material still offer the synced presets.

### vSetPt flow

1. Select open curves to align. Preselected curves seed the editable selection; add or remove curves before pressing Enter. Each curve keeps the end nearest the cursor when that curve is selected, even if its other end is nearer the eventual common target; deselecting and reselecting the curve captures a new end. Any preselected edit-point or control-point grip also seeds its owning curve and overrides endpoint detection for that curve. Closed curves are ignored.
1. With preview enabled, thin cyan temporary curves show each preselected grip, or otherwise the endpoint nearest to the viewport cursor, moving to a common target that follows the cursor at the selected points' view depth. Edit-point previews rebuild the curve through the target; control-point previews move the selected CV directly.
1. Grips are enabled and the identified points are selected automatically. After a successful [SetPt](https://docs.mcneel.com/rhino/8/help/en-us/commands/setpt.htm), including when the points are already at the chosen coordinate, the exact endpoints, edit points, or control points used remain visible and selected so Rhino displays the gumball. Cancelling placement restores the geometry while keeping those points visible and selected.
1. Pick the target location with `XSet=Yes YSet=Yes ZSet=Yes Alignment=World Copy=No` initially. With `Preview=All` and `Copy=No`, the original curves update when the placement changes, and Rhino replays their recorded history so dependent surfaces show their resulting shape in their document colors. Updates are throttled outside the mouse callback, without adding a delay after each rebuild. The preview is rolled back before Rhino's native [SetPt](https://docs.mcneel.com/rhino/8/help/en-us/commands/setpt.htm) commits the exact picked coordinate; Enter without a point or Escape cancels placement and restores the original curves and their history results. `Preview=Curves` uses temporary curve previews without editing originals or rebuilding history. Copy mode also uses temporary curve previews. Curves that are themselves history children, or sessions with history updates or undo recording disabled, also use temporary curve previews to avoid breaking history before confirmation or showing results that would not update after the final commit.
1. During live history preview, display-only cached curves and surface outlines remain at the original positions for reference. Routine native history-update, meshing, and preview-undo messages are removed; warnings and errors remain visible.
1. A committed move, including its history results, is one native Undo/Redo step; preview updates do not remain as separate undo steps. Press Enter to repeat `vSetPt`.

Options:

- `Preview`: `Off` hides previews; `Curves` shows temporary cyan curve previews without updating history surfaces; `All` (default) also previews supported history results during final placement. Available during selection and placement. The setting persists; an older enabled setting becomes `All`.
- `XSet`, `YSet`, `ZSet`: choose which coordinates align to the picked location. Disabled coordinates retain their original values. All three start enabled on each run.
- `Alignment`: `World` (initial value) or the active viewport's `CPlane` coordinate system.
- `Copy`: `No` (initial value) edits originals; `Yes` copies the edited curves using native SetPt.

### vShade flow

1. Select the first open curve near the end that forms the intended corner.
1. Select a different open curve near its corresponding corner end. The shade is placed immediately. The chosen curves remain highlighted without becoming selected.
1. Continue selecting curve pairs for additional corners in any order. Selecting an already placed corner recalculates that corner in place using the current options, retaining its label and position in the shade. Press Enter at the first-curve prompt when finished. Preselect an existing shade result before running `vShade` to continue that shade.

Options:

- `Offset`: sets the signed distance from the tangent-defined corner to the center of the perpendicular line. Positive offsets go toward the shade interior, including at reflex corners; negative offsets go in the opposite direction. When the selected source curves form a closed outline, that outline determines inward even along curved sides. Enter a number directly at either curve prompt to change it. Zero places the line at the corner and omits the bisector.
- `Chamfer`: sets the total perpendicular cap width, centered on the bisector endpoint. Zero omits the perpendicular line. Existing saved `Length` values are read as `Chamfer` until changed.
- `Reinforcement`: sets the radius of an arc centered at each perpendicular midpoint and ending on its two incident perimeter connections. Defaults to `6`; zero disables these arcs. An arc is omitted until both connections exist or when the radius lies beyond either one.
- `CreateReinf`: `No` by default; `Yes` creates a detached closed reinforcement part for each valid corner arc. Its outline follows the current finished boundary, including custom edited sides, without cut allowance, and uses `CutLayer`. Copies its corner label, groups each part separately, and moves it outward until its minimum clearance from the outer cut outline is 2 inches converted to document units. With no cut outline, clearance is measured from the finished boundary. Changing this option updates only detached reinforcement parts; it does not rebuild the shade or replace custom sides. Detached parts are excluded from shade splitting.
- In vSettings, `vShade > Shade Material` defaults to the Paper preset, and `Reinforcement Material` defaults to Pink. Choose a vNest material preset or None. Split shade pieces inherit the main shade's assignment. When tuning existing parts, saved assignments are preserved.
- `Label`: sets the next reinforcement label; Enter at its text prompt disables labels. A nonempty numeric or alphabetic suffix advances after each placed corner (for example, `1` to `2` or `A` to `B`). The next value is stored in the document and starts at `1` in each new document. Labels are 0.5 model units high, centered between a reinforcement arc and its perpendicular line, with the perpendicular line as the text's bottom direction. Numeric labels that could read as a different number upside-down receive a trailing orientation dot (for example, `6.` and `9.`). A corner without a valid reinforcement arc has no visible label.
- `LabelPrefix`: literal text prepended to new corner labels; empty by default and Enter clears it. The prefix is saved separately from the incrementing Label value, so prefix `A` and Label `1` produce `A1`, `A2`, and so on. Existing corners retain their labels and prefixes when edited or continued. An empty Label still disables labels even when a prefix is set.
- `Connect`: when `Yes`, rebuilds non-crossing perimeter connections among all placed corners, regardless of selection order. Ends belonging to the same source curve are matched first; remaining free ends are paired by proximity. With three or more corners, it closes the loop when valid connections exist, without requiring the first and last picks to share a source curve.
- `Join`: when `Yes`, joins connected perpendicular caps and perimeter lines into curves; `No` keeps each segment separate. Bisectors and reinforcement arcs remain separate.
- `FinishedLayer`: chooses the layer for perpendicular, connection, reinforcement-arc, label and joined-boundary geometry; `*Current*`, `.` or `*` follows Rhino's current layer. Shown immediately before `CutLayer`. Previous `Layer` settings are read automatically. Changing the current layer in Rhino's Layers panel also moves the finished shade output already placed during the active command. Bisectors always use `Reference`; cut outlines and detached reinforcement outlines keep their separate `CutLayer`.
- `UseCurve`: `Yes` by default; retains each shared nonlinear source side at its exact original position and shape, trimming it only at the corner-cap intersections and extending the caps to meet it. Only CutOffset offsets that finished side. Straight source lines still follow Scallop/ScallopSize; explicit ScallopTune choices also override UseCurve. `No`, or a connection without a shared curved source, uses the generated Scallop setting. The choice is remembered when continuing a shade.
- `Scallop`: when `Yes`, generates an arc bulging toward the shade interior for either offset sign; `No` generates straight connectors. Applies to sides without a source-curve profile or when UseCurve is off.
- `ScallopSize`: sets each arc's midpoint bulge distance. Enter an absolute model-unit value such as `4` or a percentage of that connector's endpoint span such as `5%` (the default). It must be positive; a size that makes scallops cross each other or a chamfer cap is rejected without replacing the existing result.
- `CutOffset`: offsets each closed shade perimeter outward by this non-negative model-unit distance. Zero (the default) omits the cut outline; open intermediate perimeters do not produce one.
- `CutLayer`: sets the layer for the outward cut outline. Defaults to `CUT1`, which is created only when a cut outline is produced and the layer does not exist.
- `ScallopTune`: set `ScallopSize` in the tune prompt, or type a value such as `12%` directly, then click perimeter sides to apply that size individually. `0` makes a clicked side a straight line; a positive model-unit value or percentage makes it an arc. Press Enter to return to corner selection. Individual choices are retained when the shade is continued later, even when `Join` combines the connectors into one boundary object. If source curves were joined later, vShade can recover a side that still has the original corner endpoints. If the side is ambiguous, vShade reports it without replacing the outline.
- Tuning the original shade leaves copied shades and parts untouched. Detached reinforcement outlines and labels update at their current position and rotation, including pieces that have been moved away from the shade.
- `OffsetTune`: set `Offset` in the tune prompt, then click a corner's bisector or perpendicular cap to move only that corner to the specified offset. The connected boundary, reinforcement, and cut outline update with it. Press Enter to return to corner selection.
- `Split`: appears once a closed cut or shade boundary exists. Opens the same split review and placement workflow as [vPartSplit](#vpartsplit-flow), with vShade's saved SplitWidth (default 63 model units) and SplitSeamType (default Overlap). Split copies use the same cut planning, finished boundaries, seam allowances, notches and labels. Accepting placement finishes vShade; canceling returns to corner selection. The original shade stays in place. One native undo removes the split copies and their Reference cuts; the next undo reverses the original shade edits.

The clicked curve ends and their tangent extensions define the corner in the active CPlane. The command creates one shade from all placed corners. Ctrl+Z and Ctrl+Y step through placed corners and tune edits while the command remains active; neither appears as a command option. Connections that would cross existing perimeter lines are omitted. Main shade output except bisectors belongs to one shade group; detached reinforcement parts have their own groups. When the command finishes, the result includes the [vFitBox](#vfitbox-flow) size of the outer cut curve, or the closed shade perimeter when there is no cut curve. An open boundary has no outside fit-box size. Created objects carry `vShade.*` identification metadata; detached parts are named `ShadeReinforcementPart`. If both Offset and Chamfer are zero, no geometry is created.

### vSmooth flow

1. Select the target curve. Preselected connected curves seed the target and neighbour preview immediately; each remains individually toggleable.
1. Connected candidate curves are pickable. Click one to select it as the neighbour for that end — the start-end neighbour highlights **orange**, the end-end neighbour highlights **green**.
1. Click a selected neighbour again to deselect it. Click the target curve to clear all neighbour selections and start over.
Options:

    - `StrengthStart` / `StrengthEnd`: independent handle-length scale per end. 0 = near-degenerate handle (very tight turn at the endpoint), 1 = rotate the existing handle to the G1 direction (default), >1 = lengthen the handle for a more extended blend.
    - `Copy`: when `Yes`, a new curve is created and the original is kept; when `No` (default) the original is replaced in-place.
    - `Join`: when `Yes`, the smoothed curve and its connected neighbours are joined into a single polycurve; the separate originals are deleted.
    - `SmoothAll`: when `No` (default), only the target curve changes. When `Yes`, the tangent correction is shared between the target and each selected neighbour so the transition is spread across both curves.
    - Direct input accepts `start`, `start,end`, or `,end` to change only `StrengthStart`, both strengths, or only `StrengthEnd` respectively.

1. Press Enter to commit. If the input curve belongs to a group the output curve inherits that group.

### vShow flow

1. Run `vShow` while another command is active or from the normal command prompt.
1. Choose one of up to twenty most-recent active set options, enter any set name directly, or press Enter to show every named hidden set while leaving ordinary unnamed hidden objects untouched. Named sets created by Rhino's [Hide](https://docs.mcneel.com/rhino/8/help/en-us/commands/hide.htm) command are polled into the same persistent list.
1. Matching active set members are shown directly, their completed set membership is cleared, and the interrupted command remains active with its prior selection restored.
1. The [vIsolate](#visolate-flow) toolbar passes A-E directly as set-name input when a named isolate button is right-clicked.

### vSlice flow

1. Select or preselect curves, surfaces, polysurfaces, extrusions or meshes.
2. Pick a visible planar surface or face, or choose `ThreePoints`. Only visible faces whose plane can split the selection highlight and accept a click. The selected face can be far away, or a face on the object being sliced.
3. Objects that do not split are left unchanged.

Options:

- `Copy`: available at every step. Yes keeps the originals and adds the split pieces; No replaces the split originals.

### vSplit flow

1. Select curves to split.
1. Click near selected curves to add real warm-yellow circular point-object split markers; point picking is constrained to the chosen curves.
1. Existing split markers are snap points; hover one to preview it as a cool-blue X, then click to remove it. Both marker states use a black halo and the configured pink outline so they remain visible over similarly colored curves.
1. Press Enter to apply splitting and replace the original curves with split pieces.
1. When splitting can break History, affected objects are shaded orange with a dark magenta outline while a native-style `Rhino N History Warning` with `OK/Cancel` appears before any source curves are replaced. `Cancel` leaves the original geometry unchanged and restores temporary command state. The warning follows Rhino's shared setting and includes affected History records on source curves and dependent children. Operations delegated to native Rhino commands continue to use Rhino's own warning.
Options:

    - `Points`: choose `Default`, `CP`, `EditPoints`, or `Hidden` while choosing split points. `Default` leaves the original point visibility untouched on start and restores each selected curve's original hidden/CP/edit-point state when switched back.

### vSplitAtCorners flow

1. Select curves to split.
1. Auto-detected corners appear as orange dots; click any to toggle it off (gray = excluded).
1. Click anywhere along a selected curve to add a manual split point (cyan X); click an existing cyan X to remove it.
1. Press Enter to apply splitting. If a curve that will actually be split is a History result or source, confirm the highlighted History warning before any pieces are added or originals are removed. Cancel leaves the whole batch unchanged.
Options:

    - `Angle`: minimum detected corner angle in degrees.
    - `MinLength`: minimum resulting segment length to keep.
    - `ClearManual`: remove all manually added split points.
    - `ClearAll`: restore all removed auto-corners and remove all manual points.

### vSweep2 flow

1. Pick the rails and sections in Rhino's native `Sweep2`. Rail highlighting, ChainEdges, Add Slash, and the native preview colors and options remain unchanged.
1. In the English Windows **Sweep 2 Rail Options** dialog, **Flip** sits between **OK** and **Cancel** in the same size as the other footer buttons. It accepts the sweep and reverses the committed normal without changing the native preview. **OK** accepts the normal as shown by default; enable `DefaultFlipNormal` in `vSettings` to reverse plain OK as well. **Cancel** leaves no new surface. If the native dialog cannot be recognized or has no room for the full-size button, the command leaves it unchanged.
1. Flip keeps the same object and its original rails and sections. With Rhino **Update Children** enabled, edits to the inputs rebuild the reversed surface. vTools temporarily enables History recording and restores the previous setting afterward. Newly flipped sweeps do not have a hidden parent or a duplicate. Older drawings that use the previous hidden parent still replay; keep that parent for those drawings.

For curve-based sweeps, use `! _vFilterExec _Layer "Surface" #_vSweep2 Curve`. Existing `Sweep2` aliases are unchanged. Run `vSweep2` directly when you need surface edges rather than the alias's curve-only filter.

**Rhino 8 and 9:** The in-place Flip component is included in the vTools DLL for each host. No additional Rhino plug-in is installed. Flip requires one open, local result with all original History inputs and no downstream History dependents. If the flip cannot be verified, it keeps the native sweep without creating a copy. Plain OK still uses Rhino's normal direction by default.

Use [vDir](#vdir-flow) to flip an existing sweep, or [vSweep2Migrate](#vsweep2migrate-flow) to update a drawing created with the separate SDK plug-in.

### vSweep2Migrate flow

1. Run `vSweep2Migrate` in Rhino 8 or 9 and select any sweeps previously flipped in place by the separate `vSweep2Sdk` plug-in.
1. The command preserves the surface direction, object ID, and original History inputs. It tests replay through vTools before accepting each transfer. Save the drawing after verifying that rail edits still update the surface. The old SDK plug-in is not needed for migrated sweeps.
1. Migration never runs on file open. Drawings with unmigrated results still refer to the old plug-in until you migrate and save them. Results with missing inputs, multiple outputs, or downstream History are not migrated. This command does not modify the older hidden-parent sweeps created by vTools.

### vTangent flow

1. Pick **S1** — click near the end of the subject curve you want aligned to D1.
1. Pick **D1** — the required driver curve; the tangent at the click point is used.
1. Pick **S2** — click the other end of the same subject curve (for a second alignment).
1. Pick **D2** — an optional second driver curve; press Enter to skip.

Behavior:

- With D1 only: the subject curve is translated and rotated rigidly so the S1-end tangent matches the D1 tangent at the pick point.
- With D1 and D2: an additional twist about the D1 tangent axis is applied to minimize the angular error between the S2-end tangent and D2 (or its reverse, whichever needs less rotation).
- The subject curve shape is not changed — only its position and orientation.

### vTextAligned flow

1. Click a curve to lock orientation base, or click existing text to edit/reposition it.
1. Pick placement point near locked curve.
Options:

    - `Text`: sets content for newly created text and active text edits.
    - `Height`: text height.
    - `Offset`: signed side offset from the curve to the true text bounds, including rotated and styled annotation bounds.
    - `Rotate`: rotates text orientation by 90 degrees each use.
    - `BothSides`: previews and creates a mirrored text pair with both visible text bounds centered at the same curve position and offset equally from the curve.
    - `AutoIncrement=Yes`: advances newly placed labels using the notch-label rules, including numbers, letters and mixed suffixes (`9` to `10`, `Z` to `AA`, `A009` to `A010`). Defaults to `No`. BothSides uses one value for the pair and advances once; moving existing text or cancelling a placement does not consume a value. The option and next value persist between runs.
    - Newly created text inherits every group membership from the locked curve; local redo preserves those groups.

Auto-incremented numeric labels use the same trailing-dot convention as vNotches, vShade corner/seam labels and vUnrollSrf part labels: `6` displays as `6.`, `9` as `9.`, and `68` as `68.`. Only `0`, `6`, `8`, and `9` are considered rotatable; numbers containing `1`, such as `16` and `18`, stay plain. Multi-digit numbers never start with zero, so `60` and `90` need no dot: their upside-down readings have a leading zero. Numbers unchanged by a half-turn, such as `69`, and labels with non-rotatable characters, such as `A6`, are also left unchanged. The marker affects preview/output text and its measured bounds, not the stored sequence value; `6.` still advances to `7`.

### vTextFlip flow

1. Select ordinary text, dimensions, leaders, or other annotation objects.
Options:

- `Flip`: mirrors selected text through its object-local frame. Dimension lines and leader arrows remain fixed, including custom text positions and leader-side alignment.
- `Rotate`: rotates selected text by 90 degrees without moving dimension or leader lines.
- `Clear`: clears the editable annotation selection.

### vTitle flow

1. Move the cursor — existing vTitle objects highlight when the cursor enters their bounding box.
1. **Click existing title** → enter edit mode (loads its text, size, and settings; the object group is highlighted).
1. **Click empty space** → place a new title at the cursor position.
Options:

    - `Text`: title string.
    - `Size`: final model-space text height; document annotation scaling does not change it.
    - `Padding`: percentage of text height added as padding on each side of the bounding box. Editing the title text object's `vTitlePadding` attribute also resizes its existing frame; use a finite non-negative number (for example, `50` for 50%). Editing an existing title loads its own stored padding.
    - `Box`: `Yes/No` — draw a padded bounding rectangle around the text.
    - `Layer`: opens the shared searchable layer selector. Use `*Current*` to follow the current layer; `-vTitle` accepts a layer name or full path directly. Default is `Reference`.

1. Press Enter to confirm, Esc to cancel.

Notes:
- Editing an existing title replaces it in place.
- If the text annotation is later changed externally (e.g. via `Properties`), the bounding box resizes automatically with the replacement.
- All settings persist to `vTools.config.json` under `vTitle`.

### vToggleAxes flow

1. The command toggles visible viewport axes: construction-plane grid axes and the display-mode Z axis are shown or hidden together.

### vToggleControlPoints flow

1. Select objects or selected points.
1. The command is transparent, so it can be run while another Rhino command is active.
1. If off-curve control points are visible, the command switches the selection to edit points on the curve.
1. If edit points are visible or selected, the command switches the selection to off-curve control points where supported.
1. If no points are visible on the selected curves, the command shows edit points first.
1. Run with nothing selected to turn points off.

### vToggleLinkedGrips flow

1. Run `vToggleLinkedGrips` to turn linked curve grips on or off. It starts off, remembers the setting across Rhino sessions and shows **LG** in the active viewport while on.
1. Run `-vToggleLinkedGrips` to edit **E**nabled, **T**rackOnCurve, **L**ocked, **H**idden and **C**hildren without automatically toggling the monitor. Use Rhino's underlined option letters or click the option names. Press Enter at the empty prompt to save, or Esc to discard changes. For example: `_-vToggleLinkedGrips _Enabled=_On _TrackOnCurve=_On _Locked=_Off _Hidden=_Off _Children=_On _Enter`.
1. Drag an endpoint or interior control point in model space. After you release it, matching control points on other curves move to its final position, even if their points are off. Matching uses the original 3D positions within the document absolute tolerance. No curves are joined and no permanent links are stored. A new coincidence takes effect on the next edit.
1. **TrackOnCurve** is on by default. At a T-junction, drag the endpoint along the supporting curve and release within Rhino's object snap radius to slide. To detach, pull the endpoint away from the curve or drop it beyond that radius. Outside the document tolerance, a drag that moves at least as far away as along the curve detaches even within the snap radius. Editing the supporting curve's grips moves attached endpoints at the same relative parameter on the curve or segment. Shared control points still move together. Turn **TrackOnCurve** off for control-point links only.
1. **Children** is off by default. With **TrackOnCurve** and **Children** on, if editing A moves B, an endpoint touching B follows it too. The chain uses the original contact locations and moves each curve at most once, so a loop cannot drag the original curve back. This does not edit Rhino History children.
1. **Locked** and **Hidden** correspond to **Include locked** and **Include hidden** in **vSettings > vToggleLinkedGrips**. Both are off by default and apply throughout the chain, including parent layers. Both are required for a hidden, locked curve. These settings apply immediately without unlocking or showing anything.
1. Whole-object moves, copies, block definitions, references, History outputs and attached vSeam allowances are excluded. Moving arc control points can convert the arc to a NURBS curve. The follow-up runs when Rhino is idle and may appear as a separate **Move linked grips** undo record.

### vTogglePerpGumball flow

1. The command toggles monitor state (`ON`/`OFF`).
2. The monitor restores its last state when the plug-in loads.
1. While `ON`, select one or more grips in a supported viewport. Mixed selections containing whole objects are ignored; queued alignment is discarded if the selected grips, their locations or the target view changes before execution.
1. The command auto-orients gumball so it stays perpendicular and view-stable without changing the viewport CPlane. Multiple curve endpoints use their shared perpendicular direction and keep the gumball at the selection center.
1. `Perspective` viewports keep default gumball, including when switched to `Parallel` projection.
1. When turning `OFF`, gumball orientation is reset to Rhino default.

Notes:

- Background gumball updates run transparently, without the ordinary callback wrapper that hides Rhino's gumball. Coordinate input stays inside a non-repeatable ScriptRunner. Active customized never-repeat lists temporarily exclude the internal relocation commands and are restored afterward; default repeat settings remain unchanged. Hidden gumballs are left alone, and failed updates are not retried until their selection or frame changes.

### vToggleView flow

1. The plain command switches immediately. From the `Perspective` tab, it enters CPlane plan first unless the viewport is already in parallel plan, then returns to perspective. After a `Projection` change, the next plain toggle always enters plan first. From another tab, it activates the `Perspective` tab and shows its CPlane in plan.
1. To choose a mode explicitly, use the hyphenated form, for example `_-vToggleView _Plan`, `_-vToggleView _Perspective`, `_-vToggleView _Projection`, or `_-vToggleView _Top`. The choice applies immediately; Enter uses `Toggle`. To create missing tabs, set `NewTab` before choosing a mode, for example `_-vToggleView _NewTab=_Yes _Right`.

Options:

- `Toggle`: default behavior, without saving a mode preference. An oblique parallel view enters plan rather than perspective; after a `Projection` change, plan also takes priority on the next toggle. If no tab named `Perspective` exists and `NewTab=No`, the command uses the first perspective-projected model view, then the current view as a fallback.
- `Projection`: toggles only the active viewport between parallel and perspective, without switching or creating tabs, reorienting the camera, or changing the CPlane. Returning to perspective restores that viewport's saved perspective lens, avoiding FOV distortion; 50 mm is used only when no valid perspective lens has been saved. Use `_-vToggleView _Projection` in place of the projection-toggle macro for native [ViewportProperties](https://docs.mcneel.com/rhino/8/help/en-us/commands/viewportproperties.htm).
- `Plan`: activates the Perspective view using the same tab-creation/fallback rules and sets parallel projection looking down its current [CPlane](https://docs.mcneel.com/rhino/8/help/en-us/commands/cplane.htm).
- `Perspective`: activates an existing `Perspective` tab, creates one when `NewTab=Yes`, or uses the current tab if none exists and `NewTab=No`. It forces perspective projection. A switch from parallel restores that viewport's saved perspective lens, or uses 50 mm if none is saved; an existing perspective camera keeps its lens.
- `Top`, `Bottom`, `Front`, `Back`, `Left`, `Right`: activate an existing model-view tab with that name, preserving its camera, zoom, and CPlane. If the tab does not exist, `NewTab=Yes` creates a docked tab with the corresponding standard World view; `NewTab=No` sets that view and CPlane in the current tab without creating or renaming a tab.
- `NewTab=No/Yes`: saved preference, default `No`. `Yes` creates a missing named model-view tab instead of changing another view; existing matching tabs are always reused. A new Perspective tab inherits the active view's CPlane. `Projection` ignores this setting.

Notes:

- Tab names are matched without case sensitivity and ignore surrounding spaces.
- Perspective lenses are remembered separately for each viewport in the open document, including when switching to plan. Returning to perspective preserves navigation performed in the parallel view instead of restoring an old camera position.
- The command is transparent and does not modify geometry or selection. While another command is running, call `_vToggleView` for the immediate toggle, or `_-vToggleView _Right` for a forced choice. Do not prefix these transparent calls with `!`, which cancels the active command.

### vTrim flow

1. Choose a workflow: select cutting curves for [Regular mode](#vtrim-regular-mode), or press Enter for [AutoClosest mode](#vtrim-autoclosest-mode).

#### Regular mode

1. Select one or more cutting curves and press Enter.
1. `vTrim` passes those cutters to Rhino's native [Trim](https://docs.mcneel.com/rhino/8/help/en-us/commands/trim.htm) command, which handles target selection, preview, and trimming normally.

#### AutoClosest mode

1. Press Enter without selecting cutting curves.
1. Hover a target curve. `vTrim` finds the nearest valid contact on each side along the curve and previews the exact portion that will be removed. Between two cutters, only the intervening section is removed; both outer sections remain.
1. Press Tab to cycle through curves under the cursor. The whole-curve highlight and exact trim/extend preview identify the current target. A Tab-chosen curve remains preferred when you move away and return to the overlap, for the duration of this command run. Ctrl+Tab and Alt+Tab retain their normal behavior.
1. Click to apply the displayed trim. Hold Shift before clicking to preview and apply an extension from the hovered end instead.
1. Hold Ctrl to preview and trim that same section on every coincident curve at the cursor. Only actual 3D overlaps count, not crossings or curves at different depths. Other sections remain intact; a curve entirely covered by the removed section is deleted. The edit is one hidden local undo/redo step.
1. Drag a box to preview multiple trim sections, then release to apply them together. A left-to-right box selects enclosed sections; right-to-left selects touched sections. Trimming uses existing cutter intersections and retains at least one section of each curve. Hold Shift when starting the box to extend open-curve ends inside it to their nearest forward cutters; a box containing both ends extends both. Intersections and extension plans are reused throughout the drag. One hidden local undo/redo step restores the entire box edit. Enter or Esc during a drag applies no box edit.
1. Continue hovering and clicking targets, or press Enter when finished.

In parallel plan views, AutoClosest also uses apparent intersections in the view direction, including curves at different depths. Angled and perspective views use 3D contacts only. Trimmed and extended curves keep their original 3D geometry rather than being flattened.

AutoClosest uses a cutter index and reuses trim contacts while hovering on a curve, and extension results while hovering on one end. Changes to the drawing, view, or tolerance invalidate those results. The bounds check keeps projected crossings in plan views; Rhino still calculates the exact intersections.

#### AutoClosest options

    - `Extend`: `Line` or `Smooth` extension style.
    - `Join`: `Yes` or `No` for joining kept trim pieces.

#### Preview colors

    - Entire affected curves: their original display colors, with bold strokes beneath the exact trim/extend preview.
    - Trim removal preview: red.
    - Extend addition preview: green.

### vTrimOff flow

1. Select at least 2 curves (open or closed, crossing or adjacent).
1. The command finds all enclosed regions formed by the selected curves and computes their combined outer boundary.
1. The original selected curves are replaced by the trimmed boundary curves; protruding ends that extend outside the enclosed region are discarded.
1. Uses the active CPlane for planar region detection.

### vUnrollSrf flow

Edge-mate search rejects incompatible endpoints before scoring the interior samples. Interior projections onto lines, arcs, and polylines batch through the embedded C++ component; other curves and failed batches retain the RhinoCommon path. Scores, tie order, markers, and flattening stay unchanged.

Detailed unroll diagnostics keep their original order and timestamps in `vTools.log`. They are written in short batches during the run and flushed on completion or cancellation, so reading the log does not require waiting for the command to finish.

Edge-mate detection skips separated edge bounds and reuses curve lengths and samples. Following marks are projected only where they can satisfy the existing placement tolerance. The UV and regular flattening engines and the mate scoring rules are unchanged.

1. Select surfaces, polysurfaces, or extrusions to unroll.
1. Select curves, points, or dots that should follow their nearest surface, or press Enter for none. Surface assignment checks each item's sample bounds once and stops projecting to a candidate when a sample is already too far away. The distance tolerance and choice of matching surface are unchanged.
1. Choose the output start point. When replacing already processed parts, press Enter to preserve each part's prior position and orientation.
1. Flat parts receive matching labels and shared-edge `M###` dots for use with [vMatch](#vmatch-flow). The default top-level output layers are `Unrolled_surface`, `Unrolled_label`, and `Unrolled_dot`, ordered immediately below `Surface`; missing layers are created only when their corresponding output is committed. Polysurface markers retain their source-edge face association and exact position on the corresponding flat edge. Text is fitted to the trimmed flat part and the same height is applied to its original-surface label. Planar single-face parts are mapped exactly. Ruled faces with a collapsed apex use a tolerance-checked conical development that preserves lengths and UV coordinates, including degree-elevated straight rulings and roundoff-only rational weights. Genuinely varying rational weights are not normalized. Other parts and their following geometry use the engine selected by UV. Failures are identified and marked instead of silently switching flattening algorithms.
1. Rerunning an already processed part preserves its part number and recoverable edge-dot identities, reuses its original label/group, and replaces its previous flat-group members after the new unroll succeeds. Existing flat labels recover the position of parts whose group contains only labels or dots. If several parts share a combined surface, their old faces are assigned back to their existing groups when every face is identified by an interior part label; the new geometry may have a different shape or face count. Ambiguous old joined geometry is retained with a warning, but every selected source is still unrolled into new output. Other existing parts update normally rather than creating another layout.

Options:

- `UV`: `Yes` by default delegates to native [UnrollSrfUV](https://docs.mcneel.com/rhino/8/help/en-us/commands/unrollsrf.htm#unrollsrfuv); `No` uses RhinoCommon's developable [Unroller](https://developer.rhino3d.com/api/rhinocommon/type/rhino.geometry.unroller/) directly with the document's tolerances, without queued command macros. Exact planar and conical development takes precedence in either mode, including joined parts made entirely of conical faces. Available during selection, following-geometry and placement prompts and remembered between runs.
- `QuietNative`: `Yes` by default. On Windows, keeps the last clean history and vTools progress prompt visible during a native UV call or preview redraw, until recognized English calculation, mesh-creation and other routine messages have been removed. This does not suspend the viewport or command input. Look for `Final geometry report` in Rhino's command history (F2) after the batch: it groups vTools' numbered results for every part, including zero changes, edge discrepancies, and failures. Other warnings, errors, and unknown/localized messages are preserved. If Rhino trims the oldest history, cleanup still works when it can match the exact surviving text. `No` retains native output, with numerical area warnings qualified by part number. Available at all option prompts and remembered between runs.
- `Labels`: creates `Text`, numbered `Dots`, or `None` for part identification. Reversible numeric labels receive the shared trailing-dot orientation mark without changing part numbers, rerun matching or edge-mate identities.
- `RotateFlatParts`: rotates flat parts to roughly match the original source orientation as projected onto World XY, using both source label-frame directions when possible and the remaining direction for edge-on sources. Uses rotation only, not mirroring; labels, following geometry and mate dots move with the part. Otherwise keeps Rhino's unroller orientation. Reruns that preserve an existing part's placement retain its edited orientation.
- `EdgeDots`: creates matching shared-edge `M###` dots for [vMatch](#vmatch-flow). If the unroller drops a dot on a single-face part, vTools uses surviving endpoint probes to identify the corresponding flat edge and restores the dot at the same fraction along that edge. If the edge cannot be identified uniquely, the final report names the missing mate. This does not retroactively change existing parts.
- `Explode`: outputs separate flat faces instead of keeping each unrolled Brep joined.
- `SplitFaces`: unrolls polysurface faces separately while retaining their source-face associations.
- `KeepPropSurface`: preserves source surface object properties; otherwise uses the selected surface output layer.
- `KeepPropFollowing`: preserves properties of following curves, points, and dots; otherwise uses the corresponding output layers.
- `Spacing`: gap between automatically laid-out flat parts in model units.
- `XExtents`: maximum layout row width in model units; `0` disables row wrapping.
- `SurfaceLayer`: layer for committed flat surfaces, selected with the shared searchable layer picker.
- `LabelLayer`: layer for committed labels, selected with the shared searchable layer picker.
- `DotLayer`: layer for committed matching dots, selected with the shared searchable layer picker.

Every numbered part gets a final area comparison, including 0% and small nonzero changes. The report shows the signed change in squared document units and percent, marks results within measurement tolerance, and identifies parts that failed or could not be measured. Individual edge-length discrepancies exceeding the document absolute tolerance are reported by part and source edge (`E1` is the first source topology edge), with a signed length in document units and a percentage of that source edge's length. Hidden transferred samples locate each edge on the actual flat geometry, including consecutive segments of a subdivided boundary; total perimeter and nearest-length guesses are not used. Edges that cannot be mapped are explicitly listed as unverified. Full-precision measurements are recorded in the diagnostic log.

Rhino's status bar shows vUnrollSrf preparation, then parts processed, percentage, elapsed time, current part number, and any failure count. A failed part counts as processed, not as a successful unroll. This works with either unroll mode and with QuietNative on or off. A long native operation may hold the display until Rhino processes UI events; the meter clears when the command ends.

The source currently being processed is highlighted with lightweight outlined wires, and completed flat parts appear progressively in their final layout positions. Output creation keeps redraw suspended; previews update only the active viewport without automatically redrawing other views or the Layers panel. Refreshes combine newly finished parts with the latest source highlight. The first source is shown immediately; later updates adapt to rendering cost, targeting no more than about ten percent display overhead rather than forcing a refresh before every native call. The final result always refreshes all views and reports completed and failed sources. The in-place command prompt uses one stable format for part, completed count, percentage and failures without adding progress lines to history. Area discrepancies exceeding estimated measurement error are reported for each identified part, using the final flat geometry, with the signed difference in squared document units and percent. Rhino's own numerical area warnings are suppressed with QuietNative=Yes; with QuietNative=No they retain a part number and `native unroll` prefix, distinguishing them from the independent final-geometry check. Native output with an unexpected face count is rejected rather than replacing existing parts. QuietNative restores the progress prompt and releases its command-control paint guards after history cleanup, including on failure; it does not suspend viewport painting or input. If the command text controls cannot be identified, safe post-call cleanup remains available and routine output may briefly appear. Cleanup is skipped if the history was replaced, has no verifiable retained text after rollover, changes during filtering, or exceeds one million characters. Raw captured output remains available to diagnostics and other active output captures. Diagnostics record the selected engine, final counts, individual enable/draw/pump times, total live-display time and history-replay time for performance comparison.

The Layers panel refreshes when unrolling finishes so newly created output layers appear without reopening the drawing.

Options persist to `vTools.config.json` under the `vUnrollSrf` section. Layer choices are saved immediately when changed. The built-in `Unrolled_surface` and `Unrolled_label` layers use black with 69% display transparency; `Unrolled_dot` uses white with 69% transparency. Current/custom output layers are not restyled. The former vUnrollSrfUV command is consolidated into this command; use UV=Yes for that mode.

### vUzip flow

1. Optionally preselect up to three U-shape arm curves before running.
1. Select the three U-shape curves (left arm, right arm, bottom).

Options:

    - `Left` / `Right` / `Bottom`: inward offset distances for each arm.  Accepts decimal, fraction (`2 3/8`, `2-3/8`), or `z`/`zipper` keyword; offset distances may be `0`.
    - `Radius`: fillet radius at the two inside corners.
    - `Glass`: `Yes/No` — compute and show glass offset curves.
    - `Vis`: `Yes/No` — compute and show vis offset curves.
    - `Parts`: `Yes/No` — enable the parts-output pipeline.
    - `Label` *(when Parts=Yes)*: text label for generated part groups.
    - `Tail` *(when Parts=Yes)*: tail length for end curves.
    - `Options`: opens the full options dialog with shared hierarchical layer dropdowns and color swatches, plus additional offset values.

1. A cyan preview of the computed center curve is shown live.
1. When `Parts=No`: press Enter to accept, or click a boundary curve to trim/extend the ends.
1. When `Parts=Yes`: select boundary curves to trim/extend end caps; press Enter to accept.
1. The center curve (and optionally glass, vis, and parts output) is committed to the document.

### vUzipCenter flow

1. Select three curves that form a U shape (left arm, right arm, bottom). You may preselect up to three curves before running the command; a fourth preselected curve is used as the initial boundary.
Options:

    - `Left`: offset distance for the left arm.
    - `Right`: offset distance for the right arm.
    - `Bottom`: offset distance for the bottom curve.
    - `Radius`: fillet radius at the two inside corners.

   Distances accept fractional inch input (`2 3/8`, `2-3/8`, `3/8`, plain decimal) and the shorthand `z`/`zipper` (returns the left-arm default). Offset distances may be `0`; radius must be greater than `0`.

1. A cyan preview curve is displayed showing the computed result.
1. While previewing, adjust the same options to recompute live.
1. Click any existing curve to set or replace the boundary: the result is trimmed or extended to meet it.
1. Press Enter to accept and add the result curve to the document.

The `Options` command-line option opens the shared hierarchical layer dropdowns with color swatches for center, glass, and vis output layers. Settings persist under the `vUzipCenter` section.

### vUzipParts flow

1. Select the center curve.
Options:

- `Label`: text used when naming generated output. It remains available while placing and rebuilds all parts when changed.
- `Tail`: tail distance used when building end curves. It remains available while placing and rebuilds all parts when changed.

1. Pick placement point for generated groups, or cancel placement to remove generated objects.

## Configuration

Commands read and write vTools.config.json next to the plug-in assembly. Sections are created per command as options are used.
Builds merge newly introduced default keys into that runtime file without replacing existing values or custom sections.

Example:

```json
{
  "vUzipParts": {
    "label": "",
    "tail": 0.75,
    "layers": {
      "reference": { "name": "Reference", "color": "#FFFFFF" },
      "plot": { "name": "PLOT", "color": "#0F8A8A" },
      "cut": { "name": "CUT1", "color": "#CC3333" }
    },
    "parts": []
  }
}
```

## Startup output

When the plug-in loads, Rhino's command history shows:

```
vTools v26.7.3.HMM loaded — N commands: vBiminiParts, vChamfer, ...
```

The plug-in version, Rhino version, and DLL path are written to `vTools.log` beside the loaded DLL.

## Logging

- `vTools.log` beside the loaded DLL — cleared on every Rhino startup. First lines show the Rhino and plug-in versions plus the command list. All commands write diagnostics here via `Log.Write(tag, message)`.

## Versioning

This project uses CalVer-style metadata (`yy.m.d.hmm`) in project and assembly versions, with no seconds and non-padded month/day/hour. The timestamp is generated from the newest plugin source file (`.cs`) rather than the compile time.

## License

This project is released under the MIT License. See LICENSE.

GitHub tag releases validate the version and Rhino SDK of the selected tracked binaries, then publish clearly named DLLs and a ZIP for each published Rhino host. Releases include Rhino 8 for .NET 7 and .NET 10, plus Rhino 9 for .NET 10 when `PublishRhino9Net10` is enabled (the default). GitHub runners package prebuilt binaries; compilation stays in the local coordinated build. Local deployed profiles, logs and traces are never packaged.

Use build.ps1 -Rebuild when compiler or packaging changes require fresh binaries despite an unchanged C#-derived version. Release retries add only missing assets and never overwrite published files.
