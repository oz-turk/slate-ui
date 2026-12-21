# Layout

A Slate window is built from four levels:

- **Workspaces** are complete, separate layouts. Only one is visible at a time.
- **Panes** divide a workspace into resizable areas.
- **Tabs** live in a pane. Each tab holds rows.
- **Groups** collect rows inside a tab. Groups can be nested.

Everything on this page is done in **Edit** mode (press `Tab`) unless it says otherwise. All of it is saved in the `.gh` file, and `Ctrl`+`Z` undoes it.

## Panes

**Split a pane**

- Drag one of its corners inward. The new pane follows the mouse until you release.
- Or right-click the pane and choose **Split Vertically** or **Split Horizontally** for an even split.

![Splitting a pane from its corner, first side by side and then one above the other](./media/05a-split-pane.gif)

**Close a pane**

- Drag a corner outward, over the neighbouring pane, to collapse that neighbour.
- Or right-click the pane and choose **Close Pane**.

![Closing a pane from the right-click menu](./media/05f-close-pane.gif)

**Add a pane along the whole window edge.** Hold `Alt` and drag one of the four corners of the window. The new pane spans the full width or height.

![Alt-dragging a window corner to add a pane along the whole edge](./media/05e-alt-window-corner.gif)

**Resize.** Drag the divider between two panes.

- A divider snaps to the exact middle when you get close to it.
- Dividers that line up with each other move together. Hold `Alt`, or shake the mouse while dragging, to move just the one you grabbed.
- Hold `Ctrl` while dragging a horizontal divider to snap to whole row heights.

![Aligned dividers moving together, then one moved on its own with Alt](./media/05d-aligned-dividers.gif)

**Pane menu.** Right-click an empty part of a pane. The menu works in Preview mode too.

