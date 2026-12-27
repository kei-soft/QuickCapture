using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace QuickCapture;

#region 설정 (settings.json)
/// <summary>저장 폴더와 플로팅 아이콘 위치. exe 옆 settings.json 에 저장</summary>
class Settings
{
    public string Folder { get; set; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "QuickCapture");
    public bool AutostartInit { get; set; }      // 첫 실행에서 "시작 시 자동 실행"을 기본으로 켰는지 (이후엔 사용자가 끈 것을 존중)
    public bool AutoSave { get; set; } = true;   // 캡쳐하자마자 자동 저장 (기본 켜짐)
    public int RetentionDays { get; set; } = 7;  // 자동 저장 파일 보관 일수. 0 이면 삭제하지 않고 계속 유지
    public double X { get; set; } = 100;
    public double Y { get; set; } = 100;

    static readonly string File_ = System.IO.Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(File_)) ?? new(); }
        catch { return new(); }   // 파일이 없거나 깨졌으면 기본값
    }
    public void Save()
    {
        try { File.WriteAllText(File_, JsonSerializer.Serialize(this)); } catch { }
    }
}
#endregion

#region 자동 저장 / 오래된 파일 정리
/// <summary>
/// 캡쳐 직후 저장 폴더\자동저장\auto_날짜_시간.png 로 저장한다.
/// 정리(Cleanup)는 이 폴더의 auto_*.png 만 지우므로, 직접 이름 붙여 저장한 파일은 절대 건드리지 않는다.
/// </summary>
static class AutoSaver
{
    const string Sub = "자동저장";

    public static string? Save(BitmapSource img, Settings cfg)
    {
        try
        {
            var dir = System.IO.Path.Combine(cfg.Folder, Sub);
            Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, $"auto_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            for (int i = 1; File.Exists(path); i++)   // 같은 초에 여러 장 찍어도 덮어쓰지 않음
                path = System.IO.Path.Combine(dir, $"auto_{DateTime.Now:yyyyMMdd_HHmmss}_{i}.png");
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
            using (var fs = File.Create(path)) enc.Save(fs);
            return path;
        }
        catch { return null; }   // 디스크 꽉 참/권한 문제여도 캡쳐 자체는 계속 동작
    }

    /// <summary>보관 기간(RetentionDays)이 지난 자동 저장 파일 삭제. 0 이면 아무것도 지우지 않음</summary>
    public static void Cleanup(Settings cfg)
    {
        if (cfg.RetentionDays <= 0) return;
        try
        {
            var dir = System.IO.Path.Combine(cfg.Folder, Sub);
            if (!Directory.Exists(dir)) return;
            var limit = DateTime.Now.AddDays(-cfg.RetentionDays);
            foreach (var f in Directory.EnumerateFiles(dir, "auto_*.png"))
                try { if (File.GetLastWriteTime(f) < limit) File.Delete(f); } catch { }
        }
        catch { }
    }
}
#endregion

#region Windows 시작 시 자동 실행 (현재 사용자 Run 레지스트리)
static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "QuickCapture";

    public static bool Enabled
    {
        get { using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(Name) != null; }
    }

    public static void Set(bool on)
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key, true);
        if (k == null) return;
        if (on) k.SetValue(Name, $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue(Name, false);
    }
}
#endregion

