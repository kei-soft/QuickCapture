using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuickCapture;

/// <summary>
/// 녹화 중 조작 막대: ● 시간 [■ 정지] [취소]. 녹화 영역 바로 아래(없으면 위)에 뜨고, 녹화 화면에는 찍히지 않는다.
/// </summary>
class RecordBar : Window
{
    public event Action? StopClicked, CancelClicked;
    readonly TextBlock label = new() { Foreground = Brushes.White, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    readonly Button stop, cancel;
    readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly Rect region;

    public RecordBar(ScreenRecorder rec, Rect region)
    {
        this.region = region;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; SizeToContent = SizeToContent.WidthAndHeight; WindowStartupLocation = WindowStartupLocation.Manual;

        var dot = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        stop = new Button { Content = "■ 정지", Style = (Style)Application.Current.FindResource("AccentButton"), Margin = new Thickness(0, 0, 6, 0) };
        cancel = new Button { Content = "취소" };
        stop.Click += (_, _) => StopClicked?.Invoke();
        cancel.Click += (_, _) => CancelClicked?.Invoke();

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot); row.Children.Add(label); row.Children.Add(stop); row.Children.Add(cancel);
        Content = new Border
        {
            Background = (Brush)Application.Current.FindResource("PanelBrush"), BorderBrush = (Brush)Application.Current.FindResource("BtnBrush"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 8, 10, 8), Child = row,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.5 }
        };

        tick.Tick += (_, _) =>
        {
            var t = rec.Elapsed;
            label.Text = $"녹화 중  {(int)t.TotalMinutes:00}:{t.Seconds:00} / 01:00";
        };
        label.Text = "녹화 중  00:00 / 01:00";
        SourceInitialized += (_, _) => { Native.HideFromCapture(this); Native.NoAnim(this); };
        Loaded += (_, _) => { Position(); tick.Start(); };
        Closed += (_, _) => tick.Stop();
    }

    /// <summary>변환 중 표시: 버튼을 막고 안내 문구로 바꿈</summary>
    public void SetBusy(string text)
    {
        tick.Stop(); label.Text = text; stop.IsEnabled = cancel.IsEnabled = false;
        stop.Visibility = cancel.Visibility = Visibility.Collapsed;
    }

    /// <summary>녹화 영역 아래 8px (화면 밖이면 위, 그것도 안 되면 영역 안쪽 아래)에 배치</summary>
    void Position()
    {
        double d = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int bw = (int)(ActualWidth * d), bh = (int)(ActualHeight * d);
        var (vx, vy, vw, vh) = Native.VirtualScreen();
        int x = (int)(region.X + region.Width / 2 - bw / 2.0);
        x = Math.Clamp(x, vx, vx + vw - bw);
        int y = (int)region.Bottom + 8;
        if (y + bh > vy + vh) y = (int)region.Top - bh - 8;
        if (y < vy) y = (int)region.Bottom - bh - 8;
        Native.Move(this, x, y);
    }
}

/// <summary>
/// 녹화 영역 테두리: 영역 "바로 바깥" 4px 에 빨간 사각형을 계속 표시. 클릭은 통과하고 녹화에도 찍히지 않는다.
/// </summary>
class RecordFrame : Window
{
    const int Edge = 4;                          // 테두리 두께 (물리 픽셀)
    readonly int x, y, w, h;                     // 테두리를 포함한 바깥 크기

    public RecordFrame(Rect region)
    {
        x = (int)region.X - Edge; y = (int)region.Y - Edge; w = (int)region.Width + Edge * 2; h = (int)region.Height + Edge * 2;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; WindowStartupLocation = WindowStartupLocation.Manual;
        Left = x; Top = y; Width = 100; Height = 100;

        // 물리 픽셀 크기의 캔버스를 Viewbox 로 창에 맞춰 늘림 → 모니터 배율과 무관하게 테두리가 정확히 4px
        var border = new Border
        {
            Width = w, Height = h, BorderThickness = new Thickness(Edge), CornerRadius = new CornerRadius(2),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)), Background = Brushes.Transparent, IsHitTestVisible = false
        };
        Content = new Viewbox { Stretch = Stretch.Fill, Child = border };

        SourceInitialized += (_, _) => { Native.Place(this, x, y, w, h); Native.ClickThrough(this); Native.HideFromCapture(this); Native.NoAnim(this); };
    }

    protected override void OnDpiChanged(DpiScale o, DpiScale n) { base.OnDpiChanged(o, n); Native.Place(this, x, y, w, h); }
}
