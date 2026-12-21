using Grasshopper.GUI.Base;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Components;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Special;
using Grasshopper.Kernel.Types;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using Rhino.Input;
using ObjectType = Rhino.DocObjects.ObjectType;
using ObjRef = Rhino.DocObjects.ObjRef;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;

namespace Slate.Bridge;

public partial class SlateWindow : Form
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    static readonly IntPtr HWND_TOPMOST    = new(-1);
    static readonly IntPtr HWND_NOTOPMOST  = new(-2);
    const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001;
    const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;

    // ── titlebar icon ────────────────────────────────────────────────────────
    // Form.Icon can't be used for this: under net48 (Rhino 7 compat) its
    // getter always substitutes an embedded "wfc.ico" default the moment you
    // touch the property, even mid-assignment, so per-theme swapping via
    // Icon doesn't work reliably across both runtimes. WM_SETICON sent
    // directly bypasses that and lets each theme show its own brand mark
    // (SlateLogo): coloured for light, monochrome for dark — see
    // ApplyTitleBarTheme, which already runs on every theme change.
    [DllImport("user32.dll")] static extern IntPtr SendMessage(
        IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    const int WM_SETICON  = 0x0080;
    const int ICON_SMALL  = 0;
    const int ICON_BIG    = 1;

    // ── Alt key state (corner-drag spanning hint) ───────────────────────────────
    // Windows treats Alt as a "system key" (WM_SYSKEYUP) — its release can get
    // swallowed before ever reaching WebView2's own DOM, especially mid corner-
    // drag, leaving the JS side's keydown/keyup tracking stuck thinking Alt is
    // still held (see CornerHandle.svelte / App.svelte's altHeld store, which
    // already has a pointermove-based self-heal for this — that helps but can't
    // fully cover it, since it only fires on Chromium's own event, delivered
    // through the same shaky path). GetAsyncKeyState reads the OS's live
    // physical key state directly, independent of focus routing or whatever
    // Chromium's internal Alt/menu-mnemonic handling decides to forward, so
    // polling it here and pushing the result to JS sidesteps the problem
    // entirely instead of chasing it symptom by symptom.
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    const int VK_MENU = 0x12;

    private readonly System.Windows.Forms.Timer _altPollTimer = new() { Interval = 30 };
    private readonly System.Windows.Forms.Timer _rangePollTimer = new() { Interval = 400 };
    private bool _altHeld;

    // ── 'c'/'x'/'g' hotkey state (capture / delete / group) ──────────────────────
    // Same underlying problem as Alt above, different trigger: Rhino's own
    // command-line textbox can silently steal keyboard focus from the WebView2
    // over a long session (a general Rhino/Eto focus-routing issue, not
    // specific to this plugin — typing into a GH canvas rename box has the same
    // symptom), so the DOM's own keydown for 'c'/'x'/'g' can go quiet with no
    // visible sign anything's wrong — worse for 'g' specifically, since the GH
    // canvas has its own native "Group" command bound to the same key, so a
    // stolen keydown doesn't just silently no-op, it groups objects on the GH
    // canvas instead. Polled here the same way: GetAsyncKeyState reads live
    // physical key state independent of focus, gated on the mouse actually
    // being over Slate's window (mirrors the hover-based semantics the
    // hotkeys already have on the JS side — this also stops a 'g' typed while
    // deliberately using GH's own canvas shortcut from leaking into Slate) and
    // edge-detected so a held key doesn't repeat-fire every 30ms.
    const int VK_C = 0x43, VK_X = 0x58, VK_G = 0x47;
    private bool _cHeld, _xHeld, _gHeld;
    const int VK_SPACE = 0x20, VK_CONTROL = 0x11;
    private bool _spaceHeld;
    const int VK_F = 0x46, VK_SHIFT = 0x10;
    private bool _fHeld;

    // Icons are cached per (theme, fill colour): the fill follows the user's
    // accent (Settings > Accent), sent from JS as "accent_changed". null = the
    // original blue.
    static readonly Dictionary<(bool dark, int argb), Icon> _iconCache = new();
    Color? _accentIconFill;

    static void ApplyWindowIcon(IntPtr hWnd, bool dark, Color? accentFill = null)
    {
        // Built once and cached — see SlateLogo.ToIcon's own note on the
        // one-time GDI handle cost.
        //
        // The dark variant used to be the SAME colour (0xefefef) for both
        // outline and fill — with zero contrast between the two overlapping
        // squares, the brand mark collapses into a single featureless white
        // blob at 32x16 titlebar-icon scale (confirmed by rendering it in
        // isolation — this is a drawing/colour-contrast issue, not a
        // WM_SETICON/GetHicon() delivery bug like the earlier fixes here
        // assumed). favicon.svg's own dark-theme variant already solved this
        // the right way (light outline + accent-blue fill, see app.css
        // --accent: #74a2ff) — mirrored here instead of true monochrome.
        var fill = accentFill ?? (dark ? Color.FromArgb(0x74, 0xa2, 0xff) : Color.FromArgb(0x5b, 0x8e, 0xf5));
        var key  = (dark, fill.ToArgb());
        if (!_iconCache.TryGetValue(key, out var cached))
        {
            var outline = dark ? Color.FromArgb(0xe8, 0xeb, 0xf0) : Color.FromArgb(0x20, 0x1e, 0x1d);
            cached = _iconCache[key] = SlateLogo.ToIcon(32, outline: outline, fill: fill);
        }

        var icon = cached.Handle;
        SendMessage(hWnd, WM_SETICON, (IntPtr)ICON_SMALL, icon);
        SendMessage(hWnd, WM_SETICON, (IntPtr)ICON_BIG,   icon);

        // WM_SETICON alone doesn't repaint the caption when sent before the
        // window is first shown (e.g. from OnHandleCreated) — DWM hasn't
        // composited the titlebar yet, so the icon silently doesn't appear
        // until something else forces a non-client repaint (which is why it
        // only showed up after a theme toggle before this fix). Force that
        // repaint immediately instead of waiting for one.
        SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    // ── dark title bar (Windows 11) ─────────────────────────────────────────
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(
        IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
    const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    const int DWMWA_BORDER_COLOR            = 34;
    const int DWMWA_CAPTION_COLOR           = 35;
    const int DWMWA_TEXT_COLOR              = 36;

    // COLORREF is 0x00BBGGRR, not RGB — build it from the palette's own tones
    static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    // Colours mirror app.css's --bg/--text for each theme, dark or light.
    void ApplyTitleBarTheme(bool dark)
    {
        var captionColor = dark ? Color.FromArgb(26, 26, 26)   : Color.FromArgb(228, 225, 216);
        var caption = ColorRef(captionColor);
        var text    = ColorRef(dark ? Color.FromArgb(239, 239, 239) : Color.FromArgb(42, 39, 36));
        var enabled = dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref enabled, sizeof(int));
        DwmSetWindowAttribute(Handle, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref caption, sizeof(int));
        DwmSetWindowAttribute(Handle, DWMWA_TEXT_COLOR, ref text, sizeof(int));
        ApplyWindowIcon(Handle, dark, _accentIconFill);

        // Form.BackColor was hardcoded near-black regardless of theme — it's
        // what shows through for a frame before WebView2 has painted (or in
        // any gap around it), so a light-mode session could catch a dark
        // flash there. Mirror it to the same tone as the caption instead.
        BackColor = captionColor;

        // WebView2's OWN default background (shown by Chromium's compositor
        // for any not-yet-painted frame — distinct from Form.BackColor above,
        // which only covers gaps outside the control) was never set, so it
        // defaulted to white. Most visible during a live left/top-edge window
        // drag: unlike right/bottom, that simultaneously moves AND resizes the
        // window, which gives the compositor more to redo per tick and more
        // chances to show an unpainted frame — this doesn't stop that, but
        // makes the flash match the theme instead of flashing white.
        _webView.DefaultBackgroundColor = captionColor;
    }

    string _lastAppliedTheme = "dark";

    // Cross-file default, mirroring uiState.js's own localStorage fallback
    // (readDefaultTheme) but on the native side: a plain text file next to
    // (not inside) the WebView2 profile folder, since that profile's actual
    // localStorage lives in a Chromium leveldb store that isn't meant to be
    // read from outside the browser — parsing it directly would be fragile
    // and break across WebView2 runtime updates. This file is our own,
    // written below whenever a real theme is known.
    static readonly string _themeDefaultFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Slate", "theme.txt");

    // Hardcoding "dark" here and waiting for the async WebView2 → JS → JS-sends-
    // state_snapshot round trip to correct it (via OnMessageFromJs) meant the
    // titlebar/icon only ever matched a persisted "light" theme once that whole
    // chain completed — invisible in practice on Rhino 8, but on Rhino 7 (no
    // bundled WebView2 runtime, see Slate.csproj) that chain can stall or never
    // finish, leaving the bar black and the brand-mark icon missing indefinitely.
    // Reading the theme straight out of already-available state (reopened-in-
    // session snapshot, or the file's persisted ui_state) makes the correct
    // theme apply synchronously, with no dependency on WebView2 ever loading.
    // A file with no ui_state of its own (first Slate session, or a document
    // that predates the theme feature) used to fall straight back to "dark"
    // here regardless of what the user had actually last picked — falling
    // back to _themeDefaultFile instead keeps that case in sync with JS's
    // own cross-file default.
    static string PeekPendingTheme()
    {
        string? json = (HostDocument != null && _uiStateByDoc.TryGetValue(HostDocument, out var s)) ? s : PendingFileState;
        if (json != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("theme", out var th))
                    return th.GetString() ?? ReadThemeDefaultFile();
            }
            catch { /* malformed/legacy state — fall through to the cross-file default */ }
        }
        return ReadThemeDefaultFile();
    }

    static string ReadThemeDefaultFile()
    {
        try
        {
            var t = File.ReadAllText(_themeDefaultFile).Trim();
            // 'beta' theme removed 2026-09-24 — an old file left over from
            // when it existed (2026-09-22..09-24) falls through to "dark".
            return t == "light" ? t : "dark";
        }
        catch { return "dark"; }
    }

    static void WriteThemeDefaultFile(string theme)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_themeDefaultFile)!);
            File.WriteAllText(_themeDefaultFile, theme);
        }
        catch { /* best-effort — worst case is next session's flash comes back */ }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _lastAppliedTheme = PeekPendingTheme();
        _accentIconFill ??= ReadAccentDefaultFile();   // last session's accent, see SlateSplash.cs
        ApplyTitleBarTheme(_lastAppliedTheme != "light");
    }

    private readonly WebView2 _webView = new();
    private readonly Dictionary<string, GH_NumberSlider> _sliders = new();
    private readonly Dictionary<string, GH_BooleanToggle> _toggles = new();
    private readonly Dictionary<string, GH_ButtonObject> _buttons = new();
    private readonly Dictionary<string, GH_ValueList> _valueLists = new();
    private readonly Dictionary<string, GH_Panel> _panels = new();
    private readonly Dictionary<string, GH_ItemPicker> _itemPickers = new();

    // "Item Selector" from the Human plugin — Human.GH_ValueList, structurally
    // a clone of core GH_ValueList (ListItems/SelectItem) but fed by a wired
    // input. Reflected rather than referenced at compile time, so Slate still
    // builds and runs fine on a machine without Human installed.
    private readonly Dictionary<string, IGH_Param> _humanValueLists = new();
    private readonly Dictionary<string, GH_ColourSwatch> _colourPickers = new();
    private readonly Dictionary<string, GH_MultiDimensionalSlider> _mdSliders = new();
    private readonly Dictionary<string, GH_GraphMapper> _graphMappers = new();

    // Pancake plugin's "True Only Button" (Pancake.GH.Params.TrueOnlyBtn) — a
    // GH_Param subclass with the same ButtonDown shape as core GH_ButtonObject,
    // reflected rather than referenced at compile time so Slate still builds
    // and runs fine on a machine without Pancake installed.
    private readonly Dictionary<string, IGH_Param> _pancakeTrueOnlyButtons = new();

    // Native "Trigger" component (Grasshopper.Kernel.Special.GH_Timer) — a
    // plain document object, not an IGH_Param like every other captured
    // control above (no data output; it only fires ExpireTargets() on its
    // wired targets).
    private readonly Dictionary<string, GH_Timer> _triggers = new();

    // Native geometry-holding params (Point/Curve/Brep/Mesh/Surface/SubD/Box/
    // generic Geometry) — IGH_Param like sliders. A wired one (SourceCount > 0)
    // is still captured (so it can be viewed/pinned/baked from Slate) but its
    // "Set Geometry" pick is disabled JS-side (see the "wired" flag on
    // GeometryParamAdded/Updated) since it's driven by its own upstream
    // source — a pick would just be overwritten on the next solve. Internalize
    // (native GH "Internalise data") disconnects the source and bakes the
    // current data in, which drops SourceCount back to 0 and re-enables the
    // pick on the next solve's GeometryParamUpdated. See TryGetGeometryParamKind
    // for the type→kind map.
    private readonly Dictionary<string, IGH_Param> _geometryParams = new();

    // Native "Data Dam" (Grasshopper.Kernel.Components.GH_DataDamComponent) —
    // unlike every entry above it IS a genuine data-carrying GH_Component (own
    // input/output), not an IGH_Param, but it's captured the same "not wired
    // into Slate's slider-value pipeline" way GH_Timer is. See
    // _barika/.../data-dam-capture.md.
    private readonly Dictionary<string, GH_DataDamComponent> _dataDams = new();

    // Native "Custom Preview" (GH_CustomPreviewComponent): Preview (Hidden,
    // inverted), Render (IncludeInRender), Enabled (Locked, inverted) and
    // ViewportFilter are all plain public properties - see the context menu.
    private readonly Dictionary<string, GH_CustomPreviewComponent> _customPreviews = new();

    // Rhino 8's native "Custom Curve Preview" (IOComponents.gha, inputs Curve /
    // Linetype / Colour). Unlike Custom Preview it draws curves in Rendered
    // mode. Not referenced at compile time (Slate builds against Rhino 7), so
    // it is recognised by component id and driven through IGH_Component. In
    // the UI it is a customPreview row with variant "curve".
    private static readonly Guid CurvePreviewGuid = new("eeb8f5d3-2c5e-46bd-a368-10f0f9576fe9");
    private static readonly Guid ContinuousLinetypeId = new("3999bed5-78ee-4d73-a059-032224c6fd55");
    private readonly Dictionary<string, IGH_Component> _curvePreviews = new();

    public static bool IsCurvePreview(object? o) =>
        o is IGH_Component c && c.ComponentGuid == CurvePreviewGuid && c.Params.Input.Count >= 3 && c is IGH_PreviewObject;

    // Either kind of captured preview row, as what the viewports need.
    private bool TryGetPreview(string id, out IGH_PreviewObject preview, out Guid guid)
    {
        if (_customPreviews.TryGetValue(id, out var cp)) { preview = cp; guid = cp.InstanceGuid; return true; }
        if (_curvePreviews.TryGetValue(id, out var cv) && cv is IGH_PreviewObject po) { preview = po; guid = cv.InstanceGuid; return true; }
        preview = null!; guid = Guid.Empty;
        return false;
    }

    // Native "Param Viewer" (Grasshopper.Kernel.Special.GH_ParamViewer) — an
    // IGH_Param whose own value type (GH_StructurePath) isn't the data we
    // actually want; what we read instead is GraphicTree, the recursive
    // structure GH already builds for its own on-canvas fan display (see
    // BuildParamViewerTree). See yapilacaklar/data-tree-editor.md.
    private readonly Dictionary<string, GH_ParamViewer> _paramViewers = new();

    // Native "Path Mapper" (Grasshopper.Kernel.Special.GH_PathMapper) — shares
    // the paramViewer ROW TYPE on the JS side (source = "mapper"), but is the
    // one that can actually rewrite the data: dragging a wedge in the graph
    // regenerates its Lexers (see ApplyPathMapperOrders). Its tree is read
    // from the mapper's OWN VolatileData (the mapped output), not a
    // GraphicTree. See yapilacaklar/data-tree-editor.md.
    private readonly Dictionary<string, GH_PathMapper> _pathMappers = new();

    // Optional "Select Gate" link, one per captured Data Dam id — the source
    // object (Param_Boolean / Param_Integer / GH_Panel, see IsValidGateSource)
    // whose value gates an automatic release. Pure Slate bookkeeping, no
    // native GH concept behind it. _dataDamGateLastValue holds the last-read
    // bool per dam id for the rising-edge check in PushDataDamGateUpdates.
    private readonly Dictionary<string, IGH_Param> _dataDamGates = new();
    private readonly Dictionary<string, bool> _dataDamGateLastValue = new();

    // Gate trigger mode — "once" (rising-edge, fire a single release) or
    // "always" (see PushDataDamGateUpdates: acts like BufferMode.Always for as
    // long as the gate reads true, WITHOUT ever touching the dam's own Mode —
    // deliberately non-destructive, see data-dam-capture.md's "Gate Options"
    // design). Pure Slate bookkeeping, defaults to "once" whenever absent.
    private readonly Dictionary<string, string> _dataDamGateMode = new();

    // Live GH object for an already-captured id — checks every per-type
    // registry above (same set RestoreState re-attaches from). Used for the
    // ephemeral "sort_positions_request" and "goto_request" round trips;
    // never cached or persisted.
    private bool TryGetLiveObject(string id, out IGH_DocumentObject obj)
    {
        if (_sliders.TryGetValue(id, out var sl))          { obj = sl;  return true; }
        if (_toggles.TryGetValue(id, out var tg))           { obj = tg;  return true; }
        if (_buttons.TryGetValue(id, out var bt))           { obj = bt;  return true; }
        if (_valueLists.TryGetValue(id, out var vl))        { obj = vl;  return true; }
        if (_panels.TryGetValue(id, out var pn))            { obj = pn;  return true; }
        if (_itemPickers.TryGetValue(id, out var ip))       { obj = ip;  return true; }
        if (_humanValueLists.TryGetValue(id, out var hv))   { obj = hv;  return true; }
        if (_colourPickers.TryGetValue(id, out var cp))     { obj = cp;  return true; }
        if (_mdSliders.TryGetValue(id, out var md))         { obj = md;  return true; }
        if (_graphMappers.TryGetValue(id, out var gmp))     { obj = gmp; return true; }
        if (_pancakeTrueOnlyButtons.TryGetValue(id, out var pb)) { obj = pb; return true; }
        if (_triggers.TryGetValue(id, out var tr))          { obj = tr;  return true; }
        if (_geometryParams.TryGetValue(id, out var gp))    { obj = gp;  return true; }
        if (_dataDams.TryGetValue(id, out var dd))          { obj = dd;  return true; }
        if (_customPreviews.TryGetValue(id, out var cpv))   { obj = cpv; return true; }
        if (_curvePreviews.TryGetValue(id, out var cvp))    { obj = cvp; return true; }
        if (_paramViewers.TryGetValue(id, out var pvw))     { obj = pvw; return true; }
        if (_pathMappers.TryGetValue(id, out var pmw))      { obj = pmw; return true; }
        obj = null!;
        return false;
    }

    private bool TryGetLivePivot(string id, out System.Drawing.PointF pivot)
    {
        if (TryGetLiveObject(id, out var obj)) { pivot = obj.Attributes.Pivot; return true; }
        pivot = default;
        return false;
    }

    // Param-type icons ("Show icons" setting). Keyed by ComponentGuid so a
    // given object type is converted to PNG once, however many rows use it.
    // null = the object type has no Icon_24x24 (custom/third-party objects).
    private readonly Dictionary<Guid, string?> _iconPngByType = new();

    private string? GetIconDataUri(IGH_DocumentObject obj)
    {
        if (_iconPngByType.TryGetValue(obj.ComponentGuid, out var cached)) return cached;
        string? uri = null;
        try
        {
            var bmp = obj.Icon_24x24;
            if (bmp != null)
            {
                using var ms = new System.IO.MemoryStream();
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                uri = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            }
        }
        catch { /* leave null — row just shows no icon */ }
        return _iconPngByType[obj.ComponentGuid] = uri;
    }

    // Save button / Ctrl+S in the UI: saves the .gh this window belongs to with
    // GH's own document IO (the same path whose Modified flip
    // OnDocModifiedChanged logs). A file that was never saved gets GH's Save As
    // dialog. Runs on the UI thread because Save As shows a dialog.
    private void SaveHostDocument()
    {
        var doc = HostDocument ?? Grasshopper.Instances.ActiveCanvas?.Document;
        if (doc == null) return;
        var io = new Grasshopper.Kernel.GH_DocumentIO(doc);
        bool saved = doc.IsFilePathDefined ? io.Save() : io.SaveAs();
        Log(saved ? $"Saved {doc.FilePath}" : "Save cancelled or failed");
        // Feedback for Slate's own Save button / Ctrl+S (a save of an unchanged
        // file never flips ModifiedChanged, so this is posted directly).
        PostToJs(JsonSerializer.Serialize(new { type = "save_result", ok = saved }));
        PushDocStatus();
    }

    // "Go to" — centres the GH canvas on the captured object at 100% zoom and selects it
    // (GH's own "Jump to" equivalent). Silently ignores an object that's gone
    // from the document (deleted after capture) or that lives in a document
    // other than the one on screen.
    private void GoToObject(string id)
    {
        if (!TryGetLiveObject(id, out var obj)) return;
        var doc    = obj.OnPingDocument();
        var canvas = Grasshopper.Instances.ActiveCanvas;
        if (doc == null || canvas == null || canvas.Document != doc) return;

        doc.DeselectAll();
        obj.Attributes.Selected = true;
        canvas.Viewport.Zoom = 1f;   // 100%
        var b = obj.Attributes.Bounds;
        canvas.Viewport.MidPoint = new System.Drawing.PointF(b.X + b.Width / 2f, b.Y + b.Height / 2f);
        // Setting Viewport.Zoom/MidPoint directly doesn't raise ViewportChanged
        // (mouse-wheel zoom does), so GH's zoom readout would keep the old value.
        canvas.OnViewportChanged();
        canvas.Refresh();
    }

    // ── Data Dam capture + Select Gate ──────────────────────────────────────

    // Select Gate source restriction — Boolean/Integer params and Panel are
    // the only types whose value maps cleanly to a release trigger (see
    // TryGetGateBoolValue). Matches the scope agreed in data-dam-capture.md.
    private static bool IsValidGateSource(IGH_DocumentObject o) =>
        o is Param_Boolean || o is Param_Integer || o is GH_Panel;

    // Casts a gate source's current value to bool the same way GH itself
    // casts wired int/string data into a Boolean param — confirmed via
    // reflection against GH_Convert.ToBoolean (Grasshopper.dll), so this
    // never reimplements GH's own 0/1/"True"/"False" coercion rules. Panel
    // goes through GetPanelText (not raw VolatileData) for the same
    // SourceCount/UserText reasoning as the panel row itself.
    private static bool TryGetGateBoolValue(IGH_Param source, out bool value)
    {
        value = false;
        if (source is GH_Panel panel)
            return GH_Convert.ToBoolean(GetPanelText(panel), out value, GH_Conversion.Both);

        var goo = source.VolatileData?.AllData(true).FirstOrDefault();
        if (goo == null) return false;
        return GH_Convert.ToBoolean(goo, out value, GH_Conversion.Both);
    }

    // Mode/Delay → wire shape. Mirrors the native right-click submenu's own
    // preset list exactly (Always / 0.25 / 0.5 / 1.0 / 2.0 / 10.0 seconds /
    // Never — confirmed from a live screenshot, see data-dam-capture.md), so
    // delayLabel always matches what GH itself would show for the same value
    // even if the file's actual Delay isn't one of the presets.
    private static (string mode, double delaySeconds, string delayLabel) DescribeDam(GH_DataDamComponent dam)
    {
        string mode = dam.Mode switch
        {
            GH_DataDamComponent.BufferMode.Always => "always",
            GH_DataDamComponent.BufferMode.Never  => "never",
            _                                      => "delay",
        };
        double seconds = dam.Delay.TotalSeconds;
        string label = mode switch
        {
            "always" => "Always",
            "never"  => "Never",
            _        => $"{seconds.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture)} seconds",
        };
        return (mode, seconds, label);
    }

    public void AddDataDam(string tabId, string? groupId, GH_DataDamComponent dam)
    {
        string id = dam.InstanceGuid.ToString();
        _dataDams[id] = dam;

        var (mode, delaySeconds, delayLabel) = DescribeDam(dam);
        PostToJs(SlateEvent.DataDamAdded(tabId, id, dam.NickName, mode, delaySeconds, delayLabel, dam.TransferPossible, gateLinked: false, gateName: null, groupId));
    }

    public void AddCustomPreview(string tabId, string? groupId, GH_CustomPreviewComponent cp)
    {
        string id = cp.InstanceGuid.ToString();
        _customPreviews[id] = cp;
        var (hex, linked) = DescribePreviewColour(cp);
        PostToJs(SlateEvent.CustomPreviewAdded(tabId, id, cp.NickName, !cp.Hidden, cp.IncludeInRender, !cp.Locked, cp.ViewportFilter ?? "", hex, linked, groupId));
    }

    public void AddCurvePreview(string tabId, string? groupId, IGH_Component cv)
    {
        string id = cv.InstanceGuid.ToString();
        _curvePreviews[id] = cv;
        var (hex, linked) = DescribeCurveColour(cv);
        var (lt, ltLinked, options) = DescribeCurveLinetype(cv);
        PostToJs(SlateEvent.CurvePreviewAdded(tabId, id, cv.NickName, !((IGH_PreviewObject)cv).Hidden, !cv.Locked, hex, linked, lt, ltLinked, options, LinetypeDashes(), groupId));
    }

    // Colour input (index 2): first colour there, "#rrggbbaa"; linked = wired.
    private static (string? hex, bool linked) DescribeCurveColour(IGH_Component cv)
    {
        var p = cv.Params.Input[2];
        bool linked = p.SourceCount > 0;
        try
        {
            IEnumerable<IGH_Goo> items = p.VolatileData.AllData(true);
            if (p.VolatileData.DataCount == 0 && p is GH_PersistentParam<GH_Colour> pp)
                items = pp.PersistentData.AllData(true);
            foreach (var g in items)
                if (g is GH_Colour col) return (ColorToHex(col.Value), linked);
        }
        catch { }
        return (null, linked);
    }

    private static void SetCurveColour(IGH_Component cv, string hex)
    {
        if (!(cv.Params.Input[2] is GH_PersistentParam<GH_Colour> p) || p.SourceCount > 0) return;
        p.PersistentData.Clear();
        p.PersistentData.Append(new GH_Colour(HexToColor(hex)));
        p.ExpireSolution(false);
    }

    // Linetype input (index 1, Param_ModelLinetype — a Rhino 8 type, hence the
    // reflection). name = the first linetype there ("" when the input is
    // empty: the component then draws nothing). options = Continuous plus the
    // Rhino document's linetype table, which is what can be picked.
    private static (string name, bool linked, List<string> options) DescribeCurveLinetype(IGH_Component cv)
    {
        var p = cv.Params.Input[1];
        string name = "";
        try
        {
            IGH_Goo? first = p.VolatileData.AllData(true).FirstOrDefault();
            if (first == null && p.GetType().GetProperty("PersistentData")?.GetValue(p) is IGH_Structure pd)
                first = pd.AllData(true).FirstOrDefault();
            var path = first?.GetType().GetProperty("Path")?.GetValue(first)?.ToString();
            // The built-in one reads "(Continuous)".
            if (!string.IsNullOrEmpty(path)) name = path!.Trim('(', ')');
        }
        catch { }

        var options = new List<string> { "Continuous" };
        try
        {
            var doc = Rhino.RhinoDoc.ActiveDoc;
            if (doc != null)
                foreach (var lt in doc.Linetypes)
                    if (lt != null && !lt.IsDeleted && !string.IsNullOrEmpty(lt.Name)
                        && !options.Contains(lt.Name, StringComparer.OrdinalIgnoreCase))
                        options.Add(lt.Name);
        }
        catch { }
        if (name != "" && !options.Contains(name, StringComparer.OrdinalIgnoreCase)) options.Add(name);
        return (name, p.SourceCount > 0, options);
    }

    // The document's linetype patterns as SVG stroke-dasharray strings, by
    // name, for the line samples in the row's list. One pattern is scaled to
    // 16 of the sample's 32 units, so it shows twice whatever its model size.
    // A name not in here (Continuous) draws solid.
    private static Dictionary<string, string> LinetypeDashes()
    {
        var result = new Dictionary<string, string>();
        try
        {
            var doc = Rhino.RhinoDoc.ActiveDoc;
            if (doc == null) return result;
            foreach (var lt in doc.Linetypes)
            {
                if (lt == null || lt.IsDeleted || string.IsNullOrEmpty(lt.Name) || result.ContainsKey(lt.Name)) continue;
                // Runs of dash / gap lengths, starting with a dash.
                var runs = new List<double>();
                bool runSolid = true;
                double total = 0;
                for (int i = 0; i < lt.SegmentCount; i++)
                {
                    lt.GetSegment(i, out double len, out bool solid);
                    len = Math.Abs(len);
                    total += len;
                    if (runs.Count == 0) { if (!solid) runs.Add(0); runs.Add(len); runSolid = solid; }
                    else if (solid == runSolid) runs[runs.Count - 1] += len;
                    else { runs.Add(len); runSolid = solid; }
                }
                if (runs.Count < 2 || total <= 0) continue;
                if (runs.Count % 2 == 1) runs.Add(0);
                double k = 16.0 / total;
                var parts = new List<string>();
                for (int i = 0; i < runs.Count; i++)
                {
                    // Round caps add to every dash: a dot is a near-zero dash,
                    // and a gap needs room to stay visible.
                    double v = i % 2 == 0 ? Math.Max(0.1, runs[i] * k - 1.6) : Math.Max(2.6, runs[i] * k + 1.6);
                    parts.Add(v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                }
                result[lt.Name] = string.Join(" ", parts);
            }
        }
        catch { }
        return result;
    }

    // Writes one linetype to the input's own data and solves. Ignored while
    // the input is wired, or when the name is no longer in the document.
    private static void SetCurveLinetype(IGH_Component cv, string name)
    {
        var p = cv.Params.Input[1];
        if (p.SourceCount > 0) return;
        try
        {
            var t = p.GetType().Assembly.GetType("Grasshopper.Rhinoceros.Drafting.ModelLinetype");
            var pd = p.GetType().GetProperty("PersistentData")?.GetValue(p);
            if (t == null || pd == null) return;
            object? item = null;
            var lt = Rhino.RhinoDoc.ActiveDoc?.Linetypes.FirstOrDefault(l =>
                l != null && !l.IsDeleted && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
            if (lt != null) item = Activator.CreateInstance(t, lt);
            else if (string.Equals(name, "Continuous", StringComparison.OrdinalIgnoreCase))
                item = Activator.CreateInstance(t, ContinuousLinetypeId);
            if (item == null) return;
            pd.GetType().GetMethod("Clear", Type.EmptyTypes)?.Invoke(pd, null);
            pd.GetType().GetMethod("Append", new[] { t })?.Invoke(pd, new[] { item });
            p.ExpireSolution(true);
        }
        catch (Exception ex) { Log("SetCurveLinetype: " + ex.Message); }
    }

    // Same fingerprint diff as PushCustomPreviewUpdates. Also runs on the
    // poll timer: the linetype list changes in Rhino, without any GH solve.
    private static void PushCurvePreviewUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._curvePreviews)
        {
            var cv = kv.Value;
            bool hiddenNow = ((IGH_PreviewObject)cv).Hidden;
            var (hex, linked) = DescribeCurveColour(cv);
            var (lt, ltLinked, options) = DescribeCurveLinetype(cv);
            var dashes = LinetypeDashes();
            var fingerprint = cv.NickName + "|" + hiddenNow + "|" + cv.Locked + "|" + hex + "|" + linked + "|" + lt + "|" + ltLinked + "|" + string.Join("\n", options)
                + "|" + string.Join("\n", dashes.Select(d => d.Key + "=" + d.Value));
            if (_lastPushedCustomPreviews.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedCustomPreviews[kv.Key] = fingerprint;
            win.PostToJs(SlateEvent.CurvePreviewUpdated(kv.Key, cv.NickName, !hiddenNow, !cv.Locked, hex, linked, lt, ltLinked, options, dashes));
        }
    }

    // Custom Preview has no colour property: the colour is the material in
    // its M input. hex = the first material there ("#rrggbbaa", alpha from
    // the material's transparency), null when M is empty. linked = M is
    // wired, so the colour comes from upstream and Slate can only show it.
    private static (string? hex, bool linked) DescribePreviewColour(GH_CustomPreviewComponent cp)
    {
        if (cp.Params.Input.Count < 2) return (null, true);
        var m = cp.Params.Input[1];
        bool linked = m.SourceCount > 0;
        try
        {
            IEnumerable<IGH_Goo> items = m.VolatileData.AllData(true);
            // Not solved yet (just opened, component disabled): fall back to
            // the value stored on the input itself.
            if (m.VolatileData.DataCount == 0 && m is GH_PersistentParam<GH_Material> pp)
                items = pp.PersistentData.AllData(true);
            foreach (var g in items)
                if (g is GH_Material mat && mat.Value != null)
                {
                    var d = mat.Value.Diffuse;
                    int a = (int)Math.Round(255 * (1 - Math.Max(0, Math.Min(1, mat.Value.Transparency))));
                    return (ColorToHex(Color.FromArgb(a, d.R, d.G, d.B)), linked);
                }
        }
        catch { }
        return (null, linked);
    }

    // Writes one material to the M input's own (persistent) data. Ignored
    // while M is wired — the wire would win anyway. Caller schedules the solve.
    private static void SetPreviewColour(GH_CustomPreviewComponent cp, string hex)
    {
        if (cp.Params.Input.Count < 2 || !(cp.Params.Input[1] is GH_PersistentParam<GH_Material> m) || m.SourceCount > 0) return;
        m.PersistentData.Clear();
        m.PersistentData.Append(new GH_Material(HexToColor(hex)));   // alpha becomes transparency
        m.ExpireSolution(false);
    }

    // Catches Preview/Render/Enabled/filter/name changes made on the native
    // canvas - same fingerprint-diff idea as PushDataDamUpdates.
    private static void PushCustomPreviewUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._customPreviews)
        {
            var cp = kv.Value;
            var (hex, linked) = DescribePreviewColour(cp);
            var fingerprint = cp.NickName + "|" + cp.Hidden + "|" + cp.IncludeInRender + "|" + cp.Locked + "|" + cp.ViewportFilter + "|" + hex + "|" + linked;
            if (_lastPushedCustomPreviews.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedCustomPreviews[kv.Key] = fingerprint;
            win.PostToJs(SlateEvent.CustomPreviewUpdated(kv.Key, cp.NickName, !cp.Hidden, cp.IncludeInRender, !cp.Locked, cp.ViewportFilter ?? "", hex, linked));
        }
    }

    // Reads the currently-selected canvas object (same "select on canvas,
    // then click the Slate button" flow as Capture itself, see
    // CaptureSelected) and, if it's a valid gate source type, links it —
    // replacing any previous gate for this dam. No match (nothing selected,
    // or the wrong type) just logs and leaves any existing gate untouched.
    private void PickDataDamGate(string damId)
    {
        if (!_dataDams.TryGetValue(damId, out var dam)) return;

        var doc = HostDocument ?? Grasshopper.Instances.ActiveCanvas?.Document;
        // Only one gate can ever be linked per dam — if the user has more
        // than one valid type selected, pick deterministically rather than
        // whatever order doc.Objects happens to enumerate in. Same canvas-
        // order convention SlatePanel.cs's own capture loop already uses:
        // top-to-bottom (Pivot.Y) then left-to-right (Pivot.X).
        var candidates = doc?.Objects
            .Where(o => o.Attributes?.Selected == true && IsValidGateSource(o))
            .OfType<IGH_Param>()
            .OrderBy(p => p.Attributes.Pivot.Y)
            .ThenBy(p => p.Attributes.Pivot.X)
            .ToList() ?? new List<IGH_Param>();
        var candidate = candidates.FirstOrDefault();

        if (candidate == null)
        {
            Log("Select Gate: no Boolean param, Integer param, or Panel selected.");
            return;
        }
        if (candidates.Count > 1)
            Log($"Select Gate: {candidates.Count} valid objects were selected — used the top-left one (\"{candidate.NickName}\").");

        _dataDamGates[damId] = candidate;
        // Seed with the CURRENT value rather than false — a link shouldn't
        // immediately fire the dam just because the source already reads
        // true at the moment it's selected, only on the next false→true
        // transition (see PushDataDamGateUpdates).
        TryGetGateBoolValue(candidate, out var seed);
        _dataDamGateLastValue[damId] = seed;

        PostToJs(SlateEvent.DataDamGateSelected(damId, gateLinked: true, candidate.NickName, candidate.InstanceGuid.ToString()));
    }

    // The "x" next to the gate button — unlinks without selecting a
    // replacement. Reuses the same DataDamGateSelected reply shape as
    // PickDataDamGate (gateLinked=false, gateId=null) so JS's persisted
    // gateId is cleared the same explicit way it was set.
    private void ClearDataDamGate(string damId)
    {
        if (!_dataDamGates.Remove(damId)) return;
        _dataDamGateLastValue.Remove(damId);
        PostToJs(SlateEvent.DataDamGateSelected(damId, gateLinked: false, gateName: null, gateId: null));
    }

    // Concrete Param_* class → our wire "kind" string. Only these 8 —
    // everything else (Vector/Plane/Transform/Field/...) is out of scope, see
    // _barika/.../geometry-param-capture.md.
    public static bool TryGetGeometryParamKind(object obj, out string kind)
    {
        switch (obj)
        {
            case Param_Point:    kind = "point";    return true;
            case Param_Curve:    kind = "curve";    return true;
            case Param_Brep:     kind = "brep";     return true;
            case Param_Mesh:     kind = "mesh";     return true;
            case Param_Surface:  kind = "surface";  return true;
            case Param_SubD:     kind = "subd";     return true;
            case Param_Box:      kind = "box";      return true;
            case Param_Geometry: kind = "geometry"; return true;
        }

        // Extended (Rhino 8-only) kinds — Param_Extrusion, the dimension/
        // annotation family, etc. Not referenced at compile time (Slate
        // builds against Rhino 7's Grasshopper.dll so the same .gha loads on
        // both — see Slate.csproj), so these are discovered by name against
        // whichever Grasshopper.dll is actually loaded at runtime, same
        // reflection pattern as IsHumanValueList/IsPancakeTrueOnlyButton use
        // for third-party plugins. Silently absent (never matches, never
        // captured) on an actual Rhino 7 host.
        EnsureExtendedGeometryReflection();
        foreach (var kv in _extendedGeometryParamTypes)
        {
            if (kv.Value.IsInstanceOfType(obj)) { kind = kv.Key; return true; }
        }

        kind = "";
        return false;
    }

    private static readonly Dictionary<string, Type> _extendedGeometryParamTypes = new();
    private static bool _extendedGeometryReflectionChecked;

    private static void EnsureExtendedGeometryReflection()
    {
        if (_extendedGeometryReflectionChecked) return;
        _extendedGeometryReflectionChecked = true;
        try
        {
            // Whichever Grasshopper.dll is actually loaded in this process —
            // Rhino 7's (compiled-against) or Rhino 8's (newer, has these
            // types) — found via a type already referenced at compile time,
            // not by assembly name/version.
            var asm = typeof(GH_Document).Assembly;
            void Reg(string kind, string paramTypeName, string gooTypeName)
            {
                var paramType = asm.GetType($"Grasshopper.Kernel.Parameters.{paramTypeName}");
                var gooType   = asm.GetType($"Grasshopper.Kernel.Types.{gooTypeName}");
                if (paramType == null || gooType == null) return; // Rhino 7 host — leave unsupported
                _extendedGeometryParamTypes[kind] = paramType;
                _geometryGooTypes[kind] = gooType;
            }
            Reg("extrusion",         "Param_Extrusion",         "GH_Extrusion");
            Reg("pointcloud",        "Param_PointCloud",        "GH_PointCloud");
            Reg("hatch",             "Param_Hatch",             "GH_Hatch");
            Reg("textentity",        "Param_TextEntity",        "GH_TextEntity");
            Reg("centermark",        "Param_Centermark",        "GH_Centermark");
            Reg("leader",            "Param_Leader",            "GH_Leader");
            Reg("light",             "Param_Light",             "GH_Light");
            Reg("blockinstance",     "Param_InstanceReference", "GH_InstanceReference");
            Reg("lineardimension",   "Param_LinearDimension",   "GH_LinearDimension");
            Reg("angulardimension",  "Param_AngularDimension",  "GH_AngularDimension");
            Reg("ordinatedimension", "Param_OrdinateDimension", "GH_OrdinateDimension");
            Reg("radialdimension",   "Param_RadialDimension",   "GH_RadialDimension");
        }
        catch { /* leave whatever got registered before the failure */ }
    }

    // 8-digit hex (#RRGGBBAA) so alpha round-trips through the wire alongside RGB.
    private static string ColorToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}";
    private static Color HexToColor(string hex)
    {
        hex = hex.TrimStart('#');
        int r = Convert.ToInt32(hex.Substring(0, 2), 16);
        int g = Convert.ToInt32(hex.Substring(2, 2), 16);
        int b = Convert.ToInt32(hex.Substring(4, 2), 16);
        int a = hex.Length >= 8 ? Convert.ToInt32(hex.Substring(6, 2), 16) : 255;
        return Color.FromArgb(a, r, g, b);
    }
    private static Type? _humanValueListType;
    private static bool  _humanReflectionChecked;

    public static bool IsHumanValueList(object obj)
    {
        EnsureHumanReflection();
        return _humanValueListType != null && _humanValueListType.IsInstanceOfType(obj);
    }

    private static void EnsureHumanReflection()
    {
        if (_humanReflectionChecked) return;
        _humanReflectionChecked = true;
        try
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "Human");
            _humanValueListType = asm?.GetType("Human.GH_ValueList");
        }
        catch { _humanValueListType = null; }
    }

    private static string GetHumanListMode(object obj) =>
        _humanValueListType?.GetProperty("ListMode")?.GetValue(obj)?.ToString() ?? "DropDown";

    private static (List<string> options, object value, bool multi, bool cycle, bool loop) GetHumanListItems(object obj)
    {
        var options  = new List<string>();
        var itemList = new List<object>();
        var items = _humanValueListType?.GetProperty("ListItems")?.GetValue(obj) as System.Collections.IEnumerable;

        PropertyInfo? nameProp = null, selProp = null;
        if (items != null)
        {
            foreach (var item in items)
            {
                nameProp ??= item.GetType().GetProperty("Name");
                selProp  ??= item.GetType().GetProperty("Selected");
                options.Add(nameProp?.GetValue(item) as string ?? "");
                itemList.Add(item);
            }
        }

        var mode  = GetHumanListMode(obj);
        // Same reclassification as the native GH_ValueList path — see
        // IsMultiSelectMode/IsCycleMode's comment.
        bool multi = mode == "CheckList";
        object value;
        if (multi)
        {
            // Same reasoning as the native GH_ValueList path: SelectedItems (not a
            // ListItems scan) is what preserves Sequence's click order.
            var selectedItems = _humanValueListType?.GetProperty("SelectedItems")?.GetValue(obj) as System.Collections.IEnumerable;
            var indices = new List<int>();
            if (selectedItems != null)
                foreach (var si in selectedItems) { int idx = itemList.IndexOf(si); if (idx >= 0) indices.Add(idx); }
            value = indices;
        }
        else
        {
            int selIdx = -1;
            for (int i = 0; i < itemList.Count; i++)
                if (selProp?.GetValue(itemList[i]) is true) { selIdx = i; break; }
            value = selIdx;
        }
        // Cycle wraps at the ends; Sequence stops there (matches GH's own
        // arrow widget — Sequence's arrows disable/no-op past the last item).
        return (options, value, multi, mode == "Cycle" || mode == "Sequence", mode == "Cycle");
    }

    private static void SelectOrToggleHumanItem(object obj, int index)
    {
        var mode = GetHumanListMode(obj);
        var methodName = mode == "CheckList" ? "ToggleItem" : "SelectItem";
        _humanValueListType?.GetMethod(methodName, new[] { typeof(int) })?.Invoke(obj, new object[] { index });
    }

    private static Type? _pancakeTrueOnlyBtnType;
    private static bool  _pancakeReflectionChecked;

    public static bool IsPancakeTrueOnlyButton(object obj)
    {
        EnsurePancakeReflection();
        return _pancakeTrueOnlyBtnType != null && _pancakeTrueOnlyBtnType.IsInstanceOfType(obj);
    }

    private static void EnsurePancakeReflection()
    {
        if (_pancakeReflectionChecked) return;
        _pancakeReflectionChecked = true;
        try
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "Pancake");
            _pancakeTrueOnlyBtnType = asm?.GetType("Pancake.GH.Params.TrueOnlyBtn");
        }
        catch { _pancakeTrueOnlyBtnType = null; }
    }

    private static bool GetPancakeButtonDown(object obj) =>
        _pancakeTrueOnlyBtnType?.GetProperty("ButtonDown")?.GetValue(obj) is true;

    private static void SetPancakeButtonDown(object obj, bool value) =>
        _pancakeTrueOnlyBtnType?.GetProperty("ButtonDown")?.SetValue(obj, value);

    private static SlateWindow? _instance;

    // ── logging ──────────────────────────────────────────────────────────────
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> LogQueue = new();
    public static Grasshopper.Kernel.GH_Component? HostComponent { get; set; }

    // Off by default — trace-level detail (every state_snapshot accepted,
    // every SyncToDocument sync/skip, every Write() dedup-skip) is only
    // useful while actively chasing a state-sync bug, not on every normal
    // solve. Toggled
    // from SlatePanel's right-click menu (not persisted — resets to off each
    // Rhino session, so it can't accidentally get baked into a saved .gh and
    // spam a client's log). See DebugLog below.
    public static bool DebugLogging { get; set; }

    private static void DebugLog(string msg)
    {
        if (DebugLogging) Log($"[debug] {msg}");
    }

    // Thin public wrapper so SlatePanel.Write()/Read() (same geometry
    // persistence path as ApplyGeometry's own DebugLog call) can log under
    // the same "Debug logging" toggle without exposing the whole Log/
    // DebugLog machinery.
    public static void DebugLogGeometry(string msg) => DebugLog(msg);

    private static Grasshopper.Kernel.GH_Document? _hostDocument;
    public static Grasshopper.Kernel.GH_Document? HostDocument
    {
        get => _hostDocument;
        set
        {
            if (_hostDocument == value) return;
            if (_hostDocument != null)
            {
                _hostDocument.SolutionStart -= OnDocSolutionStart;
                _hostDocument.SolutionEnd -= OnDocSolutionEnd;
                _hostDocument.ModifiedChanged -= OnDocModifiedChanged;
            }
            _hostDocument = value;
            _latestValues.Clear();
            _latestColourValues.Clear();
            _latestMdValues.Clear();
            _latestGraphValues.Clear();
            _solveRunning = false;

            // The live GH object references (_sliders etc.) belong to whichever
            // document last owned them — reusing them for a different document
            // (multiple .gh files open as tabs, each with its own Slate panel)
            // would apply slider drags to the wrong file's objects. Always drop
            // them on an actual document change; the per-document ui_state cache
            // below (keyed by document, not a single slot) is what lets the
            // right tab/group layout come back when switching back to a document.
            _instance?.ClearDicts();

            if (_hostDocument != null)
            {
                _hostDocument.SolutionStart += OnDocSolutionStart;
                _hostDocument.SolutionEnd += OnDocSolutionEnd;
                _hostDocument.ModifiedChanged += OnDocModifiedChanged;
            }
            _lastSolveMs = null;
            _instance?.PushDocStatus();
        }
    }

    // Keyed by document (not a single slot) so multiple open .gh files, each
    // with their own Slate panel, keep their own tabs/groups/values in memory
    // independently — switching the active GH tab (see the DocumentChanged
    // hook wired up in SlateAssemblyPriority) looks up this document's own
    // entry instead of showing whatever the previously-active file left behind.
    // Updated on every "state_snapshot" push from JS (see OnMessageFromJs) and
    // seeded from a file's persisted ui_state when it's read (see SlatePanel.Read
    // → SeedDocumentState). Entries are intentionally never evicted on document
    // close — GH_Document instances are cheap to keep and this avoids losing a
    // background tab's state if it gets closed and reopened via Undo.
    private static readonly Dictionary<Grasshopper.Kernel.GH_Document, string> _uiStateByDoc = new();

    public static string? GetSerializedState(Grasshopper.Kernel.GH_Document? doc) =>
        doc != null && _uiStateByDoc.TryGetValue(doc, out var s) ? s : null;

    // Populated in OnDocModifiedChanged (the dirty→clean transition, i.e. a
    // real disk save) — separate from StampSavedAt's per-payload timestamp so
    // DescribeCurrentState can report "last saved" even when GetSerializedState
    // is empty (nothing captured yet) or hasn't changed since the last save.
    private static readonly Dictionary<Grasshopper.Kernel.GH_Document, string> _lastSavedAt = new();

    // Backs the SlatePanel's "State" output — a live, always-current snapshot
    // of what's captured for THIS document (file name, item counts, last real
    // save time), as opposed to "Log", which only shows recent events and
    // goes back to empty after GH drains it. Meant to answer "is anything
    // actually going to be saved right now" at a glance, without needing to
    // scroll back through the log or trigger a fresh capture/save to find out.
    public static string DescribeCurrentState(Grasshopper.Kernel.GH_Document? doc)
    {
        if (doc == null) return "No document.";
        var state = GetSerializedState(doc);
        var counts = state == null ? "no captured UI" : SummarizeStateCounts(state);
        var savedAt = _lastSavedAt.TryGetValue(doc, out var s) ? s : "never saved this session";
        return $"{doc.DisplayName}: {counts} (last saved: {savedAt})";
    }

    // Write() runs on every GH_IO serialization of this document — not just an
    // actual Ctrl+S, but every undo-checkpoint and copy/paste too — so logging
    // it unconditionally would spam the output on completely unrelated canvas
    // edits elsewhere in the file. Keyed by doc and compared against the last
    // logged payload so it only ever logs when the CONTENT about to be written
    // actually changed (a real capture, layout edit, or drag that GH is now
    // persisting), which in practice tracks "what will end up on disk next
    // save" closely enough to answer "kaç slider kayıtlı" without the noise.
    private static readonly Dictionary<Grasshopper.Kernel.GH_Document, string> _lastLoggedWriteState = new();

    // Stamped into the JSON that actually gets written to disk (not into the
    // live _uiStateByDoc cache — that keeps getting overwritten by the next
    // state_snapshot regardless) so that on the NEXT open, RestoreState can
    // report exactly when the layout it's restoring was captured, answering
    // "dosya ne zaman kaydedildi" without GH exposing a per-object save time.
    //
    // Cached per doc against the UNSTAMPED input: Write() runs on every
    // undo-checkpoint, not just a real Ctrl+S (see LogWriteSummary above), so
    // minting a fresh DateTime.Now every call made the written bytes differ
    // on every single checkpoint even when nothing was actually captured —
    // which is exactly what GH's undo/IO layer uses to decide the document
    // changed, so the file stayed permanently "modified" right after saving.
    // Returning the previous byte-identical stamped output when the raw
    // state hasn't changed keeps consecutive checkpoints truly identical;
    // only a genuine capture/edit (raw state differs) earns a new timestamp.
    private static readonly Dictionary<Grasshopper.Kernel.GH_Document, (string raw, string stamped)> _lastStamped = new();

    public static string? StampSavedAt(Grasshopper.Kernel.GH_Document? doc, string? state)
    {
        if (state == null) return null;
        if (doc != null && _lastStamped.TryGetValue(doc, out var cached) && cached.raw == state)
            return cached.stamped;
        try
        {
            var node = JsonNode.Parse(state)!.AsObject();
            node["savedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var stamped = node.ToJsonString();
            if (doc != null) _lastStamped[doc] = (state, stamped);
            return stamped;
        }
        catch { return state; }
    }

    public static void LogWriteSummary(Grasshopper.Kernel.GH_Document? doc, string? state)
    {
        if (doc == null) return;
        var key = state ?? "\0empty";
        if (_lastLoggedWriteState.TryGetValue(doc, out var last) && last == key)
        {
            DebugLog($"Write: skipped logging — content unchanged since last Write for doc={doc.DisplayName}.");
            return;
        }
        _lastLoggedWriteState[doc] = key;

        Log(state == null
            ? "Write: no captured UI for this document yet — nothing to save."
            : $"Write: saving {SummarizeStateCounts(state)}.");
    }

    // Same tree shape RestoreState walks (workspaces → layout tree → tabs →
    // sliders/groups), but read-only — just tallies item "type" fields
    // instead of re-binding them to live GH objects.
    private static string SummarizeStateCounts(string stateJson)
    {
        try
        {
            var state = JsonNode.Parse(stateJson)!.AsObject();
            var counts = new Dictionary<string, int>();
            void Bump(string kind) { counts.TryGetValue(kind, out var c); counts[kind] = c + 1; }

            void CountItems(JsonArray? arr)
            {
                if (arr == null) return;
                foreach (var item in arr)
                    Bump(item!.AsObject()["type"]?.GetValue<string>() ?? "slider");
            }
            void CountTab(JsonObject tab)
            {
                CountItems(tab["sliders"]?.AsArray());
                if (tab["groups"] is JsonArray groups) CountGroups(groups);
            }
            void CountGroups(JsonArray groups)
            {
                foreach (var g in groups)
                {
                    var go = g!.AsObject();
                    CountItems(go["sliders"]?.AsArray());
                    if (go["groups"] is JsonArray sub) CountGroups(sub);
                }
            }
            void CountNode(JsonObject node)
            {
                var type = node["type"]?.GetValue<string>();
                if (type == "leaf")
                {
                    if (node["tabs"] is JsonArray tabs)
                        foreach (var t in tabs) CountTab(t!.AsObject());
                }
                else if (type == "split")
                {
                    if (node["a"] is JsonObject a) CountNode(a);
                    if (node["b"] is JsonObject b) CountNode(b);
                }
                else if (node["tabs"] is JsonArray legacyTabs)
                    foreach (var t in legacyTabs) CountTab(t!.AsObject());
            }

            if (state["workspaces"] is JsonArray workspacesArr)
                foreach (var w in workspacesArr)
                    if (w!.AsObject()["layout"] is JsonObject wLayout) CountNode(wLayout);
            else if (state["layout"] is JsonObject layoutNode)
                CountNode(layoutNode);
            else
                CountNode(state);

            return counts.Count == 0
                ? "0 item(s)"
                : string.Join(", ", counts.OrderBy(kv => kv.Key).Select(kv => $"{kv.Value} {kv.Key}(s)"));
        }
        catch (Exception ex) { return $"<count error: {ex.GetType().Name}: {ex.Message}>"; }
    }

    // Only used to seed the very first restore for a freshly-Read document —
    // see SeedDocumentState and the "ui_ready" case in OnMessageFromJs.
    public static string? PendingFileState      { get; set; }
    public static bool     NeedsFileRestore      { get; set; }

    // Called from SlatePanel.Read() so a document's saved ui_state is known
    // here as soon as the file loads, even before it ever becomes the active
    // tab (DocumentChanged can then restore it immediately on first switch,
    // instead of showing a blank panel until something else pushes state).
    public static void SeedDocumentState(Grasshopper.Kernel.GH_Document doc, string? state)
    {
        if (state != null && !_uiStateByDoc.ContainsKey(doc))
            _uiStateByDoc[doc] = state;
    }

    // ── window geometry persistence ─────────────────────────────────────────
    public static Size?  PendingWindowSize      { get; set; }
    public static Point? PendingWindowLocation  { get; set; }
    public static bool?  PendingWindowMaximized { get; set; }

    // Static, not GH_IO-serialized: survives a Show/Hide toggle recreating
    // _instance (GetOrCreate() builds a fresh SlateWindow — and thus a fresh
    // DefaultWindowSize — whenever _instance is null or disposed) within the
    // same Rhino session, distinct from PendingWindowSize which only carries
    // the size across an actual file Read().
    private static Size?  _lastKnownSize;
    private static Point? _lastKnownLocation;

    // Keyed by document, same reasoning as _uiStateByDoc above: each open .gh
    // file can have its own window size/position, and switching the active GH
    // tab (OnActiveDocumentChanged) needs to re-apply THAT file's geometry
    // instead of leaving whatever the previously-active file's window looked
    // like. Kept updated live by the Resize/Move handlers in the constructor
    // (stamped against whichever document is HostDocument at the time) and
    // seeded from a file's persisted win_w/h/x/y on Read (SeedDocumentGeometry).
    private static readonly Dictionary<Grasshopper.Kernel.GH_Document, Size>  _sizeByDoc      = new();
    private static readonly Dictionary<Grasshopper.Kernel.GH_Document, Point> _locationByDoc  = new();
    private static readonly Dictionary<Grasshopper.Kernel.GH_Document, bool>  _maximizedByDoc = new();

    // While WindowState is Maximized (or Minimized), Form.Size/Location report
    // OS-level maximized bounds — on Windows 10/11 these include an invisible
    // resize border, so a screen filled edge-to-edge reads back as a few px
    // OVER the monitor's actual size with a small NEGATIVE Location (observed
    // live: 2576x1456 at (-8,-8) on a 2560x1440 screen). Saving that raw is
    // what left the window opening oversized and pinned near the top-left on
    // the next file open.
    //
    // Not using RestoreBounds (WinForms' tracked pre-maximize bounds) either
    // — this reads the CURRENT screen's WorkingArea (excludes the taskbar,
    // matching what a real maximize visually fills) and hands that back as
    // if it were an ordinary Normal size/location. Size/Location alone don't
    // carry WHICH screen they were measured on, though, so this flattened
    // value only round-trips correctly when reopened on the same-resolution
    // screen — see GetWindowMaximized below for the actual maximized/not bit
    // that makes a 1920→2560 reopen (or any other screen change) restore
    // correctly too (added 2026-09-15 after exactly that case surfaced live;
    // an earlier version of this fix tried dropping the bit entirely and
    // re-deriving "was it maximized" purely from these px matching a screen
    // exactly on restore — works only on the same screen it was saved on).
    //
    // Minimized is a third case: the window fills no screen, so the working
    // area would be wrong too. Saving it anyway wrote a full-screen size with
    // win_maximized=false, and the px-match fallback in ApplyGeometry then
    // reopened the file maximized. RestoreBounds is what the window returns
    // to, so that is what gets saved.
    public static Size?  GetCurrentWindowSize()     => _instance != null && !_instance.IsDisposed
        ? _instance.WindowState switch
        {
            FormWindowState.Normal    => _instance.Size,
            FormWindowState.Minimized => _instance.RestoreBounds.Size,
            _                         => Screen.FromControl(_instance).WorkingArea.Size,
        }
        : (Size?)null;
    public static Point? GetCurrentWindowLocation()  => _instance != null && !_instance.IsDisposed
        ? _instance.WindowState switch
        {
            FormWindowState.Normal    => _instance.Location,
            FormWindowState.Minimized => _instance.RestoreBounds.Location,
            _                         => Screen.FromControl(_instance).WorkingArea.Location,
        }
        : (Point?)null;
    public static bool   GetCurrentWindowMaximized() =>
        _instance != null && !_instance.IsDisposed && _instance.WindowState == FormWindowState.Maximized;

    private static bool IsMinimized =>
        _instance != null && !_instance.IsDisposed && _instance.WindowState == FormWindowState.Minimized;

    // Used by SlatePanel.Write() so a document's saved geometry reflects ITS
    // OWN last-known size/position, not whatever the window currently looks
    // like if a different tab is active when that document happens to be
    // saved. Falls back to the live window geometry when this document has no
    // cached entry yet (e.g. its first-ever save this session while active).
    //
    // For the document the window is CURRENTLY showing (doc == HostDocument),
    // always reads the live window instead of the cache: the cache is only
    // refreshed by the Resize/Move handlers below while WindowState is
    // Normal, so it goes stale the moment the active window is maximized —
    // reading it here would silently save the size/position from before the
    // user maximized, not the screen-filling px GetCurrentWindowSize/
    // Location compute for that case.
    //
    // While the window is minimized the live window says nothing useful, and
    // the cache still holds what the Resize/Move handlers recorded before it
    // was minimized (they leave it alone while minimized), so the cache wins
    // for the active document too.
    public static Size?  GetWindowSize(Grasshopper.Kernel.GH_Document? doc) =>
        doc != null && (doc != HostDocument || IsMinimized) && _sizeByDoc.TryGetValue(doc, out var s) ? s : GetCurrentWindowSize();
    public static Point? GetWindowLocation(Grasshopper.Kernel.GH_Document? doc) =>
        doc != null && (doc != HostDocument || IsMinimized) && _locationByDoc.TryGetValue(doc, out var p) ? p : GetCurrentWindowLocation();
    public static bool   GetWindowMaximized(Grasshopper.Kernel.GH_Document? doc) =>
        doc != null && (doc != HostDocument || IsMinimized) && _maximizedByDoc.TryGetValue(doc, out var m) ? m : GetCurrentWindowMaximized();

    public static void SeedDocumentGeometry(Grasshopper.Kernel.GH_Document doc, Size? size, Point? location, bool? maximized)
    {
        if (size      is Size  sz && !_sizeByDoc.ContainsKey(doc))      _sizeByDoc[doc]      = sz;
        if (location  is Point pt && !_locationByDoc.ContainsKey(doc))  _locationByDoc[doc]  = pt;
        if (maximized is bool  mx && !_maximizedByDoc.ContainsKey(doc)) _maximizedByDoc[doc] = mx;
    }

    const int MinWinW = 320, MinWinH = 480, MaxWinW = 3000, MaxWinH = 2000;

    // Windows 10/11 bake an invisible resize border into a Normal-state
    // window's Bounds — when Aero Snap flushes an edge to the screen
    // boundary, it deliberately overshoots the working area on that side by
    // the border's width (confirmed live 2026-09-21: a left-snapped window
    // saved as loc.X=-7, Height=1447 on a 2560x1440-working-area screen) so
    // the VISIBLE edge lands exactly flush. The clamp below used to treat
    // that overshoot as "off-screen" and correct it straight back to 0/1440
    // — undoing the compensation and leaving the restored window a few px
    // short of the corner. This tolerance lets border-sized overshoot
    // through untouched while still clamping anything actually excessive
    // (e.g. a different/disconnected monitor's saved geometry).
    const int EdgeBorderTolerance = 12;

    // Size actually requested (e.g. from a file's saved win_w/win_h) before
    // the screen-fit clamp below potentially shrinks it — RestoreState
    // compares this against the window's live (possibly now-smaller) size to
    // know whether the saved layout's pane sizeA proportions need rescaling
    // for a different screen (see coklu-ekran-cozunurluk.md: a layout
    // authored on a 5K monitor opened on a 4K one used to leave its last
    // ~20% hidden off-screen with no way to recover it short of manually
    // resizing every pane).
    private static Size? _lastRequestedWindowSize;

    // Guards the Resize/Move handlers below against stamping _sizeByDoc/
    // _locationByDoc/_maximizedByDoc from a transient state change WE caused
    // (ApplyGeometry's own WindowState/Size/Location assignments, and the
    // Show() call in EnsureVisible that can momentarily resurface a stale
    // native WS_MAXIMIZE style left over from the singleton's previous
    // document) rather than a real user resize/maximize. Without this,
    // closing a maximized doc and switching back to a previously-Normal one
    // could observe a transient Maximized Resize event mid-transition, write
    // that into the INCOMING doc's _maximizedByDoc entry, and have
    // EnsureVisible's own post-Show reconcile read that corrupted value right
    // back and re-maximize the window it had just correctly restored to
    // Normal a moment earlier (see pencere-boyutu-maximize.md).
    private static bool _applyingGeometry;

    // Single choke point for applying window geometry — used both for a
    // freshly opened file's saved win_w/h/x/y and for switching back to an
    // already-open document's remembered size/position. Picks whichever
    // screen the target location actually lands on (falling back to the
    // nearest one if it's off every connected monitor, e.g. a second display
    // from a previous session that's no longer plugged in) and clamps both
    // size and position to THAT screen's working area — not just the fixed
    // Min/MaxWin* bounds, which say nothing about what the current screen
    // can actually show.
    private static void ApplyGeometry(SlateWindow w, Size size, Point loc, bool maximized)
    {
        _applyingGeometry = true;
        try { ApplyGeometryCore(w, size, loc, maximized); }
        finally { _applyingGeometry = false; }
    }

    private static void ApplyGeometryCore(SlateWindow w, Size size, Point loc, bool maximized)
    {
        _lastRequestedWindowSize = size;

        var screen = Screen.AllScreens.FirstOrDefault(s => s.WorkingArea.Contains(loc.X + 20, loc.Y + 20))
                     ?? Screen.FromPoint(loc);
        var wa = screen.WorkingArea;
        var waClamp = Rectangle.Inflate(wa, EdgeBorderTolerance, EdgeBorderTolerance);

        int width  = Math.Max(MinWinW, Math.Min(Math.Min(MaxWinW, size.Width),  waClamp.Width));
        int height = Math.Max(MinWinH, Math.Min(Math.Min(MaxWinH, size.Height), waClamp.Height));
        int x = Math.Max(waClamp.Left, Math.Min(loc.X, waClamp.Right  - width));
        int y = Math.Max(waClamp.Top,  Math.Min(loc.Y, waClamp.Bottom - height));

        // Already visually exactly where this call would leave it: maximized,
        // on the target screen. Skip the Normal round-trip below entirely —
        // it's a real, necessary transition when the window's bounds need to
        // change (see its own comment), but forcing it here anyway (when
        // there's genuinely nothing to change on screen) produced a purely
        // cosmetic maximize -> normal -> maximize flash, confirmed live
        // opening an already-maximized-saved file while another maximized
        // doc's window was already showing on the same screen.
        //
        // Size/Location are still written (silently redirected to
        // RestoreBounds while Maximized, per the comment below — no visible
        // effect) so a later manual un-maximize snaps to THIS document's
        // normal bounds instead of whatever doc last set them.
        if (maximized && w.WindowState == FormWindowState.Maximized && Screen.FromControl(w).Equals(screen))
        {
            w.Size     = new Size(width, height);
            w.Location = new Point(x, y);
            DebugLog($"ApplyGeometry: already maximized on target screen={screen.DeviceName} — skipped no-op reapply, refreshed RestoreBounds to size={w.Size} loc={w.Location}.");
            return;
        }

        // The window is a singleton reused across every document (see
        // GetOrCreate/_sizeByDoc above) — a window left Maximized from a
        // previous document/file stays VISUALLY maximized no matter what
        // Size/Location this call goes on to set: while Maximized, those
        // setters only update RestoreBounds (what the window snaps back to
        // once un-maximized), not what's on screen. Confirmed live
        // 2026-09-14: a file saved perfectly normal still opened full-screen
        // because the singleton was left maximized by whichever file was
        // tested right before it. So Size/Location are always computed and
        // applied in Normal state first (forcing it if needed) — the block
        // below may switch back to Maximized afterward, but only once these
        // are the real Bounds it's switching FROM, not whatever stale
        // RestoreBounds Maximized would otherwise keep.
        //
        // NOTE (2026-09-15): closing a maximized doc and landing back on a
        // previously-Normal one can still show maximized — tried forcing
        // this unconditionally through Minimized (guessing the managed
        // WindowState property was reporting Normal without the native
        // window actually settling) but that changed nothing live, so the
        // guess was wrong. Reverted to the plain conditional below pending
        // an actual diagnosed root cause — see pencere-boyutu-maximize.md.
        if (w.WindowState != FormWindowState.Normal) w.WindowState = FormWindowState.Normal;

        w.Size = new Size(width, height);
        w.Location = new Point(x, y);

        // Two ways to land on a real Maximized here — and it matters that we
        // do, rather than leaving the window merely Normal-sized to match:
        // Windows only compensates for a top-level window's invisible resize
        // border (the same border behind the maximized-bounds inflation
        // noted above) when the window is ACTUALLY Maximized, so a Normal
        // window sized to the working area keeps that border baked inside
        // its Bounds instead — its visible edge sits a few px short of the
        // screen edge, reads as "almost but not quite" fullscreen.
        //
        // `maximized` is the authoritative signal (the persisted win_maximized
        // bit, see GetWindowMaximized) — needed because Size/Location alone
        // don't say WHICH screen they were measured on, so a maximized save
        // reopened on a different-resolution screen (confirmed live
        // 2026-09-15: 1920→2560) would never satisfy the px-match fallback
        // below. That fallback stays for old saves from before this bit
        // existed, where the saved px happens to still exactly fill whatever
        // screen it's reopened on.
        if (maximized || (width == wa.Width && height == wa.Height && x == wa.Left && y == wa.Top))
            w.WindowState = FormWindowState.Maximized;

        DebugLog($"ApplyGeometry: requested size={size} loc={loc} maximized={maximized} -> screen={screen.DeviceName} wa={wa} -> applied size={w.Size} loc={w.Location} state={w.WindowState}");
    }

    // Called when OnActiveDocumentChanged switches HostDocument to a document
    // that's never had Resize/Move fire against it this session (e.g. its
    // ui_state was seeded from file but it hasn't been the active tab yet).
    private static void ApplyGeometryForDocument(Grasshopper.Kernel.GH_Document doc)
    {
        // The window is a singleton that outlives document switches (Hide
        // just hides it, GetOrCreate() reuses the same _instance) — so with
        // no per-doc entry, doing nothing here left it at whatever size/
        // location the PREVIOUSLY active document happened to leave it at,
        // same bug class as ResetAll's "no cached state → blank" but missed
        // for geometry. Fall back to the same defaults the constructor uses
        // for a session's very first window.
        var w = GetOrCreate();
        var size      = _sizeByDoc.TryGetValue(doc, out var sz) ? sz : DefaultWindowSize;
        var location  = _locationByDoc.TryGetValue(doc, out var loc) ? loc : DefaultWindowLocation;
        var maximized = _maximizedByDoc.TryGetValue(doc, out var mx) && mx;
        ApplyGeometry(w, size, location, maximized);
    }

    // Every write to HostDocument must go through here (the null-out in
    // EvictDocument is the one safe exception — the window is hidden by then).
    // Skipping this is what let a freshly-placed SlatePanel show whichever
    // document's UI happened to still be on screen: the HostDocument setter
    // only drops the C# object-reference dicts, it never touches the JS/DOM
    // side, so without an explicit RestoreState/ClearAll here the WebView
    // keeps rendering the PREVIOUS document's tabs. See cozulen-problemler.md,
    // "Yeni Slate component eklenince ... " (2026-08-31).
    //
    // `deferIfRestoring`: only `AddedToDocument` (opening/placing on a file
    // mid-deserialization) needs the BeginInvoke deferral below, and only
    // when there's cached state to restore — GH adds objects in file order,
    // so if this SlatePanel comes before some of its own captured
    // sliders/panels, doc.Objects doesn't have them yet at this exact point
    // and RestoreState would silently drop them as "not found" (a loss that
    // then gets baked into the NEXT save). Confirmed live 2026-09-01: a fully
    // synchronous restore here lost captured items on reload for exactly this
    // reason (see multi-window-state-sync.md).
    //
    // ResetAll has no such object-lookup dependency (there's nothing to find
    // in an empty/new document), and OnActiveDocumentChanged's tab-switch
    // path never runs mid-file-load — both call this with the default
    // `false` and sync immediately. This closes the race a blanket deferral
    // used to leave open: a capture landing in the still-showing PREVIOUS
    // document's DOM right after AddedToDocument, only to be silently wiped
    // when the deferred ResetAll/RestoreState finally ran afterward and
    // cleared that DOM out from under it — the actual cause of "capture
    // looked fine but Save/State showed nothing" on a freshly-placed panel.
    // (An epoch counter used to guard the JS→C# side of this same gap by
    // rejecting snapshots tagged with a stale sync generation — removed
    // 2026-09-07: it never had confirmed evidence of fixing the original
    // cross-document poisoning it targeted, and it was provably discarding
    // legitimate captures made in this exact window instead. Closing the gap
    // itself, rather than filtering messages that fall into it, needs no such
    // guard.)
    // DisplayName is "highly context sensitive" per its own doc comment and
    // isn't guaranteed to carry the saved extension — FilePath (.gh vs .ghx,
    // whichever the user actually saved as) is the reliable source once the
    // document has one. "unnamed" matches Grasshopper's own canvas title
    // (e.g. "Grasshopper - unnamed*") for a document that hasn't been saved yet.
    private static string TitleFor(Grasshopper.Kernel.GH_Document doc) =>
        $"Slate - {(doc.IsFilePathDefined ? Path.GetFileName(doc.FilePath) : "unnamed")}";

    // A document opened from disk can go active (firing OnActiveDocumentChanged,
    // which is what drives the Text update below) before GH_IO has finished
    // assigning its FilePath — confirmed live, 2026-09-24: opening a saved file
    // while an unnamed one was showing left the title stuck on "unnamed". Each
    // doc's FilePathChanged event is the actual authoritative signal for when
    // FilePath settles (covers that race AND a later Save As on a still-active
    // unnamed doc), so every doc we ever title gets hooked once, live for as
    // long as it does (unhooked in EvictDocument on close).
    private static readonly HashSet<Grasshopper.Kernel.GH_Document> _titleHookedDocs = new();

    private static void OnDocumentFilePathChanged(object sender, Grasshopper.Kernel.GH_DocFilePathEventArgs e)
    {
        if (HostDocument == e.Document) GetOrCreate().Text = TitleFor(e.Document);
    }

    // The document whose deferred RestoreState (see SyncToDocument) hasn't run
    // yet. Until it does, the WebView still shows the PREVIOUS document's
    // panel, so a state_snapshot arriving in that gap describes the previous
    // document, not HostDocument — and WebView2 can deliver one ahead of the
    // BeginInvoke'd restore. Accepting it overwrote the new file's seeded
    // ui_state with the old file's, and the restore then found none of those
    // controls in the new file: it opened with an empty panel, and saving at
    // that point wrote the empty panel into the file. Confirmed live,
    // 2026-12-21 (second Slate file opened while another was showing). Only
    // this gap is guarded: anything captured in it lands in a DOM the restore
    // is about to replace anyway.
    private static Grasshopper.Kernel.GH_Document? _pendingRestoreDoc;

    public static void SyncToDocument(Grasshopper.Kernel.GH_Document doc, bool deferIfRestoring = false)
    {
        if (doc == HostDocument) return;
        _pendingRestoreDoc = null;
        HostDocument = doc;
        if (_titleHookedDocs.Add(doc)) doc.FilePathChanged += OnDocumentFilePathChanged;
        GetOrCreate().Text = TitleFor(doc);
        ApplyGeometryForDocument(doc);

        // Applying to an already-visible window (see ApplyGeometry's own
        // comment) reliably sticks — so if that's what just happened, tell
        // EnsureVisible's reconcile below (or whenever it next runs for this
        // doc) it doesn't need to redo it. Without this, a doc switch that
        // never hides the window (a plain tab switch, or a freshly-opened
        // file's AddedToDocument firing this mid-load while the previous
        // doc's UI is still on screen) applies geometry here correctly, then
        // EnsureVisible reapplies it AGAIN moments later purely because
        // _lastGeometrySyncedDoc was never told about this call. For a
        // maximized target, ApplyGeometry's forced Normal-then-Maximized
        // round trip (needed once, to escape a stale Maximized left over
        // from the previous document — see its own comment) then visibly
        // repeats a second time on a window that was already correctly
        // maximized: confirmed live as a maximize -> flash to normal -> back
        // to maximize flicker when opening an already-maximized-saved file.
        // Only applies when the window was already visible: a hidden window
        // still needs EnsureVisible's post-Show reapply, per the same
        // "doesn't reliably stick while hidden" finding — that path is
        // untouched (its `!wasVisible` check still forces a reconcile).
        if (_instance != null && !_instance.IsDisposed && _instance.Visible)
            _lastGeometrySyncedDoc = doc;

        bool hasCachedState = _uiStateByDoc.ContainsKey(doc);

        void DoSync()
        {
            if (_pendingRestoreDoc == doc) _pendingRestoreDoc = null;
            // Superseded by a later switch before this ran — leave the
            // window to whatever that one set up instead of clobbering it.
            if (HostDocument != doc)
            {
                DebugLog($"SyncToDocument: deferred sync for doc={doc.DisplayName} skipped — superseded by a later switch to {HostDocument?.DisplayName ?? "null"}.");
                return;
            }
            if (_uiStateByDoc.TryGetValue(doc, out var json))
            {
                DebugLog($"SyncToDocument: RestoreState running for doc={doc.DisplayName}.");
                GetOrCreate().RestoreState(json, doc);
            }
            else
            {
                DebugLog($"SyncToDocument: ResetAll running for doc={doc.DisplayName} — no cached ui_state.");
                GetOrCreate().ResetAll();
            }
        }

        if (deferIfRestoring && hasCachedState)
        {
            var win = GetOrCreate();
            _ = win.Handle; // force handle creation so BeginInvoke below always works, even on this session's very first sync
            _pendingRestoreDoc = doc;
            win.BeginInvoke((Action)DoSync);
        }
        else
        {
            DoSync();
        }
    }

    // ── solve throttle (latest-value batching) ───────────────────────────────
    // Only the most recent value per slider ID survives to the next solve.
    // SetSliderValue is called exactly once per slider per solve, never on every IPC message.
    private static readonly Dictionary<string, double> _latestValues = new();
    // Colour is a hex string, not a double — same batching, its own dictionary,
    // shares the _solveRunning gate so a drag on either kind of control coalesces
    // into the same single-solve cycle instead of flooding ExpireSolution calls.
    private static readonly Dictionary<string, string> _latestColourValues = new();
    // MD Slider's (x, y) pair — same batching, same _solveRunning gate.
    private static readonly Dictionary<string, (double X, double Y)> _latestMdValues = new();
    // Graph Mapper: the graph type to be on + the grip positions (index order).
    // Only >= 0 means "just this grip moved" (a pointer drag); -1 = apply every
    // grip that differs (undo / restore). Needed because many graph types
    // reposition OTHER grips themselves when one moves (Gaussian, Perlin...) —
    // writing back the UI's stale copy of those would fight the graph.
    private static readonly Dictionary<string, (Guid TypeId, List<(double X, double Y)> Grips, int Only)> _latestGraphValues = new();
    // "Only" marker for a graph value that comes from a scene: every grip is
    // written (like -1), and the grips are applied after a type switch too.
    private const int SceneGraphApply = -2;
    private static bool _solveRunning;
    // An apply_scene is waiting for its solve(s) to finish (see OnDocSolutionEnd).
    private static bool _sceneApplyPending;

    // ── status bar: last solve time + last save ─────────────────────────────
    // Solve time is measured here (SolutionStart → SolutionEnd) rather than read
    // from a GH property, so it is exactly the wall time of the last solve.
    private static readonly System.Diagnostics.Stopwatch _solveWatch = new();
    private static double? _lastSolveMs;

    private static void OnDocSolutionStart(object sender, Grasshopper.Kernel.GH_SolutionEventArgs e) =>
        _solveWatch.Restart();

    // Last solve duration, the .gh file's last write time (the real file, not
    // GH's autosave copy) and the modified flag, for the status bar.
    internal void PushDocStatus()
    {
        var doc = HostDocument;
        long? savedAt = null;
        try
        {
            if (doc != null && doc.IsFilePathDefined && File.Exists(doc.FilePath))
                savedAt = new DateTimeOffset(File.GetLastWriteTimeUtc(doc.FilePath)).ToUnixTimeMilliseconds();
        }
        catch { /* unreadable path: just no "saved" readout */ }
        PostToJs(JsonSerializer.Serialize(new { type = "doc_status", solveMs = _lastSolveMs, savedAt, modified = doc?.IsModified ?? false }));
    }

    private static void OnDocSolutionEnd(object sender, Grasshopper.Kernel.GH_SolutionEventArgs e)
    {
        if (_solveWatch.IsRunning) { _solveWatch.Stop(); _lastSolveMs = _solveWatch.Elapsed.TotalMilliseconds; }
        // SolutionEnd may fire on GH background thread — marshal to UI thread for thread safety.
        var win = _instance;
        win?.BeginInvoke((Action)(() =>
        {
            if (_latestValues.Count == 0 && _latestColourValues.Count == 0 && _latestMdValues.Count == 0 && _latestGraphValues.Count == 0)
            {
                _solveRunning = false;
                // Nothing left queued: the last scene applied has fully solved —
                // the Scenes menu stops its spinner.
                if (_sceneApplyPending)
                {
                    _sceneApplyPending = false;
                    win.PostToJs(JsonSerializer.Serialize(new { type = "scene_applied" }));
                    // Custom Previews with Focus on: frame the model the scene built.
                    win.ZoomViewportsToFocus(extentsIfNone: false);
                }
            }
            else
            {
                // Show this solve in Slate's own viewports before the next
                // queued values expire the document again.
                win.PaintViewportsBetweenSolves();
                ApplyLatestValues();
            }
            PushSliderNameUpdates();
            PushSliderRangeUpdates();
            PushSliderValueUpdates();
            PushPanelTextUpdates();
            PushItemPickerUpdates();
            PushHumanValueListUpdates();
            PushValueListUpdates();
            PushColourPickerUpdates();
            PushMdSliderUpdates();
            PushGraphMapperUpdates();
            PushTriggerUpdates();
            PushGeometryParamUpdates();
            PushDataDamGateUpdates();
            PushDataDamUpdates();
            PushCustomPreviewUpdates();
            PushCurvePreviewUpdates();
            PushParamViewerUpdates();
            win.FlushHeldViewportPaint();
            win.PushDocStatus();
        }));
    }

    // GH_Document.Modified flips false exactly when Save/SaveQuiet/SaveAs
    // finishes writing the file to disk — a much more direct "a real save
    // just happened" signal than piggybacking on Write(), which GH also
    // calls for every undo checkpoint and copy/paste, and which
    // LogWriteSummary intentionally silences when the content hasn't
    // changed since the last call. This logs on EVERY save regardless of
    // content, which is the point: confirming the save reached this
    // component at all, even when nothing was captured/changed.
    private static void OnDocModifiedChanged(object sender, Grasshopper.Kernel.GH_DocModifiedEventArgs e)
    {
        if (e.Modified) return; // only the dirty→clean transition means "just saved"
        if (_restoringModified) return; // our own ScheduleLogFlush restoring IsModified after the fact — not a real save
        var state = GetSerializedState(e.Document);
        _lastSavedAt[e.Document] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        Log(state == null
            ? "Saved (no captured UI for this document)."
            : $"Saved: {SummarizeStateCounts(state)}.");
        _instance?.BeginInvoke((Action)(() => _instance?.PushDocStatus()));   // any save, GH's own Ctrl+S too
    }

    // Catches color changes made directly on the canvas (right-click the
    // picker), not just ones made through Slate.
    private static void PushColourPickerUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._colourPickers)
        {
            var name = kv.Value.NickName;
            var hex  = ColorToHex(kv.Value.SwatchColour);
            var fingerprint = name + hex;
            if (_lastPushedColours.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedColours[kv.Key] = fingerprint;

            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "colourPicker_update",
                id = kv.Key,
                name,
                value = hex
            }));
        }
    }

    // Catches value/domain changes made directly on the canvas (dragging the
    // MD Slider's own grip, or editing its intervals) — same reasoning as
    // PushColourPickerUpdates. Z is not shown in the row; sent anyway so a 3D
    // slider's third axis can be added later without a protocol change.
    private static void PushMdSliderUpdates()
    {
        var win = _instance;
        if (win == null) return;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var kv in win._mdSliders)
        {
            var md = kv.Value;
            var payload = MdSliderPayload(md);
            var fingerprint = md.NickName + "|" + string.Join("|", new[] {
                payload.x, payload.y, payload.xMin, payload.xMax, payload.yMin, payload.yMax
            }.Select(d => d.ToString("R", inv)));
            if (_lastPushedMdSliders.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedMdSliders[kv.Key] = fingerprint;

            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "mdSlider_update",
                id = kv.Key,
                name = md.NickName,
                value = new { x = payload.x, y = payload.y },
                payload.xMin, payload.xMax, payload.yMin, payload.yMax
            }));
        }
    }

    // ── Graph Mapper ────────────────────────────────────────────────────────
    // Fallback sample count for the curve preview (only used when a graph's own
    // GDI_GraphPath yields nothing): GH's own IGH_Graph is the only thing that
    // knows each type's maths, so JS gets points, never a formula.
    private const int GraphCurveSamples = 64;

    // Virtual width handed to GDI_GraphPath — ~3 samples per pixel of the pad
    // (~200-400 px on screen), the point past which more samples are invisible.
    private const float GraphPathResolution = 1000f;
    // Douglas-Peucker tolerance in unit-box terms: 0.0005 of a ~300 px pad is
    // ~0.15 px, so the simplified line is visually identical but a smooth curve
    // shrinks from ~1000 points to a few dozen (the path is re-sent on every solve).
    private const double GraphPathTolerance = 0.0005;

    // Douglas-Peucker, iterative (no recursion depth to worry about on 1000+ points).
    // Keeps the first and last point; works for any polyline, including curves that
    // double back on themselves (Interpolated / Polyline graphs).
    private static List<double[]> SimplifyPath(List<double[]> pts, double tol)
    {
        if (pts.Count < 3) return pts;
        var keep = new bool[pts.Count];
        keep[0] = keep[pts.Count - 1] = true;
        var stack = new Stack<(int Lo, int Hi)>();
        stack.Push((0, pts.Count - 1));
        while (stack.Count > 0)
        {
            var (lo, hi) = stack.Pop();
            double ax = pts[lo][0], ay = pts[lo][1], dx = pts[hi][0] - ax, dy = pts[hi][1] - ay;
            double len = Math.Sqrt(dx * dx + dy * dy), maxD = -1;
            int idx = -1;
            for (int i = lo + 1; i < hi; i++)
            {
                double px = pts[i][0] - ax, py = pts[i][1] - ay;
                double d = len < 1e-12 ? Math.Sqrt(px * px + py * py) : Math.Abs(px * dy - py * dx) / len;
                if (d > maxD) { maxD = d; idx = i; }
            }
            if (maxD > tol && idx > 0)
            {
                keep[idx] = true;
                stack.Push((lo, idx));
                stack.Push((idx, hi));
            }
        }
        var result = new List<double[]>(pts.Count / 4 + 2);
        for (int i = 0; i < pts.Count; i++) if (keep[i]) result.Add(pts[i]);
        return result;
    }

    private static System.Reflection.MethodInfo? _rememberGraphMi, _recallGraphMi;

    // Same two private helpers the native "graph type" menu uses, so Slate keeps
    // a type's last grip positions across switches exactly like the canvas does.
    private static void EnsureGraphMapperReflection()
    {
        if (_rememberGraphMi != null) return;
        var f = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        _rememberGraphMi = typeof(GH_GraphMapper).GetMethod("RememberGraph", f);
        _recallGraphMi   = typeof(GH_GraphMapper).GetMethod("RecallGraph", f);
    }

    private static IEnumerable<object> GraphTypeList() =>
        Grasshopper.Instances.ComponentServer.GraphProxies
            .Select(p => (object)new { id = p.GUID.ToString(), name = p.Name });

    private static object GraphMapperState(GH_GraphMapper gm)
    {
        var graph = gm.Graph;   // null = fresh mapper in the native "no graph" state
        var grips = new List<object>();
        var path  = new List<double[]>();
        if (graph != null)
        {
            foreach (var g in graph.Grips)
                grips.Add(new { x = g.X, y = g.Y, c = g.Constraint.ToString() });

            // The curve the CANVAS draws: GDI_GraphPath returns the graph's own
            // polyline in the unit box (y up) — the rectangle argument is ignored,
            // the container remaps afterwards (RemapPointsToGraphRegion). This is
            // NOT the same as sampling ValueAt(x): graphs defined by a curve through
            // their grips (Interpolated, Polyline...) stop being functions of x as
            // soon as a grip passes its neighbour, ValueAt then returns only the
            // first intersection and a sampled plot skips whole stretches — a point
            // looks stranded off the curve while GH still draws it through it.
            //
            // The rectangle's WIDTH still matters though, even though the returned
            // coordinates are unit-box: function graphs (Sine, Perlin, Sinc, Curve
            // Mapper...) are sampled by GH_AbstractGraph.GHGraphToPointArray at
            // ~one ValueAt per pixel of width, Sine scaling that with its wave
            // count too (a 1px-wide rect gives a 2-point straight line, and 25 waves
            // need ~1000 samples to stay smooth). Curve graphs (Bezier, Interpolated,
            // Polyline) turn their Rhino curve into points and ignore the width.
            try
            {
                foreach (var p in graph.GDI_GraphPath(new System.Drawing.RectangleF(0, 0, GraphPathResolution, 1)))
                    if (!float.IsNaN(p.X) && !float.IsNaN(p.Y) && !float.IsInfinity(p.X) && !float.IsInfinity(p.Y))
                        path.Add(new double[] { Math.Round(p.X, 4), Math.Round(p.Y, 4) });
                path = SimplifyPath(path, GraphPathTolerance);
            }
            catch { /* fall through to the ValueAt fallback */ }

            if (path.Count < 2)
            {
                path.Clear();
                for (int i = 0; i <= GraphCurveSamples; i++)
                {
                    double x = (double)i / GraphCurveSamples, y;
                    try { y = graph.ValueAt(x); } catch { y = 0; }
                    path.Add(new double[] { x, double.IsNaN(y) || double.IsInfinity(y) ? 0 : y });
                }
            }
        }
        return new { typeId = graph?.GraphTypeID.ToString() ?? "", grips, path, locked = gm.Container?.LockGrips ?? false };
    }

    private static void PushGraphMapperUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._graphMappers)
        {
            var state = System.Text.Json.JsonSerializer.Serialize(GraphMapperState(kv.Value));
            var fingerprint = kv.Value.NickName + state;
            if (_lastPushedGraphMappers.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedGraphMappers[kv.Key] = fingerprint;

            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "graphMapper_update",
                id = kv.Key,
                name = kv.Value.NickName,
                value = GraphMapperState(kv.Value)
            }));
        }
    }

    // Returns true when the type actually changed (caller then ignores the
    // grips that came with the message — they belong to the old type).
    private static bool ApplyGraphValue(GH_GraphMapper gm, Guid typeId, List<(double X, double Y)> grips, int only)
    {
        var current = gm.Graph;

        // Same sequence as the native graph-type menu (Menu_GraphTypeItemClicked).
        // A freshly dropped Graph Mapper has NO graph and no container at all
        // ("no graph" state) — the container is only created on the first pick,
        // so a null container is the normal starting point, not an error.
        if (current == null || current.GraphTypeID != typeId)
        {
            var next = Grasshopper.Instances.ComponentServer.EmitGraph(typeId);
            if (next == null) return false;
            EnsureGraphMapperReflection();
            if (current != null) _rememberGraphMi?.Invoke(gm, new object[] { current });
            next.PrepareForUse();
            _recallGraphMi?.Invoke(gm, new object[] { next });
            var fresh = gm.Container ?? new Grasshopper.Kernel.Graphs.GH_GraphContainer(next);
            fresh.Graph = next;
            // set_Container re-hooks GraphChanged, runs PrepareForUse and fires
            // OnGraphChanged itself (which expires the mapper) — nothing to add.
            gm.Container = fresh;
            return true;
        }

        // Same sequence as GH_GraphContainer.RespondToMouseMove: set X/Y, then
        // grip.OnGripChanged(true) — the graph subscribes to every grip's
        // GripChanged (GH_AbstractGraph.AddGrip), that is where Bezier handles,
        // grip constraints and the curve caches get updated — then ONE
        // container.OnGraphChanged(true), which clears the caches and expires
        // the mapper (GH_GraphMapper.GraphChanged -> ExpireSolution(true)).
        // Writing X/Y alone (what this used to do) left the graph's internal
        // state stale: the points moved but the curve did not follow.
        var container = gm.Container!;
        var list = container.Graph.Grips;
        if (list.Count == grips.Count)
        {
            bool changed = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (only >= 0 && i != only) continue;
                if (list[i].X == grips[i].X && list[i].Y == grips[i].Y) continue;
                list[i].X = grips[i].X;
                list[i].Y = grips[i].Y;
                list[i].OnGripChanged(true);
                changed = true;
            }
            if (changed) container.OnGraphChanged(true);
        }
        return false;
    }

    private static (double x, double y, double xMin, double xMax, double yMin, double yMax) MdSliderPayload(GH_MultiDimensionalSlider md) =>
        (md.X, md.Y, md.XInterval.Min, md.XInterval.Max, md.YInterval.Min, md.YInterval.Max);

    // Catches Interval/LockTargets changes made directly on the canvas (the
    // native ModeBox/LockBox, or the right-click Interval submenu) — same
    // reasoning as PushColourPickerUpdates. Only fires on the next solve
    // anywhere in the doc, same caveat as that one: a Trigger edit alone
    // doesn't itself schedule a solve.
    private static void PushTriggerUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._triggers)
        {
            var name = kv.Value.NickName;
            var interval = kv.Value.Interval;
            var intervalString = kv.Value.IntervalString;
            var lockTargets = kv.Value.LockTargets;
            // Paused = the object's own Locked flag: that is what the native
            // PlayBox toggles on a cyclic trigger (see trigger_fire).
            var paused = kv.Value.Locked;
            var fingerprint = name + "" + interval + "" + intervalString + "" + lockTargets + "" + paused;
            if (_lastPushedTriggers.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedTriggers[kv.Key] = fingerprint;

            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "trigger_update",
                id = kv.Key,
                name,
                interval,
                intervalString,
                lockTargets,
                paused
            }));
        }
    }

    // Catches count changes made outside a Slate pick — most importantly, a
    // referenced object deleted/undone in Rhino, which leaves the item in
    // PersistentData but breaks its live geometry (see InternalizeExistingData's
    // comment for why toggling internalize as soon as it happens is the real
    // fix; this just keeps the displayed count honest for whatever's live).
    // Also catches a NickName rename or a manual canvas-side "Set/Internalize".
    private static void PushGeometryParamUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._geometryParams)
        {
            var name  = kv.Value.NickName;
            var count = kv.Value.VolatileDataCount;
            var wired = kv.Value.SourceCount > 0;
            var fingerprint = name + "" + count + "" + wired;
            if (_lastPushedGeometryParams.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedGeometryParams[kv.Key] = fingerprint;

            win.PostToJs(SlateEvent.GeometryParamUpdated(kv.Key, name, count, wired));
        }
    }

    // Gate check — see data-dam-capture.md's "Select Gate" / "Gate Options"
    // design. Runs every solve end (same reasoning/caveat as
    // PushTriggerUpdates: a gate source changing alone doesn't itself
    // schedule a solve, so this only reacts once something else in the doc
    // causes one). A source deleted from the canvas silently drops the link —
    // no error surfaced, per the agreed UX; PushDataDamUpdates (called right
    // after) picks up the resulting gateLinked=false on its own next
    // fingerprint check.
    private static void PushDataDamGateUpdates()
    {
        var win = _instance;
        if (win == null || win._dataDamGates.Count == 0) return;
        var doc = _hostDocument;

        foreach (var damId in win._dataDamGates.Keys.ToList())
        {
            var gate = win._dataDamGates[damId];
            bool stillLive = doc != null && doc.Objects.Contains(gate);
            if (!stillLive)
            {
                win._dataDamGates.Remove(damId);
                win._dataDamGateLastValue.Remove(damId);
                continue;
            }

            if (!TryGetGateBoolValue(gate, out var current)) continue;
            bool previous = win._dataDamGateLastValue.TryGetValue(damId, out var p) && p;
            win._dataDamGateLastValue[damId] = current;

            if (!win._dataDams.TryGetValue(damId, out var dam)) continue;
            bool alwaysGate = win._dataDamGateMode.TryGetValue(damId, out var gm) && gm == "always";

            // "always": deliberately never touches dam.Mode (see the type's
            // comment) — instead it leans on TransferPossible, the same public
            // flag GH_DataDamAttributes.RespondToMouseUp itself checks before
            // enabling its click ("there's new data waiting"). It's set true
            // by the dam's own ExpireSolution override whenever upstream data
            // actually changes (even the swallowed recompute=false path still
            // sets it), and reset false at the top of every SolveInstance —
            // so checking it here is what makes "while gated true, act like
            // Always" self-throttling: no new upstream data since the last
            // forced release means no forced release, so this can never loop
            // forever on its own SolutionEnd feedback. "once" keeps the
            // original rising-edge behavior — a single release per false→true
            // transition, regardless of TransferPossible.
            bool shouldRelease = alwaysGate
                ? current && dam.TransferPossible
                : !previous && current;

            if (shouldRelease)
            {
                // GH_DataDamComponent overrides ExpireSolution(bool) —
                // confirmed via ilspycmd decompile (Grasshopper.dll). The
                // recompute=false path (ApplyLatestValues' own idiom
                // elsewhere in this file) is a dead end here: in Never/Delay
                // mode the override never calls base.ExpireSolution at all,
                // so the dam is never actually queued and nothing updates —
                // this was the real cause of a gate's false→true edge doing
                // nothing. The real release (confirmed from
                // GH_DataDamAttributes.RespondToMouseUp) is exactly
                // ExpireSolution(true). Calling that synchronously here would
                // re-enter the solver (this runs from inside SolutionEnd
                // itself), so it's deferred one tick via BeginInvoke instead —
                // same reasoning OnDocSolutionEnd already uses to get off the
                // solve thread in the first place.
                win.BeginInvoke((Action)(() => dam.ExpireSolution(true)));
            }
        }
    }

    // Catches Mode/Delay/name changes made directly on the native canvas
    // (the right-click submenu), plus a gate link breaking (see
    // PushDataDamGateUpdates) — same reasoning as PushTriggerUpdates.
    private static void PushDataDamUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._dataDams)
        {
            var dam = kv.Value;
            var (mode, delaySeconds, delayLabel) = DescribeDam(dam);
            bool gateLinked = win._dataDamGates.TryGetValue(kv.Key, out var gate);
            string? gateName = gateLinked ? gate!.NickName : null;
            bool transferPossible = dam.TransferPossible;
            var fingerprint = dam.NickName + "" + mode + "" + delaySeconds + "" + gateLinked + "" + gateName + "" + transferPossible;
            if (_lastPushedDataDams.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedDataDams[kv.Key] = fingerprint;

            win.PostToJs(SlateEvent.DataDamUpdated(kv.Key, dam.NickName, mode, delaySeconds, delayLabel, transferPossible, gateLinked, gateName));
        }
    }

    // Unlike the other Push*Updates above (a handful of scalar fields), the
    // whole rebuilt tree IS the fingerprint here — correctness over a cheap
    // proxy (e.g. branch count alone would miss an item added/removed inside
    // an existing branch). Fine at UI scale; revisit if a real file ever
    // shows this costing anything on a busy solve.
    private static void PushParamViewerUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._paramViewers)
        {
            var pv = kv.Value;
            var name = pv.NickName;
            var tree = BuildParamViewerTree(pv);
            var fingerprint = name + JsonSerializer.Serialize(tree);
            if (_lastPushedParamViewers.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedParamViewers[kv.Key] = fingerprint;

            win.PostToJs(SlateEvent.ParamViewerUpdated(kv.Key, name, tree));
        }
        foreach (var kv in win._pathMappers)
        {
            var pm = kv.Value;
            EnsureDefaultMapping(pm);
            var name = pm.NickName;
            var tree = BuildPathMapperTree(pm);
            var mapping = BuildMappingInfo(pm);
            var fingerprint = name + JsonSerializer.Serialize(tree) + JsonSerializer.Serialize(mapping);
            if (_lastPushedParamViewers.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedParamViewers[kv.Key] = fingerprint;

            win.PostToJs(SlateEvent.ParamViewerUpdated(kv.Key, name, tree, mapping));
        }
    }

    // These pushes run on EVERY document solve — anywhere in the canvas,
    // not just Slate-related changes — across every tracked object, over every
    // workspace. Left unguarded that's O(tracked objects) wasted messages (each
    // triggering a full workspace-tree rebuild in JS) per solve, even when
    // nothing actually changed. Caching the last-pushed fingerprint per id and
    // skipping unchanged ones cuts that down to just real changes.
    private static readonly Dictionary<string, string> _lastPushedNames   = new();
    private static readonly Dictionary<string, string> _lastPushedPanels = new();
    private static readonly Dictionary<string, string> _lastPushedPickers = new();
    private static readonly Dictionary<string, string> _lastPushedHumanLists = new();
    private static readonly Dictionary<string, string> _lastPushedValueLists = new();
    private static readonly Dictionary<string, string> _lastPushedColours = new();
    private static readonly Dictionary<string, string> _lastPushedMdSliders = new();
    private static readonly Dictionary<string, string> _lastPushedGraphMappers = new();
    private static readonly Dictionary<string, string> _lastPushedTriggers = new();
    private static readonly Dictionary<string, string> _lastPushedGeometryParams = new();
    private static readonly Dictionary<string, string> _lastPushedDataDams = new();
    private static readonly Dictionary<string, string> _lastPushedCustomPreviews = new();
    private static readonly Dictionary<string, string> _lastPushedParamViewers = new();
    // Slider/toggle/button VALUE — see PushSliderValueUpdates below.
    private static readonly Dictionary<string, string> _lastPushedControlValues = new();
    // Slider min/max/decimalPlaces — see PushSliderRangeUpdates below.
    private static readonly Dictionary<string, string> _lastPushedSliderRanges = new();

    private static void ClearPushCaches()
    {
        _lastPushedSliderRanges.Clear();
        _lastPushedNames.Clear();
        _lastPushedPanels.Clear();
        _lastPushedHumanLists.Clear();
        _lastPushedValueLists.Clear();
        _lastPushedColours.Clear();
        _lastPushedMdSliders.Clear();
        _lastPushedGraphMappers.Clear();
        _lastPushedPickers.Clear();
        _lastPushedTriggers.Clear();
        _lastPushedGeometryParams.Clear();
        _lastPushedDataDams.Clear();
        _lastPushedCustomPreviews.Clear();
        _lastPushedParamViewers.Clear();
        _lastPushedControlValues.Clear();
    }

    private static void PushSliderNameUpdates()
    {
        var win = _instance;
        if (win == null) return;

        // allowEmpty: ImpliedNickName (sliders) falls back automatically and never
        // comes back truly empty, but a real NickName does once the user clears
        // it in GH — that "cleared" state has to reach JS too, or it keeps
        // showing the last cached (non-empty) name.
        void PushIfChanged(string id, string name, bool allowEmpty = false)
        {
            if (!allowEmpty && string.IsNullOrWhiteSpace(name)) return;
            if (_lastPushedNames.TryGetValue(id, out var last) && last == name) return;
            _lastPushedNames[id] = name;
            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "slider_name_update",
                id,
                name
            }));
        }

        // _valueLists is excluded here — its name is folded into
        // PushValueListUpdates' own fingerprint below, alongside options/value,
        // so it isn't pushed twice.
        foreach (var kv in win._sliders)    PushIfChanged(kv.Key, kv.Value.ImpliedNickName);
        foreach (var kv in win._toggles)    PushIfChanged(kv.Key, kv.Value.NickName, allowEmpty: true);
        foreach (var kv in win._buttons)    PushIfChanged(kv.Key, kv.Value.NickName, allowEmpty: true);
        foreach (var kv in win._pancakeTrueOnlyButtons) PushIfChanged(kv.Key, kv.Value.NickName, allowEmpty: true);
    }

    // Slider bounds + precision. Captured once at add time, so editing the
    // slider's min/max/accuracy on the canvas left the JS copy on the old range
    // (thumb past 100%, stale bound labels, wrong clamp). Same solve-end
    // broadcast + diff-cache shape as the name/value pushes.
    private static void PushSliderRangeUpdates()
    {
        var win = _instance;
        if (win == null) return;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var kv in win._sliders)
        {
            double min = (double)kv.Value.Slider.Minimum;
            double max = (double)kv.Value.Slider.Maximum;
            int decimalPlaces = EffectiveDecimalPlaces(kv.Value.Slider);
            var fingerprint = min.ToString(inv) + "|" + max.ToString(inv) + "|" + decimalPlaces;
            if (_lastPushedSliderRanges.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedSliderRanges[kv.Key] = fingerprint;
            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "slider_range_update",
                id = kv.Key,
                min,
                max,
                decimalPlaces
            }));
        }
    }

    // Slider/toggle/button VALUE. Until a control could have more than one
    // Slate widget bound to it (Alt-drag copies — see duplicateSlider in
    // Pane.svelte), a value only ever changed through that one widget's own
    // drag, so JS's own optimistic update was the only place it needed to
    // live and this push never had to exist. Now a value changed through one
    // copy (or by hand on the canvas) has to reach every sibling copy too —
    // same solve-end broadcast + diff-cache shape as PushSliderNameUpdates
    // above, just for CurrentValue/Value/ButtonDown instead of the name.
    // Scoped to the three native types for now (not the Pancake true-only
    // button, which needs its own reflection-based value read).
    private static void PushSliderValueUpdates()
    {
        var win = _instance;
        if (win == null) return;

        void PushIfChanged(string id, object value)
        {
            // Invariant culture — a plain ToString() would format the diff-cache
            // fingerprint with a locale decimal separator (e.g. "1,5" under a
            // Turkish OS locale), which is harmless here (comparison-only, never
            // sent over the wire) but needlessly fragile.
            string fingerprint = value is double d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : (value.ToString() ?? "");
            if (_lastPushedControlValues.TryGetValue(id, out var last) && last == fingerprint) return;
            _lastPushedControlValues[id] = fingerprint;
            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "control_value_update",
                id,
                value
            }));
        }

        foreach (var kv in win._sliders) PushIfChanged(kv.Key, (double)kv.Value.CurrentValue);
        // Toggles and buttons go out as 0/1, the form the UI stores them in
        // (ToggleAdded/ButtonAdded, ToggleRow). Sent as true/false they never
        // equalled the saved 0/1, so the first push after opening a file read
        // as an edit: the .gh was marked modified the moment it opened.
        foreach (var kv in win._toggles) PushIfChanged(kv.Key, kv.Value.Value ? 1 : 0);
        foreach (var kv in win._buttons) PushIfChanged(kv.Key, kv.Value.ButtonDown ? 1 : 0);
    }

    // GH_Panel.UserText is only the typed-in source text for an unwired panel
    // (the string it feeds downstream). A wired panel never touches UserText —
    // GH_Param<T>.CollectData() copies the source's data straight into
    // VolatileData instead of running CollectVolatileData_Custom(), so the
    // canvas's own display (GH_PanelAttributes.GetContentAsString) reads
    // VolatileData once there's a source. Mirror that here, or a wired panel's
    // captured value always comes through empty.
    private static string GetPanelText(GH_Panel panel)
    {
        if (panel.SourceCount == 0) return panel.UserText;

        if (panel.VolatileData is Grasshopper.Kernel.Data.GH_Structure<Grasshopper.Kernel.Types.GH_String> data)
        {
            return string.Join("\n", data.AllData(true)
                .OfType<Grasshopper.Kernel.Types.GH_String>()
                .Select(g => g.Value ?? ""));
        }
        return "";
    }

    // Panels carry more than a name (text content + connected/editable state),
    // and that content can change every solve even without the user touching
    // Slate — so they get their own push, separate from the name-only sync.
    private static void PushPanelTextUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._panels)
        {
            var name     = kv.Value.NickName;
            var text     = GetPanelText(kv.Value);
            var readOnly = kv.Value.SourceCount > 0;
            var fingerprint = name + "" + text + "" + readOnly;
            if (_lastPushedPanels.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedPanels[kv.Key] = fingerprint;

            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "panel_text_update",
                id = kv.Key,
                name,
                text,
                readOnly
            }));
        }
    }

    // DataList is null when the picker has nothing wired into it yet — every
    // read of it goes through here instead of crashing capture/sync silently.
    private static List<string> GetPickerOptions(GH_ItemPicker picker) =>
        picker.DataList?.Cast<object>().Select(o => o?.ToString() ?? "").ToList() ?? new List<string>();

    // The candidate list comes from a wired input, which can change on its own
    // between solves — so like panels, item pickers get their own push instead
    // of relying on the name-only sync.
    private static void PushItemPickerUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._itemPickers)
        {
            var options = GetPickerOptions(kv.Value);
            var name    = kv.Value.NickName;
            var index   = kv.Value.TreeIndex;
            var fingerprint = name + "" + index + "" + string.Join("", options);
            if (_lastPushedPickers.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedPickers[kv.Key] = fingerprint;

            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "itemPicker_update",
                id = kv.Key,
                name,
                options,
                value = index
            }));
        }
    }

    // Human's "Item Selector" — same reasoning as item pickers: its list comes
    // from a wired input and can change between solves on its own.
    private static void PushHumanValueListUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._humanValueLists)
        {
            var (options, value, multi, cycle, loop) = GetHumanListItems(kv.Value);
            var name = kv.Value.NickName;
            var fingerprint = name + "" + multi + "" + JsonSerializer.Serialize(value) + "" + string.Join("", options);
            if (_lastPushedHumanLists.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedHumanLists[kv.Key] = fingerprint;

            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "humanValueList_update",
                id = kv.Key,
                name,
                options,
                value,
                multiSelect = multi,
                cycle,
                loop
            }));
        }
    }

    // Native Value List's items are edited by hand on the canvas ("List,
    // item" / double-click), not fed by a wired input like item pickers or
    // Human's selector — but they can still change after the Value List was
    // already added to a Slate tab, and until now nothing re-pushed them
    // (only NickName was kept live via PushSliderNameUpdates). Same
    // reasoning/shape as PushHumanValueListUpdates, just for GH_ValueList.
    private static void PushValueListUpdates()
    {
        var win = _instance;
        if (win == null) return;
        foreach (var kv in win._valueLists)
        {
            var valueList = kv.Value;
            var options = valueList.ListItems.Select(li => li.Name).ToList();
            var (value, multi) = GetValueListSelection(valueList);
            var name = valueList.NickName;
            var cycle = IsCycleMode(valueList.ListMode);
            var loop = IsLoopMode(valueList.ListMode);
            var fingerprint = name + "" + multi + "" + cycle + "" + loop + "" + System.Text.Json.JsonSerializer.Serialize(value) + "" + string.Join("", options);
            if (_lastPushedValueLists.TryGetValue(kv.Key, out var last) && last == fingerprint) continue;
            _lastPushedValueLists[kv.Key] = fingerprint;

            win.PostToJs(System.Text.Json.JsonSerializer.Serialize(new {
                type = "valueList_update",
                id = kv.Key,
                name,
                options,
                value,
                multiSelect = multi,
                cycle,
                loop
            }));
        }
    }

    private static void ApplyLatestValues()
    {
        var win = _instance;
        if (win == null) { _latestValues.Clear(); _latestColourValues.Clear(); _latestMdValues.Clear(); _latestGraphValues.Clear(); _solveRunning = false; return; }

        foreach (var kv in _latestValues)
        {
            if (win._sliders.TryGetValue(kv.Key, out var s))
            {
                s.SetSliderValue((decimal)kv.Value);
                s.ExpireSolution(false);   // expire without scheduling
            }
            else if (win._toggles.TryGetValue(kv.Key, out var tgl))
            {
                tgl.Value = kv.Value != 0;
                tgl.ExpireSolution(false);
            }
            else if (win._buttons.TryGetValue(kv.Key, out var btn))
            {
                btn.ButtonDown = kv.Value != 0;
                btn.ExpireSolution(false);
            }
            else if (win._valueLists.TryGetValue(kv.Key, out var vl))
            {
                if (IsMultiSelectMode(vl.ListMode)) vl.ToggleItem((int)kv.Value);
                else                                vl.SelectItem((int)kv.Value);
                vl.ExpireSolution(false);
            }
            else if (win._itemPickers.TryGetValue(kv.Key, out var picker))
            {
                picker.TreeIndex = (int)kv.Value;
                picker.ExpireSolution(false);
            }
            else if (win._humanValueLists.TryGetValue(kv.Key, out var hvl))
            {
                SelectOrToggleHumanItem(hvl, (int)kv.Value);
                hvl.ExpireSolution(false);
            }
            else if (win._pancakeTrueOnlyButtons.TryGetValue(kv.Key, out var pbtn))
            {
                SetPancakeButtonDown(pbtn, kv.Value != 0);
                pbtn.ExpireSolution(false);
            }
        }

        foreach (var kv in _latestColourValues)
        {
            if (win._colourPickers.TryGetValue(kv.Key, out var cp))
            {
                cp.SwatchColour = HexToColor(kv.Value);
                cp.ExpireSolution(false);
            }
            else if (win._customPreviews.TryGetValue(kv.Key, out var cpv))
                SetPreviewColour(cpv, kv.Value);
            else if (win._curvePreviews.TryGetValue(kv.Key, out var cvv))
                SetCurveColour(cvv, kv.Value);
        }

        foreach (var kv in _latestMdValues)
        {
            if (win._mdSliders.TryGetValue(kv.Key, out var md))
            {
                // X/Y have no setter — Value (Point3d) is the write path, but
                // Value is normalized (0..1 within X/Y/ZInterval) while X/Y are
                // real units: X == XInterval.ParameterAt(Value.X). The UI sends
                // real units, so normalize before writing; keep Z as-is.
                // Clamped to 0..1: a scene saved before the range was narrowed
                // holds a value outside it, which would put the grip outside the box.
                md.Value = new Rhino.Geometry.Point3d(
                    Math.Min(1.0, Math.Max(0.0, md.XInterval.NormalizedParameterAt(kv.Value.X))),
                    Math.Min(1.0, Math.Max(0.0, md.YInterval.NormalizedParameterAt(kv.Value.Y))),
                    md.Value.Z);
                md.ExpireSolution(false);
            }
        }

        foreach (var kv in _latestGraphValues)
        {
            if (win._graphMappers.TryGetValue(kv.Key, out var gm))
            {
                // No ExpireSolution here — the graph's own change notification
                // (see ApplyGraphValue) already expires the mapper.
                // try/catch: this runs inside the _solveRunning gate — an exception
                // escaping here (a graph type from a plug-in that is not installed,
                // a third-party graph throwing) would leave the gate closed and Slate
                // would silently stop applying every later change.
                // SceneGraphApply (apply_scene): the saved grips belong to the saved
                // type, so after a type switch (which ignores the grips that came
                // with it) they are written in a second pass. A type picked in the
                // UI must NOT do that: its message still carries the old type's grips.
                try
                {
                    if (ApplyGraphValue(gm, kv.Value.TypeId, kv.Value.Grips, kv.Value.Only) && kv.Value.Only == SceneGraphApply)
                        ApplyGraphValue(gm, kv.Value.TypeId, kv.Value.Grips, kv.Value.Only);
                }
                catch (Exception ex) { Log($"Graph mapper \"{gm.NickName}\": could not apply change — {ex.Message}"); }
            }
        }

        _latestValues.Clear();
        _latestColourValues.Clear();
        _latestMdValues.Clear();
        _latestGraphValues.Clear();
        _hostDocument?.ScheduleSolution(1, null);
    }

    private static void Log(string msg)
    {
        LogQueue.Enqueue($"[{DateTime.Now:HH:mm:ss}] {msg}");
        ScheduleLogFlush();
    }

    // Log() fires from async paths that run well after SlatePanel's own last
    // SolveInstance — RestoreState/dropped-item messages all arrive on
    // "ui_ready", after the file's initial load solve already
    // drained an (empty) queue to the "Log" output. Without this, every
    // diagnostic line sits in LogQueue until the user happens to flip an
    // input (Show, say), so the output looks silent even when something was
    // actually logged. ExpireSolution(true) forces exactly the recompute
    // that drains it; _logFlushScheduled coalesces a burst of Log() calls
    // (e.g. several dropped-item lines in one RestoreState) into one
    // recompute instead of one per line. Gated by HostComponent + BeginInvoke
    // (same marshalling SyncToDocument uses) since Log() can be called from
    // a WebView2 IPC callback.
    //
    // GH_Document.IsModified flips true on basically any forced recompute —
    // including this purely-diagnostic one, whose only job is refreshing the
    // "Log"/"State" outputs — so a save/open/write immediately followed by
    // this flush used to re-dirty the file the instant it was saved/opened.
    // Snapshotting IsModified and restoring it after the recompute fixes
    // that, but assigning IsModified re-raises ModifiedChanged synchronously
    // — without _restoringModified to swallow that synthetic re-entry,
    // OnDocModifiedChanged would see another dirty→clean transition, log
    // again, schedule another flush, and loop forever (this crashed
    // Grasshopper once already). The guard makes the restore's own event a
    // no-op so only the real save's transition ever does anything — this is
    // trigger-agnostic (doesn't matter if the flush came from a real save or
    // a Debug-logging trace), so it should hold with Debug logging on too,
    // though that combination hasn't been stress-tested.
    private static bool _logFlushScheduled;
    private static bool _restoringModified;
    private static void ScheduleLogFlush()
    {
        var win = _instance;
        if (win == null || win.IsDisposed || _logFlushScheduled) return;
        _logFlushScheduled = true;
        win.BeginInvoke((Action)(() =>
        {
            _logFlushScheduled = false;
            // The panel of the document on screen, and that panel's own
            // document: HostComponent is whichever panel was added last, so
            // with two files open it can sit in the OTHER file. Expiring it
            // there while saving/restoring IsModified here marked that other
            // file as modified on every tab switch (confirmed live,
            // 2026-12-21).
            var comp = HostDocument?.Objects.OfType<Slate.Components.SlatePanel>().FirstOrDefault() ?? HostComponent;
            var doc = comp?.OnPingDocument();
            bool wasModified = doc?.IsModified ?? false;
            comp?.ExpireSolution(true);
            if (doc != null && doc.IsModified != wasModified)
            {
                _restoringModified = true;
                doc.IsModified = wasModified;
                _restoringModified = false;
            }
        }));
    }

    // ── singleton ────────────────────────────────────────────────────────────

    public static SlateWindow GetOrCreate()
    {
        if (_instance == null || _instance.IsDisposed)
            _instance = new SlateWindow();
        return _instance;
    }

    // Which document's geometry was last reconciled into the live window —
    // lets EnsureVisible tell "first time this document is being shown/
    // switched to" (reconcile) apart from "still the same document, just
    // another SolveInstance re-run while already showing" (skip, so it
    // doesn't fight a live user resize/maximize of the window they're
    // currently looking at).
    private static Grasshopper.Kernel.GH_Document? _lastGeometrySyncedDoc;

    public static void EnsureVisible()
    {
        var w = GetOrCreate();

        bool wasVisible = w.Visible;
        // Guarded: Show()-ing a singleton whose native window still carries a
        // stale WS_MAXIMIZE style from a previous document can transiently
        // report Maximized to the Resize handler before settling — see
        // _applyingGeometry's own comment above.
        _applyingGeometry = true;
        try { if (!wasVisible) w.Show(); }
        finally { _applyingGeometry = false; }
        // Called from inside GH's solve on file open: the thread stays busy
        // after this, so paint now (splash included) instead of showing black.
        if (!wasVisible) w.Refresh();
        w.BringToFront();

        // Reconcile whenever the window is being (re)shown for a document it
        // wasn't just showing a moment ago — covers both "was hidden, now
        // shown" and "was already visible but for a DIFFERENT document" (a
        // tab switch while the singleton stays on screen). The latter matters
        // just as much: applying Size/Location/WindowState to an already-
        // visible window is what reliably sticks (see
        // pencere-boyutu-maximize.md — doing it while still hidden left a
        // singleton that had been Maximized for a previous document visually
        // stuck maximized), so skipping this on a same-document re-run isn't
        // about reliability, only about not undoing a resize/maximize the
        // user is actively doing to the window right now.
        //
        // Falls back through: this session's Pending* (just Read() from a
        // freshly opened file) → this document's cached geometry (already
        // seen this session, e.g. switching back to it) → the class defaults
        // (brand new document, never saved).
        if (!wasVisible || HostDocument != _lastGeometrySyncedDoc)
        {
            // The document's own entry first. The Pending* slots hold the
            // geometry of whichever panel was READ last, and a paste reads
            // one too: pasting a Slate panel copied from another file left
            // that file's window size here, and the next show used it for
            // this document (confirmed live, 2026-12-21). Every read panel
            // seeds the per-document entries (SeedDocumentGeometry), so the
            // slots are only a fallback.
            var size      = HostDocument != null && _sizeByDoc.TryGetValue(HostDocument, out var sz)       ? sz  : PendingWindowSize      ?? DefaultWindowSize;
            var location  = HostDocument != null && _locationByDoc.TryGetValue(HostDocument, out var loc)   ? loc : PendingWindowLocation  ?? DefaultWindowLocation;
            var maximized = HostDocument != null && _maximizedByDoc.TryGetValue(HostDocument, out var mx)   ? mx  : PendingWindowMaximized ?? false;

            ApplyGeometry(w, size, location, maximized);
            if (HostDocument != null)
            {
                _sizeByDoc[HostDocument]      = w.Size;
                _locationByDoc[HostDocument]  = w.Location;
                _maximizedByDoc[HostDocument] = maximized;
            }
            _lastGeometrySyncedDoc  = HostDocument;
            PendingWindowSize      = null;
            PendingWindowLocation  = null;
            PendingWindowMaximized = null;
        }

        // WinForms re-asserts its own (unset/default) Form.Icon at various
        // points around Show()/activation — same class of "Windows quietly
        // resets our custom window state" issue as TopMost below in
        // InitWebViewAsync. Reassert ours right after Show() wins that race
        // instead of losing to it (this is what showed Windows' generic
        // no-icon glyph at startup instead of the brand mark).
        if (!wasVisible) w.ApplyTitleBarTheme(w._lastAppliedTheme != "light");
    }

    public static void HideIfOpen()
    {
        if (_instance != null && !_instance.IsDisposed && _instance.Visible)
            _instance.Hide();
    }

    // ── active-tab tracking ──────────────────────────────────────────────────
    // Grasshopper can have several .gh files open as tabs on ONE canvas —
    // AddedToDocument/RemovedFromDocument (see SlatePanel) only fire when a
    // Slate panel is placed/deleted, never when the user just clicks a
    // different already-open tab, so HostDocument used to keep pointing at
    // whichever file's panel loaded/solved LAST, not whichever tab is actually
    // on screen. Hooked onto GH_Canvas.DocumentChanged from
    // SlateAssemblyPriority so every tab switch re-syncs which document (if
    // any) the window is currently showing.
    // Separate from HostDocument, which deliberately keeps pointing at the last
    // document that HAD a panel even while a panel-less tab is active (so that
    // tab's state/live object refs survive the detour) — de-duping purely on
    // HostDocument would then make switching BACK to that same document a
    // no-op and skip re-showing the window. This tracks whatever tab is
    // literally on screen right now, independent of that.
    private static Grasshopper.Kernel.GH_Document? _lastActiveDoc;

    // Called from SlateAssemblyPriority on GH_DocumentServer.DocumentRemoved —
    // fired when a .gh file is actually closed, not when a component is merely
    // deleted from a still-open document (RemovedFromDocument, which
    // deliberately keeps this document's cache around so Undo can restore it).
    // A closed document's GH_Document instance can never come back, so nothing
    // is lost by dropping every reference to it here — and since those
    // references (the per-doc dictionaries below, plus HostDocument/
    // HostComponent/_lastActiveDoc while they still point at it) are the only
    // thing keeping the file's whole object graph (sliders, panels, wires)
    // alive, this is what lets it actually get garbage collected instead of
    // leaking for the rest of the Rhino session.
    //
    // Also hides the window itself when this document was the one being
    // shown (confirmed live, 2026-09-01, see multi-window-state-sync.md):
    // SlatePanel.RemovedFromDocument has its own guard for this
    // (HostDocument != document → skip, meant for "closing a background
    // tab while the canvas already switched focus to another one" — don't
    // re-hide a window that's now correctly showing THAT document). But
    // DocumentRemoved and RemovedFromDocument fire independently, and if
    // this method runs first and nulls HostDocument below, that guard then
    // sees HostDocument(null) != document and wrongly concludes some other
    // document must already be active, skipping its own hide — leaving the
    // window orphaned, still open, showing whatever was last rendered.
    // Hiding here too makes the outcome correct regardless of which of the
    // two runs first: this check only fires when `doc` was truly the one
    // being shown (the same condition RemovedFromDocument's guard already
    // requires to act), so the background-tab case above is untouched —
    // HostDocument is already the OTHER (still-open) document by the time
    // either runs, and this stays a no-op for it.
    public static void EvictDocument(Grasshopper.Kernel.GH_Document doc)
    {
        _uiStateByDoc.Remove(doc);
        _sizeByDoc.Remove(doc);
        _locationByDoc.Remove(doc);
        _maximizedByDoc.Remove(doc);
        if (_lastActiveDoc == doc) _lastActiveDoc = null;
        if (_lastGeometrySyncedDoc == doc) _lastGeometrySyncedDoc = null;
        if (_titleHookedDocs.Remove(doc)) doc.FilePathChanged -= OnDocumentFilePathChanged;
        if (HostComponent != null && HostComponent.OnPingDocument() == doc) HostComponent = null;
        if (HostDocument == doc) DeferHide(doc);
        else                     DeferReleaseUnregisteredHost(); // host may be a throwaway copy of this file — see its comment
        PreviewPinConduit.ClearPins(doc);
    }

    // Closing a .gh tab that has an open Slate window fires DocumentRemoved
    // (-> EvictDocument) and the panel's own RemovedFromDocument
    // independently and in no guaranteed order — both used to Hide()
    // synchronously and null HostDocument the instant they saw themselves as
    // the currently-shown document. If GH's canvas ALSO switches the active
    // tab back to another already-open document with its own Slate panel
    // (canvas.DocumentChanged -> OnActiveDocumentChanged), that hand-off
    // normally happens synchronously right after, in the same call stack —
    // so the immediate Hide() was pure visual noise: the window would
    // disappear and then reappear (correctly resized) a moment later,
    // reading as a jarring flicker/shake rather than a smooth transition.
    //
    // Deferring the actual Hide()+null through BeginInvoke lets that
    // same-stack OnActiveDocumentChanged run FIRST: it reassigns HostDocument
    // to the new document and applies its geometry directly to the
    // still-visible window (SyncToDocument's `doc == HostDocument` early-out
    // no longer trips, since HostDocument hasn't been nulled out yet), so by
    // the time this deferred check runs, HostDocument no longer equals the
    // evicted document and it's a no-op — no hide, no flicker, no gap. Only
    // when nothing claims the window in the meantime (closing the last tab,
    // or switching to a document with no Slate panel of its own) does the
    // deferred callback actually hide it, one message-loop tick later —
    // imperceptible, and still correct.
    internal static void DeferHide(Grasshopper.Kernel.GH_Document evictedDoc)
    {
        var w = _instance;
        if (w == null || w.IsDisposed)
        {
            if (HostDocument == evictedDoc) HostDocument = null;
            return;
        }
        w.BeginInvoke(new Action(() =>
        {
            if (HostDocument == evictedDoc)
            {
                HideIfOpen();
                HostDocument = null;
            }
        }));
    }

    // A Slate panel is not only ever deserialized into a file on the canvas.
    // Grasshopper reads objects into a throwaway GH_Document for a clipboard
    // paste (GH_DocumentIO.Paste), a cluster, a .gh dragged onto the canvas,
    // or a script calling GH_DocumentIO itself — and every one of those fires
    // SlatePanel.AddedToDocument, which makes that throwaway copy the
    // HostDocument. A copy that is never merged into a real file never reaches
    // GH_DocumentServer, so DocumentRemoved never fires for it and nothing
    // ever hands the window back: the controls stay wired to the dead copy,
    // and closing the real file leaves the window open, because every hide
    // path (EvictDocument, RemovedFromDocument) only acts when HostDocument is
    // the document being closed. Confirmed live, 2026-11-29: window still
    // open on "Slate - unnamed" with no document left in Grasshopper,
    // HostDocument an unregistered copy of the file that had just been closed.
    //
    // AddedToDocument can't tell the two apart on the spot — a file being
    // opened isn't registered yet either (GH_DocumentServer.AddDocument reads
    // it first, then adds it, in one call stack). One message-loop tick later
    // it is, so the check runs deferred: a host that still isn't registered
    // (nor on the canvas) by then is a throwaway copy, and the window goes
    // back to whatever the canvas is actually showing. The copy's per-doc
    // caches are deliberately left alone: if this ever misfires on a real
    // file mid-open (a modal dialog pumping messages during the read), its
    // seeded ui_state must still be there when the canvas switches to it.
    internal static void DeferReleaseUnregisteredHost()
    {
        var w = _instance;
        if (w == null || w.IsDisposed) return;
        _ = w.Handle; // BeginInvoke needs the handle — see SyncToDocument
        w.BeginInvoke(new Action(() =>
        {
            var host = HostDocument;
            if (host == null) return;
            var active = Grasshopper.Instances.ActiveCanvas?.Document;
            if (host == active || Grasshopper.Instances.DocumentServer.Any(d => d == host)) return;

            DebugLog($"Releasing unregistered host document {host.DisplayName} — back to {active?.DisplayName ?? "nothing"}.");
            if (HostComponent != null && HostComponent.OnPingDocument() == host) HostComponent = null;
            HostDocument   = null;
            _lastActiveDoc = null; // or OnActiveDocumentChanged's de-dupe skips the re-sync below
            if (active == null) HideIfOpen();
            else                OnActiveDocumentChanged(active);
        }));
    }

    public static void OnActiveDocumentChanged(Grasshopper.Kernel.GH_Document? newDoc)
    {
        if (newDoc == _lastActiveDoc) return;
        _lastActiveDoc = newDoc;

        var panel = newDoc?.Objects.OfType<Slate.Components.SlatePanel>().FirstOrDefault();
        if (panel == null)
        {
            // The newly active file has no Slate panel at all — per-file
            // opt-in, so nothing of THIS file's business is shown for it.
            // HostDocument is deliberately left pointing at the last file
            // that DID have a panel, so its state/live object refs are still
            // intact if the user switches back to it.
            HideIfOpen();
            return;
        }

        SyncToDocument(newDoc!); // non-null here: panel is derived from newDoc and already returned above if null

        if (panel.LastShowValue) EnsureVisible();
        else                     HideIfOpen();
    }

    // ── construction ─────────────────────────────────────────────────────────

    // 760 -> 840: the Settings panel (undo depth, capture toggle, theme,
    // shortcuts) no longer fit a fresh 760px-tall window without scrolling —
    // it now scrolls on its own (see SettingsPanel.svelte's .panel) so this
    // isn't load-bearing, just gives a first-run window enough room that
    // Settings doesn't immediately need it.
    internal static readonly Size  DefaultWindowSize     = new Size(380, 840);
    internal static readonly Point DefaultWindowLocation = new Point(60, 60);

    private SlateWindow()
    {
        Text            = "Slate";
        FormBorderStyle = FormBorderStyle.Sizable;
        Size            = _lastKnownSize     ?? DefaultWindowSize;
        MinimumSize     = new Size(320, 480);
        StartPosition   = FormStartPosition.Manual;
        Location        = _lastKnownLocation ?? DefaultWindowLocation;
        BackColor       = Color.FromArgb(18, 18, 18);

        // Diagnostic (2026-09-14): a save made while genuinely maximized was
        // observed writing an inflated Size (matching live maximized bounds)
        // alongside an UNCHANGED, correct Location (still the pre-maximize
        // value) — see window-geometry investigation. That split only makes
        // sense if Resize and Move disagree about WindowState at the moment
        // each fires during the same transition. Logging both raw here to
        // catch it live instead of guessing further.
        Resize += (_, _) =>
        {
            DebugLog($"Resize event: WindowState={WindowState} Size={Size} (doc={HostDocument?.DisplayName}) applyingGeometry={_applyingGeometry}");
            // Skip while WE'RE the ones driving this transition (ApplyGeometry
            // / EnsureVisible's Show()) — a transient state reported mid-
            // transition here isn't a real user resize/maximize and must not
            // get baked into the doc's cache. See _applyingGeometry's comment.
            if (_applyingGeometry) return;
            if (WindowState == FormWindowState.Normal) { _lastKnownSize     = Size;     if (HostDocument != null) _sizeByDoc[HostDocument]     = Size; }
            // Minimized is neither Normal nor Maximized and isn't a state
            // worth remembering/restoring into — leave whatever Normal/
            // Maximized distinction was last recorded alone while minimized.
            if (WindowState != FormWindowState.Minimized && HostDocument != null)
                _maximizedByDoc[HostDocument] = WindowState == FormWindowState.Maximized;
        };
        Move   += (_, _) =>
        {
            DebugLog($"Move event: WindowState={WindowState} Location={Location} (doc={HostDocument?.DisplayName}) applyingGeometry={_applyingGeometry}");
            if (_applyingGeometry) return;
            if (WindowState == FormWindowState.Normal) { _lastKnownLocation = Location; if (HostDocument != null) _locationByDoc[HostDocument] = Location; }
        };

        _webView.Dock = DockStyle.Fill;
        Controls.Add(_webView);
        CreateSplash();   // over the WebView until the page has loaded — see SlateSplash.cs

        Load += async (_, _) =>
        {
            try   { await InitWebViewAsync(); }
            catch (Exception ex) { ShowError(ex.Message); }
        };

        // Started here (not gated on WebView2 being ready) since PostToJs
        // already no-ops safely until CoreWebView2 exists.
        _altPollTimer.Tick += (_, _) =>
        {
            bool held = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
            if (held != _altHeld)
            {
                _altHeld = held;
                PostToJs(SlateEvent.AltStateChanged(held));
            }

            bool mouseOverWindow = Visible && Bounds.Contains(Cursor.Position);
            bool cDown = (GetAsyncKeyState(VK_C) & 0x8000) != 0;
            bool xDown = (GetAsyncKeyState(VK_X) & 0x8000) != 0;
            bool gDown = (GetAsyncKeyState(VK_G) & 0x8000) != 0;
            if (cDown && !_cHeld && mouseOverWindow) PostToJs(SlateEvent.CaptureHotkey());
            if (xDown && !_xHeld && mouseOverWindow) PostToJs(SlateEvent.DeleteHotkey());
            if (gDown && !_gHeld && mouseOverWindow) PostToJs(SlateEvent.GroupHotkey());
            // Ctrl+Space: maximize/restore the pane under the cursor. Polled
            // only (no DOM path): over a native viewport the WebView sees
            // neither the key nor the pointer, so the position goes with it.
            bool spaceDown = (GetAsyncKeyState(VK_SPACE) & 0x8000) != 0;
            if (spaceDown && !_spaceHeld && mouseOverWindow && (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0)
            {
                var p = _webView.PointToClient(Cursor.Position);
                PostToJs(SlateEvent.MaximizeHotkey(p.X, p.Y));
            }
            _spaceHeld = spaceDown;
            // 'F' over a Slate viewport: frame what's focused. Polled for the
            // same reason as Ctrl+Space (the native viewport gets the key, not
            // the WebView). Only while Slate is the active window, so an 'f'
            // typed into Rhino's command line with the pointer resting here
            // does nothing; JS drops it while a text field has the focus.
            bool fDown = (GetAsyncKeyState(VK_F) & 0x8000) != 0;
            if (fDown && !_fHeld && mouseOverWindow && Form.ActiveForm == this
                && (GetAsyncKeyState(VK_CONTROL) & 0x8000) == 0 && (GetAsyncKeyState(VK_MENU) & 0x8000) == 0
                && (GetAsyncKeyState(VK_SHIFT) & 0x8000) == 0
                && ViewportUnderCursor() is { } focusVp)
                PostToJs(SlateEvent.ZoomFocusHotkey(focusVp));
            _fHeld = fDown;
            _cHeld = cDown;
            _xHeld = xDown;
            _gHeld = gDown;
        };
        _altPollTimer.Start();

        // Editing a slider's bounds on the canvas doesn't necessarily trigger a
        // solve (so no SolutionEnd), hence a cheap diff-cached poll on top of
        // the solve-end push in OnDocSolutionEnd.
        // The trigger rows ride along: play/pause on the canvas changes no
        // solution either.
        _rangePollTimer.Tick += (_, _) => { PushSliderRangeUpdates(); PushTriggerUpdates(); PushCurvePreviewUpdates(); };
        _rangePollTimer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _altPollTimer.Dispose(); _rangePollTimer.Dispose(); DisposeViewports(); }
        base.Dispose(disposing);
    }

    private void ShowError(string msg)
    {
        RemoveSplash();
        _webView.Visible = false;
        var lbl = new Label
        {
            Text      = "Slate: WebView2 init failed.\n\n" + msg,
            Dock      = DockStyle.Fill,
            ForeColor = Color.FromArgb(220, 80, 80),
            BackColor = Color.FromArgb(18, 18, 18),
            TextAlign = ContentAlignment.MiddleCenter,
            Font      = new Font("Segoe UI", 9f),
            Padding   = new Padding(16),
        };
        Controls.Add(lbl);
    }

    // ── WebView2 init ─────────────────────────────────────────────────────────

    private async Task InitWebViewAsync()
    {
        // LocalAppData, not Temp — Temp is fair game for disk-cleanup tools, which
        // would silently wipe the WebView2 profile (and anything Slate stores in it,
        // like localStorage) out from under a running Rhino session.
        string userDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Slate", "WebView2");

        // The embedded UI is served over https://slate.local/... via
        // SetVirtualHostNameToFolderMapping below, and Vite emits fixed
        // filenames (assets/slate.js, assets/slate.css — no content hash, see
        // vite.config.js) so the URL never changes between builds. Chromium's
        // disk cache in the persistent userDataFolder above will happily keep
        // serving an old build under that same URL across Rhino restarts —
        // capping the disk cache effectively disables it, so every reload
        // actually picks up what GetOrExtractWebRoot() just wrote to disk.
        var envOptions = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--disk-cache-size=1" };
        var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, envOptions);
        await _webView.EnsureCoreWebView2Async(env);

        _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _webView.CoreWebView2.Settings.AreDevToolsEnabled            = true;

        _webView.CoreWebView2.WebMessageReceived += OnMessageFromJs;

        // Ctrl+scroll zoom is WebView2's own default (Chromium) behaviour — not
        // something we wired up — but the UI has no way to show the current
        // percentage without this. Fires as the user scrolls, and once more on
        // release, so the status-bar hint can track it live.
        _webView.ZoomFactorChanged += (_, _) =>
            PostToJs(SlateEvent.ZoomChanged(_webView.ZoomFactor));

        _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "slate.local", GetOrExtractWebRoot(), CoreWebView2HostResourceAccessKind.Allow);

        // The page's own splash (index.html) is on screen once it has loaded:
        // drop the native one. The query (theme + accent) lets that splash take
        // the right colours before any script or stylesheet has run.
        _webView.CoreWebView2.NavigationCompleted += (_, _) => RemoveSplash();
        _webView.CoreWebView2.Navigate("https://slate.local/index.html" + SplashQuery());

        // Re-assert always-on-top and the titlebar icon after WebView2 init —
        // both can get reset by window flag/handle churn during init.
        SetPin(true);
        ApplyTitleBarTheme(_lastAppliedTheme != "light");
    }

    private void SetPin(bool pin)
    {
        TopMost = pin;
        SetWindowPos(Handle,
            pin ? HWND_TOPMOST : HWND_NOTOPMOST,
            0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
    }

    // ── JS → C# messages ─────────────────────────────────────────────────────

    // Uncaught errors from the UI (ui/src/lib/errorLog.js). A dead UI shows
    // nothing and its console cannot be opened from the host window, so this
    // file is the only record of what went wrong.
    static readonly string _uiErrorLogFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Slate", "ui-errors.log");

    private static void AppendUiErrorLog(JsonElement root)
    {
        try
        {
            string Str(string name) =>
                root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            string at = root.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetRawText() : "?";
            string trace = "";
            if (root.TryGetProperty("trace", out var tr) && tr.ValueKind == JsonValueKind.Array)
                trace = string.Join(", ", tr.EnumerateArray().Select(x => x.GetString()));

            string text =
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {Str("kind")}, {at} ms after load: {Str("message")}" + Environment.NewLine +
                Str("stack") + Environment.NewLine +
                "host messages before it: " + trace + Environment.NewLine + Environment.NewLine;

            Directory.CreateDirectory(Path.GetDirectoryName(_uiErrorLogFile)!);
            // Start over rather than grow without bound.
            var info = new FileInfo(_uiErrorLogFile);
            if (info.Exists && info.Length > 512 * 1024) info.Delete();
            File.AppendAllText(_uiErrorLogFile, text);
        }
        catch { /* logging must never break message handling */ }
    }

    private void OnMessageFromJs(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc  = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string type = root.GetProperty("type").GetString() ?? "";

            switch (type)
            {
                case "js_error":
                    AppendUiErrorLog(root);
                    break;

                case "slider_change":
                    string sid   = root.GetProperty("id").GetString()    ?? "";
                    double value = root.GetProperty("value").GetDouble();
                    if (_sliders.ContainsKey(sid) || _toggles.ContainsKey(sid) || _buttons.ContainsKey(sid) || _valueLists.ContainsKey(sid) || _itemPickers.ContainsKey(sid) || _humanValueLists.ContainsKey(sid) || _pancakeTrueOnlyButtons.ContainsKey(sid))
                    {
                        _latestValues[sid] = value;   // always overwrite — only last value survives
                        if (!_solveRunning) { _solveRunning = true; ApplyLatestValues(); }
                    }
                    break;

                case "panel_change":
                    string pid  = root.GetProperty("id").GetString() ?? "";
                    string text = root.GetProperty("value").GetString() ?? "";
                    if (_panels.TryGetValue(pid, out var panel))
                    {
                        panel.SetUserText(text);
                        panel.ExpireSolution(true);
                    }
                    break;

                case "md_change":
                    string mid = root.GetProperty("id").GetString() ?? "";
                    if (_mdSliders.ContainsKey(mid))
                    {
                        var mv = root.GetProperty("value");
                        _latestMdValues[mid] = (mv.GetProperty("x").GetDouble(), mv.GetProperty("y").GetDouble());
                        if (!_solveRunning) { _solveRunning = true; ApplyLatestValues(); }
                    }
                    break;

                case "graph_change":
                    string gid = root.GetProperty("id").GetString() ?? "";
                    if (_graphMappers.ContainsKey(gid))
                    {
                        var gv = root.GetProperty("value");
                        var gTypeId = Guid.TryParse(gv.GetProperty("typeId").GetString(), out var gt) ? gt : Guid.Empty;
                        var gGrips = new List<(double X, double Y)>();
                        foreach (var gg in gv.GetProperty("grips").EnumerateArray())
                            gGrips.Add((gg.GetProperty("x").GetDouble(), gg.GetProperty("y").GetDouble()));
                        int gOnly = root.TryGetProperty("only", out var gOnlyEl) && gOnlyEl.ValueKind == JsonValueKind.Number ? gOnlyEl.GetInt32() : -1;
                        _latestGraphValues[gid] = (gTypeId, gGrips, gOnly);
                        if (!_solveRunning) { _solveRunning = true; ApplyLatestValues(); }
                    }
                    break;

                case "colour_change":
                    string cid = root.GetProperty("id").GetString() ?? "";
                    string hex = root.GetProperty("value").GetString() ?? "";
                    if (_colourPickers.ContainsKey(cid))
                    {
                        _latestColourValues[cid] = hex;   // same latest-value batching as slider_change
                        if (!_solveRunning) { _solveRunning = true; ApplyLatestValues(); }
                    }
                    break;

                // Interval/lock are config, not solve data, but still need
                // ExpireSolution(true) (same immediate-recompute idiom as
                // panel_change above) — without it neither the Trigger's own
                // canvas widget (ModeBox/LockBox/interval text) nor anything
                // downstream redraws until some unrelated solve happens to
                // pass through.
                case "trigger_interval_change":
                    string tiid = root.GetProperty("id").GetString() ?? "";
                    int interval = root.GetProperty("value").GetInt32();
                    if (_triggers.TryGetValue(tiid, out var trInterval))
                    {
                        trInterval.Interval = interval;
                        trInterval.ExpireSolution(true);
                    }
                    break;

                case "trigger_lock_change":
                    string tlid = root.GetProperty("id").GetString() ?? "";
                    bool lockTargets = root.GetProperty("value").GetBoolean();
                    if (_triggers.TryGetValue(tlid, out var trLock))
                    {
                        trLock.LockTargets = lockTargets;
                        trLock.ExpireSolution(true);
                    }
                    break;

                // Mirrors clicking the native PlayBox, which does two different
                // things (GH_TimerAttributes.RespondToMouseDown):
                //   manual trigger: one update — ExpireTargets() marks the wired
                //     targets expired, ExpireSolution(true) on the timer forces
                //     the recompute now (same idiom as panel_change, not the
                //     batched _latestValues/ScheduleSolution path).
                //   cyclic trigger: play/pause — it toggles the timer's own
                //     Locked flag. A paused timer is never scheduled, so firing
                //     it once (what this did for both until 2026-12-18) moved
                //     one step and stopped, and a trigger paused on the canvas
                //     could not be started from Slate at all.
                case "trigger_fire":
                    string tfid = root.GetProperty("id").GetString() ?? "";
                    if (_triggers.TryGetValue(tfid, out var trFire))
                    {
                        if (trFire.Manual) trFire.ExpireTargets();
                        else trFire.Locked = !trFire.Locked;
                        trFire.ExpireSolution(true);
                        // Pausing ends the solves, so no SolutionEnd comes to
                        // report the new state.
                        PushTriggerUpdates();
                    }
                    break;

                // Mirrors the native right-click Mode/Delay submenu (Always /
                // preset seconds / Never — one combined list, see
                // data-dam-capture.md). Mode and Delay are both plain public
                // settable properties (confirmed via reflection), no private
                // Menu_*Clicked handler needed. ExpireSolution(true): same
                // immediate idiom as trigger_interval_change, not the batched
                // slider path.
                case "datadam_mode_change":
                    string dmid = root.GetProperty("id").GetString() ?? "";
                    string dmMode = root.GetProperty("mode").GetString() ?? "never";
                    double dmSeconds = root.TryGetProperty("delaySeconds", out var dsEl) ? dsEl.GetDouble() : 0;
                    if (_dataDams.TryGetValue(dmid, out var damMode))
                    {
                        damMode.Mode = dmMode switch
                        {
                            "always" => GH_DataDamComponent.BufferMode.Always,
                            "delay"  => GH_DataDamComponent.BufferMode.Delay,
                            _        => GH_DataDamComponent.BufferMode.Never,
                        };
                        if (dmMode == "delay") damMode.Delay = TimeSpan.FromSeconds(dmSeconds);
                        damMode.ExpireSolution(true);
                    }
                    break;

                // Mirrors clicking the native component itself (release) —
                // GH_DataDamAttributes.RespondToMouseUp handles that directly
                // on the component, no dedicated ExpireTargets()-style method
                // exists (see data-dam-capture.md reflection notes);
                // ExpireSolution(true) is the direct equivalent. The
                // TransferPossible check matches RespondToMouseUp exactly too
                // (native no-ops a click when there's nothing new to send —
                // its own tooltip says "you do not need to click here") —
                // deliberately NOT applied to the gate's "Once" trigger
                // (PushDataDamGateUpdates): that's a programmatic signal, not
                // a manual click, and gating it the same way could silently
                // swallow a trigger whose edge won't recur.
                // Custom Preview: one boolean/text field per message. Preview/
                // Render/filter only change drawing (ExpirePreview); Enabled is
                // Locked, which changes the solution (ExpireSolution), same as
                // the native menu items.
                case "custompreview_change":
                    string cpid = root.GetProperty("id").GetString() ?? "";
                    string cpField = root.GetProperty("field").GetString() ?? "";
                    if (_customPreviews.TryGetValue(cpid, out var cpv2))
                    {
                        switch (cpField)
                        {
                            case "preview":
                                cpv2.Hidden = !root.GetProperty("value").GetBoolean();
                                cpv2.ExpirePreview(true);
                                break;
                            case "render":
                                cpv2.IncludeInRender = root.GetProperty("value").GetBoolean();
                                cpv2.ExpirePreview(true);
                                break;
                            case "enabled":
                                cpv2.Locked = !root.GetProperty("value").GetBoolean();
                                cpv2.ExpireSolution(true);
                                break;
                            case "filter":
                                string cpFilter = root.GetProperty("value").GetString() ?? "";
                                cpv2.ViewportFilter = cpFilter;
                                cpv2.Message = cpFilter;   // native shows the filter under the component
                                cpv2.ExpirePreview(true);
                                break;
                            // Changes the solution, and the picker sends one per
                            // drag step: same latest-value batching as colour_change.
                            case "colour":
                                _latestColourValues[cpid] = root.GetProperty("value").GetString() ?? "";
                                if (!_solveRunning) { _solveRunning = true; ApplyLatestValues(); }
                                break;
                        }
                    }
                    else if (_curvePreviews.TryGetValue(cpid, out var cvc))
                    {
                        switch (cpField)
                        {
                            case "preview":
                                ((IGH_PreviewObject)cvc).Hidden = !root.GetProperty("value").GetBoolean();
                                cvc.ExpirePreview(true);
                                break;
                            case "enabled":
                                cvc.Locked = !root.GetProperty("value").GetBoolean();
                                cvc.ExpireSolution(true);
                                break;
                            case "linetype":
                                SetCurveLinetype(cvc, root.GetProperty("value").GetString() ?? "");
                                break;
                            case "colour":
                                _latestColourValues[cpid] = root.GetProperty("value").GetString() ?? "";
                                if (!_solveRunning) { _solveRunning = true; ApplyLatestValues(); }
                                break;
                        }
                    }
                    break;

                // Same native "Bake..." flow as geometry_bake (GH's own layer
                // dialog, modal) — see BakeGeometryParam. For Custom Preview it
                // bakes every previewed item AND assigns the material wired into
                // its M input (GH_CustomPreviewComponent.BakeGeometry).
                case "custompreview_bake":
                    string cpbid = root.GetProperty("id").GetString() ?? "";
                    Invoke(() => BakeCustomPreview(cpbid));
                    break;

                case "datadam_fire":
                    string dfid = root.GetProperty("id").GetString() ?? "";
                    if (_dataDams.TryGetValue(dfid, out var damFire) && damFire.TransferPossible)
                        damFire.ExpireSolution(true);
                    break;

                // Reads the currently-selected canvas object — see
                // PickDataDamGate. Runs directly (not via Invoke) same as the
                // "capture" case above, which reads doc.Objects the same way.
                case "datadam_select_gate":
                    string dgid = root.GetProperty("id").GetString() ?? "";
                    PickDataDamGate(dgid);
                    break;

                case "datadam_clear_gate":
                    string dcgid = root.GetProperty("id").GetString() ?? "";
                    ClearDataDamGate(dcgid);
                    break;

                // "once"/"always" — see PushDataDamGateUpdates. Pure Slate
                // bookkeeping, no live GH counterpart, no ExpireSolution here
                // (this alone doesn't change anything, just how the next gate
                // check behaves).
                case "datadam_gate_mode_change":
                    string dgmid = root.GetProperty("id").GetString() ?? "";
                    string dgmMode = root.GetProperty("gateMode").GetString() ?? "once";
                    _dataDamGateMode[dgmid] = dgmMode == "always" ? "always" : "once";
                    break;

                // Opens Rhino's own object picker (modal, blocks this thread
                // until the user finishes/cancels — same as any native Rhino
                // command) via Invoke, same as every other GH-canvas-thread
                // operation here.
                case "geometry_pick":
                    string gpid = root.GetProperty("id").GetString() ?? "";
                    bool internalize = root.TryGetProperty("internalize", out var gi) && gi.GetBoolean();
                    Invoke(() => PickGeometryForParam(gpid, internalize));
                    break;

                // Only fires when the toggle switches to ON (see
                // onGeometryParamChange in Pane.svelte) — bakes whatever's
                // currently captured right away instead of waiting for the
                // next pick.
                case "geometry_internalize_change":
                    string gicid = root.GetProperty("id").GetString() ?? "";
                    Invoke(() => InternalizeExistingData(gicid));
                    break;

                case "geometry_clear":
                    string gcid = root.GetProperty("id").GetString() ?? "";
                    Invoke(() => ClearGeometryParamData(gcid));
                    break;

                // Opens GH's own native bake dialog (layer picker) — see
                // BakeGeometryParam. Modal, so this blocks the UI thread
                // until the user finishes/cancels, same as geometry_pick.
                case "geometry_bake":
                    string gbid = root.GetProperty("id").GetString() ?? "";
                    Invoke(() => BakeGeometryParam(gbid));
                    break;

                // Scene apply: every value goes into the same latest-value
                // dictionaries the drag path uses, then ONE ApplyLatestValues
                // writes them all and schedules a single solve. If a solve is
                // already running (_solveRunning) the values just wait there
                // and OnDocSolutionEnd drains them. Ids that no longer match a
                // live object are skipped silently (scene outlived the control).
                case "apply_scene":
                    {
                        bool scQueued = false, scPanels = false;
                        if (root.TryGetProperty("items", out var scItems) && scItems.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var scIt in scItems.EnumerateArray())
                            {
                                string scId   = scIt.GetProperty("id").GetString() ?? "";
                                string scKind = scIt.GetProperty("kind").GetString() ?? "";
                                var scVal     = scIt.GetProperty("value");
                                switch (scKind)
                                {
                                    case "num":
                                        if (scVal.ValueKind == JsonValueKind.Number
                                            && (_sliders.ContainsKey(scId) || _toggles.ContainsKey(scId) || _valueLists.ContainsKey(scId) || _itemPickers.ContainsKey(scId) || _humanValueLists.ContainsKey(scId)))
                                        { _latestValues[scId] = scVal.GetDouble(); scQueued = true; }
                                        break;
                                    case "colour":
                                        if (scVal.ValueKind == JsonValueKind.String && _colourPickers.ContainsKey(scId))
                                        { _latestColourValues[scId] = scVal.GetString() ?? ""; scQueued = true; }
                                        break;
                                    case "md":
                                        if (scVal.ValueKind == JsonValueKind.Object && _mdSliders.ContainsKey(scId))
                                        { _latestMdValues[scId] = (scVal.GetProperty("x").GetDouble(), scVal.GetProperty("y").GetDouble()); scQueued = true; }
                                        break;
                                    case "graph":
                                        if (scVal.ValueKind == JsonValueKind.Object && _graphMappers.ContainsKey(scId)
                                            && scVal.TryGetProperty("typeId", out var scType) && Guid.TryParse(scType.GetString(), out var scTypeId)
                                            && scVal.TryGetProperty("grips", out var scGripsEl) && scGripsEl.ValueKind == JsonValueKind.Array)
                                        {
                                            var scGrips = new List<(double X, double Y)>();
                                            foreach (var sg in scGripsEl.EnumerateArray())
                                                scGrips.Add((sg.GetProperty("x").GetDouble(), sg.GetProperty("y").GetDouble()));
                                            _latestGraphValues[scId] = (scTypeId, scGrips, SceneGraphApply);
                                            scQueued = true;
                                        }
                                        break;
                                    case "panel":
                                        if (scVal.ValueKind == JsonValueKind.String && _panels.TryGetValue(scId, out var scPanel))
                                        { scPanel.SetUserText(scVal.GetString() ?? ""); scPanel.ExpireSolution(false); scPanels = true; }
                                        break;
                                    // CheckList selection: the wanted set of item indices.
                                    // Written here (not through _latestValues, which holds
                                    // one number per id and means "toggle this index" for a
                                    // CheckList); solved with the panels' ScheduleSolution.
                                    case "multi":
                                        if (scVal.ValueKind == JsonValueKind.Array)
                                        {
                                            var scWant = new HashSet<int>();
                                            foreach (var sm in scVal.EnumerateArray())
                                                if (sm.ValueKind == JsonValueKind.Number) scWant.Add(sm.GetInt32());
                                            if (_valueLists.TryGetValue(scId, out var scVl) && IsMultiSelectMode(scVl.ListMode))
                                            {
                                                for (int si = 0; si < scVl.ListItems.Count; si++)
                                                    if (scVl.ListItems[si].Selected != scWant.Contains(si)) scVl.ToggleItem(si);
                                                scVl.ExpireSolution(false); scPanels = true;
                                            }
                                            else if (_humanValueLists.TryGetValue(scId, out var scHvl))
                                            {
                                                var (scOpts, scCur, scMulti, _, _) = GetHumanListItems(scHvl);
                                                if (scMulti && scCur is List<int> scHave)
                                                {
                                                    for (int si = 0; si < scOpts.Count; si++)
                                                        if (scHave.Contains(si) != scWant.Contains(si)) SelectOrToggleHumanItem(scHvl, si);
                                                    scHvl.ExpireSolution(false); scPanels = true;
                                                }
                                            }
                                        }
                                        break;
                                }
                            }
                        }
                        if (scQueued || scPanels) _sceneApplyPending = true;
                        if (scQueued) { if (!_solveRunning) { _solveRunning = true; ApplyLatestValues(); } }
                        if (scPanels && !scQueued) _hostDocument?.ScheduleSolution(1, null);
                    }
                    break;

                case "pin":
                    bool pinned = root.GetProperty("value").GetBoolean();
                    Invoke(() => SetPin(pinned));
                    break;

                case "capture":
                    string tabId = root.TryGetProperty("tabId", out var t) ? t.GetString() ?? "main" : "main";
                    string? groupId = root.TryGetProperty("groupId", out var g) ? g.GetString() : null;
                    CaptureSelected(tabId, groupId);
                    break;

                // Pane's right-click "Sort: Canvas Position" — JS never stores GH
                // pivots itself (would bloat every saved .gh's ui_state), so it
                // asks for them live here, once, for exactly the ids it needs.
                case "sort_positions_request":
                {
                    string sortTabId = root.TryGetProperty("tabId", out var stid) ? stid.GetString() ?? "" : "";
                    var sortIds = new List<string>();
                    if (root.TryGetProperty("ids", out var idsEl))
                        foreach (var idEl in idsEl.EnumerateArray())
                            sortIds.Add(idEl.GetString() ?? "");

                    Invoke(() =>
                    {
                        var positions = new Dictionary<string, float[]>();
                        foreach (var sortId in sortIds)
                            if (TryGetLiveObject(sortId, out var sortObj))
                                // [left, y, width] — the horizontal extent (not just the pivot)
                                // is what lets JS group items into columns regardless of
                                // left/right/centre alignment (see rankByColumns).
                                positions[sortId] = new[] { sortObj.Attributes.Bounds.Left, sortObj.Attributes.Pivot.Y, sortObj.Attributes.Bounds.Width };
                        PostToJs(SlateEvent.SortPositionsResult(sortTabId, positions));
                    });
                    break;
                }

                case "icon_catalog_request":
                {
                    Invoke(() => PostToJs(SlateEvent.IconCatalogResult(BuildIconCatalog())));
                    break;
                }

                case "icons_request":
                {
                    var iconIds = new List<string>();
                    if (root.TryGetProperty("ids", out var iconIdsEl))
                        foreach (var idEl in iconIdsEl.EnumerateArray())
                            iconIds.Add(idEl.GetString() ?? "");

                    Invoke(() =>
                    {
                        var keys   = new Dictionary<string, string>();
                        var images = new Dictionary<string, string>();
                        foreach (var iconId in iconIds)
                        {
                            if (!TryGetLiveObject(iconId, out var iconObj)) continue;
                            var uri = GetIconDataUri(iconObj);
                            if (uri == null) continue;
                            string key = iconObj.ComponentGuid.ToString();
                            keys[iconId] = key;
                            images[key]  = uri;
                        }
                        PostToJs(SlateEvent.IconsResult(keys, images));
                    });
                    break;
                }

                case "viewport_rect":   OnViewportRect(root);   break;
                case "viewport_remove": OnViewportRemove(root); break;
                case "viewport_cmd":    OnViewportCmd(root);    break;
                case "viewport_focus":  OnViewportFocus(root);  break;
                case "viewport_snapshot_shown": OnViewportSnapshotShown(root); break;

                case "goto_request":
                {
                    string gotoId = root.GetProperty("id").GetString() ?? "";
                    Invoke(() => GoToObject(gotoId));
                    break;
                }

                case "save_document":
                    Invoke(SaveHostDocument);
                    break;

                // Strata tab (StrataLink): availability probe, status request, and the two
                // commands, which open Strata's own dialogs / report window. A checkpoint
                // changes the status, so a fresh one follows it.
                case "strata_probe":
                    PostToJs(SlateEvent.StrataStatus(StrataLink.Available, null));
                    break;
                case "strata_request":
                    Invoke(() => PostToJs(SlateEvent.StrataStatus(StrataLink.Available, StrataLink.Status())));
                    break;
                case "strata_checkpoint":
                    Invoke(() =>
                    {
                        StrataLink.Checkpoint();
                        PostToJs(SlateEvent.StrataStatus(StrataLink.Available, StrataLink.Status()));
                    });
                    break;
                case "strata_compare":
                    Invoke(StrataLink.Compare);
                    break;
                // Analysis (no git): read what is saved, run a new one (nothing in the
                // definition is recomputed or saved), open the separate drawing.
                case "strata_analysis_request":
                    Invoke(() => PostToJs(SlateEvent.StrataAnalysis(StrataLink.CanAnalyse, StrataLink.Analysis(), null)));
                    break;
                case "strata_analyse":
                    Invoke(() =>
                    {
                        var result = StrataLink.Analyse();
                        PostToJs(SlateEvent.StrataAnalysis(StrataLink.CanAnalyse, StrataLink.Analysis(), result));
                    });
                    break;
                case "strata_activity_request":
                    Invoke(() => PostToJs(SlateEvent.StrataActivity(StrataLink.Activity())));
                    break;
                case "strata_theme":
                {
                    string surface = root.TryGetProperty("surface", out var sfEl) ? sfEl.GetString() ?? "" : "";
                    string ink = root.TryGetProperty("text", out var txEl) ? txEl.GetString() ?? "" : "";
                    Invoke(() => StrataLink.SetTheme(surface, ink));
                    break;
                }
                case "strata_limit":
                {
                    int limit = root.TryGetProperty("seconds", out var lsEl) && lsEl.TryGetInt32(out var ls) ? ls : 0;
                    Invoke(() => StrataLink.SetLimit(limit));
                    break;
                }
                case "strata_solve_once":
                    Invoke(() => StrataLink.SolveOnce());
                    break;
                case "strata_open_drawing":
                    Invoke(StrataLink.OpenDrawing);
                    break;
                case "strata_open_report":
                    Invoke(StrataLink.OpenReport);
                    break;

                // A real user change in Slate (ipc.js markDirty: an undo step,
                // undo, scene list change/apply). state_snapshot alone never
                // touches IsModified: it also fires on file load, window
                // resize and GH-side syncs, which must not dirty the file
                // (85eb99e). Only ever sets true, never false — the doc may
                // be modified for GH-side reasons too. ScheduleLogFlush reads
                // IsModified when it runs, so it keeps this flag.
                case "mark_dirty":
                {
                    var dirtyDoc = HostDocument;
                    if (dirtyDoc != null && !dirtyDoc.IsModified) dirtyDoc.IsModified = true;
                    break;
                }

                // Data Tree Explorer's leaf item view (drilling all the way into
                // a real branch, not just its arc/count — bkz.
                // yapilacaklar/data-tree-editor.md, 2026-09-26 "item değerlerini
                // okuma" kararı: on-demand, not sent eagerly with the tree, since
                // a branch can hold thousands of items and this is only ever
                // needed for the one leaf a user actually drills into).
                case "paramViewer_request_items":
                {
                    string pvid = root.GetProperty("id").GetString() ?? "";
                    var pathIdx = new List<int>();
                    if (root.TryGetProperty("path", out var pvPathEl))
                        foreach (var pEl in pvPathEl.EnumerateArray())
                            pathIdx.Add(pEl.GetInt32());

                    Invoke(() =>
                    {
                        var items = GetParamViewerLeafItems(pvid, pathIdx);
                        PostToJs(SlateEvent.ParamViewerItemsResult(pvid, pathIdx, items));
                    });
                    break;
                }

                // Path Mapper reorder (data-tree-editor.md): the front end owns the
                // full permutation state and sends all of it every time;
                // ApplyPathMapperOrders rebuilds the Lexers from it.
                case "pathMapper_apply":
                {
                    string pmid = root.GetProperty("id").GetString() ?? "";
                    var orders = new Dictionary<string, List<int>>();
                    if (root.TryGetProperty("orders", out var ordEl) && ordEl.ValueKind == JsonValueKind.Object)
                        foreach (var prop in ordEl.EnumerateObject())
                            orders[prop.Name] = prop.Value.EnumerateArray().Select(x => x.GetInt32()).ToList();

                    Invoke(() => ApplyPathMapperOrders(pmid, orders));
                    break;
                }

                // Hand-written Path Mapper rules from the row's Source/Target
                // editor — replaces the whole Lexers list (empty list = clear
                // the mapping → pass-through).
                case "pathMapper_setLexers":
                {
                    string lid = root.GetProperty("id").GetString() ?? "";
                    var rules = new List<(string src, string tgt)>();
                    if (root.TryGetProperty("lexers", out var lxEl) && lxEl.ValueKind == JsonValueKind.Array)
                        foreach (var el in lxEl.EnumerateArray())
                            rules.Add((el.GetProperty("source").GetString() ?? "", el.GetProperty("target").GetString() ?? ""));

                    Invoke(() => SetPathMapperLexers(lid, rules));
                    break;
                }

                case "ui_ready":
                    // Page (re)loaded — restore state if available
                    // The document's own entry first. PendingFileState is a
                    // single slot holding whichever file was READ last, and
                    // only this handler empties it: with the page already
                    // loaded when a second file opened, it stayed full, and
                    // a later page reload (F5) applied that file's panel to
                    // whatever document was showing, overwriting its saved
                    // state (confirmed live, 2026-12-21). Every read file
                    // seeds _uiStateByDoc (SeedDocumentState), so the slot is
                    // only a fallback now, and is emptied either way.
                    if (HostDocument is Grasshopper.Kernel.GH_Document sd
                        && _uiStateByDoc.TryGetValue(sd, out var ss))
                    {
                        RestoreState(ss, sd);
                    }
                    else if (NeedsFileRestore && PendingFileState is string fs && HostDocument is Grasshopper.Kernel.GH_Document fd)
                    {
                        RestoreState(fs, fd);
                    }
                    NeedsFileRestore = false;
                    PendingFileState = null;
                    break;

                // Accent colour changed (or theme changed, which swaps the accent's
                // dark/light variant): redraw the window icon's fill.
                case "accent_changed":
                {
                    string accHex = root.TryGetProperty("color", out var accEl) ? accEl.GetString() ?? "" : "";
                    try
                    {
                        _accentIconFill = ColorTranslator.FromHtml(accHex);
                        ApplyWindowIcon(Handle, _lastAppliedTheme != "light", _accentIconFill);
                        WriteAccentDefaultFile(accHex);
                    }
                    catch { /* malformed colour: keep the current icon */ }
                    break;
                }

                case "state_snapshot":
                    // Used to be guarded by an epoch check here (rejecting a
                    // snapshot generated before the most recent SyncToDocument,
                    // to stop a stale resize-debounce timer from re-poisoning
                    // HostDocument's cache right after ClearAll/RestoreState
                    // just set it correctly). Removed 2026-09-07: that guard
                    // never had confirmed evidence of fixing the cross-document
                    // case it targeted, and it was provably discarding
                    // legitimate captures made in the gap between a document
                    // switch and its deferred restore. SyncToDocument now closes
                    // that gap directly (synchronous ResetAll/tab-switch, only
                    // RestoreState-with-cached-state defers), so every
                    // snapshot that arrives here is trusted for whatever
                    // HostDocument currently is.
                    if (HostDocument != null && HostDocument == _pendingRestoreDoc)
                    {
                        DebugLog($"state_snapshot ignored for doc={HostDocument.DisplayName}: its restore is still pending, the panel on screen is the previous document's.");
                        break;
                    }
                    DebugLog($"state_snapshot accepted for doc={HostDocument?.DisplayName ?? "null"}: {SummarizeStateCounts(e.WebMessageAsJson)}.");
                    if (HostDocument != null) _uiStateByDoc[HostDocument] = e.WebMessageAsJson;
                    if (HostDocument != null)
                        ApplyPreviewPins(JsonNode.Parse(e.WebMessageAsJson)!.AsObject(), HostDocument);
                    string themeName = root.TryGetProperty("theme", out var th) ? th.GetString() ?? "dark" : "dark";
                    // Written on every snapshot, not just when it differs from
                    // _lastAppliedTheme: a document whose own ui_state already
                    // carries the right theme applies it at OnHandleCreated, so
                    // this snapshot never looks like a "change" and the file
                    // fallback below would otherwise stay empty forever — which
                    // is exactly what happened before this fix (verified via an
                    // empty %LocalAppData%\Slate\theme.txt after normal use).
                    WriteThemeDefaultFile(themeName);
                    if (themeName != _lastAppliedTheme)
                    {
                        _lastAppliedTheme = themeName;
                        ApplyTitleBarTheme(themeName != "light");
                    }
                    break;
            }
        }
        catch (Exception ex) { Log($"OnMessageFromJs error: {ex.GetType().Name}: {ex.Message}"); }
    }

    private void CaptureSelected(string tabId, string? groupId = null)
    {
        var doc = HostDocument
               ?? Grasshopper.Instances.ActiveCanvas?.Document;
        if (doc == null) return;

        // Canvas order (columns left to right, top to bottom — see CanvasOrder),
        // one interleaved pass: same order Capture on the component uses and
        // Sort: Canvas Position produces. Used to batch by type (all sliders,
        // then all toggles, ...) in doc.Objects' creation order, which put
        // mixed selections in an order that matched neither.
        EnsureHumanReflection();
        EnsurePancakeReflection();

        var counts  = new Dictionary<string, int>();
        var visited = new HashSet<Guid>();
        CaptureObjects(doc, tabId, groupId,
            doc.Objects.Where(o => o.Attributes?.Selected == true).ToList(), counts, visited);

        Log(counts.Count == 0
            ? "Captured nothing (no supported objects selected)."
            : "Captured " + string.Join(", ", counts.Select(kv => $"{kv.Value} {kv.Key}")) + ".");
    }

    // One level of a capture. A GH group in the set becomes a Slate group
    // (its name, and its colour unless it's GH's default) holding its own
    // members, recursively for groups inside it. Anything that is a member of
    // a group in this same set is left to that group, so it lands inside it
    // and only once. Groups with nothing capturable inside are skipped.
    // Only selected groups count: a selected slider that merely sits inside an
    // unselected GH group is captured on its own, as before.
    private void CaptureObjects(GH_Document doc, string tabId, string? groupId,
        List<IGH_DocumentObject> objs, Dictionary<string, int> counts, HashSet<Guid> visited)
    {
        var owned = new HashSet<Guid>(objs.OfType<GH_Group>().SelectMany(g => g.ObjectIDs));
        foreach (var o in CanvasOrder.Sort(objs.Where(o => !owned.Contains(o.InstanceGuid))))
        {
            if (!visited.Add(o.InstanceGuid)) continue;
            if (o is GH_Group g)
            {
                var members = GroupMembers(doc, g);
                if (!members.Any(m => IsCapturable(doc, m, new HashSet<Guid> { g.InstanceGuid }))) continue;
                string slateId = "g_" + Guid.NewGuid().ToString("N");
                string name = string.IsNullOrWhiteSpace(g.NickName) ? "Group" : g.NickName;
                PostToJs(SlateEvent.GroupAdded(tabId, slateId, name, GroupColourCss(g), groupId, g.InstanceGuid.ToString()));
                Bump(counts, "group(s)");
                CaptureObjects(doc, tabId, slateId, members, counts, visited);
            }
            else CaptureOne(tabId, groupId, o, counts);
        }
    }

    private static List<IGH_DocumentObject> GroupMembers(GH_Document doc, GH_Group g) =>
        g.ObjectIDs.Select(id => doc.FindObject(id, true)).Where(m => m != null).ToList()!;

    private bool IsCapturable(GH_Document doc, IGH_DocumentObject o, HashSet<Guid> seen)
    {
        if (o is GH_Group g)
            return seen.Add(g.InstanceGuid) && GroupMembers(doc, g).Any(m => IsCapturable(doc, m, seen));
        return CaptureOne(null, null, o, null);
    }

    // GH draws groups semi-transparent over the canvas; Slate takes the RGB.
    // GH's default group colour (the skin's) is not carried over, so only
    // groups the user actually coloured get a tinted Slate group.
    private static string? GroupColourCss(GH_Group g)
    {
        var c = g.Colour;
        if (c.IsEmpty || c.ToArgb() == Grasshopper.GUI.Canvas.GH_Skin.group_back.ToArgb()) return null;
        return $"#{c.R:x2}{c.G:x2}{c.B:x2}";
    }

    private static void Bump(Dictionary<string, int> counts, string kind) =>
        counts[kind] = counts.TryGetValue(kind, out var n) ? n + 1 : 1;

    // Adds one supported object to the tab/group and counts it. With
    // counts == null it only answers "is this capturable?" and adds nothing.
    private bool CaptureOne(string? tabId, string? groupId, IGH_DocumentObject o, Dictionary<string, int>? counts)
    {
        bool dry = counts == null;
        string? kind = null;
        Action? add = null;
        if (o is GH_NumberSlider s)         { kind = "slider(s)";        add = () => AddSlider(tabId!, groupId, s); }
        else if (o is GH_BooleanToggle t)   { kind = "toggle(s)";        add = () => AddToggle(tabId!, groupId, t); }
        else if (o is GH_ButtonObject b)    { kind = "button(s)";        add = () => AddButton(tabId!, groupId, b); }
        else if (o is GH_ValueList v)       { kind = "value list(s)";    add = () => AddValueList(tabId!, groupId, v); }
        else if (o is GH_Panel p)           { kind = "panel(s)";         add = () => AddPanel(tabId!, groupId, p); }
        else if (o is GH_ItemPicker ip)     { kind = "item picker(s)";   add = () => AddItemPicker(tabId!, groupId, ip); }
        else if (_humanValueListType != null && _humanValueListType.IsInstanceOfType(o) && o is IGH_Param hp)
                                             { kind = "item selector(s)"; add = () => AddHumanValueList(tabId!, groupId, hp); }
        else if (o is GH_ColourSwatch c)    { kind = "colour picker(s)"; add = () => AddColourPicker(tabId!, groupId, c); }
        else if (o is GH_MultiDimensionalSlider mdp) { kind = "MD slider(s)"; add = () => AddMdSlider(tabId!, groupId, mdp); }
        else if (o is GH_GraphMapper gmp2)  { kind = "graph mapper(s)";  add = () => AddGraphMapper(tabId!, groupId, gmp2); }
        else if (_pancakeTrueOnlyBtnType != null && _pancakeTrueOnlyBtnType.IsInstanceOfType(o) && o is IGH_Param pbp)
                                             { kind = "true-only button(s)"; add = () => AddPancakeTrueOnlyButton(tabId!, groupId, pbp); }
        else if (o is GH_Timer tr)          { kind = "trigger(s)";       add = () => AddTrigger(tabId!, groupId, tr); }
        else if (o is GH_PathMapper pmp)    { kind = "path mapper(s)";   add = () => AddPathMapper(tabId!, groupId, pmp); }
        else if (o is IGH_Param gp && TryGetGeometryParamKind(gp, out var gpKind))
                                             { kind = "geometry param(s)"; add = () => AddGeometryParam(tabId!, groupId, gp, gpKind); }
        else if (o is GH_DataDamComponent dd) { kind = "data dam(s)";    add = () => AddDataDam(tabId!, groupId, dd); }
        else if (o is GH_CustomPreviewComponent cpc) { kind = "custom preview(s)"; add = () => AddCustomPreview(tabId!, groupId, cpc); }
        else if (IsCurvePreview(o))         { kind = "custom preview(s)"; add = () => AddCurvePreview(tabId!, groupId, (IGH_Component)o); }
        else if (o is GH_ParamViewer pv)    { kind = "param viewer(s)";  add = () => AddParamViewer(tabId!, groupId, pv); }

        if (kind == null || add == null) return false;
        if (dry) return true;
        add();
        Bump(counts!, kind);
        return true;
    }

    // ── Geometry param "Set Geometry" pick ──────────────────────────────────

    // ObjectType filter per kind — best-effort, not exhaustive: "brep"/
    // "surface"/"box" all accept Brep/Surface/Extrusion since most real Rhino
    // surfaces are stored as single-face Breps, and each kind's Guid-
    // referencing Goo constructor (see BuildReferencedGoo) resolves whatever
    // actually gets picked. "geometry" accepts anything.
    private static ObjectType PickFilterFor(string kind) => kind switch
    {
        "point"   => ObjectType.Point,
        "curve"   => ObjectType.Curve,
        "brep"    => ObjectType.Brep | ObjectType.Extrusion,
        "mesh"    => ObjectType.Mesh,
        "surface" => ObjectType.Surface | ObjectType.Brep | ObjectType.Extrusion,
        "subd"    => ObjectType.SubD,
        "box"     => ObjectType.Brep | ObjectType.Extrusion | ObjectType.Surface,
        // Extended (Rhino 8-only) kinds — see EnsureExtendedGeometryReflection.
        "extrusion"         => ObjectType.Extrusion,
        "pointcloud"        => ObjectType.PointSet,
        "hatch"             => ObjectType.Hatch,
        "light"             => ObjectType.Light,
        "blockinstance"     => ObjectType.InstanceReference,
        // Rhino has one umbrella object type for every annotation kind —
        // which concrete GH_X wrapper results is resolved by the Guid-ctor
        // itself (BuildReferencedGoo), same as "geometry"'s ResolveKindFromObjectType.
        "textentity" or "centermark" or "leader"
            or "lineardimension" or "angulardimension"
            or "ordinatedimension" or "radialdimension" => ObjectType.Annotation,
        _         => ObjectType.AnyObject,   // "geometry"
    };

    // A picked Rhino object's own type → our kind string — used only to
    // resolve Param_Geometry (generic) picks to a concrete Goo wrapper; the
    // 7 typed params already know their kind from PickFilterFor above.
    private static string? ResolveKindFromObjectType(ObjectType t)
    {
        if (t == ObjectType.Point)   return "point";
        if (t == ObjectType.Curve)   return "curve";
        if (t == ObjectType.Mesh)    return "mesh";
        if (t == ObjectType.SubD)    return "subd";
        if (t == ObjectType.Surface) return "surface";
        if (t == ObjectType.Brep || t == ObjectType.Extrusion) return "brep";
        return null;
    }

    // Referenced (live Rhino-doc-linked) Goo for the picked object — every
    // supported type has a Guid constructor that resolves its geometry from
    // the Rhino document lazily. This is exactly how native GH's own "Set
    // one X" commands build their reference, confirmed via reflection
    // against Grasshopper.dll (see geometry-param-capture research notes).
    private static IGH_GeometricGoo? BuildReferencedGoo(ObjRef objRef, string kind)
    {
        if (kind == "geometry")
            kind = ResolveKindFromObjectType(objRef.Object()?.ObjectType ?? ObjectType.None) ?? "brep";

        var id = objRef.ObjectId;
        switch (kind)
        {
            case "point":   return new GH_Point(id);
            case "curve":   return new GH_Curve(id);
            case "brep":    return new GH_Brep(id);
            case "mesh":    return new GH_Mesh(id);
            case "surface": return new GH_Surface(id);
            case "subd":    return new GH_SubD(id);
            case "box":     return new GH_Box(id);
        }

        // Extended (Rhino 8-only) kinds — same Guid-ctor convention,
        // confirmed via reflection against Rhino 8's Grasshopper.dll, but
        // the Goo type itself is only known at runtime (see
        // EnsureExtendedGeometryReflection), so this builds via Activator
        // instead of a compile-time `new`.
        if (_geometryGooTypes.TryGetValue(kind, out var gooType))
            return Activator.CreateInstance(gooType, id) as IGH_GeometricGoo;

        return null;
    }

    private void PickGeometryForParam(string id, bool internalize)
    {
        if (!_geometryParams.TryGetValue(id, out var param) || !TryGetGeometryParamKind(param, out var kind))
            return;
        // JS disables the Pick button while wired; this mirrors that guard
        // server-side in case a stale click still lands mid-round-trip.
        if (param.SourceCount > 0) return;

        var goos = new List<IGH_GeometricGoo>();

        // Points go through GH's own "Set Multiple Points" prompt instead of a
        // plain object pick: it takes a click anywhere (a new coordinate) as
        // well as an existing Rhino point (Type option on the command line),
        // so a point can be made on the spot. Prompt_Plural is protected, so
        // it is reached by reflection; if that ever fails the object pick
        // below still runs.
        var pointPrompt = param is Grasshopper.Kernel.Parameters.Param_Point
            ? typeof(Grasshopper.Kernel.Parameters.Param_Point).GetMethod("Prompt_Plural", BindingFlags.NonPublic | BindingFlags.Instance)
            : null;
        if (pointPrompt != null)
        {
            var args = new object?[] { new List<GH_Point>() };
            object? result;
            try { result = pointPrompt.Invoke(param, args); }
            catch { return; }
            if (!(result is GH_GetterResult gr) || gr != GH_GetterResult.success || !(args[0] is List<GH_Point> picked))
                return;
            foreach (var pt in picked)
            {
                if (pt == null) continue;
                // Same rule as below: internalize keeps a detached copy, not
                // the reference to the Rhino point.
                goos.Add(internalize && pt.IsReferencedGeometry ? pt.DuplicateGeometry() : pt);
            }
        }
        else
        {
        var filterResult = RhinoGet.GetMultipleObjects($"Select {kind} for \"{param.NickName}\"", false, PickFilterFor(kind), out var objRefs);
        if (filterResult != Rhino.Commands.Result.Success || objRefs == null || objRefs.Length == 0)
            return;

        foreach (var objRef in objRefs)
        {
            var referenced = BuildReferencedGoo(objRef, kind);
            if (referenced == null) continue;
            referenced.LoadGeometry();
            // Internalizing bakes a detached copy (matches native GH's own
            // "Internalize data" — the referenced goo's DuplicateGeometry()
            // is documented to strip the Rhino-doc reference); otherwise the
            // live-referenced goo itself is kept, so moving/deleting the
            // Rhino object updates this param on the next solve.
            goos.Add(internalize ? referenced.DuplicateGeometry() : referenced);
        }
        }
        if (goos.Count == 0) return;

        // Each pick replaces the current selection rather than adding to it
        // — matches native GH's own "Set one X"/"Set Multiple X" (repeating
        // either always overwrites, never accumulates). Explicit clear first
        // rather than trusting SetPersistentData alone to replace, since that
        // assumption turned out wrong for the Internalize/Clear buttons too
        // (see GetPersistentParamMenuMethod's comment) — this is the same
        // confirmed-working native handler, not a fresh assumption.
        GetPersistentParamMenuMethod(kind, "Menu_DestroyPersistentData")?.Invoke(param, new object?[] { null, EventArgs.Empty });
        SetGeometryParamData(param, kind, goos);
        param.ExpireSolution(true);

        PostToJs(SlateEvent.GeometryParamUpdated(id, param.NickName, param.VolatileDataCount, param.SourceCount > 0));
    }

    // GH_PersistentParam<T>'s own private menu-click handlers — invoking them
    // directly reproduces the exact native "Internalise data"/"Clear"
    // behavior instead of reimplementing PersistentData manipulation
    // ourselves (same reasoning as BakeGeometryParam's Menu_BakeItemClick).
    //
    // Unlike Menu_BakeItemClick (declared on the non-generic GH_ActiveObject),
    // these are declared on the generic GH_PersistentParam<T> base. A
    // MethodInfo fetched from GH_PersistentParam<>'s OPEN generic type
    // definition LOOKS valid but throws InvalidOperationException
    // ("late bound operations cannot be performed on types or methods for
    // which ContainsGenericParameters is true") the moment you .Invoke() it —
    // confirmed by reproducing it via reflection. It must come from the
    // CLOSED generic type instead (GH_PersistentParam<GH_Point>, etc. — one
    // per kind's actual Goo type), which is what this builds and caches.
    private static readonly Dictionary<string, Type> _geometryGooTypes = new()
    {
        ["point"]    = typeof(GH_Point),
        ["curve"]    = typeof(GH_Curve),
        ["brep"]     = typeof(GH_Brep),
        ["mesh"]     = typeof(GH_Mesh),
        ["surface"]  = typeof(GH_Surface),
        ["subd"]     = typeof(GH_SubD),
        ["box"]      = typeof(GH_Box),
        ["geometry"] = typeof(IGH_GeometricGoo),
    };
    private static readonly Dictionary<(string kind, string method), MethodInfo?> _persistentParamMenuMethods = new();

    private static MethodInfo? GetPersistentParamMenuMethod(string kind, string methodName)
    {
        var key = (kind, methodName);
        if (_persistentParamMenuMethods.TryGetValue(key, out var cached)) return cached;

        MethodInfo? found = null;
        if (_geometryGooTypes.TryGetValue(kind, out var gooType))
        {
            var closedType = typeof(GH_PersistentParam<>).MakeGenericType(gooType);
            found = closedType.GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance);
        }
        _persistentParamMenuMethods[key] = found;
        return found;
    }

    // Toggling internalize ON must apply immediately to whatever's already
    // captured, not just the next pick — otherwise a user who picks, then
    // internalizes, then deletes the Rhino object still loses the data (the
    // param was still holding a live reference the whole time). Toggling OFF
    // is a no-op on existing data: baked-in geometry has no Guid left to
    // resolve a live reference back from, so it only changes the next pick.
    private void InternalizeExistingData(string id)
    {
        if (!_geometryParams.TryGetValue(id, out var param) || !TryGetGeometryParamKind(param, out var kind))
            return;
        GetPersistentParamMenuMethod(kind, "Menu_InternaliseDataClicked")?.Invoke(param, new object?[] { null, EventArgs.Empty });
        param.ExpireSolution(true);

        PostToJs(SlateEvent.GeometryParamUpdated(id, param.NickName, param.VolatileDataCount, param.SourceCount > 0));
    }

    // Native "Bake..." (GH_ActiveObject.Menu_BakeItemClick -> _GrasshopperBake ->
    // Commands.Run_GrasshopperBake) opens GH_RhAttributesEditor centred on the
    // cursor and owned by the GH editor, so it lands wherever the user clicked
    // and, with Slate pinned (TopMost), behind Slate. Same flow reproduced here
    // with public API only: same dialog + defaults, but owned by Slate (always
    // above it) and centred on the Rhino main window. Running outside a command
    // means Rhino opens no undo record by itself, hence Begin/EndUndoRecord.
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }

    private void BakeWithDialog(IGH_BakeAwareObject obj)
    {
        if (Rhino.Commands.Command.InCommand())
        {
            MessageBox.Show(this, "We're sorry but Baking is only possible" + Environment.NewLine +
                "when no other Commands are running.", "Bake failure",
                MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            return;
        }
        var doc = Rhino.RhinoDoc.ActiveDoc;
        if (doc == null || !obj.IsBakeCapable) return;

        using var editor = new Grasshopper.GUI.GH_RhAttributesEditor();
        editor.SetDefaultAttributes();
        editor.StartPosition = FormStartPosition.Manual;
        editor.Location = CenteredOnRhino(editor.Size);
        if (editor.ShowDialog(this) != DialogResult.OK) return;

        var attributes = editor.GetAttributes();
        uint undo = doc.BeginUndoRecord("Bake");
        try { obj.BakeGeometry(doc, attributes, new List<Guid>()); }
        finally { doc.EndUndoRecord(undo); }
        doc.Views.Redraw();
    }

    private static Point CenteredOnRhino(Size size)
    {
        Rectangle area = GetWindowRect(Rhino.RhinoApp.MainWindowHandle(), out var r) && r.Right > r.Left
            ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)
            : Screen.PrimaryScreen!.WorkingArea;
        var p = new Point(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2);
        // Keep it fully on the screen the Rhino window is on (e.g. Rhino half off-screen).
        var wa = Screen.FromRectangle(area).WorkingArea;
        p.X = Math.Max(wa.Left, Math.Min(p.X, wa.Right - size.Width));
        p.Y = Math.Max(wa.Top, Math.Min(p.Y, wa.Bottom - size.Height));
        return p;
    }

    private void BakeGeometryParam(string id)
    {
        if (!_geometryParams.TryGetValue(id, out var param) || param is not IGH_BakeAwareObject bakeable)
            return;
        BakeWithDialog(bakeable);
    }

    // Settings > "Show icons" lets the user pick which kinds of icon to show,
  // grouped the way GH's own Params tab groups them (Category / SubCategory).
  // Anything outside Params (Custom Preview, Data Dam, ...) is "other".
  private static string IconGroupOf(string? category, string? subCategory)
  {
      if (!string.Equals(category, "Params", StringComparison.OrdinalIgnoreCase)) return "other";
      switch (subCategory?.ToLowerInvariant())
      {
          case "geometry":  return "geometry";
          case "primitive": return "primitive";
          case "input":     return "input";
          default:          return "other";
      }
  }

  // Every object type the user can sensibly capture: GH's Params > Geometry /
  // Primitive / Input, plus the other types Slate captures itself.
  private List<object> BuildIconCatalog()
  {
      var extra = new HashSet<Type> { typeof(GH_DataDamComponent), typeof(GH_CustomPreviewComponent), typeof(GH_ParamViewer), typeof(GH_PathMapper) };
      // Third-party types Slate captures (Human Item Selector, Pancake true-only
      // button) live outside Params; list them under "other" when the plugin is loaded.
      EnsureHumanReflection();
      EnsurePancakeReflection();
      if (_humanValueListType != null)     extra.Add(_humanValueListType);
      if (_pancakeTrueOnlyBtnType != null) extra.Add(_pancakeTrueOnlyBtnType);
      var items = new List<object>();
      var seen  = new HashSet<Guid>();
      foreach (var proxy in Grasshopper.Instances.ComponentServer.ObjectProxies)
      {
          if (proxy.Obsolete || proxy.Exposure == GH_Exposure.hidden) continue;
          string group = IconGroupOf(proxy.Desc.Category, proxy.Desc.SubCategory);
          if (group == "other" && !extra.Contains(proxy.Type) && proxy.Guid != CurvePreviewGuid) continue;
          if (!seen.Add(proxy.Guid)) continue;
          string? icon = null;
          try
          {
              var bmp = proxy.Icon;
              if (bmp != null)
              {
                  using var ms = new System.IO.MemoryStream();
                  bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                  icon = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
              }
          }
          catch { }
          items.Add(new { guid = proxy.Guid.ToString(), name = proxy.Desc.Name, group, icon });
      }
      return items;
  }

  private void BakeCustomPreview(string id)
    {
        if (_customPreviews.TryGetValue(id, out var cp)) BakeWithDialog(cp);
        else if (_curvePreviews.TryGetValue(id, out var cv) && cv is IGH_BakeAwareObject bake) BakeWithDialog(bake);
    }

    private void ClearGeometryParamData(string id)
    {
        if (!_geometryParams.TryGetValue(id, out var param) || !TryGetGeometryParamKind(param, out var kind))
            return;
        GetPersistentParamMenuMethod(kind, "Menu_DestroyPersistentData")?.Invoke(param, new object?[] { null, EventArgs.Empty });
        param.ExpireSolution(true);

        PostToJs(SlateEvent.GeometryParamUpdated(id, param.NickName, param.VolatileDataCount, param.SourceCount > 0));
    }

    // GH_PersistentParam<T>.SetPersistentData(IEnumerable<T>) is strongly
    // typed per concrete param class with no shared non-generic base to call
    // it through, so this switches once here instead of duplicating the pick
    // flow above per kind.
    private static void SetGeometryParamData(IGH_Param param, string kind, List<IGH_GeometricGoo> goos)
    {
        switch (kind)
        {
            case "point":    ((Param_Point)param).SetPersistentData(goos.Cast<GH_Point>());     return;
            case "curve":    ((Param_Curve)param).SetPersistentData(goos.Cast<GH_Curve>());     return;
            case "brep":     ((Param_Brep)param).SetPersistentData(goos.Cast<GH_Brep>());       return;
            case "mesh":     ((Param_Mesh)param).SetPersistentData(goos.Cast<GH_Mesh>());       return;
            case "surface":  ((Param_Surface)param).SetPersistentData(goos.Cast<GH_Surface>()); return;
            case "subd":     ((Param_SubD)param).SetPersistentData(goos.Cast<GH_SubD>());       return;
            case "box":      ((Param_Box)param).SetPersistentData(goos.Cast<GH_Box>());         return;
            case "geometry": ((Param_Geometry)param).SetPersistentData(goos);                    return;
        }

        // Extended (Rhino 8-only) kinds — no compile-time param/Goo type to
        // switch on, so this goes fully through reflection:
        // SetPersistentData(IEnumerable<T>) fetched from the CLOSED generic
        // GH_PersistentParam<T> (an open-generic MethodInfo throws on
        // Invoke — see GetPersistentParamMenuMethod's comment), called with
        // a reflectively-built List<T> since `goos` is only List<IGH_GeometricGoo>.
        if (!_geometryGooTypes.TryGetValue(kind, out var gooType)) return;

        var closedParamType = typeof(GH_PersistentParam<>).MakeGenericType(gooType);
        var enumerableType  = typeof(IEnumerable<>).MakeGenericType(gooType);
        var setMethod = closedParamType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m =>
            {
                if (m.Name != "SetPersistentData") return false;
                var ps = m.GetParameters();
                return ps.Length == 1 && ps[0].ParameterType == enumerableType;
            });
        if (setMethod == null) return;

        var typedList = Activator.CreateInstance(typeof(List<>).MakeGenericType(gooType))!;
        var addMethod = typedList.GetType().GetMethod("Add")!;
        foreach (var g in goos) addMethod.Invoke(typedList, new object?[] { g });

        setMethod.Invoke(param, new object?[] { typedList });
    }

    // ── C# → JS ──────────────────────────────────────────────────────────────

    private void PostToJs(string json)
    {
        if (_webView.CoreWebView2 == null) return;
        _webView.CoreWebView2.PostWebMessageAsString(json);
    }

    // ── public API ────────────────────────────────────────────────────────────

    // GH_SliderBase.DecimalPlaces is only meaningful in Float mode — GH doesn't
    // reset it when a slider is switched to Integer/Even/Odd, so it can carry a
    // stale nonzero value (e.g. left over from before the mode was changed).
    static int EffectiveDecimalPlaces(GH_SliderBase slider) =>
        slider.Type == GH_SliderAccuracy.Float ? slider.DecimalPlaces : 0;

    public void AddSlider(string tabId, GH_NumberSlider slider) =>
        AddSlider(tabId, null, slider);

    // ImpliedNickName, not NickName: an unrenamed slider's NickName is empty,
    // but the canvas shows the nearest wired recipient's name in its place
    // (GH_NumberSlider.ImpliedNickName falls back to that automatically) — a
    // plain NickName read here would just show blank for those.
    public void AddSlider(string tabId, string? groupId, GH_NumberSlider slider)
    {
        string id = slider.InstanceGuid.ToString();
        _sliders[id] = slider;

        PostToJs(SlateEvent.SliderAdded(
            tabId,
            id,
            slider.ImpliedNickName,
            (double)slider.Slider.Minimum,
            (double)slider.Slider.Maximum,
            (double)slider.CurrentValue,
            EffectiveDecimalPlaces(slider.Slider),
            groupId));
    }

    public void AddToggle(string tabId, string? groupId, GH_BooleanToggle toggle)
    {
        string id = toggle.InstanceGuid.ToString();
        _toggles[id] = toggle;

        PostToJs(SlateEvent.ToggleAdded(tabId, id, toggle.NickName, toggle.Value, groupId));
    }

    public void AddButton(string tabId, string? groupId, GH_ButtonObject button)
    {
        string id = button.InstanceGuid.ToString();
        _buttons[id] = button;

        PostToJs(SlateEvent.ButtonAdded(tabId, id, button.NickName, button.ButtonDown, groupId));
    }

    // Only CheckList allows more than one item checked at once (ToggleItem,
    // value = array of indices). DropDown, Cycle AND Sequence are all
    // single-select (SelectItem, value = one index) — confirmed via reflection
    // on GH_ValueListAttributes: it has LayoutDropDown/LayoutCheckList/
    // LayoutSequence + RenderLeftArrow/RenderRightArrow/RenderSequence, but no
    // Cycle-specific layout/render at all, and Sequence's own render is the
    // "◀ value ▶" arrow widget (single current value, not a list of toggles)
    // — this used to be misclassified as multi-select, which is why a
    // Sequence-mode value list (what GH itself calls "Value Sequence" in that
    // arrow-widget form) captured into Slate as a checklist instead of
    // matching its own on-canvas look. See yapilacaklar/value-sequence.md.
    private static bool IsMultiSelectMode(GH_ValueListMode mode) =>
        mode == GH_ValueListMode.CheckList;

    // Cycle and Sequence both render as Slate's single-value "cycle" widget
    // (current item + prev/next) rather than a dropdown — Sequence's click
    // order (what makes it a "sequence" downstream) is preserved by clicking
    // through Slate's own cycle button the same way GH's arrows would.
    private static bool IsCycleMode(GH_ValueListMode mode) =>
        mode == GH_ValueListMode.Cycle || mode == GH_ValueListMode.Sequence;

    // Cycle wraps at the ends; Sequence stops there (matches GH's own arrow
    // widget — Sequence's arrows disable/no-op past the last item).
    private static bool IsLoopMode(GH_ValueListMode mode) =>
        mode == GH_ValueListMode.Cycle;

    // For CheckList, item order carries no meaning, so scanning ListItems top-to-bottom
    // is fine. Sequence's whole point is the CLICK order (its downstream value depends
    // on it), which ListItems can't give us — SelectedItems is GH's own order-preserving
    // record of that, so use it for both and let Sequence come out right.
    private static (object value, bool multi) GetValueListSelection(GH_ValueList valueList)
    {
        bool multi = IsMultiSelectMode(valueList.ListMode);
        if (multi)
        {
            var items = valueList.ListItems;
            var indices = valueList.SelectedItems.Select(si => items.IndexOf(si)).Where(i => i >= 0).ToList();
            return (indices, true);
        }
        return (valueList.ListItems.FindIndex(li => li.Selected), false);
    }

    public void AddValueList(string tabId, string? groupId, GH_ValueList valueList)
    {
        string id = valueList.InstanceGuid.ToString();
        _valueLists[id] = valueList;

        var options = valueList.ListItems.Select(i => i.Name);
        var (value, multi) = GetValueListSelection(valueList);
        PostToJs(SlateEvent.ValueListAdded(tabId, id, valueList.NickName, options, value, multi, IsCycleMode(valueList.ListMode), IsLoopMode(valueList.ListMode), groupId));
    }

    public void AddPanel(string tabId, string? groupId, GH_Panel panel)
    {
        string id = panel.InstanceGuid.ToString();
        _panels[id] = panel;

        PostToJs(SlateEvent.PanelAdded(tabId, id, panel.NickName, GetPanelText(panel), panel.SourceCount > 0, groupId));
    }

    public void AddItemPicker(string tabId, string? groupId, GH_ItemPicker picker)
    {
        string id = picker.InstanceGuid.ToString();
        _itemPickers[id] = picker;

        var options = GetPickerOptions(picker);
        PostToJs(SlateEvent.ItemPickerAdded(tabId, id, picker.NickName, options, picker.TreeIndex, groupId));
    }

    public void AddHumanValueList(string tabId, string? groupId, IGH_Param humanValueList)
    {
        string id = humanValueList.InstanceGuid.ToString();
        _humanValueLists[id] = humanValueList;

        var (options, value, multi, cycle, loop) = GetHumanListItems(humanValueList);
        PostToJs(SlateEvent.HumanValueListAdded(tabId, id, humanValueList.NickName, options, value, multi, cycle, loop, groupId));
    }

    public void AddColourPicker(string tabId, string? groupId, GH_ColourSwatch picker)
    {
        string id = picker.InstanceGuid.ToString();
        _colourPickers[id] = picker;

        PostToJs(SlateEvent.ColourPickerAdded(tabId, id, picker.NickName, ColorToHex(picker.SwatchColour), groupId));
    }

    public void AddMdSlider(string tabId, string? groupId, GH_MultiDimensionalSlider md)
    {
        string id = md.InstanceGuid.ToString();
        _mdSliders[id] = md;

        var p = MdSliderPayload(md);
        PostToJs(SlateEvent.MdSliderAdded(tabId, id, md.NickName, p.x, p.y, p.xMin, p.xMax, p.yMin, p.yMax, groupId));
    }

    public void AddGraphMapper(string tabId, string? groupId, GH_GraphMapper gm)
    {
        string id = gm.InstanceGuid.ToString();
        _graphMappers[id] = gm;

        PostToJs(SlateEvent.GraphMapperAdded(tabId, id, gm.NickName, GraphMapperState(gm), GraphTypeList(), groupId));
    }

    public void AddPancakeTrueOnlyButton(string tabId, string? groupId, IGH_Param button)
    {
        string id = button.InstanceGuid.ToString();
        _pancakeTrueOnlyButtons[id] = button;

        PostToJs(SlateEvent.PancakeButtonAdded(tabId, id, button.NickName, GetPancakeButtonDown(button), groupId));
    }

    public void AddTrigger(string tabId, string? groupId, GH_Timer timer)
    {
        string id = timer.InstanceGuid.ToString();
        _triggers[id] = timer;

        PostToJs(SlateEvent.TriggerAdded(tabId, id, timer.NickName, timer.Interval, timer.IntervalString, timer.LockTargets, timer.Locked, groupId));
    }

    public void AddGeometryParam(string tabId, string? groupId, IGH_Param param, string kind)
    {
        string id = param.InstanceGuid.ToString();
        _geometryParams[id] = param;

        // internalize starts false (native GH parity — "Set one X" keeps a
        // live Rhino reference by default, internalizing is opt-in). It's a
        // pure UI preference with no live GH counterpart, so JS owns it from
        // here on — RestoreState never overwrites it, only count/name/kind.
        PostToJs(SlateEvent.GeometryParamAdded(tabId, id, param.NickName, kind, param.VolatileDataCount, param.SourceCount > 0, groupId));
    }

    // Recurses GH's own GraphicTree (built for GH_ParamViewer's native
    // on-canvas fan display — see the reflection notes in
    // yapilacaklar/data-tree-editor.md: GH_GraphicBranch.Twigs is already
    // exactly the recursive grouping our front end wants) into the generic
    // { kids: [...] } / { count } shape the sunburst view consumes.
    // GraphicTree itself is the invisible root — only its Twigs (the real
    // top-level paths) are distributed, same convention as treeLayout.js's
    // computeSunburst never drawing the root it's handed.
    //
    // GraphicTree.Twigs[].DataCount is NOT usable here — decompiled
    // GH_ParamViewer.CollectVolatileData_FromSources only ever calls
    // GraphicTree.GrowTree(allPaths), which builds the tree from bare
    // GH_Path structure and explicitly sets Data = null on every branch;
    // nothing downstream ever assigns it, so DataCount reads 0 for every
    // leaf regardless of real content (bkz. data-tree-editor.md, session
    // 2026-09-26 — reported as "no branch is empty but everything shows
    // empty"). Twigs DO get a real Path though (same GrowTree pass), so the
    // true count comes from looking that path up in the actual upstream
    // source's VolatileData instead — GH_ParamViewer only supports a single
    // source (its own HtmlHelp text), so Sources[0] is authoritative.
    private static object BuildParamViewerTree(GH_ParamViewer pv)
    {
        var twigs = pv.GraphicTree?.Twigs ?? new List<GH_GraphicBranch>();
        var source = pv.SourceCount > 0 ? pv.Sources[0].VolatileData : null;
        return new { kids = twigs.Select(t => BuildTreeNode(t, source)).ToArray() };
    }

    private static object BuildTreeNode(GH_GraphicBranch branch, IGH_Structure? source)
    {
        if (branch.Twigs == null || branch.Twigs.Count == 0)
        {
            var count = source != null && branch.Path != null && source.PathExists(branch.Path)
                ? source.get_Branch(branch.Path).Count
                : 0;
            return new { count };
        }
        return new { kids = branch.Twigs.Select(t => BuildTreeNode(t, source)).ToArray() };
    }

    // On-demand fetch for the item-view drill-in (see paramViewer_request_items
    // above) — reads real values straight from the source's VolatileData, same
    // lookup path as BuildTreeNode's count fix, just returning the branch's
    // actual items instead of just its length. Every IGH_Goo has a ToString()
    // (numbers, text, booleans, geometry summaries — no per-type handling
    // needed); null slots inside a branch print literally as "null".
    private List<string> GetParamViewerLeafItems(string id, List<int> pathIndices)
    {
        IGH_Structure source;
        if (_paramViewers.TryGetValue(id, out var pv) && pv.SourceCount > 0)
            source = pv.Sources[0].VolatileData;
        else if (_pathMappers.TryGetValue(id, out var pm))
            source = pm.VolatileData;   // the mapped OUTPUT — what the graph shows
        else
            return new List<string>();
        var path = new GH_Path(pathIndices.ToArray());
        if (!source.PathExists(path)) return new List<string>();
        var branch = source.get_Branch(path);
        var result = new List<string>(branch.Count);
        foreach (var item in branch)
            result.Add(item?.ToString() ?? "null");
        return result;
    }

    // ── Path Mapper capture ──────────────────────────────────────────────────

    private sealed class MapperNode
    {
        public int Count;
        public readonly SortedDictionary<int, MapperNode> Kids = new();
    }

    // Generic { kids } / { count } tree from the mapper's OWN VolatileData
    // (its mapped output, so a reorder shows up here after the solve). Built
    // as a trie over the real path indices; a missing index in a run (e.g.
    // {0},{2}) is filled with an empty leaf so the front end's positional
    // labels ({0},{1},{2}) stay equal to the true path indices. Such a filler
    // carries gap=true so the front end gives it zero width and no label (it
    // isn't a real branch — 2026-10-04: {5;4}..{5;7} fillers piled their labels
    // on top of each other). Known limit:
    // if a path is a strict prefix of another ({0} next to {0;1}) the deeper
    // one wins and the shorter one's own items aren't drawn.
    private static object BuildPathMapperTree(GH_PathMapper pm)
    {
        var data = pm.VolatileData;
        var root = new MapperNode();
        for (int i = 0; i < data.PathCount; i++)
        {
            var p = data.get_Path(i);
            var node = root;
            for (int j = 0; j < p.Length; j++)
            {
                if (!node.Kids.TryGetValue(p[j], out var next)) node.Kids[p[j]] = next = new MapperNode();
                node = next;
            }
            node.Count = data.get_Branch(i).Count;
        }
        return new { kids = ConvertMapperKids(root) };
    }

    private static object[] ConvertMapperKids(MapperNode node)
    {
        if (node.Kids.Count == 0) return Array.Empty<object>();
        int max = node.Kids.Keys.Max();
        var list = new List<object>();
        for (int i = 0; i <= max && i < 100000; i++)
        {
            if (!node.Kids.TryGetValue(i, out var k)) { list.Add(new { count = 0, gap = true }); continue; }
            list.Add(k.Kids.Count == 0 ? new { count = k.Count } : (object)new { kids = ConvertMapperKids(k) });
        }
        return list.ToArray();
    }

    // A captured mapper with no rules gets the identity rule per source path
    // length ({A;B} → {A;B}) — native CreateDefaultMapping, same thing the
    // component's own "Default" menu item makes (2026-10-04 kullanıcı: "default
    // olarak da bir rule eklenmiş olsun"). Output is unchanged (identity), so
    // no solve is forced; it just gives the Source | Target grid a real first
    // row and the drag a rule set to build on. Needs a connected source (the
    // lengths come from its data) — retried on every solve until one is.
    // Was switched off briefly (2026-10-04) while chasing a UI crash that
    // turned out to be PathMapperPanel's own init bug, not this. Kept as a
    // switch in case it ever needs turning off again.
    private const bool AutoDefaultMapping = true;

    private static void EnsureDefaultMapping(GH_PathMapper pm)
    {
        if (AutoDefaultMapping && pm.Lexers.Count == 0 && pm.SourceCount > 0)
            pm.CreateDefaultMapping();
    }

    private static object BuildMappingInfo(GH_PathMapper pm) =>
        pm.Lexers.Select(l => new { source = l.Source.Mask, target = l.Target.Mask }).ToArray();

    public void AddPathMapper(string tabId, string? groupId, GH_PathMapper pm)
    {
        string id = pm.InstanceGuid.ToString();
        _pathMappers[id] = pm;
        EnsureDefaultMapping(pm);

        PostToJs(SlateEvent.ParamViewerAdded(tabId, id, pm.NickName, BuildPathMapperTree(pm), groupId,
            "mapper", BuildMappingInfo(pm)));
    }

    // Placeholder names GH's own default mappings use (no 'I' — that's the item
    // variable in "(i)").
    private const string MapperNames = "ABCDEFGHJKLMNOPQRSTUVWXYZ";

    // Regenerates the mapper's Lexers FROM SCRATCH out of the front end's full
    // reorder state (data-tree-editor.md: never incremental diffs). `orders`
    // is keyed by the SOURCE-index prefix of a parent ("" = root, "1" = under
    // source {1}, "1;0" ...); value[outPos] = srcIndex. One lexer per distinct
    // source path length (a branch whose length no lexer covers is dropped by
    // PerformLexicalReplace, so every length present must be listed).
    //
    // Source masks can't carry conditions (matching is by path LENGTH only —
    // decompiled GH_Lexer), so the "only under this parent" test lives in the
    // target element's expression: If(prefixKey=N, lookup, fallthrough), with
    // the prefix packed into one number (base 100000) so the fallthrough is
    // written once instead of once per nested level. Only ASCII operators
    // (= + * ) and If() are used — the engine's and/or are unicode glyphs.
    private void ApplyPathMapperOrders(string id, Dictionary<string, List<int>> orders)
    {
        if (!_pathMappers.TryGetValue(id, out var pm)) return;

        var lengths = new SortedSet<int>();
        foreach (var src in pm.Sources)
            foreach (var path in src.VolatileData.Paths)
                if (path.Length > 0 && path.Length <= MapperNames.Length) lengths.Add(path.Length);
        if (lengths.Count == 0) return;

        // (prefix, src->out map for the non-identity entries only)
        var entries = new List<(int[] prefix, Dictionary<int, int> map)>();
        foreach (var kv in orders)
        {
            var prefix = kv.Key.Length == 0
                ? Array.Empty<int>()
                : kv.Key.Split(';').Select(int.Parse).ToArray();
            var map = new Dictionary<int, int>();
            for (int outPos = 0; outPos < kv.Value.Count; outPos++)
                if (kv.Value[outPos] != outPos) map[kv.Value[outPos]] = outPos;
            if (map.Count > 0) entries.Add((prefix, map));
        }

        pm.RecordUndoEvent("Slate: reorder branches");
        pm.Lexers.Clear();
        foreach (int n in lengths)
        {
            var names = MapperNames.Take(n).Select(c => c.ToString()).ToArray();
            var elements = new string[n];
            for (int j = 0; j < n; j++)
            {
                string e = names[j];
                foreach (var (prefix, map) in entries.Where(x => x.prefix.Length == j))
                {
                    string lookup = names[j];
                    foreach (var kv in map.OrderByDescending(m => m.Key))
                        lookup = $"If({names[j]}={kv.Key},{kv.Value},{lookup})";
                    if (j == 0) { e = lookup; continue; }
                    string keyExpr = names[0];
                    long acc = prefix[0];
                    for (int q = 1; q < j; q++)
                    {
                        keyExpr = $"({keyExpr}*100000+{names[q]})";
                        acc = acc * 100000 + prefix[q];
                    }
                    e = $"If(({keyExpr})={acc},{lookup},{e})";
                }
                elements[j] = e;
            }
            string source = "{" + string.Join(";", names) + "}";
            string target = "{" + string.Join(";", elements) + "}";
            pm.Lexers.Add(new GH_LexerCombo(source, target));
        }
        pm.ExpireSolution(true);
    }

    // Rules that don't parse (GH_Lexer needs at least one path element, which
    // ParseMask only yields for a {...}-wrapped mask) are skipped and logged
    // rather than written — a rule GH can't read would just silently drop
    // that path length's branches from the output.
    private void SetPathMapperLexers(string id, List<(string src, string tgt)> rules)
    {
        if (!_pathMappers.TryGetValue(id, out var pm)) return;
        var lexers = new List<GH_LexerCombo>();
        foreach (var (src, tgt) in rules)
        {
            var combo = new GH_LexerCombo(src, tgt);
            if (combo.Source.Path.Count == 0 || combo.Target.Path.Count == 0)
            {
                Log($"Path Mapper rule skipped (not a valid mask): {src}  →  {tgt}");
                continue;
            }
            lexers.Add(combo);
        }
        pm.RecordUndoEvent("Slate: edit mapping rules");
        pm.Lexers.Clear();
        pm.Lexers.AddRange(lexers);
        pm.ExpireSolution(true);
    }

    public void AddParamViewer(string tabId, string? groupId, GH_ParamViewer pv)
    {
        string id = pv.InstanceGuid.ToString();
        _paramViewers[id] = pv;

        PostToJs(SlateEvent.ParamViewerAdded(tabId, id, pv.NickName, BuildParamViewerTree(pv), groupId));
    }

    public void ClearAll()
    {
        ClearDicts();
        PostToJs(SlateEvent.Cleared());
    }

    // Full structural reset — back to one empty workspace/pane/tab, as if the
    // panel had never captured anything. Clear only empties sliders/groups and
    // leaves the tab/pane/workspace layout as-is; this also drops that layout.
    public void ResetAll()
    {
        ClearDicts();
        PostToJs(SlateEvent.Reset());
    }

    // Everything ResetAll() does, plus the window goes back to its
    // as-if-never-opened size — unlike ResetAll(), which leaves the window
    // where the user put it. Location is left untouched (WinForms keeps the
    // top-left corner fixed and grows/shrinks Size from there), so the
    // window resets in place instead of jumping to a fixed corner every time.
    public void HardResetAll()
    {
        ResetAll();
        Size = DefaultWindowSize;
    }

    // Drops references to captured GH objects without telling JS anything
    // changed — used when the window is being handed off to a different
    // document (see HostDocument's setter), where the JS side is about to
    // get a fresh ui_ready/restore of its own instead of a "cleared" wipe.
    internal void ClearDicts()
    {
        _sliders.Clear();
        _toggles.Clear();
        _buttons.Clear();
        _valueLists.Clear();
        _panels.Clear();
        _itemPickers.Clear();
        _humanValueLists.Clear();
        _colourPickers.Clear();
        _mdSliders.Clear();
        _graphMappers.Clear();
        _pancakeTrueOnlyButtons.Clear();
        _triggers.Clear();
        _geometryParams.Clear();
        _dataDams.Clear();
        _customPreviews.Clear();
        _curvePreviews.Clear();
        _paramViewers.Clear();
        _pathMappers.Clear();
        _dataDamGates.Clear();
        _dataDamGateLastValue.Clear();
        _dataDamGateMode.Clear();
        ClearPushCaches();
    }

    public void RestoreState(string stateJson, Grasshopper.Kernel.GH_Document doc)
    {
        // Any restore for this document ends the snapshot guard, not only the
        // deferred one that set it: if that one never runs (window recreated
        // in between), the guard must not stay up and swallow every later
        // change to this document.
        if (_pendingRestoreDoc == doc) _pendingRestoreDoc = null;
        try
        {
            var state = JsonNode.Parse(stateJson)!.AsObject();

            var docSliders = doc.Objects
                .OfType<GH_NumberSlider>()
                .ToDictionary(s => s.InstanceGuid.ToString(), s => s);
            var docToggles = doc.Objects
                .OfType<GH_BooleanToggle>()
                .ToDictionary(t => t.InstanceGuid.ToString(), t => t);
            var docButtons = doc.Objects
                .OfType<GH_ButtonObject>()
                .ToDictionary(b => b.InstanceGuid.ToString(), b => b);
            var docValueLists = doc.Objects
                .OfType<GH_ValueList>()
                .ToDictionary(v => v.InstanceGuid.ToString(), v => v);
            var docPanels = doc.Objects
                .OfType<GH_Panel>()
                .ToDictionary(p => p.InstanceGuid.ToString(), p => p);
            var docItemPickers = doc.Objects
                .OfType<GH_ItemPicker>()
                .ToDictionary(p => p.InstanceGuid.ToString(), p => p);
            EnsureHumanReflection();
            var docHumanValueLists = (_humanValueListType != null
                    ? doc.Objects.Where(o => _humanValueListType.IsInstanceOfType(o)).OfType<IGH_Param>()
                    : Enumerable.Empty<IGH_Param>())
                .ToDictionary(p => p.InstanceGuid.ToString(), p => p);
            var docColourPickers = doc.Objects
                .OfType<GH_ColourSwatch>()
                .ToDictionary(c => c.InstanceGuid.ToString(), c => c);
            var docMdSliders = doc.Objects
                .OfType<GH_MultiDimensionalSlider>()
                .ToDictionary(m => m.InstanceGuid.ToString(), m => m);
            var docGraphMappers = doc.Objects
                .OfType<GH_GraphMapper>()
                .ToDictionary(g => g.InstanceGuid.ToString(), g => g);
            EnsurePancakeReflection();
            var docPancakeButtons = (_pancakeTrueOnlyBtnType != null
                    ? doc.Objects.Where(o => _pancakeTrueOnlyBtnType.IsInstanceOfType(o)).OfType<IGH_Param>()
                    : Enumerable.Empty<IGH_Param>())
                .ToDictionary(p => p.InstanceGuid.ToString(), p => p);
            var docTriggers = doc.Objects
                .OfType<GH_Timer>()
                .ToDictionary(t => t.InstanceGuid.ToString(), t => t);
            var docGeometryParams = doc.Objects
                .OfType<IGH_Param>()
                .Where(p => TryGetGeometryParamKind(p, out _))
                .ToDictionary(p => p.InstanceGuid.ToString(), p => p);
            var docDataDams = doc.Objects
                .OfType<GH_DataDamComponent>()
                .ToDictionary(d => d.InstanceGuid.ToString(), d => d);
            var docCustomPreviews = doc.Objects
                .OfType<GH_CustomPreviewComponent>()
                .ToDictionary(c => c.InstanceGuid.ToString(), c => c);
            var docCurvePreviews = doc.Objects
                .Where(IsCurvePreview)
                .ToDictionary(c => c.InstanceGuid.ToString(), c => (IGH_Component)c);
            var docParamViewers = doc.Objects
                .OfType<GH_ParamViewer>()
                .ToDictionary(p => p.InstanceGuid.ToString(), p => p);
            var docPathMappers = doc.Objects
                .OfType<GH_PathMapper>()
                .ToDictionary(p => p.InstanceGuid.ToString(), p => p);
            // Candidate pool for resolving a saved "gateId" — see the
            // "dataDam" branch below. Same 3 types as IsValidGateSource.
            var docGateSources = doc.Objects
                .Where(o => o is Param_Boolean || o is Param_Integer || o is GH_Panel)
                .OfType<IGH_Param>()
                .ToDictionary(p => p.InstanceGuid.ToString(), p => p);

            _sliders.Clear();
            _toggles.Clear();
            _buttons.Clear();
            _valueLists.Clear();
            _panels.Clear();
            _itemPickers.Clear();
            _humanValueLists.Clear();
            _colourPickers.Clear();
            _mdSliders.Clear();
            _graphMappers.Clear();
            _pancakeTrueOnlyButtons.Clear();
            _triggers.Clear();
            _geometryParams.Clear();
            _dataDams.Clear();
            _customPreviews.Clear();
            _curvePreviews.Clear();
            _paramViewers.Clear();
            _pathMappers.Clear();
            _dataDamGates.Clear();
            _dataDamGateLastValue.Clear();
            _dataDamGateMode.Clear();

            void ProcessItems(JsonArray arr)
            {
                for (int i = arr.Count - 1; i >= 0; i--)
                {
                    var s    = arr[i]!.AsObject();
                    // sourceId is the live GH object's guid — id is the widget's
                    // own (possibly random, possibly shared-with-a-copy) id, only
                    // meaningful client-side. A file saved before the id/sourceId
                    // split has no sourceId at all, where id already was the guid.
                    var id   = s["sourceId"]?.GetValue<string>() ?? s["id"]!.GetValue<string>();
                    var kind = s["type"]?.GetValue<string>() ?? "slider";

                    if (kind == "toggle")
                    {
                        if (docToggles.TryGetValue(id, out var tgl))
                        {
                            _toggles[id] = tgl;
                            s["value"] = tgl.Value ? 1 : 0;
                            s["name"]  = tgl.NickName;
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "button")
                    {
                        if (docButtons.TryGetValue(id, out var btn))
                        {
                            _buttons[id] = btn;
                            s["value"] = btn.ButtonDown ? 1 : 0;
                            s["name"]  = btn.NickName;
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "valueList")
                    {
                        if (docValueLists.TryGetValue(id, out var vl))
                        {
                            _valueLists[id] = vl;
                            var (value, multi) = GetValueListSelection(vl);
                            s["value"] = multi
                                ? new JsonArray(((List<int>)value).Select(v => JsonValue.Create(v)).ToArray())
                                : JsonValue.Create((int)value);
                            s["name"]        = vl.NickName;
                            s["multiSelect"] = multi;
                            s["cycle"]       = IsCycleMode(vl.ListMode);
                            s["loop"]        = IsLoopMode(vl.ListMode);
                            s["options"]     = new JsonArray(vl.ListItems.Select(li => JsonValue.Create(li.Name)).ToArray());
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "panel")
                    {
                        if (docPanels.TryGetValue(id, out var pnl))
                        {
                            _panels[id] = pnl;
                            s["value"]    = GetPanelText(pnl);
                            s["name"]     = pnl.NickName;
                            s["readOnly"] = pnl.SourceCount > 0;
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "itemPicker")
                    {
                        if (docItemPickers.TryGetValue(id, out var picker))
                        {
                            _itemPickers[id] = picker;
                            s["value"]   = picker.TreeIndex;
                            s["name"]    = picker.NickName;
                            s["options"] = new JsonArray(GetPickerOptions(picker).Select(o => JsonValue.Create(o)).ToArray());
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "humanValueList")
                    {
                        if (docHumanValueLists.TryGetValue(id, out var hvl))
                        {
                            _humanValueLists[id] = hvl;
                            var (options, value, multi, cycle, loop) = GetHumanListItems(hvl);
                            s["value"] = multi
                                ? new JsonArray(((List<int>)value).Select(v => JsonValue.Create(v)).ToArray())
                                : JsonValue.Create((int)value);
                            s["name"]        = hvl.NickName;
                            s["multiSelect"] = multi;
                            s["cycle"]       = cycle;
                            s["loop"]        = loop;
                            s["options"]     = new JsonArray(options.Select(o => JsonValue.Create(o)).ToArray());
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "colourPicker")
                    {
                        if (docColourPickers.TryGetValue(id, out var cp))
                        {
                            _colourPickers[id] = cp;
                            s["value"] = ColorToHex(cp.SwatchColour);
                            s["name"]  = cp.NickName;
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "mdSlider")
                    {
                        if (docMdSliders.TryGetValue(id, out var mds))
                        {
                            _mdSliders[id] = mds;
                            var mp = MdSliderPayload(mds);
                            s["value"] = new JsonObject { ["x"] = mp.x, ["y"] = mp.y };
                            s["name"]  = mds.NickName;
                            s["xMin"] = mp.xMin; s["xMax"] = mp.xMax;
                            s["yMin"] = mp.yMin; s["yMax"] = mp.yMax;
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "graphMapper")
                    {
                        if (docGraphMappers.TryGetValue(id, out var gmr))
                        {
                            _graphMappers[id] = gmr;
                            s["value"] = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(GraphMapperState(gmr)));
                            s["types"] = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(GraphTypeList()));
                            s["name"]  = gmr.NickName;
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "pancakeButton")
                    {
                        if (docPancakeButtons.TryGetValue(id, out var pbtn))
                        {
                            _pancakeTrueOnlyButtons[id] = pbtn;
                            s["value"] = GetPancakeButtonDown(pbtn) ? 1 : 0;
                            s["name"]  = pbtn.NickName;
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "trigger")
                    {
                        if (docTriggers.TryGetValue(id, out var tr))
                        {
                            _triggers[id] = tr;
                            s["interval"]       = tr.Interval;
                            s["intervalString"] = tr.IntervalString;
                            s["lockTargets"]    = tr.LockTargets;
                            s["paused"]         = tr.Locked;
                            s["name"]           = tr.NickName;
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "geometryParam")
                    {
                        if (docGeometryParams.TryGetValue(id, out var gpm) && TryGetGeometryParamKind(gpm, out var gpKind))
                        {
                            _geometryParams[id] = gpm;
                            s["name"]     = gpm.NickName;
                            s["geomKind"] = gpKind;
                            s["count"]    = gpm.VolatileDataCount;
                            s["wired"]    = gpm.SourceCount > 0;
                            // "internalize" is left untouched — pure UI preference,
                            // no live GH counterpart to refresh it from.
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "dataDam")
                    {
                        if (docDataDams.TryGetValue(id, out var dd))
                        {
                            _dataDams[id] = dd;
                            var (ddMode, ddDelaySeconds, ddDelayLabel) = DescribeDam(dd);
                            s["name"]             = dd.NickName;
                            s["mode"]             = ddMode;
                            s["delaySeconds"]     = ddDelaySeconds;
                            s["delayLabel"]       = ddDelayLabel;
                            s["transferPossible"] = dd.TransferPossible;

                            // "gateMode" ("once"/"always") is pure Slate
                            // bookkeeping too (see PushDataDamGateUpdates) —
                            // left untouched in the saved JSON (JS owns it,
                            // same as geometryParam's "internalize"), just
                            // loaded into the runtime dict that actually
                            // drives the gate check.
                            var savedGateMode = s["gateMode"]?.GetValue<string>();
                            _dataDamGateMode[id] = savedGateMode == "always" ? "always" : "once";

                            // "gateId" is pure Slate bookkeeping (see
                            // SlateEvent.DataDamGateSelected) — resolve it
                            // against the live doc the same way docGeometryParams
                            // etc. resolve their own saved ids; a source that's
                            // gone just silently comes back unlinked, no
                            // warning, per the agreed UX.
                            var gateId = s["gateId"]?.GetValue<string>();
                            if (gateId != null && docGateSources.TryGetValue(gateId, out var gateSource))
                            {
                                _dataDamGates[id] = gateSource;
                                TryGetGateBoolValue(gateSource, out var seed);
                                // Seed, don't fire — a false→true edge on load
                                // shouldn't retroactively release the dam, see
                                // the same reasoning in PickDataDamGate.
                                _dataDamGateLastValue[id] = seed;
                                s["gateLinked"] = true;
                                s["gateName"]   = gateSource.NickName;
                            }
                            else
                            {
                                s["gateLinked"] = false;
                                s["gateName"]   = null;
                                s.Remove("gateId");
                            }
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "customPreview")
                    {
                        if (docCustomPreviews.TryGetValue(id, out var cpr))
                        {
                            _customPreviews[id] = cpr;
                            s["name"]    = cpr.NickName;
                            s["preview"] = !cpr.Hidden;
                            s["render"]  = cpr.IncludeInRender;
                            s["enabled"] = !cpr.Locked;
                            s["filter"]  = cpr.ViewportFilter ?? "";
                            var (rHex, rLinked) = DescribePreviewColour(cpr);
                            s["colour"]       = rHex;
                            s["colourLinked"] = rLinked;
                        }
                        else if (docCurvePreviews.TryGetValue(id, out var cvr))
                        {
                            // The linetype list follows with the first poll
                            // (PushCurvePreviewUpdates).
                            _curvePreviews[id] = cvr;
                            s["variant"] = "curve";
                            s["name"]    = cvr.NickName;
                            s["preview"] = !((IGH_PreviewObject)cvr).Hidden;
                            s["enabled"] = !cvr.Locked;
                            var (vHex, vLinked) = DescribeCurveColour(cvr);
                            s["colour"]       = vHex;
                            s["colourLinked"] = vLinked;
                            var (vLt, vLtLinked, _) = DescribeCurveLinetype(cvr);
                            s["linetype"]       = vLt;
                            s["linetypeLinked"] = vLtLinked;
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} - no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (kind == "paramViewer")
                    {
                        if (docParamViewers.TryGetValue(id, out var pv))
                        {
                            _paramViewers[id] = pv;
                            s["name"] = pv.NickName;
                            s["tree"] = JsonNode.Parse(JsonSerializer.Serialize(BuildParamViewerTree(pv)));
                        }
                        else if (docPathMappers.TryGetValue(id, out var pmr))
                        {
                            _pathMappers[id] = pmr;
                            EnsureDefaultMapping(pmr);
                            s["name"] = pmr.NickName;
                            s["tree"] = JsonNode.Parse(JsonSerializer.Serialize(BuildPathMapperTree(pmr)));
                            s["mapping"] = JsonNode.Parse(JsonSerializer.Serialize(BuildMappingInfo(pmr)));
                        }
                        else { Log($"RestoreState: dropped {kind} id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                    }
                    else if (docSliders.TryGetValue(id, out var gh))
                    {
                        _sliders[id] = gh;
                        s["value"]          = (double)gh.CurrentValue;
                        s["min"]            = (double)gh.Slider.Minimum;
                        s["max"]            = (double)gh.Slider.Maximum;
                        s["decimalPlaces"]  = EffectiveDecimalPlaces(gh.Slider);
                        s["name"]           = gh.ImpliedNickName;
                    }
                    else { Log($"RestoreState: dropped slider id={id} — no matching live object in doc.Objects."); arr.RemoveAt(i); }
                }
            }

            void ProcessTab(JsonObject tab)
            {
                ProcessItems(tab["sliders"]!.AsArray());
                ProcessGroups(tab["groups"]!.AsArray());
            }
            // Groups nest (group.groups) — walk every level, or a nested group's
            // controls never get re-bound to their live GH objects.
            void ProcessGroups(JsonArray groups)
            {
                foreach (var g in groups)
                {
                    var go = g!.AsObject();
                    ProcessItems(go["sliders"]!.AsArray());
                    if (go["groups"] is JsonArray sub) ProcessGroups(sub);
                }
            }

            void ProcessNode(JsonObject node)
            {
                var type = node["type"]?.GetValue<string>();
                if (type == "leaf")
                {
                    foreach (var t in node["tabs"]!.AsArray())
                        ProcessTab(t!.AsObject());
                }
                else if (type == "split")
                {
                    ProcessNode(node["a"]!.AsObject());
                    ProcessNode(node["b"]!.AsObject());
                }
                else // legacy flat format: node IS the state object with "tabs" array
                {
                    if (node["tabs"] is JsonArray legacyTabs)
                        foreach (var t in legacyTabs)
                            ProcessTab(t!.AsObject());
                }
            }

            // Current format: state has "workspaces" (each with its own "layout" tree).
            // Older formats fall back gracefully: single "layout" key, or (oldest) the
            // state itself being the flat legacy tree with a "tabs" key.
            if (state["workspaces"] is JsonArray workspacesArr)
            {
                foreach (var w in workspacesArr)
                    if (w!.AsObject()["layout"] is JsonObject wLayout)
                        ProcessNode(wLayout);
            }
            else if (state["layout"] is JsonObject layoutNode)
                ProcessNode(layoutNode);
            else
                ProcessNode(state);

            // Old (pre-sizeA) split nodes only have a fractional "ratio" — converting
            // that to pixels needs the window size it was measured against. By this
            // point EnsureVisible() has already applied the saved win_w/win_h (clamped)
            // to the actual window, so the live size IS that reference size.
            state["winW"] = Width;
            state["winH"] = Height;

            // The size this geometry cycle was actually requested at, before
            // ApplyGeometry's screen-fit clamp (if any) shrank it — lets the
            // JS side tell "reopened on a smaller screen" apart from "reopened
            // at the same size" and rescale pane sizeA only when it actually
            // needs to. See ApplyGeometry's own comment.
            if (_lastRequestedWindowSize is Size requested)
            {
                state["savedWinW"] = requested.Width;
                state["savedWinH"] = requested.Height;
            }

            ApplyPreviewPins(state, doc);

            state["type"] = "restore_state";
            PostToJs(state.ToJsonString());
            var savedAt = state["savedAt"]?.GetValue<string>();
            Log($"State restored{(savedAt != null ? $" (file saved {savedAt})" : " (no save timestamp — older file)")}: {_sliders.Count} slider(s), {_toggles.Count} toggle(s), {_buttons.Count} button(s), {_valueLists.Count} value list(s), {_panels.Count} panel(s), {_itemPickers.Count} item picker(s), {_humanValueLists.Count} item selector(s), {_colourPickers.Count} colour picker(s), {_pancakeTrueOnlyButtons.Count} true-only button(s).");
        }
        catch (Exception ex) { Log($"RestoreState error: {ex.Message}"); }
    }

    // ── preview pin resolution ───────────────────────────────────────────────
    // Blender collection/object visibility model (per user request): each
    // geometryParam item has its own "previewPinned" opt-in (drawn regardless
    // of GH's own PreviewFilter/PreviewMode/PreviewBoundary — see
    // PreviewPinConduit), and each group has a "previewShow" gate over its
    // (possibly nested) items — group gate closed → nothing under it draws
    // regardless of item flags; gate open (the default — missing/undefined
    // counts as open, so groups saved before this feature existed aren't
    // silently hidden) → items decide for themselves. Called from both
    // RestoreState (doc load/switch) and the "state_snapshot" IPC case (every
    // structural UI change), so a toggle click takes effect immediately
    // instead of waiting for the next doc switch.
    private static void ApplyPreviewPins(JsonObject state, Grasshopper.Kernel.GH_Document doc)
    {
        var pinnedIds = new HashSet<string>();

        void CollectPinnedItems(JsonArray? sliders)
        {
            if (sliders == null) return;
            foreach (var s in sliders)
            {
                var so = s!.AsObject();
                // "id" is the widget's own UUID; the GH object's guid lives in
                // "sourceId" (absent on widgets that predate the id/sourceId split).
                if (so["previewPinned"]?.GetValue<bool>() ?? false)
                    pinnedIds.Add((so["sourceId"] ?? so["id"])!.GetValue<string>());
            }
        }
        void CollectFromGroup(JsonObject group, bool ancestorsVisible)
        {
            bool visible = ancestorsVisible && (group["previewShow"]?.GetValue<bool>() ?? true);
            if (visible) CollectPinnedItems(group["sliders"] as JsonArray);
            if (group["groups"] is JsonArray subgroups)
                foreach (var g in subgroups)
                    CollectFromGroup(g!.AsObject(), visible);
        }
        void CollectFromTab(JsonObject tab)
        {
            // Top-level (ungrouped) items have no gate above them.
            CollectPinnedItems(tab["sliders"] as JsonArray);
            if (tab["groups"] is JsonArray groups)
                foreach (var g in groups)
                    CollectFromGroup(g!.AsObject(), true);
        }
        void CollectFromNode(JsonObject node)
        {
            var type = node["type"]?.GetValue<string>();
            if (type == "leaf")
            {
                foreach (var t in node["tabs"]!.AsArray()) CollectFromTab(t!.AsObject());
            }
            else if (type == "split")
            {
                CollectFromNode(node["a"]!.AsObject());
                CollectFromNode(node["b"]!.AsObject());
            }
            else if (node["tabs"] is JsonArray legacyTabs)
            {
                foreach (var t in legacyTabs) CollectFromTab(t!.AsObject());
            }
        }

        if (state["workspaces"] is JsonArray workspacesArr)
        {
            foreach (var w in workspacesArr)
                if (w!.AsObject()["layout"] is JsonObject wLayout) CollectFromNode(wLayout);
        }
        else if (state["layout"] is JsonObject layoutNode) CollectFromNode(layoutNode);
        else CollectFromNode(state);

        if (pinnedIds.Count == 0)
        {
            PreviewPinConduit.ClearPins(doc);
            Rhino.RhinoDoc.ActiveDoc?.Views.Redraw();
            return;
        }

        var docObjectsById = doc.Objects
            .OfType<Grasshopper.Kernel.IGH_DocumentObject>()
            .ToDictionary(o => o.InstanceGuid.ToString(), o => o);

        var pinnedObjects = pinnedIds
            .Select(id => docObjectsById.TryGetValue(id, out var o) ? o : null)
            .OfType<Grasshopper.Kernel.IGH_PreviewObject>()
            .Where(o => o.IsPreviewCapable)
            .ToList();

        PreviewPinConduit.SetPins(doc, pinnedObjects);
        // The conduit's own state changing isn't something Rhino watches for —
        // it only repaints on camera moves/other invalidation, which is why a
        // toggle click didn't visibly do anything until the next pan. Forcing
        // a redraw here closes that gap.
        Rhino.RhinoDoc.ActiveDoc?.Views.Redraw();
    }

    // ── embedded resource helper ─────────────────────────────────────────────

    private static string? _webRoot;

    private static string GetOrExtractWebRoot()
    {
        if (_webRoot != null && Directory.Exists(_webRoot)) return _webRoot;

        string tmp = Path.Combine(Path.GetTempPath(), "SlateUI");
        Directory.CreateDirectory(tmp);

        var asm = Assembly.GetExecutingAssembly();
        foreach (var name in asm.GetManifestResourceNames())
        {
            if (!name.Contains("Resources")) continue;

            // Convert resource name back to relative path
            // e.g. "Slate.Resources.assets.index-abc.js" → "assets/index-abc.js"
            string rel = name
                .Replace("Slate.Resources.", "")
                .Replace('.', Path.DirectorySeparatorChar);

            // Restore extension (last segment after last original dot)
            // Vite output: index.html, assets/index-Abc123.js etc.
            // ResourceName dots replace slashes, so we re-split on known extensions
            rel = FixResourcePath(name);

            string dest = Path.Combine(tmp, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

            using var stream = asm.GetManifestResourceStream(name)!;
            using var file   = File.Create(dest);
            stream.CopyTo(file);
        }

        _webRoot = tmp;
        return tmp;
    }

    private static string FixResourcePath(string resourceName)
    {
        // Strip "Slate.Resources." prefix
        // (Substring, not the [x..] range operator — System.Range isn't in net48's mscorlib)
        string rel = resourceName.Substring("Slate.Resources.".Length);

        // Known web extensions — find the last occurrence to reconstruct the path
        string[] exts = { ".html", ".js", ".css", ".svg", ".png", ".ico", ".json" };
        foreach (var ext in exts)
        {
            string extKey = ext.TrimStart('.');
            int idx = rel.LastIndexOf('.' + extKey);
            if (idx < 0) continue;

            string withoutExt = rel.Substring(0, idx).Replace('.', Path.DirectorySeparatorChar);
            return withoutExt + ext;
        }

        return rel.Replace('.', Path.DirectorySeparatorChar);
    }
}