| Item | What it does |
| --- | --- |
| Split Vertically / Split Horizontally | Splits the pane in half |
| Sort: Canvas Position / Type / Name (A-Z) | Reorders the rows of the active tab. See [Rows](#rows). |
| Pane Settings… | Background colour and pattern for this pane |
| Viewport Tab | Turns the active tab into a live Rhino viewport. See [Viewport tab](scenes-and-viewport.md#viewport-tab). |
| Show Tab Bar | For a pane with a single tab: hides the tab bar in Preview mode |
| Close Pane | Removes the pane |

## Tabs

- **Add:** click `+` in the tab bar.
- **Rename:** double-click the tab.
- **Colour:** right-click the tab and choose **Change Colour…** or **Reset Colour**.
- **Reorder:** drag the tab along the tab bar.
- **Move to another pane:** drag the tab onto that pane's tab bar, or onto the middle of the pane.
- **Split into its own pane:** drag the tab onto the edge of a pane. A preview shows where the new pane will appear. This works on the tab's own pane too, as long as the pane has another tab to keep.
- **Remove:** click the tab's `×`. The last tab of a pane cannot be removed.

![Dragging a tab to the edge of its own pane to split it off](./media/06a-tab-to-pane.gif)

![The drop zones of a pane: an edge splits it, the middle adds the tab to it](./media/06e-tab-drop-zones.gif)

## Workspaces

Workspaces sit in the bar at the top of the window. Each has its own panes and tabs.

- **Add:** click `+`.
- **Rename:** double-click.
- **Reorder:** drag.
- **Switch:** click, or press `Ctrl`+`1` to `Ctrl`+`9`. This works in Preview mode too.
- **Remove:** click the workspace's `×`. The last workspace cannot be removed.

![Adding and switching workspaces](./media/06b-workspaces.gif)

## Rows

**Select**

| Action | Result |
| --- | --- |
| Click | Selects one row. A second click deselects it. |
| `Ctrl`+click | Adds a row to the selection or removes it |
| `Shift`+click | Selects the range from the last clicked row |
| `Esc` | Clears the selection |

While rows are selected, a bar appears with **Move to:** (the other tabs of the pane) and **Group**.

**Move.** Drag a row, or the whole selection:

- within the tab to reorder,
- onto a tab in the tab bar to move it to that tab,
- into another pane,
- onto a group header to put it in the group.

**Remove.** Hover the row and press `x`, click its `×`, or right-click and choose **Delete**. The Grasshopper object stays on the canvas.

`x` and `c` act on what is under the mouse, not on the selection. `g` acts on the selection.

**Sort.** Right-click an empty part of the pane and choose one of the sort commands. Each reorders the active tab once.

| Command | Order |
| --- | --- |
| Sort: Canvas Position | The order the objects have on the Grasshopper canvas: columns from left to right, and top to bottom inside each column. The rows inside groups are sorted the same way. |
| Sort: Type | Rows of the same control type together. Groups go last and keep their own order inside. |
| Sort: Name (A-Z) | Alphabetical by name. A group is placed by its own name and keeps its order inside. |

After capturing a Grasshopper group, **Sort: Canvas Position** is the quick way to make its rows follow the layout of the definition.

![Selecting rows, reordering, moving a row to another tab and deleting a row](./media/07d-rows.gif)

### Copies

Hold `Alt` and drag a row to make a copy and leave the original in place. A copy is a second row for the same Grasshopper object, so both always show the same value. Use copies to show one control in several tabs or workspaces. Alt-dragging a group copies the group.

To remove every copy of a control at once, hover one of them and press `Alt`+`x`, or right-click and choose **Delete All Copies**.

![Alt-dragging a row to make a copy](./media/07c-copy.gif)

## Groups

- **Create:** select rows and press `g`.
- **Create from Grasshopper:** capture a selected Grasshopper group. It arrives as a Slate group with the same name and colour and with its members inside. Nested groups come along.
- **Rename:** double-click the name.
- **Collapse or expand:** click the arrow at the left of the header. In Preview mode a click anywhere on the header does the same.
- **Select with its contents:** `Ctrl`+click the header.
- **Nest:** drag a group onto another group's header.
- **Capture straight into a group:** select objects on the canvas, then click the capture button on the group header, or press `c` with the mouse over the group.
- **Appearance:** the `⋮` button on the header, or a right-click on it, opens a menu for a background tint and for the label's alignment, colour, size, bold, italic and underline.
- **Preview pins:** a group that holds geometry parameters has an eye on its header. Closed, it hides every pinned parameter inside; open, each row's own pin decides. See [Geometry parameters](controls.md#geometry-parameters).
- **Delete:** click the `×` on the header, or hover the header and press `x`. A group at the top level of a tab is dissolved and its rows stay. A group inside another group is removed together with its rows.

![Capturing a Grasshopper group as a Slate group](./media/04-capture-group.gif)

**Where a dragged row lands**

- On the middle of a group header: inside the group.
- On the top edge of a header: before the group.
- On the strip below the last row of an expanded group: after the group.
- On the bottom edge of a collapsed group's header: after the group.

## Appearance

Open the settings with the gear button in the top toolbar.

| Setting | Notes |
| --- | --- |
| **Theme** | Dark or Light. Saved with the file. |
| **Accent** | Blue, Orange, Red, Green, Purple or Mono. Saved on this computer, not in the file. |
| **Show icons** | Shows Grasshopper icons next to row names. **Choose icons…** picks the object types. |
| **Undo history depth** | 1 to 50 steps. Not saved: it is back at 50 in the next session. |
| **Allow multiple captures of the same parameter** | Lets one object be captured more than once from the canvas. |

![Switching theme and accent colour](./media/08-theme-accent.gif)

**Pane background:** right-click the pane and choose **Pane Settings…**.

![Setting a pane's background colour and pattern](./media/08c-pane-background.gif)

## The window

- **Zoom:** `Ctrl`+scroll zooms the whole interface.
- **Pin on top:** the pin button in the top toolbar keeps the Slate window above other applications.
- **Size and position** are saved with the file and fitted to the screen it is opened on.
- **Status bar:** shortcuts for what is under the mouse on the left; the last solution time, the save state and the Slate version on the right.
