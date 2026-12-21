using GH_IO.Serialization;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Special;
using Slate.Bridge;
using System.Drawing;
using System.Windows.Forms;

namespace Slate.Components;

public class SlatePanel : GH_Component
{
    public SlatePanel()
        : base("Slate", "Slate",
               "Modern parametric UI panel. Select sliders on canvas then Capture.",
               "Slate", "UI")
    { }

    public override Guid ComponentGuid => new Guid("F1E2D3C4-B5A6-7890-FEDC-BA9876543210");
    public override GH_Exposure Exposure => GH_Exposure.primary;

    protected override Bitmap Icon =>
        Bridge.SlateLogo.ToBitmap(24, Bridge.SlateLogo.CanvasOutline, Bridge.SlateLogo.CanvasFill);

    protected override void RegisterInputParams(GH_InputParamManager pManager)
    {
        pManager.AddBooleanParameter("Show",    "S", "True = show window, False = hide",           GH_ParamAccess.item, true);
        pManager.AddTextParameter   ("Tab",     "T", "Tab path (use / for nesting)",               GH_ParamAccess.item, "Main");
        pManager.AddBooleanParameter("Capture", "C", "Capture selected sliders into the tab",      GH_ParamAccess.item, false);
        pManager.AddBooleanParameter("Clear",   "X", "Clear all sliders from the panel",           GH_ParamAccess.item, false);
        pManager.AddBooleanParameter("Reset",   "R", "Full reset: clears tabs/panes/workspaces back to one blank tab and snaps the window back to its default size/position", GH_ParamAccess.item, false);
    }

    protected override void RegisterOutputParams(GH_OutputParamManager pManager)
    {
        pManager.AddTextParameter("Log", "L", "Status", GH_ParamAccess.item);
        pManager.AddTextParameter("State", "S", "What's currently captured for this document — file name, item counts, last save time. Always current, unlike Log (which only shows recent events).", GH_ParamAccess.item);
    }

    // Cached ui_state/geometry read from the file, held here until
    // AddedToDocument knows which GH_Document it belongs to (see
    // SlateWindow.SeedDocumentState / SeedDocumentGeometry).
    private string? _savedUiState;
    private System.Drawing.Size?  _savedWinSize;
    private System.Drawing.Point? _savedWinLocation;
    private bool?                 _savedWinMaximized;

    // Last "Show" input value seen in SolveInstance — read by
    // SlateWindow.OnActiveDocumentChanged to decide whether to show/hide the
    // window when this component's document becomes the active tab, without
    // forcing a fresh solve just from switching tabs.
    public bool LastShowValue { get; private set; } = true;

    public override bool Write(GH_IWriter writer)
    {
        var doc = OnPingDocument();
        var state = SlateWindow.GetSerializedState(doc);
        SlateWindow.LogWriteSummary(doc, state); // dedup fingerprint must see the unstamped content
        if (state != null) writer.SetString("ui_state", SlateWindow.StampSavedAt(doc, state)!); // non-null: state is non-null here

        var size      = SlateWindow.GetWindowSize(OnPingDocument());
        var loc       = SlateWindow.GetWindowLocation(OnPingDocument());
        var maximized = SlateWindow.GetWindowMaximized(OnPingDocument());
        if (size is System.Drawing.Size sz)
        {
            writer.SetInt32("win_w", sz.Width);
            writer.SetInt32("win_h", sz.Height);
        }
        if (loc is System.Drawing.Point pt)
        {
            writer.SetInt32("win_x", pt.X);
            writer.SetInt32("win_y", pt.Y);
        }
        writer.SetBoolean("win_maximized", maximized);
        SlateWindow.DebugLogGeometry($"Write: doc={doc?.DisplayName} saving size={size} loc={loc} maximized={maximized}");

        return base.Write(writer);
    }

    public override bool Read(GH_IReader reader)
    {
        if (reader.ItemExists("ui_state"))
        {
            _savedUiState = reader.GetString("ui_state");
            SlateWindow.PendingFileState = _savedUiState;
            SlateWindow.NeedsFileRestore = true;
        }
        if (reader.ItemExists("win_w") && reader.ItemExists("win_h"))
        {
            _savedWinSize = new System.Drawing.Size(reader.GetInt32("win_w"), reader.GetInt32("win_h"));
            SlateWindow.PendingWindowSize = _savedWinSize;
        }
        if (reader.ItemExists("win_x") && reader.ItemExists("win_y"))
        {
            _savedWinLocation = new System.Drawing.Point(reader.GetInt32("win_x"), reader.GetInt32("win_y"));
            SlateWindow.PendingWindowLocation = _savedWinLocation;
        }
        if (reader.ItemExists("win_maximized"))
        {
            _savedWinMaximized = reader.GetBoolean("win_maximized");
            SlateWindow.PendingWindowMaximized = _savedWinMaximized;
        }
        SlateWindow.DebugLogGeometry($"Read: file had size={_savedWinSize} loc={_savedWinLocation} maximized={_savedWinMaximized}");
        return base.Read(reader);
    }

