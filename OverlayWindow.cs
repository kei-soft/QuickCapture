using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuickCapture;

/// <summary>
/// 선택 오버레이. 미리 찍어둔 전체 화면을 정지 화면으로 깔고 그 위에서 영역(드래그) 또는 창(클릭)을 고른다.
/// 내부 좌표는 전부 "물리 픽셀" — Viewbox 가 DPI 차이를 흡수한다.
/// </summary>
class OverlayWindow : Window
{
    #region 필드
    readonly BitmapSource shot;
    readonly int vx, vy, vw, vh;                 // 가상 화면 위치/크기 (물리 픽셀)
    readonly List<Rect> wins;                    // 창 경계 (캔버스 좌표)
    readonly Canvas cv = new();
    readonly System.Windows.Shapes.Path dim = new() { Fill = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), IsHitTestVisible = false };
    readonly Border frame = new() { BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), BorderThickness = new Thickness(2), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly Border tag = new() { Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly TextBlock tagText = new() { Foreground = Brushes.White, FontSize = 13, FontFamily = new FontFamily("Segoe UI") };
    Point start, cur; bool down; Rect hover;
    public BitmapSource? Result;
    public Rect? Region;                         // 선택한 영역 (화면 물리 픽셀 좌표) — 녹화에서 사용
    #endregion

    public OverlayWindow(BitmapSource shot, int x, int y, int w, int h, List<Rect> windows)
    {
        this.shot = shot; vx = x; vy = y; vw = w; vh = h;
        wins = windows.Select(r => new Rect(r.X - x, r.Y - y, r.Width, r.Height)).ToList();   // 화면 좌표 → 캔버스 좌표

        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual; Left = x; Top = y; Width = 100; Height = 100;
        Background = Brushes.Black; Cursor = Cursors.Cross; UseLayoutRounding = true;

        cv.Width = w; cv.Height = h; cv.Background = Brushes.Black;
        cv.Children.Add(new Image { Source = shot, Width = w, Height = h, Stretch = Stretch.Fill });
        cv.Children.Add(dim); cv.Children.Add(frame);
        tag.Child = tagText; cv.Children.Add(tag);
        Content = new Viewbox { Stretch = Stretch.Fill, Child = cv };

        SourceInitialized += (_, _) => { Native.Place(this, vx, vy, vw, vh); Native.NoAnim(this); };
        Loaded += (_, _) => { Native.Foreground(this); Activate(); Focus(); Refresh(); };

        // 단축키로 시작하면 창이 포커스를 못 받는 경우가 있어서, Esc 는 키 상태를 직접 감시해 어떤 경우에도 취소되게 함
        var esc = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        esc.Tick += (_, _) => { if (Native.EscDown()) Close(); };
        Loaded += (_, _) => esc.Start();
        Closed += (_, _) => esc.Stop();
    }

    protected override void OnDpiChanged(DpiScale o, DpiScale n)
    {
        base.OnDpiChanged(o, n);
        Native.Place(this, vx, vy, vw, vh);      // 다른 배율 모니터로 걸치면 크기를 다시 맞춤
    }

    #region 입력 처리
    protected override void OnKeyDown(KeyEventArgs e) { if (e.Key == Key.Escape) Close(); }
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e) => Close();   // 우클릭 취소

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        start = cur = e.GetPosition(cv); down = true; CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        cur = e.GetPosition(cv);
        if (!down) hover = wins.FirstOrDefault(w => w.Contains(cur));   // z순서 첫 번째 = 맨 위 창
        Refresh();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!down) return;
        down = false; ReleaseMouseCapture();
        var r = new Rect(start, cur);
        if (r.Width < 5 || r.Height < 5) r = hover;                      // 클릭만 했으면 창 캡쳐
        r.Intersect(new Rect(0, 0, vw, vh));
        if (!r.IsEmpty && r.Width >= 1 && r.Height >= 1)
        {
            var c = new CroppedBitmap(shot, new Int32Rect((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height));
            c.Freeze(); Result = c;
            Region = new Rect(r.X + vx, r.Y + vy, r.Width, r.Height);
        }
        Close();
    }
    #endregion

    #region 그리기: 선택 영역만 밝게, 바깥은 어둡게
    void Refresh()
    {
        var full = new RectangleGeometry(new Rect(0, 0, vw, vh));
        var sel = down ? new Rect(start, cur) : hover;
        if (sel.Width < 1 || sel.Height < 1)
        {
            dim.Data = full; frame.Visibility = tag.Visibility = Visibility.Collapsed; return;
        }
        dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(sel));
        Canvas.SetLeft(frame, sel.X - 1); Canvas.SetTop(frame, sel.Y - 1);
        frame.Width = sel.Width + 2; frame.Height = sel.Height + 2; frame.Visibility = Visibility.Visible;

        tagText.Text = $"{(int)sel.Width} × {(int)sel.Height}";
        Canvas.SetLeft(tag, sel.X); Canvas.SetTop(tag, sel.Y > 28 ? sel.Y - 28 : sel.Y + 4);
        tag.Visibility = Visibility.Visible;
    }
    #endregion
}
