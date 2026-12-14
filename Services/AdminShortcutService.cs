using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Создаёт нативные ярлыки Windows (.lnk) с флагом SLDF_RUNAS_USER (запуск от имени администратора)
/// через стандартные COM-интерфейсы IShellLinkW + IShellLinkDataList (без скриптов и без Defender-триггеров).
/// </summary>
internal static class AdminShortcutService
{
    private const uint SldfRunAsUser = 0x00002000;

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1")]
    private interface IShellLinkDataList
    {
        void AddDataBlock(IntPtr pDataBlock);
        void CopyDataBlock(uint dwSig, out IntPtr ppDataBlock);
        void RemoveDataBlock(uint dwSig);
        void GetFlags(out uint pdwFlags);
        void SetFlags(uint dwFlags);
    }

    internal static List<string> GetShortcutPaths(bool desktop, bool startMenu, string desktopDir, string startMenuDir)
    {
        var list = new List<string>();
        if (desktop && !string.IsNullOrWhiteSpace(desktopDir))
            list.Add(Path.Combine(desktopDir, "MagicTray.lnk"));
        if (startMenu && !string.IsNullOrWhiteSpace(startMenuDir))
            list.Add(Path.Combine(startMenuDir, "MagicTray.lnk"));
        return list;
    }

    internal static void CreateAdminShortcut(string shortcutPath, string exePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);
        var linkObj = new ShellLink();
        try
        {
            var link = (IShellLinkW)linkObj;
            link.SetPath(exePath);
            link.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? "");
            link.SetDescription("MagicTray (Administrator)");
            link.SetIconLocation(exePath, 0);

            var dataList = (IShellLinkDataList)linkObj;
            dataList.GetFlags(out uint flags);
            dataList.SetFlags(flags | SldfRunAsUser);

            var file = (IPersistFile)linkObj;
            file.Save(shortcutPath, false);
        }
        finally
        {
            Marshal.FinalReleaseComObject(linkObj);
        }
    }

    internal static Form BuildCreateShortcutFormForTest()
        => CreateShortcutDialogForm(out _, out _);

    private static Form CreateShortcutDialogForm(out CheckBox cbDesktop, out CheckBox cbStartMenu)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Ярлык (Админ)", "MagicTray — Admin Shortcut", "MagicTray — 管理员快捷方式"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 14);

        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };

        root.Controls.Add(new Label
        {
            Text = L.T(
                "Создать ярлык MagicTray с флагом запуска от имени администратора:",
                "Create a MagicTray shortcut configured to run as administrator:",
                "创建以管理员身份运行的 MagicTray 快捷方式："),
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 440), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        });

        cbDesktop = new CheckBox
        {
            Text = L.T("Рабочий стол", "Desktop", "桌面"),
            Checked = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 4, 2, 4, 4)
        };
        cbStartMenu = new CheckBox
        {
            Text = L.T("Меню «Пуск» (Программы)", "Start Menu (Programs)", "开始菜单（程序）"),
            Checked = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 4, 2, 4, 10)
        };
        root.Controls.Add(cbDesktop);
        root.Controls.Add(cbStartMenu);

        var btns = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Anchor = AnchorStyles.Right
        };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), DialogResult = DialogResult.Cancel };
        var btnOk = new Button { Text = L.T("Создать", "Create", "创建"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0), Tag = "primary", DialogResult = DialogResult.OK };
        btns.Controls.AddRange([btnCancel, btnOk]);
        root.Controls.Add(btns);

        form.Controls.Add(root);
        form.AcceptButton = btnOk;
        form.CancelButton = btnCancel;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        return form;
    }

    internal static void ShowCreateShortcutDialog(IWin32Window? owner = null)
    {
        using var form = CreateShortcutDialogForm(out var cbDesktop, out var cbStartMenu);

        if (ThemePalette.ShowDialogSafe(form, owner) != DialogResult.OK)
            return;

        if (!cbDesktop.Checked && !cbStartMenu.Checked)
            return;

        try
        {
            string exePath = Environment.ProcessPath
                ?? Path.Combine(AppContext.BaseDirectory, "MagicTray.exe");
            var paths = GetShortcutPaths(
                cbDesktop.Checked,
                cbStartMenu.Checked,
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs));

            foreach (var p in paths)
                CreateAdminShortcut(p, exePath);

            ExtendedTools.Notify(L.T(
                $"Ярлык(и) с правами администратора созданы ({paths.Count}).",
                $"Administrator shortcut(s) created ({paths.Count}).",
                $"已创建管理员快捷方式（{paths.Count} 个）。"));
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner,
                L.T($"Не удалось создать ярлык:\n{ex.Message}", $"Failed to create shortcut:\n{ex.Message}", $"无法创建快捷方式：\n{ex.Message}"),
                "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