    public override void AddedToDocument(GH_Document document)
    {
        SlateWindow.SeedDocumentState(document, _savedUiState);
        SlateWindow.SeedDocumentGeometry(document, _savedWinSize, _savedWinLocation, _savedWinMaximized);
        SlateWindow.HostComponent = this;
        SlateWindow.SyncToDocument(document, deferIfRestoring: true);
        // `document` may be a throwaway copy (clipboard paste, cluster, a
        // script reading the file) rather than a file on the canvas — checked
        // one tick later, once a real file would have been registered.
        SlateWindow.DeferReleaseUnregisteredHost();
        base.AddedToDocument(document);
    }

    public override void RemovedFromDocument(GH_Document document)
    {
        // Guard against a stale call clobbering a document that's already
        // become active again by the time this fires (e.g. closing a
        // background tab: GH tears down its objects, including this panel,
        // AFTER the canvas has already switched focus back and re-synced
        // HostDocument to the now-active tab). Without this check, hiding
        // the window and nulling HostDocument here re-hides a window that
        // was just correctly shown for a DIFFERENT document.
        if (SlateWindow.HostDocument != document) { base.RemovedFromDocument(document); return; }

        // Another Slate panel is still in this document (this one was a
        // pasted or duplicated copy): the window stays, handed to that panel.
        // Hiding here left the file with a panel on the canvas and no window.
        var remaining = document.Objects.OfType<SlatePanel>().FirstOrDefault(p => p != this);
        if (remaining != null)
        {
            if (SlateWindow.HostComponent == this) SlateWindow.HostComponent = remaining;
            base.RemovedFromDocument(document);
            return;
        }

        // Deferred (not an immediate Hide()) — see SlateWindow.DeferHide's own
        // comment: lets a same-stack OnActiveDocumentChanged (switching back
        // to another open tab) claim the window first, so a closed tab's
        // teardown doesn't cause a visible hide/reshow flicker.
        SlateWindow.DeferHide(document);
        SlateWindow.HostComponent = null;
        base.RemovedFromDocument(document);
    }

    // Not persisted (Write/Read don't touch it) and not per-document — a
    // single process-wide switch, on purpose: this is a throwaway
    // troubleshooting aid, not a setting anyone should need to remember
    // between sessions or ship captured in a saved .gh.
    public override void AppendAdditionalMenuItems(ToolStripDropDown menu)
    {
        Menu_AppendItem(menu, "Debug logging", (s, e) => SlateWindow.DebugLogging = !SlateWindow.DebugLogging,
            true, SlateWindow.DebugLogging);
        base.AppendAdditionalMenuItems(menu);
    }

