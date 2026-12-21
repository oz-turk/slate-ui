# Getting started

This page takes you from an empty Slate window to a working panel. It assumes Slate is installed (see [Installation](https://github.com/oz-turk/slate-ui#installation)).

## 1. Place the Slate component

In Grasshopper, open the **Slate** tab and drop the **Slate** component on the canvas. The Slate window opens next to Grasshopper.

You only need one Slate component per file. It stores the whole panel, so keep it in the definition. Its inputs are optional; see [The Slate component](#the-slate-component).

## 2. Switch to Edit mode

The window opens in **Preview** mode, the clean view for using the panel. Press `Tab`, or click the **Preview / Edit** button in the top toolbar, to switch to **Edit** mode, where you capture controls and arrange the panel.

![Switching between Preview and Edit mode](./media/01-preview-edit.gif)

The status bar at the bottom lists the shortcuts that apply to what is under the mouse. Hold `Ctrl` or `Alt` to see the shortcuts for that key.

## 3. Capture objects from the canvas

1. On the Grasshopper canvas, select the objects you want in the panel: sliders, toggles, value lists, panels and so on. The full list is in [Controls](controls.md).
2. Move the mouse over the Slate pane and press `c`. You can also click the **Capture** button at the right end of the tab bar.

Each selected object becomes a row. Rows appear in canvas order: columns from left to right, and top to bottom inside each column.

![Capturing Grasshopper objects into the panel](./media/03-capture.gif)

Rows take their names from the objects' Grasshopper names. To rename a row, rename the object on the canvas; the row follows on the next solution.

## 4. Organise

- **Reorder:** drag a row up or down.
- **Group:** select a few rows (click, `Ctrl`+click, `Shift`+click) and press `g`. Double-click the group name to rename it. Click the arrow on its header to collapse it.
- **More tabs:** click `+` in the tab bar. Double-click a tab to rename it. Drag rows onto a tab to move them there.
- **More panes:** drag a pane corner inward to split it, or right-click the pane and choose **Split Vertically** or **Split Horizontally**.
- **Remove:** hover a row and press `x`, or click the row's `×`. This removes the row from Slate only; the Grasshopper object is not touched.

![Reordering rows, grouping them, splitting the pane, adding a tab and removing a row](./media/04b-organise.gif)

`Ctrl`+`Z` undoes any of these. See [Layout](layout.md) for everything else.

## 5. Go back to Preview and save

Press `Tab` again. The editing buttons disappear and the panel is ready to use.

Press `Ctrl`+`S` in the Slate window, or click the **Save** button in the top toolbar, to save the Grasshopper file. The panel is saved inside the `.gh` file.

## What next

- Add a live Rhino view next to the controls: [Viewport tab](scenes-and-viewport.md#viewport-tab).
- Save design options and switch between them: [Scenes](scenes-and-viewport.md#scenes).
- Send the file to someone: [Handing a panel to someone else](scenes-and-viewport.md#handing-a-panel-to-someone-else).

## The Slate component

| Input | Meaning |
| --- | --- |
| **Show** (S) | `True` shows the Slate window, `False` hides it. Default `True`. |
| **Tab** (T) | Name of the tab the **Capture** input captures into. Default `Main`. |
| **Capture** (C) | When `True`, captures the objects selected on the canvas into that tab. |
| **Clear** (X) | When `True`, removes every row, group and scene from the panel. |
| **Reset** (R) | When `True`, does a full reset: no scenes, one blank tab, one pane, one workspace, and the window back at its default size. |

| Output | Meaning |
| --- | --- |
| **Log** (L) | Recent events, such as what the last capture picked up. |
| **State** (S) | What is currently captured for this file: file name, item counts, last save time. |

**Clear** and **Reset** act as soon as their input is `True`. Connect a Button to them, not a Toggle, so they do not fire again on every solution.

There is one Slate window. It follows the active Grasshopper file: when you switch to another open file, the window shows that file's panel, and hides if the file has no Slate component.
