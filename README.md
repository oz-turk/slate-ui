# Slate UI

<a href="https://buymeacoffee.com/oz.turk"><img src="https://cdn.buymeacoffee.com/buttons/v2/default-yellow.png" alt="Buy Me A Coffee" height="40"></a>

A modern parametric control panel for Grasshopper, an alternative to Human UI, built as a WebView2/Svelte interface instead of native WinForms.

**Documentation:** <https://oz-turk.github.io/slate-ui/>. An example file is in [`examples/`](examples/).

> **Status:** early, actively developed. Expect rough edges. Feedback and bug reports welcome.

## Why Slate

Grasshopper definitions often need a clean control surface for clients or teammates who shouldn't have to touch the canvas. Slate captures your existing sliders, toggles, buttons, panels and other controls into a floating panel. State (layout, tabs, groups, captured controls) is saved with your `.gh` file, so a saved definition reopens with its panel exactly as you left it.

**Multi-panel layout.** Split the window into resizable panes from any corner, each with its own tabs. Panes snap into place as you resize, including an invisible 50% midpoint snap, or pull a tab out into its own floating window when you want it on a second monitor or out of the way.

<table>
<tr>
<td width="50%"><img src="media/01-resize.gif" width="100%"><br>Resizing the panel</td>
<td width="50%"><img src="media/03-split-pane.gif" width="100%"><br>Splitting into panes</td>
</tr>
<tr>
<td><img src="media/04-snap.gif" width="100%"><br>Snapping panes into place</td>
<td><img src="media/05-detach.gif" width="100%"><br>Detaching a tab</td>
</tr>
</table>

**Edit mode.** Every panel starts empty. Flip the `Tab / Edit` toggle at the bottom to enter edit mode, where you can capture and rearrange controls; flip back and the panel becomes a clean, read-only surface for clients.

![Entering edit mode](media/02-edit-mode.gif)

**Capturing controls.** Select sliders, toggles, buttons, panels and other controls on the GH canvas, then pull them into a tab with the capture button. Wide control coverage: sliders, boolean toggles, buttons, value lists (dropdown/checklist/sequence: in checklist mode, naming an item `# `, `## ` or `### ` turns it into a header line instead of a checkbox, for grouping items visually), text panels, item pickers, colour swatches, freestanding geometry params (Point, Curve, Brep, Mesh, Surface, SubD, Box, and more, with Set/Clear/Internalize/Bake), and the native Trigger (GH_Timer) component. Also read via reflection, with no compile-time dependency on either plugin: [Human UI](https://www.food4rhino.com/en/app/human-ui)'s Item Selector and [Pancake](https://www.food4rhino.com/en/app/pancake)'s True Only Button.

Some components get their own dedicated rows: Path Mapper (the output tree as a radial graph; drag a branch to reorder it), MD Slider (an XY pad), Graph Mapper (drag the curve's control points), Custom Preview (Preview, Render, Bake and Enabled buttons), Data Dam and Param Viewer.

**Preview pin.** Pin any captured geometry param, or a whole group at once, to always draw on the GH canvas, regardless of GH's own preview filter or mode. Useful for keeping key geometry visible while a client clicks through a panel that never touches GH's native selection.

![Capturing Grasshopper controls into the panel](media/06-add-to-ui.gif)

**Viewport tab.** Right-click any pane and choose Viewport Tab to turn it into a live Rhino viewport, right next to your controls. Each viewport tab has its own camera, view and display mode menus, grid and axes switches, and a Locked option. Right-drag orbits, Shift+right-drag pans, Ctrl+right-drag dollies, and the wheel zooms (optionally at the cursor). Camera and settings are saved with the `.gh`. A Focus button on Custom Preview rows frames that geometry in every open viewport tab and makes it the orbit centre.

![Viewport tab and Focus](media/12-viewport.gif)

**Scenes.** Save named snapshots of control values from the top toolbar and switch between them, which is handy for walking a client through design options. Scenes are saved with the `.gh`, and a dot next to the active scene shows when the live values no longer match it.

**Groups and drag-and-drop.** Collapsible, nestable groups with a one-click "capture selected" button. Drag-and-drop works everywhere: reorder controls and tabs, move between tabs and panes, drop into groups. Alt-drag a control to make a synced copy instead of moving it. Capturing a selected Grasshopper group brings it in as a Slate group, with its name, colour and members.

![Moving and grouping controls](media/08-movement-and-group.gif)

**Multiple workspaces.** Separate tab sets per workspace, saved per `.gh` file, quick-switch with `Ctrl+1–9`.

![Workspaces and tabs](media/07-workspace-and-tabs.gif)

**Themes.** Dark and light themes in six accent colours, per-pane background colours and patterns, plus per-tab colour tagging with a custom HSLA/RGBA colour picker (8-digit hex, `#RRGGBBAA`, supported).

![Dark and light theme](media/09-dark-light-mode.gif)

**Closing and deleting.** Tabs, panes, and groups can all be closed or removed directly from the panel.

![Closing and deleting tabs/panes](media/10-close-and-delete.gif)

**Undo and save.** `Ctrl+Z` undoes with a configurable history depth, and `Ctrl+S` or the toolbar's Save button saves the `.gh` without leaving Slate. Changes made in Slate mark the Grasshopper file as modified, so closing it asks to save them, and the status bar shows the last solve time and how long ago the file was saved.

Put it all together and a fully built-out panel looks like this:

![Edit mode, fully populated](media/11-edit-mode-overview.gif)

## Requirements

- Rhino 7, 8 or 9, Windows
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/): Slate's panel is a WebView2 (Chromium) control; the runtime ships with Windows 10/11 by default, so most people already have it
- **Windows only.** Slate embeds WebView2 via WinForms, so there is currently no macOS build and none is planned unless the underlying dependency changes.

## Installation

Available via Rhino's built-in Package Manager: run `_PackageManager`, search for "Slate", and install.

Alternatively, build from source (below): the build copies `Slate.gha` **and every dependency DLL next to it** (WebView2 + System.Text.Json's chain) into your Grasshopper `Libraries` folder automatically; copying just `Slate.gha` on its own will fail to load.

## Building from source

```powershell
# 1. Build the Svelte UI (embedded into the .gha as a resource)
cd ui
npm install
npm run build

# 2. Build the plugin (Rhino must be closed)
cd ../src
dotnet build Slate.csproj
```

Or run `.\build.ps1` from the repo root, which does both steps, closes/reopens Rhino, and deploys the built `.gha` to `%APPDATA%\Grasshopper\Libraries` automatically.

## Changelog

See [CHANGELOG.md](CHANGELOG.md) for a running list of notable changes.

## License

[GPLv3](LICENSE). Third-party notices (icons) in [NOTICE.md](NOTICE.md).
