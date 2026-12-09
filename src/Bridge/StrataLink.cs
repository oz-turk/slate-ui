using System.Reflection;

namespace Slate.Bridge;

// Optional link to Strata (readable history for Grasshopper definitions), a separate plugin.
// Found by reflection only: Slate has no reference to it, and when it is not installed the
// Strata tab is simply not offered. Contract: static class Strata.GH.Api, const int Version
// (>= 1), static string Status() returning JSON, static void Checkpoint() / Compare().
// Analysis (no git) came later and is looked up member by member: static string Analyse()
// (writes an analysis next to the definition, returns a JSON result), static string Analysis()
// (everything saved for the definition as JSON), static void OpenDrawing() / OpenReport().
// Activity (time worked, solve figures) came after that: static string Activity().
internal static class StrataLink
{
    const int MinVersion = 1;
    static Type? _api;

    static Type? Api
    {
        get
        {
            if (_api != null) return _api;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type? t;
                try { t = asm.GetType("Strata.GH.Api", false); } catch { continue; }
                if (t == null) continue;
                var v = t.GetField("Version", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                if (v is int n && n >= MinVersion) return _api = t;
            }
            return null;
        }
    }

    public static bool Available => Api != null;

    // JSON from Strata, or null when it is not installed / the call failed.
    public static string? Status()
    {
        try { return Api?.GetMethod("Status", Type.EmptyTypes)?.Invoke(null, null) as string; }
        catch { return null; }
    }

    // True when the installed Strata can analyse (older builds have no such member).
    public static bool CanAnalyse => Api?.GetMethod("Analyse", Type.EmptyTypes) != null;

    // Runs an analysis; Strata's JSON result ({ ok, message?, stamp, folder }) or null.
    public static string? Analyse() => Text("Analyse");

    // Everything saved for the active definition ({ folder, schema, index, latest }) or null.
    public static string? Analysis() => Text("Analysis");

    // Time worked on the active definition and its solve figures ({ ok, workMs, sessionMs, ... })
    // or null (older Strata builds have no such member). Cheap: polled once a second by the tab.
    public static string? Activity() => Text("Activity");

    // Strata's panel on the canvas takes Slate's colours (newer Strata): "#rrggbb" surface and text.
    public static void SetTheme(string surface, string text)
    {
        try { Api?.GetMethod("SetTheme", new[] { typeof(string), typeof(string) })?.Invoke(null, new object[] { surface, text }); }
        catch { }
    }

    // Solve limit (newer Strata): recompute the definition, this once without the limit.
    public static void SolveOnce() => Call("SolveOnce");

    // Solve limit of the active definition in seconds, 0 = off (newer Strata).
    public static void SetLimit(int seconds)
    {
        try { Api?.GetMethod("SetLimit", new[] { typeof(int) })?.Invoke(null, new object[] { seconds }); }
        catch { }
    }

    public static void OpenDrawing() => Call("OpenDrawing");
    // The report page of the definition's analyses, in the browser.
    public static void OpenReport() => Call("OpenReport");

    static string? Text(string name)
    {
        try { return Api?.GetMethod(name, Type.EmptyTypes)?.Invoke(null, null) as string; }
        catch { return null; }
    }

    public static void Checkpoint() => Call("Checkpoint");
    public static void Compare()    => Call("Compare");

    static void Call(string name)
    {
        try { Api?.GetMethod(name, Type.EmptyTypes)?.Invoke(null, null); }
        catch (TargetInvocationException ex) { MessageBox.Show(ex.InnerException?.Message ?? ex.Message, "Strata"); }
    }
}
