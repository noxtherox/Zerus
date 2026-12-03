using System.Runtime.InteropServices;

namespace Zerus.App.Links;

/// <summary>
/// "Open With" for a document (macOS <c>NSWorkspace.urlsForApplications</c>
/// in <c>MacFileHubPane.fileMenu</c>): the apps Windows recommends for the
/// file type (<c>SHAssocEnumHandlers</c>), the default app's name for the
/// "Open in …" button, and the system "Choose another app" dialog. Choosing
/// an app opens the file with it once; nothing is remembered. COM is called
/// through vtable function pointers (AOT-safe, no runtime marshalling).
/// </summary>
internal static unsafe class OpenWith
{
    internal sealed record Handler(string Id, string Name);

    private const int AssocFilterRecommended = 1;

    /// <summary>The recommended apps for the file's extension (none when Windows has none).</summary>
    public static List<Handler> Handlers(string path)
    {
        var result = new List<Handler>();
        var extension = Path.GetExtension(path);
        if (extension.Length == 0) return result;
        Enumerate(extension, handler =>
        {
            if (Text(handler, 3) is { Length: > 0 } id && Text(handler, 4) is { Length: > 0 } name && !result.Exists(item => item.Id == id))
            {
                result.Add(new Handler(id, name));
            }
            return false;
        });
        result.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        return result;
    }

    /// <summary>Opens the file with the handler whose id is <paramref name="id"/>.</summary>
    public static bool Open(string path, string id)
    {
        var opened = false;
        Enumerate(Path.GetExtension(path), handler =>
        {
            if (Text(handler, 3) != id) return false;
            nint data = 0;
            try
            {
                data = DataObject(path);
                if (data == 0) return true;
                // IAssocHandler::Invoke(IDataObject*)
                opened = ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(handler, 8))(handler, data) >= 0;
            }
            finally
            {
                if (data != 0) Marshal.Release(data);
            }
            return true;
        });
        return opened;
    }

    /// <summary>The default app's display name for the file type, if any.</summary>
    public static string? DefaultAppName(string path)
    {
        var extension = Path.GetExtension(path);
        if (extension.Length == 0) return null;
        const int FriendlyAppName = 4;
        var size = 512u;
        var buffer = stackalloc char[(int)size];
        // ASSOCF_INIT_IGNOREUNKNOWN: no "Pick an application" placeholder for types without a default.
        const int IgnoreUnknown = 0x400;
        return AssocQueryStringW(IgnoreUnknown, FriendlyAppName, extension, null, buffer, ref size) == 0 && size > 1
            ? new string(buffer, 0, (int)size - 1)
            : null;
    }

    /// <summary>The system "Open with" chooser for this file (it opens the file once).</summary>
    public static bool ChooseOther(nint owner, string path)
    {
        const int Exec = 0x4, HideRegistration = 0x20;
        fixed (char* file = path)
        {
            var info = new OpenAsInfo { File = file, Class = null, Flags = Exec | HideRegistration };
            return SHOpenWithDialog(owner, &info) >= 0;
        }
    }

    private static void Enumerate(string extension, Func<nint, bool> visit)
    {
        if (SHAssocEnumHandlers(extension, AssocFilterRecommended, out var enumerator) < 0 || enumerator == 0) return;
        try
        {
            // IEnumAssocHandlers::Next(ULONG, IAssocHandler**, ULONG*)
            var next = (delegate* unmanaged[Stdcall]<nint, uint, nint*, uint*, int>)Slot(enumerator, 3);
            for (var count = 0; count < 64; count++)
            {
                nint handler = 0;
                uint fetched = 0;
                if (next(enumerator, 1, &handler, &fetched) != 0 || fetched == 0 || handler == 0) break;
                try
                {
                    if (visit(handler)) break;
                }
                finally
                {
                    Marshal.Release(handler);
                }
            }
        }
        finally
        {
            Marshal.Release(enumerator);
        }
    }

    /// <summary>IAssocHandler::GetName (slot 3) or GetUIName (slot 4).</summary>
    private static string? Text(nint handler, int slot)
    {
        char* value = null;
        if (((delegate* unmanaged[Stdcall]<nint, char**, int>)Slot(handler, slot))(handler, &value) < 0 || value == null) return null;
        try
        {
            return new string(value);
        }
        finally
        {
            Marshal.FreeCoTaskMem((nint)value);
        }
    }

    /// <summary>The file's shell data object (IShellItem::BindToHandler with BHID_DataObject).</summary>
    private static nint DataObject(string path)
    {
        var shellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        if (SHCreateItemFromParsingName(path, 0, &shellItem, out var item) < 0 || item == 0) return 0;
        try
        {
            var bindDataObject = new Guid("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4");
            var dataObject = new Guid("0000010e-0000-0000-c000-000000000046");
            nint data = 0;
            var bind = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, Guid*, nint*, int>)Slot(item, 3);
            return bind(item, 0, &bindDataObject, &dataObject, &data) >= 0 ? data : 0;
        }
        finally
        {
            Marshal.Release(item);
        }
    }

    private static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAsInfo
    {
        public char* File;
        public char* Class;
        public int Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHAssocEnumHandlers(string extension, int filter, out nint enumerator);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, Guid* riid, out nint item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenWithDialog(nint owner, OpenAsInfo* info);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AssocQueryStringW(int flags, int kind, string association, string? extra, char* output, ref uint size);
}
