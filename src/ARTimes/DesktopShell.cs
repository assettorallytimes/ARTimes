using System.Reflection;
using System.Runtime.InteropServices;
using ARTimes.Site;

namespace ARTimes;

/// <summary>
/// Has the desktop's shell (explorer, run without the administrator rights) open a page
/// or a folder, as a double click would: the program it starts gets the player's rights,
/// not ARTimes's. The way: the desktop window among the shell windows, its folder view,
/// whose Shell.Application object runs ShellExecute inside explorer.
/// </summary>
internal static class DesktopShell
{
    private static readonly Guid ShellWindowsClass = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid TopLevelBrowserService = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid ShellBrowserInterface = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid DispatchInterface = new("00020400-0000-0000-C000-000000000046");

    private const int CsidlDesktop = 0;
    private const int SwcDesktop = 8;
    private const int SwfoNeedDispatch = 1;
    private const uint SvgioBackground = 0;
    private const int SwShowNormal = 1;

    /// <summary>False when there is no desktop shell to ask (explorer closed, another
    /// shell) or it refused: the caller falls back to its own way.</summary>
    public static bool TryOpen(string target)
    {
        var objects = new List<object>();
        try
        {
            var windowsType = Type.GetTypeFromCLSID(ShellWindowsClass, throwOnError: true)!;
            var windows = (IShellWindows)Keep(objects, Activator.CreateInstance(windowsType)!);
            object location = CsidlDesktop;
            object root = null!;
            object? desktop = windows.FindWindowSW(ref location, ref root, SwcDesktop, out _, SwfoNeedDispatch);
            if (desktop is null) return false;
            Keep(objects, desktop);

            Guid service = TopLevelBrowserService, browserId = ShellBrowserInterface, dispatchId = DispatchInterface;
            var provider = (IComServiceProvider)desktop;
            var browser = (IShellBrowser)Keep(objects, provider.QueryService(ref service, ref browserId));
            var view = (IShellView)Keep(objects, browser.QueryActiveShellView());
            object folderView = Keep(objects, view.GetItemObject(SvgioBackground, ref dispatchId));

            // Shell.Application (IShellDispatch2) is reached through IDispatch only
            object application = Keep(objects, Late(folderView, "Application", BindingFlags.GetProperty)!);
            Late(application, "ShellExecute", BindingFlags.InvokeMethod, target, "", "", "open", SwShowNormal);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // any refusal of the COM call between an elevated process and the desktop
            // (E_ACCESSDENIED comes as UnauthorizedAccessException, a bad argument as
            // ArgumentException): the caller falls back to explorer
            AppLog.Warn("ui", $"The desktop shell did not open it ({ex.GetType().Name}): falling back");
            return false;
        }
        finally
        {
            foreach (object o in objects)
            {
                if (Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
            }
        }
    }

    private static object Keep(List<object> objects, object o)
    {
        objects.Add(o);
        return o;
    }

    private static object? Late(object target, string name, BindingFlags flags, params object[] args) =>
        target.GetType().InvokeMember(name, flags, binder: null, target, args);

    // Only the methods up to the one called are declared, each in its vtable slot; the
    // ones before it are placeholders, never called.

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        void Count();
        void Item();
        void NewEnum();
        void Register();
        void RegisterPending();
        void Revoke();
        void OnNavigate();
        void OnActivated();

        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object pvarLoc,
                             [MarshalAs(UnmanagedType.Struct)] ref object pvarLocRoot,
                             int swClass, out int phwnd, int swfwOptions);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComServiceProvider
    {
        [return: MarshalAs(UnmanagedType.Interface)]
        object QueryService(ref Guid guidService, ref Guid riid);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow();
        void ContextSensitiveHelp();
        void InsertMenusSB();
        void SetMenuSB();
        void RemoveMenusSB();
        void SetStatusTextSB();
        void EnableModelessSB();
        void TranslateAcceleratorSB();
        void BrowseObject();
        void GetViewStateStream();
        void GetControlWindow();
        void SendControlMsg();

        IShellView QueryActiveShellView();
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void GetWindow();
        void ContextSensitiveHelp();
        void TranslateAccelerator();
        void EnableModeless();
        void UIActivate();
        void Refresh();
        void CreateViewWindow();
        void DestroyViewWindow();
        void GetCurrentInfo();
        void AddPropertySheetPages();
        void SaveViewState();
        void SelectItem();

        [return: MarshalAs(UnmanagedType.Interface)]
        object GetItemObject(uint uItem, ref Guid riid);
    }
}
