using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MagicTray;

internal enum WindowsHistoryStatus
{
    Success = 0,
    AccessDenied = 1,
    Disabled = 2,
    Unavailable = 3
}

internal sealed class WindowsClipboardEntry
{
    public string Id { get; init; } = "";
    public DateTimeOffset Timestamp { get; init; }
    public bool IsImage { get; init; }
    public string? Text { get; init; }
    public byte[]? ImageBytes { get; init; }
    public int ImageWidth { get; init; }
    public int ImageHeight { get; init; }
}

/// <summary>
/// Прямой мост к системной истории буфера обмена Windows 10/11 (WinRT DataTransfer.Clipboard)
/// через combase.dll без сторонних NuGet-пакетов и без фонового перехвата Ctrl+C.
/// Менеджеры паролей и защита истории полностью обеспечиваются самой Windows.
/// </summary>
internal static unsafe class WindowsClipboardHistoryBridge
{
    private const long MaxImageStreamBytes = 8 * 1024 * 1024;
    private const string ClipboardRuntimeClass = "Windows.ApplicationModel.DataTransfer.Clipboard";
    private const string BufferRuntimeClass = "Windows.Storage.Streams.Buffer";

    private static readonly Guid IidIClipboardStatics2 = new("d2ac1b6a-d29f-554b-b303-f0452345fe02");
    private static readonly Guid IidIClipboardHistoryItemsResult = new("e6dfdee6-0ee2-52e3-852b-f295db65939a");
    private static readonly Guid IidIClipboardHistoryItem = new("0173bd8a-afff-5c50-ab92-3d19f481ec58");
    private static readonly Guid IidIDataPackageView = new("7b840471-5900-4d85-a90b-10cb85fe3552");
    private static readonly Guid IidIRandomAccessStreamReference = new("33ee3134-1dd6-4e3a-8067-d1c162e8642b");
    private static readonly Guid IidIRandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidIInputStream = new("905a0fe2-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidIBufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
    private static readonly Guid IidIBuffer = new("905a0fe0-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidIBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidIAsyncInfo = new("00000036-0000-0000-c000-000000000046");

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll")]
    private static extern void RoUninitialize();

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string? sourceString, uint length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    internal static string FormatPreviewText(string? raw, int maxLines = 3, int maxChars = 160)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        var normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var lines = normalized.Split('\n');
        var kept = new List<string>(Math.Min(maxLines, lines.Length));
        foreach (var line in lines)
        {
            string trimmed = line.TrimEnd();
            if (trimmed.Length == 0 && kept.Count == 0)
                continue;
            kept.Add(trimmed);
            if (kept.Count >= maxLines)
                break;
        }

        string joined = string.Join(Environment.NewLine, kept);
        if (joined.Length > maxChars)
            joined = joined[..maxChars].TrimEnd() + "…";
        else if (lines.Length > maxLines)
            joined += "…";
        return joined;
    }

    internal static bool IsTextTruncated(string? raw, int maxLines = 5, int maxChars = 340)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var lines = normalized.Split('\n');
        var kept = new List<string>(Math.Min(maxLines, lines.Length));
        foreach (var line in lines)
        {
            string trimmed = line.TrimEnd();
            if (trimmed.Length == 0 && kept.Count == 0)
                continue;
            kept.Add(trimmed);
            if (kept.Count >= maxLines)
                break;
        }

        if (lines.Length > maxLines)
            return true;

        string joined = string.Join(Environment.NewLine, kept);
        return joined.Length > maxChars;
    }

    internal static bool IsHistoryEnabled()
    {
        try
        {
            return RunOnSta(() =>
            {
                using var ro = EnsureRoInit();
                IntPtr statics = GetStaticsFactory();
                if (statics == IntPtr.Zero)
                    return IsRegistryHistoryEnabled();
                try
                {
                    var fn = (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)Vtbl(statics)[10];
                    byte enabled = 0;
                    int hr = fn(statics, &enabled);
                    return hr == 0 ? enabled != 0 : IsRegistryHistoryEnabled();
                }
                finally
                {
                    ReleaseCom(statics);
                }
            });
        }
        catch
        {
            return IsRegistryHistoryEnabled();
        }
    }

