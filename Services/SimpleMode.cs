using Microsoft.JSInterop;

namespace panialera.Services;

// "Modo simple": a cleaner face of the same app for people who use the system little. It only has
// Productos, Ventas, Clientes and Distribuidor, with fewer columns and buttons; the data and the
// rules are the same. Anyone turns it on or off from the top bar. It is remembered on this PC
// (WebView storage), not per user: whoever logs in on this PC sees it as it was left.
public class SimpleMode
{
    public const string StorageKey = "modoSimple";

    // Where simple mode starts, and where a hidden page sends to.
    public const string Start = "sales";

    // First segment of the pages that exist in simple mode (account and login are always reachable).
    private static readonly string[] Allowed = { "products", "sales", "customers", "distributor", "account", "login" };

    public bool IsOn { get; private set; }

    // Raised when the mode changes, so the menu and the screens redraw.
    public event Action? Changed;

    public async Task LoadAsync(IJSRuntime js)
    {
        try
        {
            var saved = await js.InvokeAsync<string?>("localStorage.getItem", StorageKey);
            Set(saved == "1");
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException or TaskCanceledException)
        {
            // Without storage it just stays as it is (full mode at start).
        }
    }

    public async Task SetAsync(IJSRuntime js, bool on)
    {
        Set(on);
        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", StorageKey, on ? "1" : "0");
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException or TaskCanceledException)
        {
            // Not remembered for next time, but it works for now.
        }
    }

    private void Set(bool on)
    {
        if (IsOn == on)
            return;
        IsOn = on;
        Changed?.Invoke();
    }

    // Whether a page (path relative to the base, as NavigationManager gives it) exists in simple mode.
    public static bool Allows(string relativePath)
    {
        var path = relativePath.Split('?', '#')[0].Trim('/');
        var first = path.Split('/')[0];
        return Allowed.Contains(first, StringComparer.OrdinalIgnoreCase);
    }
}
