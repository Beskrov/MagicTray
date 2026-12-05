using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

internal static class HonorColorProfileInstaller
{
    private const string ColorDir = @"C:\Windows\System32\spool\drivers\color";

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool InstallColorProfileW(string? pMachineName, string pProfileName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool AssociateColorProfileWithDeviceW(string? pMachineName, string pProfileName, string pDeviceName);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);

    internal static void RunInteractive()
    {
        try
        {
            Directory.CreateDirectory(ColorDir);

            string[] fileNames = { "HonorNative.icc", "HonorsRGB.icc", "HonorP3.icc" };
            var existing = fileNames.Where(f => File.Exists(Path.Combine(ColorDir, f))).ToList();

            string prompt = L.T(
                "Будут созданы и зарегистрированы базовые матричные профили экрана:\n" +
                "• HonorNative.icc — по координатам EDID текущей матрицы\n" +
                "• HonorsRGB.icc — стандарт sRGB (1024-точечная кривая IEC 61966-2-1)\n" +
                "• HonorP3.icc — стандарт Display P3\n\n" +
                "Важно: это стандартные математические профили без индивидуальных заводских замеров колориметром (подходят после чистой установки Windows без PC Manager).",
                "Basic matrix display profiles will be generated and registered:\n" +
                "• HonorNative.icc — from your display EDID chromaticity\n" +
                "• HonorsRGB.icc — standard sRGB (1024-point IEC 61966-2-1 curve)\n" +
                "• HonorP3.icc — standard Display P3\n\n" +
                "Note: these are standard mathematical profiles without individual factory colorimeter calibration (useful after a clean Windows install without PC Manager).",
                "将生成并注册基础矩阵色彩配置文件：\n" +
                "• HonorNative.icc — 基于当前屏幕 EDID 色度坐标\n" +
                "• HonorsRGB.icc — 标准 sRGB（1024 点 IEC 61966-2-1 曲线）\n" +
                "• HonorP3.icc — 标准 Display P3\n\n" +
                "注意：这些是标准数学配置文件，不含单机出厂校色仪测量数据（适用于无荣耀电脑管家的纯净 Windows 系统）。");

            if (existing.Count > 0)
            {
                string list = string.Join("\n• ", existing);
                prompt += L.T(
                    $"\n\nВНИМАНИЕ! В системе уже найдены файлы:\n• {list}\n\nЕсли среди них есть оригинальная заводская калибровка, она будет перезаписана. Продолжить и перезаписать?",
                    $"\n\nWARNING! Existing files were found:\n• {list}\n\nIf they contain original factory calibration, they will be overwritten. Continue and overwrite?",
                    $"\n\n警告！系统中已存在以下文件：\n• {list}\n\n如果其中包含原厂校色文件，将会被覆盖。是否继续覆盖？");
            }
            else
            {
                prompt += L.T(
                    "\n\nСоздать и зарегистрировать профили?",
                    "\n\nCreate and register these profiles?",
                    "\n\n是否创建并注册配置文件？");
            }

            var confirm = MessageBox.Show(
                prompt,
                L.T("Базовые цветовые профили экрана", "Basic Display Color Profiles", "基础屏幕色彩配置文件"),
                MessageBoxButtons.YesNo,
                existing.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);

            if (confirm != DialogResult.Yes)
                return;

            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
            var (rx, ry, gx, gy, bx, by, wx, wy, fromEdid) = TryReadPrimaryEdidChromaticity();

            var profiles = new (string FileName, string Desc, byte[] Data)[]
            {
                ("HonorNative.icc", "Native",    BuildRgbMatrixIcc("Native",    rx, ry, gx, gy, bx, by, wx, wy, useSrgbTrc: false)),
                ("HonorsRGB.icc",   "sRGB",      BuildRgbMatrixIcc("sRGB",      0.6400, 0.3300, 0.3000, 0.6000, 0.1500, 0.0600, 0.3127, 0.3290, useSrgbTrc: true)),
                ("HonorP3.icc",     "DisplayP3", BuildRgbMatrixIcc("DisplayP3", 0.6800, 0.3200, 0.2650, 0.6900, 0.1500, 0.0600, 0.3127, 0.3290, useSrgbTrc: false))
            };

            string? monitorDevice = GetPrimaryMonitorDeviceName();
            int installed = 0;

            foreach (var p in profiles)
            {
                string fullPath = Path.Combine(ColorDir, p.FileName);
                File.WriteAllBytes(fullPath, p.Data);
                InstallColorProfileW(null, fullPath);
                if (!string.IsNullOrEmpty(monitorDevice))
                    AssociateColorProfileWithDeviceW(null, fullPath, monitorDevice);
                installed++;
            }

            string edidNote = fromEdid
                ? L.T("HonorNative.icc построен по данным EDID вашей матрицы.", "HonorNative.icc was built from your display's EDID.", "HonorNative.icc 已根据当前屏幕 EDID 生成。")
                : L.T("EDID не найден — для HonorNative.icc использованы стандартные параметры.", "EDID not found — default parameters were used for HonorNative.icc.", "未找到 EDID — HonorNative.icc 使用了默认参数。");

            MessageBox.Show(
                L.T(
                    $"Создано и зарегистрировано профилей: {installed}\n• HonorNative.icc\n• HonorsRGB.icc (sRGB 1024-pt)\n• HonorP3.icc\n\n{edidNote}\n\nПрофили доступны в «Параметрах экрана» Windows и в переключателе утилиты.",
                    $"Created and registered {installed} profiles:\n• HonorNative.icc\n• HonorsRGB.icc (sRGB 1024-pt)\n• HonorP3.icc\n\n{edidNote}\n\nProfiles are now available in Windows Display Settings and the tray menu.",
                    $"已创建并注册 {installed} 个配置文件：\n• HonorNative.icc\n• HonorsRGB.icc (sRGB 1024-pt)\n• HonorP3.icc\n\n{edidNote}\n\n现可在 Windows 显示设置和托盘菜单中切换。"),
                L.T("Базовые цветовые профили экрана", "Basic Display Color Profiles", "基础屏幕色彩配置文件"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
                }
                catch (UnauthorizedAccessException)
                {
                    MessageBox.Show(
                        L.T("Нет прав для записи профилей в системную папку Windows.\nЗапустите MagicTray от имени администратора.",
                            "Access denied writing profiles to Windows color folder.\nPlease run MagicTray as Administrator.",
                            "无权限写入 Windows 颜色配置文件夹。\n请以管理员身份运行 MagicTray。"),
                        "MagicTray",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
                catch (Exception bgEx)
                {
                    AppLog.Error("ICC profile install failed", bgEx);
                    MessageBox.Show(bgEx.Message, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                L.T(
                    $"Не удалось создать цветовые профили:\n{ex.Message}\n\nУбедитесь, что утилита запущена от имени администратора.",
                    $"Failed to create color profiles:\n{ex.Message}\n\nMake sure the app is running as Administrator.",
                    $"创建色彩配置文件失败：\n{ex.Message}\n\n请确保以管理员身份运行本程序。"),
                L.T("Ошибка создания профилей", "Profile Creation Error", "创建配置文件出错"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static string? GetPrimaryMonitorDeviceName()
    {
        var adapter = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevicesW(null, i, ref adapter, 0); i++)
        {
            if ((adapter.StateFlags & 0x4) != 0)
            {
                var monitor = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
                if (EnumDisplayDevicesW(adapter.DeviceName, 0, ref monitor, 0))
                    return monitor.DeviceName;
            }
            adapter.cb = Marshal.SizeOf<DisplayDevice>();
        }
        return null;
    }

    private static (double rx, double ry, double gx, double gy, double bx, double by, double wx, double wy, bool ok) TryReadPrimaryEdidChromaticity()
    {
        try
        {
            using var displayKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY");
            if (displayKey is not null)
            {
                foreach (var modelName in displayKey.GetSubKeyNames())
                {
                    using var modelKey = displayKey.OpenSubKey(modelName);
                    if (modelKey is null) continue;
                    foreach (var instName in modelKey.GetSubKeyNames())
                    {
                        using var paramKey = modelKey.OpenSubKey(instName + @"\Device Parameters");
                        if (paramKey?.GetValue("EDID") is byte[] edid && edid.Length >= 35)
                        {
                            int rX = (edid[27] << 2) | ((edid[25] >> 6) & 3);
                            int rY = (edid[28] << 2) | ((edid[25] >> 4) & 3);
                            int gX = (edid[29] << 2) | ((edid[25] >> 2) & 3);
                            int gY = (edid[30] << 2) | (edid[25] & 3);
                            int bX = (edid[31] << 2) | ((edid[26] >> 6) & 3);
                            int bY = (edid[32] << 2) | ((edid[26] >> 4) & 3);
                            int wX = (edid[33] << 2) | ((edid[26] >> 2) & 3);
                            int wY = (edid[34] << 2) | (edid[26] & 3);

                            double rx = rX / 1024.0, ry = rY / 1024.0;
                            double gx = gX / 1024.0, gy = gY / 1024.0;
                            double bx = bX / 1024.0, by = bY / 1024.0;
                            double wx = wX / 1024.0, wy = wY / 1024.0;

                            if (rx > 0.5 && ry > 0.25 && gx > 0.15 && gy > 0.5 && bx > 0.05 && by > 0.01 && wx > 0.25 && wy > 0.25)
                                return (rx, ry, gx, gy, bx, by, wx, wy, true);
                        }
                    }
                }
            }
        }
        catch { }

        return (0.6400, 0.3300, 0.3000, 0.6000, 0.1500, 0.0600, 0.3127, 0.3290, false);
    }

    private static byte[] BuildRgbMatrixIcc(string desc, double rx, double ry, double gx, double gy, double bx, double by, double wx, double wy, bool useSrgbTrc)
    {
        double Xr = rx / ry, Yr = 1.0, Zr = (1.0 - rx - ry) / ry;
        double Xg = gx / gy, Yg = 1.0, Zg = (1.0 - gx - gy) / gy;
        double Xb = bx / by, Yb = 1.0, Zb = (1.0 - bx - by) / by;
        double Xw = wx / wy, Yw = 1.0, Zw = (1.0 - wx - wy) / wy;

        double det = Xr * (Yg * Zb - Yb * Zg) - Xg * (Yr * Zb - Yb * Zr) + Xb * (Yr * Zg - Yg * Zr);
        double Sr = (Xw * (Yg * Zb - Yb * Zg) - Xg * (Yw * Zb - Yb * Zw) + Xb * (Yw * Zg - Yg * Zw)) / det;
        double Sg = (Xr * (Yw * Zb - Yb * Zw) - Xw * (Yr * Zb - Yb * Zr) + Xb * (Yr * Zw - Yw * Zr)) / det;
        double Sb = (Xr * (Yg * Zw - Yw * Zg) - Xg * (Yr * Zw - Yw * Zr) + Xw * (Yr * Zg - Yg * Zr)) / det;

        var rD50 = AdaptToD50(Sr * Xr, Sr * Yr, Sr * Zr, Xw, Yw, Zw);
        var gD50 = AdaptToD50(Sg * Xg, Sg * Yg, Sg * Zg, Xw, Yw, Zw);
        var bD50 = AdaptToD50(Sb * Xb, Sb * Yb, Sb * Zb, Xw, Yw, Zw);

        byte[] trc = useSrgbTrc ? MakeSrgbCurveTag(1024) : MakeGammaTag(2.2);

        var tags = new List<(string Sig, byte[] Data)>
        {
            ("desc", MakeDescTag(desc)),
            ("cprt", MakeTextTag("Generated by MagicTray")),
            ("wtpt", MakeXyzTag(0.9642, 1.0000, 0.8249)),
            ("rXYZ", MakeXyzTag(rD50.X, rD50.Y, rD50.Z)),
            ("gXYZ", MakeXyzTag(gD50.X, gD50.Y, gD50.Z)),
            ("bXYZ", MakeXyzTag(bD50.X, bD50.Y, bD50.Z)),
            ("rTRC", trc),
            ("gTRC", trc),
            ("bTRC", trc)
        };

        int headerSize = 128;
        int tableSize = 4 + tags.Count * 12;
        int offset = headerSize + tableSize;

        var offsets = new int[tags.Count];
        for (int i = 0; i < tags.Count; i++)
        {
            offsets[i] = offset;
            offset += (tags[i].Data.Length + 3) & ~3;
        }

        byte[] icc = new byte[offset];
        WriteBE32(icc, 0, (uint)offset);
        WriteTag(icc, 4, "MSFT");
        WriteBE32(icc, 8, 0x02400000);
        WriteTag(icc, 12, "mntr");
        WriteTag(icc, 16, "RGB ");
        WriteTag(icc, 20, "XYZ ");
        WriteTag(icc, 36, "acsp");
        WriteTag(icc, 40, "MSFT");
        WriteTag(icc, 48, "MTRY");
        WriteBE32(icc, 68, 0x0000F6D6);
        WriteBE32(icc, 72, 0x00010000);
        WriteBE32(icc, 76, 0x0000D32D);

        WriteBE32(icc, headerSize, (uint)tags.Count);
        for (int i = 0; i < tags.Count; i++)
        {
            int entryPos = headerSize + 4 + i * 12;
            WriteTag(icc, entryPos, tags[i].Sig);
            WriteBE32(icc, entryPos + 4, (uint)offsets[i]);
            WriteBE32(icc, entryPos + 8, (uint)tags[i].Data.Length);
            Buffer.BlockCopy(tags[i].Data, 0, icc, offsets[i], tags[i].Data.Length);
        }

        return icc;
    }

    private static (double X, double Y, double Z) AdaptToD50(double x, double y, double z, double xw, double yw, double zw)
    {
        double Ls =  0.8951 * xw + 0.2664 * yw - 0.1614 * zw;
        double Ms = -0.7502 * xw + 1.7135 * yw + 0.0367 * zw;
        double Ss =  0.0389 * xw - 0.0685 * yw + 1.0296 * zw;

        const double xd = 0.9642, yd = 1.0000, zd = 0.8249;
        double Ld =  0.8951 * xd + 0.2664 * yd - 0.1614 * zd;
        double Md = -0.7502 * xd + 1.7135 * yd + 0.0367 * zd;
        double Sd =  0.0389 * xd - 0.0685 * yd + 1.0296 * zd;

        double L = ( 0.8951 * x + 0.2664 * y - 0.1614 * z) * (Ld / Ls);
        double M = (-0.7502 * x + 1.7135 * y + 0.0367 * z) * (Md / Ms);
        double S = ( 0.0389 * x - 0.0685 * y + 1.0296 * z) * (Sd / Ss);

        return (
             0.9869929 * L - 0.1470543 * M + 0.1599627 * S,
             0.4323053 * L + 0.5183603 * M + 0.0492912 * S,
            -0.0085287 * L + 0.0400428 * M + 0.9684867 * S
        );
    }

    private static byte[] MakeDescTag(string text)
    {
        byte[] ascii = Encoding.ASCII.GetBytes(text + "\0");
        byte[] buf = new byte[12 + ascii.Length + 8 + 67];
        WriteTag(buf, 0, "desc");
        WriteBE32(buf, 8, (uint)ascii.Length);
        Buffer.BlockCopy(ascii, 0, buf, 12, ascii.Length);
        return buf;
    }

    private static byte[] MakeTextTag(string text)
    {
        byte[] ascii = Encoding.ASCII.GetBytes(text + "\0");
        byte[] buf = new byte[8 + ascii.Length];
        WriteTag(buf, 0, "text");
        Buffer.BlockCopy(ascii, 0, buf, 8, ascii.Length);
        return buf;
    }

    private static byte[] MakeXyzTag(double x, double y, double z)
    {
        byte[] buf = new byte[20];
        WriteTag(buf, 0, "XYZ ");
        WriteBE32(buf, 8,  (uint)(int)Math.Round(x * 65536.0));
        WriteBE32(buf, 12, (uint)(int)Math.Round(y * 65536.0));
        WriteBE32(buf, 16, (uint)(int)Math.Round(z * 65536.0));
        return buf;
    }

    private static byte[] MakeGammaTag(double gamma)
    {
        byte[] buf = new byte[14];
        WriteTag(buf, 0, "curv");
        WriteBE32(buf, 8, 1);
        ushort u8f8 = (ushort)Math.Round(gamma * 256.0);
        buf[12] = (byte)(u8f8 >> 8);
        buf[13] = (byte)(u8f8 & 0xFF);
        return buf;
    }

    private static byte[] MakeSrgbCurveTag(int count)
    {
        byte[] buf = new byte[12 + count * 2];
        WriteTag(buf, 0, "curv");
        WriteBE32(buf, 8, (uint)count);
        for (int i = 0; i < count; i++)
        {
            double x = i / (double)(count - 1);
            double y = x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
            ushort val = (ushort)Math.Clamp((int)Math.Round(y * 65535.0), 0, 65535);
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(12 + i * 2, 2), val);
        }
        return buf;
    }

    private static void WriteTag(byte[] buf, int offset, string sig)
    {
        for (int i = 0; i < 4; i++) buf[offset + i] = (byte)sig[i];
    }

    private static void WriteBE32(byte[] buf, int offset, uint val)
    {
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(offset, 4), val);
    }
}