    protected override void SolveInstance(IGH_DataAccess DA)
    {
        bool   show    = true;
        string tab     = "Main";
        bool   capture = false;
        bool   clear   = false;
        bool   reset   = false;

        DA.GetData(0, ref show);
        DA.GetData(1, ref tab);
        DA.GetData(2, ref capture);
        DA.GetData(3, ref clear);
        DA.GetData(4, ref reset);

        LastShowValue = show;

        // Drain log messages queued by SlateWindow
        var logLines = new System.Text.StringBuilder();
        while (SlateWindow.LogQueue.TryDequeue(out var line))
            logLines.AppendLine(line);
        string log = logLines.ToString();

        void UiWork()
        {
            if (reset)
            {
                SlateWindow.GetOrCreate().HardResetAll();
                log += "Reset. ";
            }
            else if (clear)
            {
                SlateWindow.GetOrCreate().ClearAll();
                log += "Cleared. ";
            }

            if (capture)
            {
                var doc = OnPingDocument();
                // Canvas order — columns left to right, top to bottom within each
                // (see CanvasOrder) — rather than doc.Objects' internal (creation)
                // order, and rather than grouping by type first: mixed-type
                // selections capture interleaved exactly as they sit on the canvas.
                var selected = CanvasOrder.Sort(
                    doc?.Objects.Where(o => o.Attributes?.Selected == true)
                        ?? Enumerable.Empty<IGH_DocumentObject>());

                int sliderCount = 0, toggleCount = 0, buttonCount = 0, valueListCount = 0, panelCount = 0,
                    itemPickerCount = 0, humanListCount = 0, colourPickerCount = 0, pancakeButtonCount = 0, triggerCount = 0,
                    geometryParamCount = 0, dataDamCount = 0, customPreviewCount = 0, paramViewerCount = 0, pathMapperCount = 0, mdSliderCount = 0, graphMapperCount = 0;

                if (selected.Count == 0)
                    log += "Nothing selected.";
                else
                {
                    var win = SlateWindow.GetOrCreate();
                    foreach (var o in selected)
                    {
                        if (o is GH_NumberSlider s)            { win.AddSlider(tab, s); sliderCount++; }
                        else if (o is GH_BooleanToggle t)       { win.AddToggle(tab, null, t); toggleCount++; }
                        else if (o is GH_ButtonObject b)        { win.AddButton(tab, null, b); buttonCount++; }
                        else if (o is GH_ValueList v)           { win.AddValueList(tab, null, v); valueListCount++; }
                        else if (o is GH_Panel p)               { win.AddPanel(tab, null, p); panelCount++; }
                        else if (o is GH_ItemPicker ip)         { win.AddItemPicker(tab, null, ip); itemPickerCount++; }
                        else if (SlateWindow.IsHumanValueList(o) && o is IGH_Param h)          { win.AddHumanValueList(tab, null, h); humanListCount++; }
                        else if (o is GH_ColourSwatch c)        { win.AddColourPicker(tab, null, c); colourPickerCount++; }
                        else if (o is GH_MultiDimensionalSlider md) { win.AddMdSlider(tab, null, md); mdSliderCount++; }
                        else if (o is GH_GraphMapper gm) { win.AddGraphMapper(tab, null, gm); graphMapperCount++; }
                        else if (SlateWindow.IsPancakeTrueOnlyButton(o) && o is IGH_Param pb)  { win.AddPancakeTrueOnlyButton(tab, null, pb); pancakeButtonCount++; }
                        else if (o is GH_Timer tr)              { win.AddTrigger(tab, null, tr); triggerCount++; }
                        else if (o is Grasshopper.Kernel.Special.GH_PathMapper pm) { win.AddPathMapper(tab, null, pm); pathMapperCount++; }
                        else if (o is IGH_Param gp && gp.SourceCount == 0 && SlateWindow.TryGetGeometryParamKind(gp, out var gpKind))
                                                                 { win.AddGeometryParam(tab, null, gp, gpKind); geometryParamCount++; }
                        else if (o is Grasshopper.Kernel.Components.GH_DataDamComponent dd)
                                                                 { win.AddDataDam(tab, null, dd); dataDamCount++; }
                        else if (o is Grasshopper.Kernel.Components.GH_CustomPreviewComponent cpc)
                                                                 { win.AddCustomPreview(tab, null, cpc); customPreviewCount++; }
                        else if (SlateWindow.IsCurvePreview(o))  { win.AddCurvePreview(tab, null, (IGH_Component)o); customPreviewCount++; }
                        else if (o is GH_ParamViewer pv)        { win.AddParamViewer(tab, null, pv); paramViewerCount++; }
                    }

                    if (sliderCount == 0 && toggleCount == 0 && buttonCount == 0 && valueListCount == 0 && panelCount == 0 && itemPickerCount == 0 && humanListCount == 0 && colourPickerCount == 0 && pancakeButtonCount == 0 && triggerCount == 0 && geometryParamCount == 0 && dataDamCount == 0 && customPreviewCount == 0 && paramViewerCount == 0 && pathMapperCount == 0 && mdSliderCount == 0 && graphMapperCount == 0)
                        log += "Nothing selected.";
                    else
                        log += $"Captured {sliderCount} slider(s), {toggleCount} toggle(s), {buttonCount} button(s), {valueListCount} value list(s), {panelCount} panel(s), {itemPickerCount} item picker(s), {humanListCount} item selector(s), {colourPickerCount} colour picker(s), {mdSliderCount} MD slider(s), {graphMapperCount} graph mapper(s), {pancakeButtonCount} true-only button(s), {triggerCount} trigger(s), {geometryParamCount} geometry param(s), {dataDamCount} data dam(s), {customPreviewCount} custom preview(s), {paramViewerCount} param viewer(s), {pathMapperCount} path mapper(s) → \"{tab}\".";
                }
            }

            if (show) SlateWindow.EnsureVisible();
            else      SlateWindow.HideIfOpen();
        }

        var canvas = Grasshopper.Instances.ActiveCanvas;
        if (canvas != null && canvas.InvokeRequired)
            canvas.Invoke((Action)UiWork);
        else
            UiWork();

        DA.SetData(0, log.TrimEnd());
        DA.SetData(1, SlateWindow.DescribeCurrentState(OnPingDocument()));
    }
}