    internal static bool TryEnableHistoryInRegistry()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Clipboard", writable: true);
            key?.SetValue("EnableClipboardHistory", 1, RegistryValueKind.DWord);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static (WindowsHistoryStatus Status, List<WindowsClipboardEntry> Items) ReadHistory(int maxItems = 25)
    {
        try
        {
            return RunOnSta(() => ReadHistorySta(maxItems));
        }
        catch (Exception ex)
        {
            AppLog.Error("WindowsClipboardHistoryBridge.ReadHistory failed", ex);
            return (WindowsHistoryStatus.Unavailable, []);
        }
    }

    private static (WindowsHistoryStatus Status, List<WindowsClipboardEntry> Items) ReadHistorySta(int maxItems)
    {
        var items = new List<WindowsClipboardEntry>();
        try
        {
            using var ro = EnsureRoInit();
            IntPtr statics = GetStaticsFactory();
            if (statics == IntPtr.Zero)
                return (WindowsHistoryStatus.Unavailable, items);

            try
            {
                var getHistFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(statics)[6];
                IntPtr asyncOp = IntPtr.Zero;
                int hr = getHistFn(statics, &asyncOp);
                if (hr != 0 || asyncOp == IntPtr.Zero)
                    return (WindowsHistoryStatus.Unavailable, items);

                try
                {
                    if (!TryAwaitAsyncOp(asyncOp, out IntPtr resultObj) || resultObj == IntPtr.Zero)
                        return (WindowsHistoryStatus.Unavailable, items);

                    try
                    {
                        IntPtr resView = QueryInterfacePtr(resultObj, IidIClipboardHistoryItemsResult);
                        if (resView == IntPtr.Zero)
                            return (WindowsHistoryStatus.Unavailable, items);

                        try
                        {
                            // IClipboardHistoryItemsResult: slot 6 = get_Status, slot 7 = get_Items
                            int statusVal = 3;
                            var getStatusFn = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(resView)[6];
                            if (getStatusFn(resView, &statusVal) != 0)
                                return (WindowsHistoryStatus.Unavailable, items);

                            var status = statusVal switch
                            {
                                0 => WindowsHistoryStatus.Success,
                                1 => WindowsHistoryStatus.AccessDenied,
                                2 => WindowsHistoryStatus.Disabled,
                                _ => WindowsHistoryStatus.Unavailable
                            };
                            if (status != WindowsHistoryStatus.Success)
                                return (status, items);

                            IntPtr listPtr = IntPtr.Zero;
                            var getItemsFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(resView)[7];
                            if (getItemsFn(resView, &listPtr) != 0 || listPtr == IntPtr.Zero)
                                return (WindowsHistoryStatus.Success, items);

                            try
                            {
                                // IVectorView<ClipboardHistoryItem>: slot 6 = GetAt(uint, T*), slot 7 = get_Size(uint*)
                                uint count = 0;
                                var getSizeFn = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(listPtr)[7];
                                if (getSizeFn(listPtr, &count) != 0)
                                    return (WindowsHistoryStatus.Success, items);

                                uint limit = (uint)Math.Min(count, (uint)Math.Max(1, maxItems));
                                var getAtFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(listPtr)[6];

                                for (uint i = 0; i < limit; i++)
                                {
                                    IntPtr rawItem = IntPtr.Zero;
                                    if (getAtFn(listPtr, i, &rawItem) != 0 || rawItem == IntPtr.Zero)
                                        continue;

                                    try
                                    {
                                        try
                                        {
                                            if (ReadSingleItem(rawItem) is { } parsed)
                                                items.Add(parsed);
                                        }
                                        catch (Exception itemEx)
                                        {
                                            AppLog.Error("WindowsClipboardHistoryBridge.ReadSingleItem skipped item", itemEx);
                                        }
                                    }
                                    finally
                                    {
                                        ReleaseCom(rawItem);
                                    }
                                }
                            }
                            finally
                            {
                                ReleaseCom(listPtr);
                            }

                            return (WindowsHistoryStatus.Success, items);
                        }
                        finally
                        {
                            ReleaseCom(resView);
                        }
                    }
                    finally
                    {
                        ReleaseCom(resultObj);
                    }
                }
                finally
                {
                    ReleaseCom(asyncOp);
                }
            }
            finally
            {
                ReleaseCom(statics);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("WindowsClipboardHistoryBridge.ReadHistory failed", ex);
            return (WindowsHistoryStatus.Unavailable, items);
        }
    }

    internal static bool TryRestoreItem(string itemId)
    {
        if (string.IsNullOrEmpty(itemId))
            return false;

        try
        {
            return RunOnSta(() =>
            {
                using var ro = EnsureRoInit();
                return WithHistoryItem(itemId, (statics, itemPtr) =>
                {
                    // IClipboardStatics2 slot 9 = SetHistoryItemAsContent(item, out status)
                    var setFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int*, int>)Vtbl(statics)[9];
                    int resStatus = -1;
                    return setFn(statics, itemPtr, &resStatus) == 0 && resStatus == 0;
                });
            });
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryDeleteItem(string itemId)
    {
        if (string.IsNullOrEmpty(itemId))
            return false;

        try
        {
            return RunOnSta(() =>
            {
                using var ro = EnsureRoInit();
                return WithHistoryItem(itemId, (statics, itemPtr) =>
                {
                    // IClipboardStatics2 slot 8 = DeleteItemFromHistory(item, out bool)
                    var delFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, byte*, int>)Vtbl(statics)[8];
                    byte ok = 0;
                    return delFn(statics, itemPtr, &ok) == 0 && ok != 0;
                });
            });
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryClearHistory()
    {
        try
        {
            return RunOnSta(() =>
            {
                using var ro = EnsureRoInit();
                IntPtr statics = GetStaticsFactory();
                if (statics == IntPtr.Zero)
                    return false;
                try
                {
                    // IClipboardStatics2 slot 7 = ClearHistory(out bool)
                    var clearFn = (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)Vtbl(statics)[7];
                    byte ok = 0;
                    return clearFn(statics, &ok) == 0 && ok != 0;
                }
                finally
                {
                    ReleaseCom(statics);
                }
            });
        }
        catch
        {
            return false;
        }
    }

    private static bool WithHistoryItem(string targetId, Func<IntPtr, IntPtr, bool> action)
    {
        IntPtr statics = GetStaticsFactory();
        if (statics == IntPtr.Zero)
            return false;
        try
        {
            var getHistFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(statics)[6];
            IntPtr asyncOp = IntPtr.Zero;
            if (getHistFn(statics, &asyncOp) != 0 || asyncOp == IntPtr.Zero)
                return false;

            try
            {
                if (!TryAwaitAsyncOp(asyncOp, out IntPtr resultObj) || resultObj == IntPtr.Zero)
                    return false;
                try
                {
                    IntPtr resView = QueryInterfacePtr(resultObj, IidIClipboardHistoryItemsResult);
                    if (resView == IntPtr.Zero)
                        return false;
                    try
                    {
                        IntPtr listPtr = IntPtr.Zero;
                        var getItemsFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(resView)[7];
                        if (getItemsFn(resView, &listPtr) != 0 || listPtr == IntPtr.Zero)
                            return false;
                        try
                        {
                            uint count = 0;
                            var getSizeFn = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(listPtr)[7];
                            if (getSizeFn(listPtr, &count) != 0)
                                return false;

                            var getAtFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(listPtr)[6];
                            for (uint i = 0; i < count; i++)
                            {
                                IntPtr rawItem = IntPtr.Zero;
                                if (getAtFn(listPtr, i, &rawItem) != 0 || rawItem == IntPtr.Zero)
                                    continue;
                                try
                                {
                                    IntPtr itemView = QueryInterfacePtr(rawItem, IidIClipboardHistoryItem);
                                    if (itemView == IntPtr.Zero)
                                        continue;
                                    try
                                    {
                                        string id = ReadItemId(itemView);
                                        if (string.Equals(id, targetId, StringComparison.Ordinal))
                                            return action(statics, itemView);
                                    }
                                    finally
                                    {
                                        ReleaseCom(itemView);
                                    }
                                }
                                finally
                                {
                                    ReleaseCom(rawItem);
                                }
                            }
                            return false;
                        }
                        finally
                        {
                            ReleaseCom(listPtr);
                        }
                    }
                    finally
                    {
                        ReleaseCom(resView);
                    }
                }
                finally
                {
                    ReleaseCom(resultObj);
                }
            }
            finally
            {
                ReleaseCom(asyncOp);
            }
        }
        finally
        {
            ReleaseCom(statics);
        }
    }

    private static WindowsClipboardEntry? ReadSingleItem(IntPtr rawItem)
    {
        IntPtr itemView = QueryInterfacePtr(rawItem, IidIClipboardHistoryItem);
        if (itemView == IntPtr.Zero)
            return null;

        try
        {
            // IClipboardHistoryItem: 6 get_Id, 7 get_Timestamp, 8 get_Content
            string id = ReadItemId(itemView);

            long universalTime = 0; // WinRT DateTime = 100-ns ticks since 1601-01-01 UTC (FILETIME)
            var getTsFn = (delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Vtbl(itemView)[7];
            DateTimeOffset ts = getTsFn(itemView, &universalTime) == 0 && universalTime > 0
                ? DateTimeOffset.FromFileTime(universalTime).ToLocalTime()
                : DateTimeOffset.Now;

            IntPtr pkgRaw = IntPtr.Zero;
            var getContentFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(itemView)[8];
            if (getContentFn(itemView, &pkgRaw) != 0 || pkgRaw == IntPtr.Zero)
                return null;

            try
            {
                IntPtr pkg = QueryInterfacePtr(pkgRaw, IidIDataPackageView);
                if (pkg == IntPtr.Zero)
                    return null;
                try
                {
                    if (ContainsFormat(pkg, "Text"))
                    {
                        // IDataPackageView: slot 12 = GetTextAsync()
                        var getTextFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(pkg)[12];
                        IntPtr textOp = IntPtr.Zero;
                        if (getTextFn(pkg, &textOp) == 0 && textOp != IntPtr.Zero)
                        {
                            try
                            {
                                if (TryAwaitAsyncHString(textOp, out string? txt) && !string.IsNullOrWhiteSpace(txt))
                                {
                                    return new WindowsClipboardEntry
                                    {
                                        Id = id,
                                        Timestamp = ts,
                                        IsImage = false,
                                        Text = txt
                                    };
                                }
                            }
                            finally
                            {
                                ReleaseCom(textOp);
                            }
                        }
                    }

                    if (ContainsFormat(pkg, "Bitmap"))
                    {
                        // IDataPackageView: slot 18 = GetBitmapAsync()
                        var getBmpFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(pkg)[18];
                        IntPtr bmpOp = IntPtr.Zero;
                        if (getBmpFn(pkg, &bmpOp) == 0 && bmpOp != IntPtr.Zero)
                        {
                            try
                            {
                                if (TryAwaitAsyncOp(bmpOp, out IntPtr streamRefRaw) && streamRefRaw != IntPtr.Zero)
                                {
                                    try
                                    {
                                        var bytes = ReadStreamReferenceBytes(streamRefRaw);
                                        if (bytes is { Length: > 0 })
                                        {
                                            int w = 0, h = 0;
                                            try
                                            {
                                                using var ms = new MemoryStream(bytes);
                                                using var img = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: false);
                                                w = img.Width;
                                                h = img.Height;
                                            }
                                            catch { }

                                            return new WindowsClipboardEntry
                                            {
                                                Id = id,
                                                Timestamp = ts,
                                                IsImage = true,
                                                ImageBytes = bytes,
                                                ImageWidth = w,
                                                ImageHeight = h
                                            };
                                        }
                                    }
                                    finally
                                    {
                                        ReleaseCom(streamRefRaw);
                                    }
                                }
                            }
                            finally
                            {
                                ReleaseCom(bmpOp);
                            }
                        }
                    }
                }
                finally
                {
                    ReleaseCom(pkg);
                }
            }
            finally
            {
                ReleaseCom(pkgRaw);
            }

            return null;
        }
        finally
        {
            ReleaseCom(itemView);
        }
    }

    private static string ReadItemId(IntPtr itemView)
    {
        IntPtr hstr = IntPtr.Zero;
        var getIdFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(itemView)[6];
        if (getIdFn(itemView, &hstr) != 0 || hstr == IntPtr.Zero)
            return "";
        try
        {
            return HStringToString(hstr) ?? "";
        }
        finally
        {
            _ = WindowsDeleteString(hstr);
        }
    }

    private static bool ContainsFormat(IntPtr pkg, string formatId)
    {
        if (WindowsCreateString(formatId, (uint)formatId.Length, out IntPtr hfmt) != 0)
            return false;
        try
        {
            // IDataPackageView: slot 10 = Contains(HSTRING formatId, out bool)
            var containsFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, byte*, int>)Vtbl(pkg)[10];
            byte has = 0;
            return containsFn(pkg, hfmt, &has) == 0 && has != 0;
        }
        finally
        {
            _ = WindowsDeleteString(hfmt);
        }
    }

    private static byte[]? ReadStreamReferenceBytes(IntPtr streamRefRaw)
    {
        IntPtr streamRef = QueryInterfacePtr(streamRefRaw, IidIRandomAccessStreamReference);
        if (streamRef == IntPtr.Zero)
            return null;
        try
        {
            // IRandomAccessStreamReference: slot 6 = OpenReadAsync()
            var openFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(streamRef)[6];
            IntPtr openOp = IntPtr.Zero;
            if (openFn(streamRef, &openOp) != 0 || openOp == IntPtr.Zero)
                return null;
            try
            {
                if (!TryAwaitAsyncOp(openOp, out IntPtr streamRaw) || streamRaw == IntPtr.Zero)
                    return null;
                try
                {
                    IntPtr ras = QueryInterfacePtr(streamRaw, IidIRandomAccessStream);
                    IntPtr inp = QueryInterfacePtr(streamRaw, IidIInputStream);
                    if (ras == IntPtr.Zero || inp == IntPtr.Zero)
                    {
                        ReleaseCom(ras);
                        ReleaseCom(inp);
                        return null;
                    }
                    try
                    {
                        // IRandomAccessStream: slot 6 = get_Size(out ulong)
                        ulong size = 0;
                        var getSizeFn = (delegate* unmanaged[Stdcall]<IntPtr, ulong*, int>)Vtbl(ras)[6];
                        if (getSizeFn(ras, &size) != 0 || size == 0 || size > (ulong)MaxImageStreamBytes)
                            return null;

                        uint capacity = (uint)size;
                        IntPtr buf = CreateWinRtBuffer(capacity);
                        if (buf == IntPtr.Zero)
                            return null;
                        try
                        {
                            // IInputStream: slot 6 = ReadAsync(IBuffer buffer, uint32 count, InputStreamOptions options, out IAsyncOperationWithProgress)
                            var readFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, IntPtr*, int>)Vtbl(inp)[6];
                            IntPtr readOp = IntPtr.Zero;
                            if (readFn(inp, buf, capacity, 0, &readOp) != 0 || readOp == IntPtr.Zero)
                                return null;
                            try
                            {
                                if (!TryAwaitAsyncOpWithProgress(readOp, out IntPtr outBufRaw) || outBufRaw == IntPtr.Zero)
                                    return null;
                                try
                                {
                                    return CopyWinRtBufferBytes(outBufRaw);
                                }
                                finally
                                {
                                    ReleaseCom(outBufRaw);
                                }
                            }
                            finally
                            {
                                ReleaseCom(readOp);
                            }
                        }
                        finally
                        {
                            ReleaseCom(buf);
                        }
                    }
                    finally
                    {
                        ReleaseCom(ras);
                        ReleaseCom(inp);
                    }
                }
                finally
                {
                    ReleaseCom(streamRaw);
                }
            }
            finally
            {
                ReleaseCom(openOp);
            }
        }
        finally
        {
            ReleaseCom(streamRef);
        }
    }

    private static IntPtr CreateWinRtBuffer(uint capacity)
    {
        if (WindowsCreateString(BufferRuntimeClass, (uint)BufferRuntimeClass.Length, out IntPtr hCls) != 0)
            return IntPtr.Zero;
        try
        {
            Guid iidFactory = IidIBufferFactory;
            if (RoGetActivationFactory(hCls, ref iidFactory, out IntPtr factory) != 0 || factory == IntPtr.Zero)
                return IntPtr.Zero;
            try
            {
                // IBufferFactory: slot 6 = Create(uint32 capacity, out IBuffer)
                var createFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(factory)[6];
                IntPtr buf = IntPtr.Zero;
                return createFn(factory, capacity, &buf) == 0 ? buf : IntPtr.Zero;
            }
            finally
            {
                ReleaseCom(factory);
            }
        }
        finally
        {
            _ = WindowsDeleteString(hCls);
        }
    }

    private static byte[]? CopyWinRtBufferBytes(IntPtr bufRaw)
    {
        IntPtr ibuf = QueryInterfacePtr(bufRaw, IidIBuffer);
        IntPtr byteAccess = QueryInterfacePtr(bufRaw, IidIBufferByteAccess);
        if (ibuf == IntPtr.Zero || byteAccess == IntPtr.Zero)
        {
            ReleaseCom(ibuf);
            ReleaseCom(byteAccess);
            return null;
        }
        try
        {
            // IBuffer: slot 7 = get_Length(out uint)
            uint len = 0;
            var getLenFn = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(ibuf)[7];
            if (getLenFn(ibuf, &len) != 0 || len == 0 || len > MaxImageStreamBytes)
                return null;

            // IBufferByteAccess (inherits IUnknown): slot 3 = Buffer(out byte*)
            IntPtr dataPtr = IntPtr.Zero;
            var bufPtrFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(byteAccess)[3];
            if (bufPtrFn(byteAccess, &dataPtr) != 0 || dataPtr == IntPtr.Zero)
                return null;

            byte[] result = new byte[len];
            Marshal.Copy(dataPtr, result, 0, (int)len);
            return result;
        }
        finally
        {
            ReleaseCom(ibuf);
            ReleaseCom(byteAccess);
        }
    }

    private static bool TryAwaitAsyncOp(IntPtr asyncOp, out IntPtr resultObj)
    {
        resultObj = IntPtr.Zero;
        if (!WaitForAsyncInfo(asyncOp))
            return false;

        // IAsyncOperation<T>: slot 8 = GetResults(out T)
        var getResFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(asyncOp)[8];
        IntPtr tmp = IntPtr.Zero;
        int hr = getResFn(asyncOp, &tmp);
        if (hr != 0)
            return false;
        resultObj = tmp;
        return true;
    }

    private static bool TryAwaitAsyncOpWithProgress(IntPtr asyncOp, out IntPtr resultObj)
    {
        resultObj = IntPtr.Zero;
        if (!WaitForAsyncInfo(asyncOp))
            return false;

        // IAsyncOperationWithProgress<T, P>: 0..2 IUnknown, 3..5 IInspectable,
        // 6 put_Progress, 7 get_Progress, 8 put_Completed, 9 get_Completed, 10 GetResults(out T)
        var getResFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(asyncOp)[10];
        IntPtr tmp = IntPtr.Zero;
        int hr = getResFn(asyncOp, &tmp);
        if (hr != 0)
            return false;
        resultObj = tmp;
        return true;
    }

    private static bool TryAwaitAsyncHString(IntPtr asyncOp, out string? resultText)
    {
        resultText = null;
        if (!WaitForAsyncInfo(asyncOp))
            return false;

        var getResFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(asyncOp)[8];
        IntPtr hstr = IntPtr.Zero;
        int hr = getResFn(asyncOp, &hstr);
        if (hr != 0 || hstr == IntPtr.Zero)
            return false;
        try
        {
            resultText = HStringToString(hstr);
            return resultText is not null;
        }
        finally
        {
            _ = WindowsDeleteString(hstr);
        }
    }

    private static bool WaitForAsyncInfo(IntPtr asyncObj)
    {
        IntPtr asyncInfo = QueryInterfacePtr(asyncObj, IidIAsyncInfo);
        if (asyncInfo == IntPtr.Zero)
            return false;
        try
        {
            // IAsyncInfo: slot 7 = get_Status(out AsyncStatus) (0=Started, 1=Completed, 2=Canceled, 3=Error)
            var getStatusFn = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(asyncInfo)[7];
            long deadline = Environment.TickCount64 + 2_500;
            while (Environment.TickCount64 < deadline)
            {
                int status = 0;
                if (getStatusFn(asyncInfo, &status) != 0)
                    return false;
                if (status == 1) // Completed
                    return true;
                if (status is 2 or 3) // Canceled or Error
                    return false;
                Thread.Sleep(5);
            }
            return false;
        }
        finally
        {
            ReleaseCom(asyncInfo);
        }
    }

    private static IntPtr GetStaticsFactory()
    {
        if (WindowsCreateString(ClipboardRuntimeClass, (uint)ClipboardRuntimeClass.Length, out IntPtr hCls) != 0)
            return IntPtr.Zero;
        try
        {
            Guid iid = IidIClipboardStatics2;
            int hr = RoGetActivationFactory(hCls, ref iid, out IntPtr factory);
            return hr == 0 ? factory : IntPtr.Zero;
        }
        finally
        {
            _ = WindowsDeleteString(hCls);
        }
    }

    private static IntPtr QueryInterfacePtr(IntPtr obj, in Guid iid)
    {
        if (obj == IntPtr.Zero)
            return IntPtr.Zero;
        Guid local = iid;
        return Marshal.QueryInterface(obj, in local, out IntPtr ppv) == 0 ? ppv : IntPtr.Zero;
    }

    private static void ReleaseCom(IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
            Marshal.Release(ptr);
    }

    private static void** Vtbl(IntPtr comPtr) => *(void***)comPtr;

    private static string? HStringToString(IntPtr hstr)
    {
        if (hstr == IntPtr.Zero)
            return null;
        IntPtr raw = WindowsGetStringRawBuffer(hstr, out uint len);
        return raw == IntPtr.Zero || len == 0 ? "" : Marshal.PtrToStringUni(raw, (int)len);
    }

    private static bool IsRegistryHistoryEnabled()
    {
        try
        {
            return Convert.ToInt32(Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Clipboard",
                "EnableClipboardHistory",
                0)) != 0;
        }
        catch
        {
            return false;
        }
    }

    private readonly struct RoInitScope(bool shouldUninit) : IDisposable
    {
        public void Dispose()
        {
            if (shouldUninit)
                RoUninitialize();
        }
    }

    private static RoInitScope EnsureRoInit()
    {
        int hr = RoInitialize(0); // RO_INIT_SINGLETHREADED (Windows.ApplicationModel.DataTransfer.Clipboard требует STA)
        if (hr == 0 || hr == 1) // S_OK or S_FALSE
            return new RoInitScope(true);
        // Уже инициализирован (RPC_E_CHANGED_MODE) — используем текущий апартамент.
        return new RoInitScope(false);
    }

    private static T RunOnSta<T>(Func<T> func)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return func();

        T? result = default;
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { captured = ex; }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured is not null)
            throw captured;
        return result!;
    }
}
