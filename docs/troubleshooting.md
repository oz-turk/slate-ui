# Troubleshooting

## Installing and loading

**The Slate component does not appear in Grasshopper.**
If you installed by copying files, `Slate.gha` needs its dependency DLLs (WebView2 and others) in the same folder. Copying `Slate.gha` alone fails to load. Install from Rhino's Package Manager (`_PackageManager`, search for "Slate"), or copy the whole folder.

**The window opens but stays blank.**
Slate's interface runs in the Microsoft Edge WebView2 Runtime. Windows 10 and 11 normally include it. If it is missing, install it from [Microsoft's WebView2 page](https://developer.microsoft.com/microsoft-edge/webview2/) and restart Rhino.

**macOS.**
Slate is Windows only.

## The window

**The Slate window does not show.**
Check, in this order:

1. The file has a Slate component on the canvas.
2. The component's **Show** input is `True`.
3. The file is the active Grasshopper document. The window follows the active file and hides for files without a Slate component.

**The window is off-screen.**
Close the file and open it again. The window is fitted to a visible screen when a file opens.

**The layout is beyond repair.**
Try `Ctrl`+`Z` in Slate first. As a last resort, set the Slate component's **Reset** input to `True` once: it clears the panel back to one blank tab and deletes the scenes.

**The window flickers while I resize it from the left or top edge.**
This comes from how WebView2 redraws during a live resize. It is cosmetic.

## Capturing

**Pressing `c` does nothing.**

- You are in Preview mode. Press `Tab` to switch to Edit mode.
- The mouse is not over a Slate pane.
- Nothing is selected on the Grasshopper canvas, or the selected objects are of a type Slate cannot capture. See the list in [Controls](controls.md#what-can-be-captured).
- The object is already captured, possibly in another tab or workspace. An object is captured once by default and a second capture is skipped without a message. Alt-drag the existing row to make a copy, or turn on **Allow multiple captures of the same parameter** in the settings.
- The active tab is a viewport tab. Switch to a normal tab.

**A row has the wrong name.**
Rows take their name from the Grasshopper object. Rename the object on the canvas; the row updates on the next solution.

## Values and saving

**I closed the file and my panel changes were lost.**
The panel is saved with the `.gh` file, so the file has to be saved. Use `Ctrl`+`S` in the Slate window or save in Grasshopper.

**`Ctrl`+`S` or `Ctrl`+`Z` did the wrong thing.**
These go to whichever window has focus. With the Slate window active, `Ctrl`+`S` saves the Grasshopper file and `Ctrl`+`Z` steps back through Slate's own history (captures, layout, values changed in Slate). With Grasshopper active, they are Grasshopper's own commands.

**Sliders feel slow.**
Slate waits for each Grasshopper solution to finish before it sends the next value, so a slider is as fast as the definition. The status bar shows the last solution time. For heavy definitions, put a Data Dam in front of the slow part and capture it; see [Data Dam](controls.md#data-dam).

## Known limitations

- **Viewport tab, Rendered display mode:** curves and the axes icon are not drawn. Other display modes are not affected.
- **Graph Mapper:** Grasshopper's Default, No graph and Lock menu commands are not available in the row. A locked mapper is respected.
- **Path Mapper:** removing empty branches and renumbering (prune) is not supported from the graph.
- **Panel headings:** a panel is recognised as a heading when it is captured. Adding `#` to an already captured panel does not turn it into one.

## Reporting a problem

Open an issue on the [GitHub repository](https://github.com/oz-turk/slate-ui/issues), or post in the [Slate thread on the McNeel forum](https://discourse.mcneel.com/t/slate-a-modern-control-panel-for-grasshopper-human-ui-alternative/222879), with:

- the Slate version from the status bar, including the part in brackets,
- your Rhino version,
- what you did and what happened.

For problems with window size or position, right-click the Slate component and turn on **Debug logging** before you reproduce the problem. Extra detail is then written to the component's **Log** output.
