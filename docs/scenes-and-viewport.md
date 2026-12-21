# Scenes and viewport

## Scenes

A scene is a named snapshot of control values. Use scenes to keep design options and switch between them with one click.

Open the **Scenes** menu in the top toolbar. It works the same in Edit and Preview mode.

| Action | How |
| --- | --- |
| Save the current values as a new scene | Type a name and click **Save** or press `Enter` |
| Apply a scene | Click its name |
| Overwrite a scene with the current values | Click the overwrite button next to it |
| Rename | Double-click the name. This also applies the scene. |
| Delete | Click the scene's `×` |

Applying a scene sets all its values at once and runs a single Grasshopper solution. A spinner shows on the Scenes button until that solution has finished. If a control that the scene holds a value for is no longer in the panel, the menu says how many were not found and applies the rest.

![Applying saved scenes from the Scenes menu](./media/11a-scenes-apply.gif)

**Seeing what changed.** When the live values no longer match the active scene, a dot appears next to the scene's name. Turn on **Show changes** in the Scenes menu to also put a dot next to each control that differs.

![Changing values until the scene shows as modified, then overwriting it](./media/11b-scenes-overwrite.gif)

**What a scene stores.** Values of these rows:

- Number Sliders
- Boolean Toggles
- Value Lists (in check list mode, the whole set of ticked items), Item Pickers and Item Selectors
- Colour Swatches
- MD Sliders
- Graph Mappers: the graph type and the grip positions
- Panels you type into
- Custom Previews: whether the preview is shown (the eye), and each row's **Isolate** and **Show Only in This Workspace** states. Focus is not stored.

Other rows (buttons, panels fed by a wire, geometry parameters, Triggers, Data Dams and the rest) are not part of a scene and keep their current state when a scene is applied.

Scenes are saved in the `.gh` file, together with which one is active.

Scenes saved in an older version of Slate did not record check lists or previews. When such a file is first opened, each of its scenes takes the state those controls have at that moment.

## Viewport tab

A viewport tab is a live Rhino viewport inside a Slate pane, so the model sits next to its controls in one window.

To make one, switch to a tab you want to use for it (an empty one, usually), right-click the pane and choose **Viewport Tab**. Choose it again to turn the tab back into a normal tab.

![A viewport tab next to the controls, with Focus](./media/12-viewport.gif)

**Navigation**

| Action | Result |
| --- | --- |
| Right-drag | Orbit. In a parallel view (Top, Front and so on): pan. |
| `Shift` + right-drag | Pan |
| `Ctrl`+`Shift` + right-drag | Orbit in a parallel view |
| `Ctrl` + right-drag | Zoom |
| Mouse wheel | Zoom |
| `F` | Zoom to the focused previews, or to the whole model when nothing is focused |
| Right-click without dragging | The pane's right-click menu |
| `Ctrl`+`Space` | Maximise the pane, or restore it |

**Buttons.** Each viewport tab has three buttons in its top-left corner, with its own settings:

- **View menu:** the view (Perspective, Two-Point, Top, Bottom, Front, Back, Left, Right), perspective or parallel projection, **Zoom Extents**, **Zoom to Focus**, and two switches:
  - **Wheel Zoom at Cursor:** the wheel zooms toward the mouse position. When it is off, the wheel zooms toward the focused object.
  - **Locked:** blocks navigation so the view cannot be moved by accident.
- **Display menu:** the display mode, and switches for **Grid**, **CPlane Axes** and **World Axes**.
- **Focus button** (the target icon): turns Focus on or off for this viewport only. Off, the viewport moves freely and ignores Focus clicks; click the button or press `F` to zoom to the focused previews and turn it back on.

The camera and all these settings are saved in the `.gh` file, per viewport tab.

**Focus.** A [Custom Preview](controls.md#custom-preview) row has a **Focus** button. Clicking it frames that geometry in every viewport tab that has Focus on, and makes it the centre that orbiting turns around. Applying a scene also zooms the viewport tabs to the focused preview.

A viewport tab shows no rows. Rows the tab already had are kept and come back when you turn it into a normal tab again.

## Handing a panel to someone else

The panel is saved in the `.gh` file: layout, workspaces, scenes and viewport tabs. Send the file and the panel goes with it.

The recipient needs:

- **Slate**, in your version or a newer one (Rhino's Package Manager).
- **The other plug-ins the definition uses.**
- **Windows.** Slate does not run on macOS.

The file opens on the workspace that was active when you saved.
