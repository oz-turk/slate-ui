using System.Text.Json;

namespace Slate.Bridge;

public static class SlateEvent
{
    public static string SliderAdded(string tabId, string id, string name, double min, double max, double value, int decimalPlaces, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "slider_added", tabId, id, name, min, max, value, decimalPlaces, groupId });

    // A captured GH group: sent before its members, which then carry id as their groupId.
    // sourceId is the GH group's InstanceGuid, so JS can reuse a Slate group
    // already made from the same GH group instead of opening a second one.
    public static string GroupAdded(string tabId, string id, string name, string? color, string? groupId, string sourceId) =>
        JsonSerializer.Serialize(new { type = "group_added", tabId, id, name, color, groupId, sourceId });

    public static string ToggleAdded(string tabId, string id, string name, bool value, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "toggle_added", tabId, id, name, value = value ? 1 : 0, groupId });

    public static string ButtonAdded(string tabId, string id, string name, bool value, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "button_added", tabId, id, name, value = value ? 1 : 0, groupId });

    // Pancake plugin's "True Only Button" — same ButtonDown shape as core GH_ButtonObject,
    // kept as its own wire type so it round-trips through RestoreState correctly.
    public static string PancakeButtonAdded(string tabId, string id, string name, bool value, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "pancakeButton_added", tabId, id, name, value = value ? 1 : 0, groupId });

    public static string ValueListAdded(string tabId, string id, string name, IEnumerable<string> options, object value, bool multiSelect, bool cycle, bool loop, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "valueList_added", tabId, id, name, options, value, multiSelect, cycle, loop, groupId });

    public static string PanelAdded(string tabId, string id, string name, string text, bool readOnly, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "panel_added", tabId, id, name, value = text, readOnly, groupId });

    public static string ItemPickerAdded(string tabId, string id, string name, IEnumerable<string> options, int selectedIndex, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "itemPicker_added", tabId, id, name, options, value = selectedIndex, groupId });

    public static string ColourPickerAdded(string tabId, string id, string name, string hex, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "colourPicker_added", tabId, id, name, value = hex, groupId });

    // GH_MultiDimensionalSlider — value is the (x, y) pair, xMin..yMax are the
    // X/Y domains. Z (3D mode) is deliberately not part of v1.
    public static string MdSliderAdded(string tabId, string id, string name, double x, double y, double xMin, double xMax, double yMin, double yMax, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "mdSlider_added", tabId, id, name, value = new { x, y }, xMin, xMax, yMin, yMax, groupId });

    // GH_GraphMapper — state is { typeId, grips: [{x,y,c}], path: [[x,y]...], locked };
    // types is the full list of graph types GH knows (native + third-party), so
    // the row can offer the same type picker as the canvas right-click menu.
    public static string GraphMapperAdded(string tabId, string id, string name, object state, IEnumerable<object> types, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "graphMapper_added", tabId, id, name, value = state, types, groupId });

    // GH_Timer ("Trigger") — interval's sign IS the mode (negative = Manual,
    // positive = cyclic, value = ms); intervalString is GH's own formatted
    // display text ("1 second", "----------" for Manual), sent so Slate never
    // has to reimplement that formatting for the initial/native-driven state.
    public static string TriggerAdded(string tabId, string id, string name, int interval, string intervalString, bool lockTargets, bool paused, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "trigger_added", tabId, id, name, interval, intervalString, lockTargets, paused, groupId });

    // Native "Custom Preview" (GH_CustomPreviewComponent): four independent
    // native properties - preview (!Hidden), render (IncludeInRender),
    // enabled (!Locked) and the viewport name filter.
    public static string CustomPreviewAdded(string tabId, string id, string name, bool preview, bool render, bool enabled, string filter, string? colour, bool colourLinked, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "customPreview_added", tabId, id, name, preview, render, enabled, filter, colour, colourLinked, groupId });

    // Rhino 8's native "Custom Curve Preview": the same row (variant "curve")
    // with a linetype in place of the viewport filter and no Render flag.
    // linetypes = the names the row's list offers.
    public static string CurvePreviewAdded(string tabId, string id, string name, bool preview, bool enabled, string? colour, bool colourLinked, string linetype, bool linetypeLinked, List<string> linetypes, Dictionary<string, string> linetypeDashes, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "customPreview_added", variant = "curve", tabId, id, name, preview, enabled, colour, colourLinked, linetype, linetypeLinked, linetypes, linetypeDashes, groupId });

    public static string CurvePreviewUpdated(string id, string name, bool preview, bool enabled, string? colour, bool colourLinked, string linetype, bool linetypeLinked, List<string> linetypes, Dictionary<string, string> linetypeDashes) =>
        JsonSerializer.Serialize(new { type = "customPreview_update", variant = "curve", id, name, preview, enabled, colour, colourLinked, linetype, linetypeLinked, linetypes, linetypeDashes });

    public static string CustomPreviewUpdated(string id, string name, bool preview, bool render, bool enabled, string filter, string? colour, bool colourLinked) =>
        JsonSerializer.Serialize(new { type = "customPreview_update", id, name, preview, render, enabled, filter, colour, colourLinked });

    // Native "Data Dam" (Grasshopper.Kernel.Components.GH_DataDamComponent) —
    // unlike GH_Timer this is a genuine data-carrying GH_Component, but it's
    // captured the same "not an IGH_Param" way. mode is "always"/"never"/"delay"
    // (mirrors the native right-click Mode/Delay submenu, which is one preset
    // list, not two separate controls — see yapilacaklar/data-dam-capture.md);
    // delayLabel is our own formatted text (no native IntervalString-style
    // property exists here) so JS never reimplements "X seconds" formatting.
    // gateLinked/gateName describe the optional Select Gate link — always
    // false/null on a fresh capture. transferPossible mirrors the native
    // property of the same name (true = there's new input data the dam
    // hasn't sent out yet) — JS uses it to swap the release icon and disable
    // the button the same way native dims its own click target and changes
    // its tooltip when there's nothing to do (see datadam_fire's own
    // TransferPossible check in SlateWindow.cs for the matching backend half).
    public static string DataDamAdded(string tabId, string id, string name, string mode, double delaySeconds, string delayLabel, bool transferPossible, bool gateLinked, string? gateName, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "dataDam_added", tabId, id, name, mode, delaySeconds, delayLabel, transferPossible, gateLinked, gateName, groupId });

    // Periodic push (OnDocSolutionEnd, same PushTriggerUpdates reasoning) —
    // catches Mode/Delay/name changes made directly on the native canvas, and
    // a gate source's own rename or deletion (gateLinked flips false once its
    // source is gone — see PushDataDamGateUpdates). Never carries gateId: the
    // link itself only ever changes via an explicit Select Gate action
    // (DataDamGateSelected), not from anything a solve alone could cause.
    public static string DataDamUpdated(string id, string name, string mode, double delaySeconds, string delayLabel, bool transferPossible, bool gateLinked, string? gateName) =>
        JsonSerializer.Serialize(new { type = "dataDam_update", id, name, mode, delaySeconds, delayLabel, transferPossible, gateLinked, gateName });

    // One-shot reply to "datadam_select_gate" — the only message that carries
    // gateId, because that id is pure Slate bookkeeping with no live GH
    // counterpart (like GeometryParamAdded's "internalize"): RestoreState can't
    // refresh it from anywhere, so JS persists it explicitly (see App.svelte's
    // handler calling postStateSnapshot right after this one, unlike
    // dataDam_update above which never does).
    public static string DataDamGateSelected(string id, bool gateLinked, string? gateName, string? gateId) =>
        JsonSerializer.Serialize(new { type = "dataDam_gate_selected", id, gateLinked, gateName, gateId });

    public static string HumanValueListAdded(string tabId, string id, string name, IEnumerable<string> options, object value, bool multiSelect, bool cycle, bool loop, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "humanValueList_added", tabId, id, name, options, value, multiSelect, cycle, loop, groupId });

    // Native geometry-holding param (Point/Curve/Brep/Mesh/Surface/SubD/Box/
    // generic Geometry) — geomKind is the wire "kind" string SlateWindow's
    // TryGetGeometryParamKind maps concrete Param_* classes to. "internalize"
    // is deliberately absent here — it's a pure UI preference with no live GH
    // counterpart, so JS defaults it itself and owns it from then on. "wired"
    // (SourceCount > 0) tells JS to disable the Pick button — the param's data
    // comes from its own upstream source, so a pick would just be overwritten
    // on the next solve; Internalize disconnects the source and clears it.
    public static string GeometryParamAdded(string tabId, string id, string name, string geomKind, int count, bool wired, string? groupId = null) =>
        JsonSerializer.Serialize(new { type = "geometryParam_added", tabId, id, name, geomKind, count, wired, groupId });

    // Sent after a "geometry_pick"/"geometry_internalize_change" round trip,
    // and on every solve for a captured param (catches deletion/rename made
    // directly on the canvas, same reasoning as PushTriggerUpdates). geomKind
    // can't change from any of these; internalize is JS-owned and never
    // echoed back. wired — see GeometryParamAdded — flips back to false once
    // an Internalize disconnects the param's source, re-enabling Pick.
    public static string GeometryParamUpdated(string id, string name, int count, bool wired) =>
        JsonSerializer.Serialize(new { type = "geometryParam_updated", id, name, count, wired });

    // Native "Param Viewer" (Grasshopper.Kernel.Special.GH_ParamViewer). `tree`
    // is a generic { kids: [...] } (grouping level) / { count } (real branch)
    // shape built from GH's own GraphicTree (see BuildParamViewerTree in
    // SlateWindow.cs) — not GH-specific, so the front end's sunburst/layout
    // code isn't tied to this one capture path. See yapilacaklar/data-tree-editor.md.
    //
    // The same row type also carries a captured native Path Mapper
    // (`source` = "mapper", `mapping` = its Lexers as {source,target} pairs) —
    // for a plain Param Viewer both stay null/absent. See data-tree-editor.md.
    public static string ParamViewerAdded(string tabId, string id, string name, object tree, string? groupId = null,
        string? source = null, object? mapping = null) =>
        JsonSerializer.Serialize(new { type = "paramViewer_added", tabId, id, name, tree, groupId, source, mapping });

    // Periodic push (OnDocSolutionEnd) — a Param Viewer's tree changes
    // whenever its wired source's data changes, same "recompute every solve"
    // reasoning as PanelTextUpdated.
    public static string ParamViewerUpdated(string id, string name, object tree, object? mapping = null) =>
        JsonSerializer.Serialize(new { type = "paramViewer_update", id, name, tree, mapping });

    // Reply to "paramViewer_request_items" (Data Tree Explorer's leaf item
    // view, drilling all the way into a real branch's actual values, not just
    // its count) — fetched fresh per request, never cached/stored on the C#
    // side. `path` is echoed back unchanged so JS can key its own item cache
    // without needing to serialize the path itself.
    public static string ParamViewerItemsResult(string id, IEnumerable<int> path, IEnumerable<string> items) =>
        JsonSerializer.Serialize(new { type = "paramViewer_items_result", id, path, items });

    // Reply to Pane's "sort_positions_request" (right-click Sort: Canvas
    // Position) — live GH bounds-left, pivot Y + bounds width per requested id, as [left, y, width]. Computed fresh
    // for this one round trip; never stored on the C# or JS side.
    public static string IconsResult(IDictionary<string, string> keys, IDictionary<string, string> images) =>
        JsonSerializer.Serialize(new { type = "icons_result", keys, images });

    // Settings > Show icons: the per-type list (guid, name, group, icon PNG).
    public static string IconCatalogResult(IEnumerable<object> items) =>
        JsonSerializer.Serialize(new { type = "icon_catalog_result", items });

    public static string SortPositionsResult(string tabId, IDictionary<string, float[]> positions) =>
        JsonSerializer.Serialize(new { type = "sort_positions_result", tabId, positions });

    // Strata tab (StrataLink): available = the plugin is installed; status = its own JSON
    // (Strata.GH.Api.Status), passed through untouched, null for a plain availability probe.
    public static string StrataStatus(bool available, string? statusJson)
    {
        JsonElement? status = null;
        if (statusJson != null)
        {
            try { using var d = JsonDocument.Parse(statusJson); status = d.RootElement.Clone(); } catch { }
        }
        return JsonSerializer.Serialize(new { type = "strata_status", available, status });
    }

    // Strata activity (Strata.GH.Api.Activity): its own JSON passed through untouched, null
    // when the installed Strata has no such member.
    public static string StrataActivity(string? activityJson)
    {
        JsonElement? activity = null;
        if (activityJson != null)
        {
            try { using var d = JsonDocument.Parse(activityJson); activity = d.RootElement.Clone(); } catch { }
        }
        return JsonSerializer.Serialize(new { type = "strata_activity", activity });
    }

    // Strata analysis: supported = the installed Strata can analyse; analysis = its own JSON
    // (Strata.GH.Api.Analysis), passed through untouched; result = the JSON of an Analyse()
    // call that just ran, else null.
    public static string StrataAnalysis(bool supported, string? analysisJson, string? resultJson)
    {
        static JsonElement? Parse(string? json)
        {
            if (json == null) return null;
            try { using var d = JsonDocument.Parse(json); return d.RootElement.Clone(); } catch { return null; }
        }
        return JsonSerializer.Serialize(new { type = "strata_analysis", supported, analysis = Parse(analysisJson), result = Parse(resultJson) });
    }

    public static string ZoomChanged(double factor) =>
        JsonSerializer.Serialize(new { type = "zoom_changed", factor });

    // Ground-truth Alt state, polled via GetAsyncKeyState — see the poll
    // timer in SlateWindow.cs for why the DOM's own keydown/keyup can't be
    // trusted for this on its own.
    public static string AltStateChanged(bool held) =>
        JsonSerializer.Serialize(new { type = "alt_state", held });

    // Ground-truth 'c'/'x' hotkey trigger, polled via GetAsyncKeyState — same
    // reasoning as AltStateChanged, see the poll timer in SlateWindow.cs.
    public static string CaptureHotkey() =>
        JsonSerializer.Serialize(new { type = "capture_hotkey" });

    public static string DeleteHotkey() =>
        JsonSerializer.Serialize(new { type = "delete_hotkey" });

    public static string GroupHotkey() =>
        JsonSerializer.Serialize(new { type = "group_hotkey" });

    // Ctrl+Space: maximize/restore the pane under the cursor. x/y are the
    // cursor in device px from the WebView's client origin.
    public static string MaximizeHotkey(int x, int y) =>
        JsonSerializer.Serialize(new { type = "maximize_hotkey", x, y });

    // 'F' over a viewport: frame what's focused there. id = the viewport tab.
    public static string ZoomFocusHotkey(string id) =>
        JsonSerializer.Serialize(new { type = "zoomfocus_hotkey", id });

    public static string Cleared() =>
        JsonSerializer.Serialize(new { type = "cleared" });

    // Unlike Cleared (empties sliders/groups but keeps tabs/panes/workspaces),
    // Reset drops the whole layout back to one empty workspace/pane/tab.
    public static string Reset() =>
        JsonSerializer.Serialize(new { type = "reset" });
}