#region Win32 / DWM / 화면 캡쳐
static class Native
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32")] static extern int GetSystemMetrics(int i);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int s);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    /// <summary>모든 모니터를 합친 가상 화면 (물리 픽셀)</summary>
    public static (int x, int y, int w, int h) VirtualScreen() =>
        (GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    /// <summary>창을 물리 픽셀 좌표로 정확히 배치하고 최상위로 올림 (DPI 계산 우회)</summary>
    public static void Place(Window w, int x, int y, int cw, int ch) =>
        SetWindowPos(new WindowInteropHelper(w).Handle, (IntPtr)(-1), x, y, cw, ch, 0);

    /// <summary>이 창을 화면 캡쳐/녹화에 찍히지 않게 함 (녹화 중 조작 막대용). Windows 10 2004 이상</summary>
    public static void HideFromCapture(Window w) =>
        SetWindowDisplayAffinity(new WindowInteropHelper(w).Handle, 0x11 /*WDA_EXCLUDEFROMCAPTURE*/);

    /// <summary>마우스 클릭이 창을 통과해 아래 프로그램으로 가게 함 + 포커스를 가져가지 않음 (녹화 테두리용)</summary>
    public static void ClickThrough(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        // GWL_EXSTYLE = -20 : WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
        SetWindowLongPtr(h, -20, (IntPtr)((long)GetWindowLongPtr(h, -20) | 0x20 | 0x80 | 0x08000000));
    }

    /// <summary>창을 물리 픽셀 좌표로 이동 (크기·활성화 그대로, 최상위 유지)</summary>
    public static void Move(Window w, int x, int y) =>
        SetWindowPos(new WindowInteropHelper(w).Handle, (IntPtr)(-1), x, y, 0, 0, 0x0001 | 0x0010);

    /// <summary>Esc 가 지금 눌려 있는지 (창에 포커스가 없어도 감지)</summary>
    public static bool EscDown() => (GetAsyncKeyState(0x1B) & 0x8000) != 0;

    /// <summary>창을 앞으로 가져와 포커스를 줌 (메뉴가 바깥 클릭에 닫히려면 필요)</summary>
    public static void Foreground(Window w) => SetForegroundWindow(new WindowInteropHelper(w).Handle);

    /// <summary>다크 모드 제목표시줄</summary>
    public static void DarkTitle(Window w)
    {
        int on = 1; DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 20, ref on, 4);
        NoAnim(w);
    }

    /// <summary>창 열기/닫기 페이드 애니메이션 끄기 — 닫는 중인 반투명 창이 다음 캡쳐 화면에 찍히는 것을 막음</summary>
    public static void NoAnim(Window w)
    {
        int on = 1; DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 3 /*DWMWA_TRANSITIONS_FORCEDISABLED*/, ref on, 4);
    }

    /// <summary>제목이 없어도 툴팁/메뉴 창은 캡쳐 대상으로 인정</summary>
    static bool IsPopup(IntPtr h)
    {
        var sb = new System.Text.StringBuilder(64); GetClassName(h, sb, 64);
        return sb.ToString() is "tooltips_class32" or "#32768";
    }

    /// <summary>화면에 보이는 최상위 창들의 실제 경계(그림자 제외)를 z순서(위→아래)로 반환</summary>
    public static List<Rect> VisibleWindows()
    {
        var list = new List<Rect>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h)) return true;
            if (GetWindowTextLength(h) == 0 && !IsPopup(h)) return true;
            DwmGetWindowAttribute(h, 14, out int cloaked, 4);          // DWMWA_CLOAKED (가상데스크톱 숨김창 등)
            if (cloaked != 0) return true;
            if (DwmGetWindowAttribute(h, 9, out RECT r, Marshal.SizeOf<RECT>()) != 0) return true; // EXTENDED_FRAME_BOUNDS
            if (r.R - r.L > 1 && r.B - r.T > 1) list.Add(new Rect(r.L, r.T, r.R - r.L, r.B - r.T));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>화면 영역을 비트맵으로 복사 (한 번에 전체 가상 화면)</summary>
    public static BitmapSource Grab(int x, int y, int w, int h)
    {
        using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
            g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
        var d = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h),
            System.Drawing.Imaging.ImageLockMode.ReadOnly, bmp.PixelFormat);
        try
        {
            var src = BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, d.Scan0, d.Stride * h, d.Stride);
            src.Freeze();
            return src;
        }
        finally { bmp.UnlockBits(d); }
    }
}
#endregion
