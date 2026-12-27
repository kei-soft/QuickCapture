using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;

namespace QuickCapture;

public partial class FloatWindow : Window
{
    readonly Settings cfg = Settings.Load();
    readonly ContextMenu menu;                   // 플로팅 아이콘 우클릭 / 트레이 우클릭 공용
    System.Windows.Forms.NotifyIcon? tray;
    bool capturing;                              // 캡쳐 중 중복 실행 방지
    ScreenRecorder? recorder;                    // 녹화 중이면 값이 있음
    RecordBar? bar;
    RecordFrame? recFrame;                       // 녹화 영역을 계속 보여주는 빨간 테두리
    string? lastRec;                             // 마지막으로 저장한 녹화 파일 (알림 클릭 시 폴더에서 선택)
    const int HotkeyId = 1, WM_HOTKEY = 0x312;

    /// <summary>편집창의 [새 캡쳐] 버튼 등 다른 창에서 캡쳐를 시작할 때 사용</summary>
    public static FloatWindow? Instance { get; private set; }

    public FloatWindow()
    {
        InitializeComponent();
        Instance = this;

        // 저장된 위치 복원 (모니터가 바뀌어 화면 밖이면 보이는 곳으로 보정)
        Left = Math.Clamp(cfg.X, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 46);
        Top = Math.Clamp(cfg.Y, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 46);

        // 첫 실행 때 Windows 시작 시 자동 실행을 기본으로 켠다. 이후 메뉴에서 끄면 업데이트해도 다시 켜지 않음
        if (!cfg.AutostartInit) { Autostart.Set(true); cfg.AutostartInit = true; cfg.Save(); }

        ContextMenu = menu = BuildMenu();
        BuildTray();

        // 오래된 자동 저장 파일 정리: 시작할 때 한 번 + 이후 1시간마다 (프로그램이 계속 떠 있으므로)
        AutoSaver.Cleanup(cfg);
        var cleanTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        cleanTimer.Tick += (_, _) => AutoSaver.Cleanup(cfg);
        cleanTimer.Start();

        SourceInitialized += (_, _) => { RegisterHotkeys(); Native.NoAnim(this); };
        Closed += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.UnregisterHotKey(h, HotkeyId); Native.UnregisterHotKey(h, HotkeyId + 1);
        };
        Application.Current.Exit += (_, _) => { if (tray != null) { tray.Visible = false; tray.Dispose(); } };  // 유령 트레이 아이콘 방지
    }

    /// <summary>메뉴에서/다른 창에서 호출 — 클릭 이벤트가 끝난 뒤에 실행해 메뉴가 먼저 닫히게 함</summary>
    public void RequestCapture() => Dispatcher.BeginInvoke(StartCapture);

    #region 메뉴 (아이콘 우클릭 + 트레이 공용)
    ContextMenu BuildMenu()
    {
        var m = new ContextMenu();
        m.Items.Add(Item("캡쳐 시작      PrtSc", RequestCapture));
        m.Items.Add(Item("GIF / MP4 녹화", () => Dispatcher.BeginInvoke(StartRecord)));
        m.Items.Add(new Separator());
        m.Items.Add(Item("저장폴더 열기", OpenFolder));
        m.Items.Add(Item("저장폴더 변경...", ChangeFolder));
        m.Items.Add(new Separator());

        // 캡쳐 즉시 자동 저장 + 자동 저장 파일 보관 기간 (직접 저장한 파일은 삭제되지 않음)
        var save = new MenuItem { Header = "캡쳐 즉시 자동 저장", IsCheckable = true };
        save.Click += (_, _) => { cfg.AutoSave = save.IsChecked; cfg.Save(); };
        m.Items.Add(save);
        var keeps = new List<(MenuItem mi, int days)>();
        foreach (var (days, label) in new[] { (1, "1일 후 삭제"), (3, "3일 후 삭제"), (7, "7일 후 삭제"), (30, "30일 후 삭제"), (0, "삭제 안 함 (계속 유지)") })
        {
            var mi = new MenuItem { Header = "    자동 저장 " + label };
            mi.Click += (_, _) => { cfg.RetentionDays = days; cfg.Save(); AutoSaver.Cleanup(cfg); };
            keeps.Add((mi, days)); m.Items.Add(mi);
        }
        m.Opened += (_, _) =>
        {
            save.IsChecked = cfg.AutoSave;
            foreach (var (mi, days) in keeps) mi.IsChecked = days == cfg.RetentionDays;
        };
        m.Items.Add(new Separator());

        var auto = new MenuItem { Header = "Windows 시작 시 자동 실행", IsCheckable = true };
        auto.Click += (_, _) => Autostart.Set(auto.IsChecked);        // IsCheckable 이 먼저 값을 뒤집은 뒤 Click 이 옴
        m.Opened += (_, _) => auto.IsChecked = Autostart.Enabled;     // 열 때마다 실제 레지스트리 상태 반영
        m.Items.Add(auto);

        m.Items.Add(new Separator());
        m.Items.Add(Item("종료", () => Application.Current.Shutdown()));
        return m;
    }

    static MenuItem Item(string text, Action a)
    {
        var m = new MenuItem { Header = text }; m.Click += (_, _) => a(); return m;
    }
    #endregion

    #region 트레이 아이콘 (좌클릭=캡쳐, 우클릭=메뉴)
    void BuildTray()
    {
        using var s = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico")).Stream;
        tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize),
            Text = "QuickCapture — 클릭: 캡쳐",
            Visible = true
        };
        tray.MouseUp += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left) RequestCapture();
            else if (e.Button == System.Windows.Forms.MouseButtons.Right)
            {
                Native.Foreground(this);                         // 포커스가 있어야 바깥 클릭 시 메뉴가 닫힘
                menu.PlacementTarget = this;
                menu.Placement = PlacementMode.MousePoint;
                menu.IsOpen = true;
            }
        };
    }
    #endregion

    #region 전역 단축키 (PrtSc, Ctrl+Shift+X)
    void RegisterHotkeys()
    {
        var h = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(h).AddHook(Hook);
        // Alt 키는 열려 있는 메뉴/툴팁을 닫아버리므로 사용하지 않는다. 하나라도 등록되면 OK
        bool a = Native.RegisterHotKey(h, HotkeyId, 0, 0x2C /*PrtSc*/);
        bool b = Native.RegisterHotKey(h, HotkeyId + 1, 0x2 | 0x4 /*Ctrl+Shift*/, 0x58 /*X*/);
        if (!a && !b) MessageBox.Show("단축키(PrtSc, Ctrl+Shift+X)가 다른 프로그램과 충돌해 등록하지 못했습니다.\n아이콘 클릭으로는 사용할 수 있습니다.", "QuickCapture");
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WM_HOTKEY) { handled = true; RequestCapture(); }   // 메시지 처리 밖에서 실행
        return IntPtr.Zero;
    }
    #endregion

    #region 클릭 / 드래그 구분
    void Window_MouseLeftButtonDown(object s, MouseButtonEventArgs e)
    {
        double l = Left, t = Top;
        DragMove();                                              // 마우스를 뗄 때까지 반환되지 않음
        if (Math.Abs(Left - l) + Math.Abs(Top - t) < 5)          // 5px 미만 이동은 클릭으로 간주
        {
            Left = l; Top = t;
            StartCapture();
        }
        else { cfg.X = Left; cfg.Y = Top; cfg.Save(); }
    }

    void Logo_MouseEnter(object s, MouseEventArgs e) => Zoom.ScaleX = Zoom.ScaleY = 1.08;
    void Logo_MouseLeave(object s, MouseEventArgs e) => Zoom.ScaleX = Zoom.ScaleY = 1.0;
    #endregion

    #region 캡쳐 시작
    void StartCapture()
    {
        if (recorder != null) { StopRecord(false); return; }   // 녹화 중에는 같은 단축키가 "정지"
        if (capturing) return;
        capturing = true;
        try
        {
            // 새 캡쳐를 시작하면 열려 있던 편집창은 모두 닫는다 (화면에 찍히지도 않게)
            var old = Application.Current.Windows.OfType<PreviewWindow>().ToList();
            foreach (var w in old) w.Close();

            var (x, y, w2, h) = Native.VirtualScreen();
            Hide();                                  // 아이콘이 찍히지 않도록 숨김
            Thread.Sleep(old.Count > 0 ? 160 : 80);  // 숨김/닫힘이 화면에 완전히 반영될 시간 (편집창은 좀 더 여유)
            var shot = Native.Grab(x, y, w2, h);     // 선택 화면을 띄우기 "전에" 먼저 찍는다 (툴팁/메뉴 보존)
            var wins = Native.VisibleWindows();

            var ov = new OverlayWindow(shot, x, y, w2, h, wins);
            ov.ShowDialog();
            Show();
            if (ov.Result is { } img) new PreviewWindow(img, cfg).Show();
        }
        finally { capturing = false; }
    }
    #endregion

    #region GIF / MP4 녹화
    /// <summary>영역을 고르고 녹화를 시작한다. 정지는 [■ 정지] 버튼 또는 PrtSc / Ctrl+Shift+X</summary>
    void StartRecord()
    {
        if (recorder != null) { StopRecord(false); return; }
        if (capturing) return;
        capturing = true;
        try
        {
            foreach (var w in Application.Current.Windows.OfType<PreviewWindow>().ToList()) w.Close();
            var (x, y, w2, h) = Native.VirtualScreen();
            Hide(); Thread.Sleep(160);
            var ov = new OverlayWindow(Native.Grab(x, y, w2, h), x, y, w2, h, Native.VisibleWindows());
            ov.ShowDialog();
            if (ov.Region is not { } r) { Show(); return; }

            Thread.Sleep(160);                       // 선택 화면이 완전히 사라진 뒤부터 녹화
            recorder = new ScreenRecorder((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
            recorder.LimitReached += () => Dispatcher.BeginInvoke(() => StopRecord(false));   // 60초 / 용량 제한
            recFrame = new RecordFrame(r); recFrame.Show();
            bar = new RecordBar(recorder, r);
            bar.StopClicked += () => StopRecord(false);
            bar.CancelClicked += () => StopRecord(true);
            bar.Show();
            recorder.Start();
        }
        finally { capturing = false; }
    }

    /// <summary>녹화를 멈추고 GIF + MP4 로 저장. cancel 이면 저장하지 않고 버림</summary>
    async void StopRecord(bool cancel)
    {
        var rec = recorder; var b = bar;
        if (rec == null) return;
        recorder = null;                              // 중복 호출 방지
        rec.Stop();
        try
        {
            if (cancel) return;
            b?.SetBusy("GIF / MP4 변환 중...");
            var dir = System.IO.Path.Combine(cfg.Folder, "녹화");
            var name = System.IO.Path.Combine(dir, $"rec_{DateTime.Now:yyyyMMdd_HHmmss}");
            await Task.Run(() => rec.EncodeAsync(name));
            lastRec = name + ".mp4";
            if (tray != null)
            {
                tray.BalloonTipClicked -= OpenLastRec; tray.BalloonTipClicked += OpenLastRec;
                tray.ShowBalloonTip(4000, "QuickCapture", "녹화 저장됨 (GIF + MP4) — 클릭하면 폴더가 열립니다", System.Windows.Forms.ToolTipIcon.Info);
            }
        }
        catch (Exception ex) { MessageBox.Show("녹화 저장 실패: " + ex.Message, "QuickCapture"); }
        finally { b?.Close(); bar = null; recFrame?.Close(); recFrame = null; rec.Dispose(); Show(); }
    }

    void OpenLastRec(object? s, EventArgs e)
    {
        if (lastRec != null && File.Exists(lastRec)) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{lastRec}\"");
    }
    #endregion

    #region 저장 폴더
    void OpenFolder()
    {
        Directory.CreateDirectory(cfg.Folder);
        System.Diagnostics.Process.Start("explorer.exe", $"\"{cfg.Folder}\"");
    }

    void ChangeFolder()
    {
        var d = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = cfg.Folder, Title = "저장 폴더 선택" };
        if (d.ShowDialog() == true) { cfg.Folder = d.FolderName; cfg.Save(); }
    }
    #endregion
}
