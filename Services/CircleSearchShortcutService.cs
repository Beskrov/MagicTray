using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Создаёт отдельный системный ярлык «Обведи и найди (MagicTray)» с собственной иконкой
/// и AppUserModelID через чистые COM-интерфейсы Windows (IShellLinkW + IPropertyStore),
/// чтобы пользователь мог закрепить его на панели задач возле «Пуска» и запускать в 1 клик.
/// </summary>
internal static class CircleSearchShortcutService
{
    private const string AppUserModelId = "MagicTray.CircleToSearch";
    private const string CircleSearchArg = "--circle-search";

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        int GetIDList(out IntPtr ppidl);
        int SetIDList(IntPtr pidl);
        int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        int GetHotkey(out ushort pwHotkey);
        int SetHotkey(ushort wHotkey);
        int GetShowCmd(out int piShowCmd);
        int SetShowCmd(int iShowCmd);
        int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        int Resolve(IntPtr hwnd, uint fFlags);
        int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointerValue;
        [FieldOffset(16)] public IntPtr extra;
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PropertyKey pkey);
        int GetValue(ref PropertyKey key, out PropVariant pv);
        int SetValue(ref PropertyKey key, ref PropVariant pv);
        int Commit();
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    internal static string GetDefaultIconPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MagicTray",
        "CircleSearch.ico");

    internal static string GetDefaultShortcutPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft",
        "Windows",
        "Start Menu",
        "Programs",
        L.T("Обведи и найди (MagicTray).lnk", "Circle to Search (MagicTray).lnk", "画圈搜索 (MagicTray).lnk"));

    internal static void WriteCircleSearchIcon(string icoPath)
    {
        string? dir = Path.GetDirectoryName(icoPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        int[] sizes = [32, 48, 256];
        var frames = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
        {
            using var bmp = RenderIconBitmap(sizes[i]);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            frames[i] = ms.ToArray();
        }

        using var fs = File.Create(icoPath);
        using var bw = new BinaryWriter(fs);

        // Заголовок ICO: Reserved=0, Type=1 (Icon), Count=frames.Length
        bw.Write((ushort)0);
        bw.Write((ushort)1);
        bw.Write((ushort)frames.Length);

        int offset = 6 + frames.Length * 16;
        for (int i = 0; i < frames.Length; i++)
        {
            byte dim = sizes[i] >= 256 ? (byte)0 : (byte)sizes[i];
            bw.Write(dim);                  // bWidth
            bw.Write(dim);                  // bHeight
            bw.Write((byte)0);              // bColorCount
            bw.Write((byte)0);              // bReserved
            bw.Write((ushort)1);            // wPlanes
            bw.Write((ushort)32);           // wBitCount
            bw.Write(frames[i].Length);     // dwBytesInRes
            bw.Write(offset);               // dwImageOffset
            offset += frames[i].Length;
        }

        for (int i = 0; i < frames.Length; i++)
            bw.Write(frames[i]);
    }

    private static Bitmap RenderIconBitmap(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        float s = size;
        float margin = s * 0.06f;
        var bgRect = new RectangleF(margin, margin, s - margin * 2f, s - margin * 2f);
        float radius = s * 0.24f;

        using (var bgPath = CreateRoundedRect(bgRect, radius))
        using (var bgBrush = new LinearGradientBrush(
            bgRect,
            Color.FromArgb(255, 22, 34, 62),
            Color.FromArgb(255, 12, 76, 118),
            LinearGradientMode.ForwardDiagonal))
        using (var borderPen = new Pen(Color.FromArgb(200, 74, 210, 255), Math.Max(1.2f, s * 0.03f)))
        {
            g.FillPath(bgBrush, bgPath);
            g.DrawPath(borderPen, bgPath);
        }

        // Светящаяся дуга лассо вокруг лупы
        var arcRect = new RectangleF(s * 0.19f, s * 0.19f, s * 0.62f, s * 0.62f);
        using (var lassoPen = new Pen(Color.FromArgb(245, 56, 217, 255), Math.Max(2f, s * 0.085f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        })
        {
            g.DrawArc(lassoPen, arcRect, 145f, 245f);
        }

        // Белая лупа по центру
        var lensRect = new RectangleF(s * 0.31f, s * 0.30f, s * 0.28f, s * 0.28f);
        using var lensPen = new Pen(Color.White, Math.Max(2f, s * 0.085f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawEllipse(lensPen, lensRect);
        g.DrawLine(
            lensPen,
            s * 0.55f, s * 0.54f,
            s * 0.72f, s * 0.71f);

        return bmp;
    }

    private static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void CreateShortcutFile(
        string lnkPath,
        string targetExePath,
        string arguments,
        string iconPath,
        string description,
        string appUserModelId = AppUserModelId)
    {
        string? lnkDir = Path.GetDirectoryName(lnkPath);
        if (!string.IsNullOrEmpty(lnkDir))
            Directory.CreateDirectory(lnkDir);

        var shellLink = (IShellLinkW)new ShellLink();
        try
        {
            Marshal.ThrowExceptionForHR(shellLink.SetPath(targetExePath));
            Marshal.ThrowExceptionForHR(shellLink.SetArguments(arguments));
            string? workDir = Path.GetDirectoryName(targetExePath);
            if (!string.IsNullOrEmpty(workDir))
                Marshal.ThrowExceptionForHR(shellLink.SetWorkingDirectory(workDir));
            Marshal.ThrowExceptionForHR(shellLink.SetDescription(description));
            if (!string.IsNullOrWhiteSpace(iconPath))
                Marshal.ThrowExceptionForHR(shellLink.SetIconLocation(iconPath, 0));

            if (shellLink is IPropertyStore propStore && !string.IsNullOrWhiteSpace(appUserModelId))
            {
                var pkey = new PropertyKey
                {
                    fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                    pid = 5 // PKEY_AppUserModel_ID
                };
                var pv = new PropVariant
                {
                    vt = 31, // VT_LPWSTR
                    pointerValue = Marshal.StringToCoTaskMemUni(appUserModelId)
                };
                try
                {
                    Marshal.ThrowExceptionForHR(propStore.SetValue(ref pkey, ref pv));
                    Marshal.ThrowExceptionForHR(propStore.Commit());
                }
                finally
                {
                    _ = PropVariantClear(ref pv);
                }
            }

            var persistFile = (IPersistFile)shellLink;
            persistFile.Save(lnkPath, true);
        }
        finally
        {
            if (Marshal.IsComObject(shellLink))
                _ = Marshal.FinalReleaseComObject(shellLink);
        }
    }

    internal static (string TargetPath, string Arguments) ReadShortcutInfo(string lnkPath)
    {
        var shellLink = (IShellLinkW)new ShellLink();
        try
        {
            var persistFile = (IPersistFile)shellLink;
            persistFile.Load(lnkPath, 0);

            var pathBuf = new StringBuilder(1024);
            var argsBuf = new StringBuilder(1024);
            _ = shellLink.GetPath(pathBuf, pathBuf.Capacity, IntPtr.Zero, 0);
            _ = shellLink.GetArguments(argsBuf, argsBuf.Capacity);
            return (pathBuf.ToString(), argsBuf.ToString());
        }
        finally
        {
            if (Marshal.IsComObject(shellLink))
                _ = Marshal.FinalReleaseComObject(shellLink);
        }
    }

    internal static (bool Ok, string LnkPath, string? Error) CreateStartMenuShortcut(string? exePathOverride = null)
    {
        try
        {
            string exePath = !string.IsNullOrWhiteSpace(exePathOverride)
                ? exePathOverride
                : (Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MagicTray.exe"));

            string icoPath = GetDefaultIconPath();
            string lnkPath = GetDefaultShortcutPath();
            string desc = L.T(
                "Обведи и найди (MagicTray): распознавание текста, перевод и поиск с экрана",
                "Circle to Search (MagicTray): offline OCR, screen translate and search",
                "画圈搜索 (MagicTray)：离线识字、屏幕翻译与搜索");

            WriteCircleSearchIcon(icoPath);
            CreateShortcutFile(lnkPath, exePath, CircleSearchArg, icoPath, desc);
            return (true, lnkPath, null);
        }
        catch (Exception ex)
        {
            AppLog.Error("CircleSearchShortcutService.CreateStartMenuShortcut failed", ex);
            return (false, "", ex.Message);
        }
    }

    internal static void CreateAndRevealShortcut(Action<string>? notify = null)
    {
        var (ok, lnkPath, err) = CreateStartMenuShortcut();
        if (!ok)
        {
            MessageBox.Show(
                L.T($"Не удалось создать ярлык: {err}", $"Failed to create shortcut: {err}", $"创建快捷方式失败：{err}"),
                "MagicTray",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{lnkPath}\"")
            {
                UseShellExecute = true
            });
        }
        catch
        {
        }

        notify?.Invoke(L.T(
            "Ярлык создан! Перетащите его на панель задач или нажмите ПКМ → «Закрепить на панели задач».",
            "Shortcut created! Drag it to the taskbar or right-click → Pin to taskbar.",
            "快捷方式已创建！拖到任务栏或右键选择“固定到任务栏”。"));

        MessageBox.Show(
            L.T(
                "Ярлык «Обведи и найди (MagicTray)» создан и открыт в Проводнике (и добавлен в меню «Пуск»).\n\n" +
                "Чтобы быстро запускать его мышью внизу возле кнопки «Пуск»:\n" +
                "• перетащите ярлык мышью на нижнюю панель задач,\n" +
                "• или нажмите ПКМ по ярлыку (при необходимости «Показать дополнительные параметры») → «Закрепить на панели задач».",
                "Shortcut \"Circle to Search (MagicTray)\" has been created and selected in Explorer (and added to Start Menu).\n\n" +
                "To pin it next to Start on the taskbar:\n" +
                "• drag the shortcut onto the taskbar,\n" +
                "• or right-click it → \"Pin to taskbar\".",
                "已创建“画圈搜索 (MagicTray)”快捷方式并在资源管理器中选中（同时已加入开始菜单）。\n\n" +
                "固定到任务栏的方法：\n" +
                "• 将该快捷方式直接拖到任务栏上，\n" +
                "• 或右键点击 → “固定到任务栏”。"),
            "MagicTray",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }
}
