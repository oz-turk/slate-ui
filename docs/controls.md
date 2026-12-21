# Controls

Slate does not create controls of its own. It captures objects on the Grasshopper canvas and shows each one as a row. The row and the object stay in sync in both directions.

To capture, select objects on the canvas and press `c` over a pane in Edit mode. See [Getting started](getting-started.md#3-capture-objects-from-the-canvas).

## What can be captured

| Grasshopper object | Row in Slate | Worth knowing |
| --- | --- | --- |
| [Number Slider](#number-slider) | Slider with a typed value field | A typed value outside the slider's range is pulled back to the nearest end. |
| [Boolean Toggle](#boolean-toggle) | Switch | |
| [Button](#button) | Push button | `True` only while it is held down. |
| [Value List](#value-list) | Dropdown, checklist or stepper, following the list's own mode | A dropdown with nine or more items gets a search box. |
| [Panel](#panel) | Text input, or read-only text when the panel is wired | Click the text in Preview mode to type. `**bold**`, `*italic*` and lists are rendered. |
| [Item Picker](#value-list) | Picker | Always a dropdown. |
| [Colour Swatch](#colour-swatch) | Colour swatch that opens Slate's colour picker | Changes apply while you drag; there is no Cancel. |
| [MD Slider](#md-slider) | XY pad | `Ctrl` + drag snaps to tenths of the range. |
| [Graph Mapper](#graph-mapper) | Graph with draggable control points | The points are hidden until you hover. Right-click for the graph type. |
| [Trigger](#trigger) | Interval, mode, lock and fire buttons | The last button fires once in manual mode, and runs or pauses in cyclic mode. |
| [Data Dam](#data-dam) | Mode, release and gate | A gate can release once per change, or hold the dam open while it is true. |
| [Custom Preview](#custom-preview) | Preview, Render, Bake, Enabled and Focus buttons | `Alt`+click the eye to isolate it, or to show it only in this workspace. |
| [Custom Curve Preview](#custom-preview) | Linetype, colour, Preview, Bake, Enabled and Focus | The curves are not drawn until a linetype is chosen. |
| [Param Viewer](#param-viewer) | Radial data tree graph | Click a branch that holds data to see its items one by one. |
| [Path Mapper](#path-mapper) | Radial data tree graph plus a rule editor | Open the **Graph** section to reorder branches by dragging. |
| [Geometry parameters](#geometry-parameters) (Point, Curve, Brep, Mesh, Surface, SubD, Box, Geometry and more) | Set, Clear, Internalize, Bake and a preview pin | On a Point parameter you can also click new points. |
| Human **Item Selector** | Dropdown, checklist or stepper, following its own mode | |
| Pancake **True Only Button** | Push button | |
| A Grasshopper **group** | A Slate group with the same name, colour and members | A group that holds geometry parameters gets an eye that can hide all of them. |

The Human and Pancake rows only appear when that plug-in is installed.

An object can be captured once by default. To allow the same object in several places, either Alt-drag an existing row to make a synced copy (see [Layout](layout.md#copies)), or turn on **Allow multiple captures of the same parameter** in the settings.

## Number Slider

![Number sliders in a group](./media/ctl-sliders.png)

Drag the track, or click the value and type a number. The range, rounding and name come from the Grasshopper slider; a typed value outside the range is pulled back to the nearest end.

## Boolean Toggle

![A toggle and a button](./media/ctl-toggle-button.png)

Click the switch.

## Button

The row presses the Grasshopper button itself: `True` while held down, `False` on release.

## Value List

![Value lists: dropdown, checklist with headers, sequence and cycle](./media/ctl-value-lists.png)

![An Item Picker fed by a panel](./media/ctl-item-picker.png)

The row follows the mode set on the Grasshopper Value List:

- **Dropdown:** a dropdown menu.
- **Check List:** a list of checkboxes. In Edit mode, drag the handle at the bottom to resize it; hold `Ctrl` while dragging to snap to whole row heights.
- **Sequence** and **Cycle:** a stepper with previous and next arrows. You can also scroll the mouse wheel over it. Cycle wraps around at the ends, Sequence stops.

**Headers in a checklist.** In Check List mode, an item whose name starts with `# `, `## ` or `### ` is shown as a header line and has no checkbox. An item that starts with `- ` is treated the same way, so do not start a real option with a dash and a space.

**Tips**

- A dropdown with nine or more items shows a search box. Type part of a name, or the item's number, to find it.
- With a dropdown open, the arrow keys move through the list, `Enter` picks and `Esc` closes.
- A Check List with an empty name has no name bar, which makes it more compact. It then has no `×` button in Edit mode; right-click it and choose **Delete**.

## Panel

![A heading panel and a text input panel](./media/ctl-panel-text.png)

![Subheadings, a read-only result panel and a multi-line panel](./media/ctl-panels.png)

- A panel with **no input wire** becomes a text field. What you type is written to the panel.
- A panel **with an input wire** becomes read-only text that shows the panel's content.

In Preview mode, click the text of an unwired panel to type. The text is applied when you click elsewhere; `Ctrl`+`Enter` applies it without leaving the field.

In Edit mode, drag the handle at the bottom to resize the row (hold `Ctrl` to snap to whole row heights), and use the **Text settings** button to set alignment, colour, font size, bold, italic and underline for the whole panel.

**Formatting.** In Preview mode a panel renders a small set of marks. In Edit mode an unwired panel shows the text as it was typed.

| You type | You get |
| --- | --- |
| `**bold**` | **bold** |
| `*italic*` | *italic* |
| `- item` | A bullet |
| `1. item` or `1) item` | A numbered item |

Wired, read-only panels render the same marks. The marks stay in the panel's text, so Grasshopper sees the asterisks too.

**Headings.** A panel whose whole text is a single line starting with `# `, `## ` or `### ` is shown as a heading. A heading cannot be edited in Preview mode.

A panel with an empty name has no name bar.

## Colour Swatch

![A colour swatch row](./media/ctl-colour.png)

Click the swatch to open the colour picker. It works in HSL or RGB with an alpha channel, and has an eyedropper that picks a colour from the screen. Click the number next to any channel to type a value.

**Tips**

- Every change is applied at once. Closing the picker does not bring the old colour back; use `Ctrl`+`Z`.
- The hex field takes six digits and applies on `Enter`. Set the alpha with the **A** channel.

![The colour picker](./media/09b-colour-picker.gif)

## MD Slider

The row is an XY pad that uses the slider's own X and Y domains. The current X and Y are shown under the name.

- Hold `Ctrl` while dragging to snap to tenths of each range. Hovering the pad shows the ruler.
- In Edit mode, the `+` and `−` buttons change the pad's height.

![Dragging the MD Slider pad](./media/09a-md-slider.gif)

## Graph Mapper

- Hover the pad to see the control points, then drag them.
- Hold `Ctrl` while dragging to snap to the ruler divisions.
- Right-click the row to change the graph type.
- In Edit mode, the `+` and `−` buttons change the pad's height.

If the Graph Mapper is locked in Grasshopper, its points cannot be dragged in Slate.

**Tips**

- The X and Y shown while you hover or drag a point, and the ruler, always run from 0 to 1. They are positions on the pad, not the Graph Mapper's own domains.
- Points cannot be added or removed in Slate.

![Dragging Graph Mapper control points](./media/09d-graph-mapper.gif)

## Trigger

![A Trigger row](./media/ctl-trigger.png)

One row with four parts:

- **Interval:** click to choose a preset from 10 ms to 1 hour, or type your own in milliseconds. **Manual**, at the top of the list, switches back to manual mode.
- **Mode:** switches between manual and cyclic.
- **Lock:** switches between free and locked target objects.
- **Play:** in manual mode, fires the trigger once. In cyclic mode it starts the trigger, and turns into a pause button while it runs.

Choosing a preset interval while in manual mode switches the trigger to cyclic.

## Data Dam

![A Data Dam row](./media/ctl-data-dam.png)

- **Mode / Delay:** click to choose how the dam releases data.
- **Release:** lets the waiting data through. It is disabled when the data is already up to date.
- **Gate:** select a Boolean parameter, an Integer parameter or a Panel on the canvas, then click the gate button. The dam now releases by itself whenever that value changes from false to true. Click the **Remove gate** button to disconnect it.

A gate lets a value elsewhere in the definition act as an "Update" switch for a slow part of it.

**Tips**

- The **Mode / Delay** menu ends with **Gate Options**. **Trigger Once** releases once each time the gate turns true. **Act as Always** lets data through for as long as the gate is true, without changing the dam's own mode.

## Custom Preview

![A Custom Preview row](./media/ctl-custom-preview.png)

- **Viewport filter:** a wildcard pattern matched against viewport names, for example `Perspective`, `Top` or `P*`. Leave it empty to draw in every viewport.
- **Preview:** shows or hides the geometry in viewports.
- **Render:** includes or excludes it from renders.
- **Bake:** opens Grasshopper's Bake dialog and bakes the geometry with its materials. One `Ctrl`+`Z` in Rhino undoes the bake.
- **Enabled:** enables or disables the component.
- **Focus:** frames this geometry in every [viewport tab](scenes-and-viewport.md#viewport-tab) and makes it the orbit centre. Click again to release.

**Isolate and workspaces.** `Alt`+click the **Preview** eye to step through four states. They act on viewport tabs, not on Rhino's own viewports.

| `Alt`+click | State | What the viewport tabs show |
| --- | --- | --- |
| Once | Isolated | This workspace shows only its isolated previews. |
| Twice | Only here | The preview is hidden in every other workspace. |
| Three times | Both | Isolated in this workspace and hidden in the others. The eye is split diagonally. |
| Four times | Back to on | |

The row's right-click menu has **Isolate Preview in This Workspace** and **Show Only in This Workspace** as two separate switches. A plain click on the eye while either is on hides the preview.

`Alt`+click **Focus**, or choose **Isolate Focus in This Workspace** in the right-click menu, to keep the focus to this workspace: its viewport tabs orbit around its own focused rows only.

**Custom Curve Preview.** The row has a linetype menu in place of the viewport filter, and no Render button. The curves are not drawn until a linetype is chosen. Bake keeps the linetype and colour.

**Tips**

- Preview, Render, Enabled, Focus and the colour are shared by every copy of the row. Isolate and Only here belong to the single row.
- When the colour or linetype input is wired, the row's swatch or menu is disabled. Change it at the wire's source.
- `Ctrl`+`Z` in Slate does not undo changes made on a Custom Preview row.

## Geometry parameters

![Geometry parameter rows](./media/ctl-geometry.png)

- **Set:** pick one or more objects in Rhino. Each pick replaces what the parameter held before, and the button then shows how many objects it holds.
- **Clear:** empties the parameter.
- **Internalize:** stores the geometry in the Grasshopper file so it no longer depends on the Rhino object.
- **Bake:** opens Grasshopper's Bake dialog.
- **Preview pin (eye):** always draws this parameter's geometry in Rhino, even when Grasshopper is set to preview selected objects only. The eye on a group header can hide every pinned parameter inside the group.

**Tips**

- On a Point parameter, **Set Points** takes several points in one go: click new points in Rhino or pick existing ones, then press `Enter`.
- Turning **Internalize** on stores the current geometry in the file at once. Turning it off changes nothing until the next **Set**.

A parameter with an input wire can be captured too. **Set** is disabled while it is wired. **Internalize** disconnects the wire, as it does in Grasshopper, and enables **Set** again.

Supported types: Point, Curve, Brep, Mesh, Surface, SubD, Box and generic Geometry in every Rhino version. In Rhino 8 and later also Extrusion, Point Cloud, Hatch, Text Entity, Centermark, Leader, Light, Block Instance, and Linear, Angular, Ordinate and Radial Dimension.

## Param Viewer

![The Param Viewer tree rings: the whole tree, one branch opened, and its items](./media/param-viewer-tree-rings.png)

The row shows the parameter's data tree as rings: the centre is the root, each ring is one level of the path, and each wedge is a branch.

- Click a wedge to drill into it. Click a wedge at the end of a branch to see its items one by one, each with its value.
- Click **‹ back** in the centre to go up one level.
- Hover a wedge to see its path and item count.
- The **fullscreen** button opens the graph across the whole window. `Esc` closes it.
- In Edit mode, **N** shows item counts on the wedges and `+` / `−` change the graph's size.

## Path Mapper

![A Path Mapper row](./media/ctl-path-mapper.png)

The row shows the Path Mapper's output tree in the same ring graph, with two extras:

- **Reorder by dragging.** Drag a wedge along its ring to move that branch among its siblings. Its children move with it. Slate writes the Path Mapper rules that produce the new order.
- **Rule editor.** The **Rules** section lists the rules as Source and Target pairs. In Edit mode you can add, edit or remove rules, then click **Apply**. **Revert** discards your edits.

When you have written rules by hand, dragging wedges is turned off so that it does not overwrite them. Applying an empty rule list turns it on again.

**Tips**

- The row has two sections, **Rules** and **Graph**. **Graph** starts closed; click its header to open it before you drag.
- Dragging wedges works in Preview mode too.
- `Enter` does not apply a rule; click **Apply**. A rule with an empty Source or Target is dropped.
- Rules you have typed but not applied are discarded when you leave Edit mode.

## Icons and jumping to the canvas

Turn on **Show icons** in the settings to show each object's Grasshopper icon next to its name. **Choose icons…** lets you pick which object types show one.

In Preview mode, click a row's icon or double-click its name to jump the Grasshopper canvas to that object and select it. The canvas zoom is set to 100%.

![Clicking a row icon to jump to the object on the canvas](./media/10-jump-to-canvas.gif)
