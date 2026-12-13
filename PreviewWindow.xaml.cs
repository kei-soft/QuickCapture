using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace QuickCapture;

enum Tool { Rect, Line, Mosaic, Blur, Select }

public partial class PreviewWindow : Window
{
    #region 필드
    readonly BitmapSource img;
    readonly Settings cfg;
    static readonly string[] Palette = { "#EF4444", "#F97316", "#FACC15", "#22C55E", "#3B82F6", "#A855F7", "#FFFFFF", "#000000" };
    Color color = (Color)ColorConverter.ConvertFromString("#EF4444");
    string? savedPath;
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    Point? anchor;                               // 드래그 시작점 (이미지 픽셀 좌표)
    Shape? live;                                 // 새로 그리는 중인 도형
    FrameworkElement? selected;                  // 선택된 도형
    bool dragging; Point dragLast; Vector dragTotal;   // 선택 도형 이동 중 상태
    readonly Stack<Action> undo = new();         // 되돌리기: 추가/삭제/이동 각각을 되돌리는 동작을 쌓아둠
    BitmapSource? mosaicSrc, blurSrc;            // 모자이크/블러 처리된 전체 이미지 (처음 쓸 때 한 번만 생성)
    #endregion

    internal PreviewWindow(BitmapSource img, Settings cfg)
    {
        InitializeComponent();
        this.img = img; this.cfg = cfg;
        SourceInitialized += (_, _) => Native.DarkTitle(this);
        Loaded += (_, _) => FixDpi(VisualTreeHelper.GetDpi(this));

        Pic.Source = img; Doc.Width = img.PixelWidth; Doc.Height = img.PixelHeight;

        // 창 크기: 이미지에 맞추되 너무 크거나 작지 않게
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Width = Math.Clamp(img.PixelWidth / dpi + 40, 860, 1500);
        Height = Math.Clamp(img.PixelHeight / dpi, 240, 800) + 130;

        BuildSwatches();
        HexBox.TextChanged += (_, _) => TryParseHex();
        foreach (var r in new[] { RectTool, LineTool, MosaicTool, BlurTool, SelectTool }) r.Checked += (_, _) => ToolChanged();
        toastTimer.Tick += (_, _) => { Toast.Visibility = Visibility.Collapsed; toastTimer.Stop(); };

        try { Clipboard.SetImage(img); } catch { }   // 캡쳐 즉시 클립보드 복사 (다른 프로그램이 점유 중이면 무시)

        // 캡쳐 즉시 자동 저장 (설정에서 끌 수 있음). 저장 후 Ctrl+O 로 열면 이 파일이 선택된다
        if (cfg.AutoSave && AutoSaver.Save(img, cfg) is { } auto)
        {
            savedPath = auto;
            ShowToast("✓ 자동 저장됨 — " + System.IO.Path.GetFileName(auto) + "   (Ctrl+S 로 이름 지정 저장)");
        }
    }

    protected override void OnDpiChanged(DpiScale o, DpiScale n) { base.OnDpiChanged(o, n); FixDpi(n); }
    void FixDpi(DpiScale d) => DpiFix.ScaleX = DpiFix.ScaleY = 1.0 / d.DpiScaleX;

    #region 색 선택
    void BuildSwatches()
    {
        foreach (var hex in Palette)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var dot = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(2, 0, 2, 0),
                Background = new SolidColorBrush(c), BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
                Cursor = Cursors.Hand, Tag = c
            };
            dot.MouseLeftButtonUp += (_, _) => SetColor(c, true);
            Swatches.Children.Add(dot);
        }
        SetColor(color, false);
    }

    void SetColor(Color c, bool updateHex)
    {
        color = c;
        if (updateHex) HexBox.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        foreach (Border b in Swatches.Children)   // 선택된 색에 흰 테두리
            b.BorderBrush = (Color)b.Tag == c ? Brushes.White : Brushes.Transparent;
    }

    void TryParseHex()
    {
        try { SetColor((Color)ColorConverter.ConvertFromString(HexBox.Text.Trim()), false); }
        catch { /* 입력 중인 불완전한 값은 무시 */ }
    }
    #endregion

    #region 도구 선택
    Tool CurTool =>
        SelectTool.IsChecked == true ? Tool.Select :
        MosaicTool.IsChecked == true ? Tool.Mosaic :
        BlurTool.IsChecked == true ? Tool.Blur :
        LineTool.IsChecked == true ? Tool.Line : Tool.Rect;

    void ToolChanged()
    {
        Draw.Cursor = CurTool == Tool.Select ? Cursors.Arrow : Cursors.Cross;
        Select(null);
    }
    #endregion

    #region 모자이크 / 블러 원본 만들기
    int W => img.PixelWidth;
    int H => img.PixelHeight;

    /// <summary>원본을 작게 줄였다가 다시 키워 블록(모자이크) 이미지를 만든다</summary>
    BitmapSource MosaicSrc()
    {
        if (mosaicSrc != null) return mosaicSrc;
        int block = Math.Max(8, Math.Max(W, H) / 100);
        var small = new TransformedBitmap(img, new ScaleTransform(1.0 / block, 1.0 / block));
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.NearestNeighbor);   // 키울 때 뭉개지지 않고 네모 블록으로
        using (var dc = dv.RenderOpen()) dc.DrawImage(small, new Rect(0, 0, W, H));
        return mosaicSrc = RenderToBitmap(dv);
    }

    /// <summary>원본 전체에 가우시안 블러를 적용한 이미지</summary>
    BitmapSource BlurSrc()
    {
        if (blurSrc != null) return blurSrc;
        var dv = new DrawingVisual
        {
            Effect = new BlurEffect { Radius = Math.Max(8, Math.Max(W, H) / 120), KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality }
        };
        using (var dc = dv.RenderOpen()) dc.DrawImage(img, new Rect(0, 0, W, H));
        return blurSrc = RenderToBitmap(dv);
    }

    BitmapSource RenderToBitmap(Visual v)
    {
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(v); rtb.Freeze();
        return rtb;
    }

    /// <summary>모자이크/블러 사각형이 "자기 위치 아래의 원본 영역"을 보여주도록 브러시 영역을 맞춘다</summary>
    void SetViewbox(Rectangle r)
    {
        ((ImageBrush)r.Fill).Viewbox = new Rect(Canvas.GetLeft(r) / W, Canvas.GetTop(r) / H,
            Math.Max(r.Width, 0) / W, Math.Max(r.Height, 0) / H);
    }
    #endregion

    #region 도형 그리기 (사각형 / 선 / 모자이크 / 블러)
    Point Clamp(Point p) => new(Math.Clamp(p.X, 0, W), Math.Clamp(p.Y, 0, H));   // 이미지 밖으로 나가지 않게

    Shape MakeShape()
    {
        var t = CurTool;
        if (t is Tool.Mosaic or Tool.Blur)
        {
            var src = t == Tool.Mosaic ? MosaicSrc() : BlurSrc();
            return new Rectangle
            {   // Tag 에 종류를 넣어 두면 이동/선택 때 일반 사각형과 구분할 수 있음
                Tag = t,
                Fill = new ImageBrush(src) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.RelativeToBoundingBox }
            };
        }
        Shape s = t == Tool.Line ? new Line() : new Rectangle();
        s.Stroke = new SolidColorBrush(color);
        s.StrokeThickness = Thick.Value;
        s.StrokeStartLineCap = s.StrokeEndLineCap = PenLineCap.Round;
        s.StrokeLineJoin = PenLineJoin.Round;
        return s;
    }

    void Draw_Down(object s, MouseButtonEventArgs e)
    {
        var p = Clamp(e.GetPosition(Draw));
        if (CurTool == Tool.Select)
        {
            Select(HitItem(p));
            if (selected != null) { dragging = true; dragLast = p; dragTotal = new Vector(); Draw.CaptureMouse(); }
            return;
        }
        Select(null);
        anchor = p; live = MakeShape(); Draw.Children.Add(live);
        Draw.CaptureMouse();
        UpdateShape(p);
    }

    void Draw_Move(object s, MouseEventArgs e)
    {
        var p = Clamp(e.GetPosition(Draw));
        if (dragging && selected != null)
        {
            var d = p - dragLast;
            MoveBy(selected, d.X, d.Y); dragLast = p; dragTotal += d;
            Select(selected);                    // 점선 테두리 위치 갱신
        }
        else if (anchor != null) UpdateShape(p);
    }

    void Draw_Up(object s, MouseButtonEventArgs e)
    {
        Draw.ReleaseMouseCapture();
        if (dragging)
        {
            dragging = false;
            if (selected is { } el && dragTotal.Length > 0) { var t = dragTotal; undo.Push(() => MoveBy(el, -t.X, -t.Y)); }
            return;
        }
        if (live == null || anchor == null) return;
        if ((Clamp(e.GetPosition(Draw)) - anchor.Value).Length < 2) Draw.Children.Remove(live);   // 클릭만 하고 끝난 점은 버림
        else { var el = live; undo.Push(() => Draw.Children.Remove(el)); }
        anchor = null; live = null;
    }

    void UpdateShape(Point p)
    {
        var a = anchor!.Value;
        // Shift 를 누른 채 선을 그리면 더 많이 움직인 쪽(가로/세로)으로만 고정
        if (live is Line && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            if (Math.Abs(p.X - a.X) >= Math.Abs(p.Y - a.Y)) p.Y = a.Y; else p.X = a.X;
        }
        if (live is Line l) { l.X1 = a.X; l.Y1 = a.Y; l.X2 = p.X; l.Y2 = p.Y; }
        else if (live is Rectangle r)
        {
            Canvas.SetLeft(r, Math.Min(a.X, p.X)); Canvas.SetTop(r, Math.Min(a.Y, p.Y));
            r.Width = Math.Abs(a.X - p.X); r.Height = Math.Abs(a.Y - p.Y);
            if (r.Tag is Tool) SetViewbox(r);
        }
    }
    #endregion

    #region 선택 / 이동 / 삭제 / 되돌리기
    static Rect Bounds(FrameworkElement e)
    {
        if (e is Line l)
        {
            var b = new Rect(new Point(l.X1, l.Y1), new Point(l.X2, l.Y2));
            b.Inflate(l.StrokeThickness / 2, l.StrokeThickness / 2);
            return b;
        }
        return new Rect(Canvas.GetLeft(e), Canvas.GetTop(e), e.Width, e.Height);
    }

    static double DistToSegment(Point p, Point a, Point b)
    {
        var ab = b - a; double len2 = ab.LengthSquared;
        double t = len2 == 0 ? 0 : Math.Clamp(((p - a) * ab) / len2, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    /// <summary>클릭한 위치의 도형 찾기. 나중에 그린(위에 있는) 것부터 검사</summary>
    FrameworkElement? HitItem(Point p)
    {
        for (int i = Draw.Children.Count - 1; i >= 0; i--)
        {
            var e = (FrameworkElement)Draw.Children[i];
            double tol = ((e as Shape)?.StrokeThickness ?? 0) / 2 + 6;     // 얇은 선도 잡히도록 여유
            bool hit;
            if (e is Line l) hit = DistToSegment(p, new Point(l.X1, l.Y1), new Point(l.X2, l.Y2)) <= tol;
            else if (e.Tag is Tool) hit = Bounds(e).Contains(p);          // 모자이크/블러: 안쪽 어디든
            else
            {   // 일반 사각형: 테두리 근처만 (안쪽을 비워둬야 그 안의 다른 도형을 잡을 수 있음)
                var b = Bounds(e);
                bool outer = p.X >= b.Left - tol && p.X <= b.Right + tol && p.Y >= b.Top - tol && p.Y <= b.Bottom + tol;
                bool inner = p.X > b.Left + tol && p.X < b.Right - tol && p.Y > b.Top + tol && p.Y < b.Bottom - tol;
                hit = outer && !inner;
            }
            if (hit) return e;
        }
        return null;
    }

    void MoveBy(FrameworkElement e, double dx, double dy)
    {
        if (e is Line l) { l.X1 += dx; l.Y1 += dy; l.X2 += dx; l.Y2 += dy; }
        else if (e is Rectangle r)
        {
            Canvas.SetLeft(r, Canvas.GetLeft(r) + dx); Canvas.SetTop(r, Canvas.GetTop(r) + dy);
            if (r.Tag is Tool) SetViewbox(r);    // 모자이크/블러는 옮긴 위치의 원본 영역을 다시 가림
        }
    }

    void Select(FrameworkElement? el)
    {
        selected = el; Sel.Children.Clear();
        if (el == null) return;
        var b = Bounds(el); b.Inflate(5, 5);
        var box = new Rectangle
        {
            Width = b.Width, Height = b.Height, Stroke = (Brush)FindResource("AccentHoverBrush"),
            StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 }
        };
        Canvas.SetLeft(box, b.X); Canvas.SetTop(box, b.Y);
        Sel.Children.Add(box);
    }

    void DeleteSelected()
    {
        if (selected is not { } el) return;
        int idx = Draw.Children.IndexOf(el);
        Draw.Children.Remove(el); Select(null);
        undo.Push(() => Draw.Children.Insert(idx, el));   // 삭제도 되돌리기 가능
    }

    void Undo()
    {
        if (undo.Count == 0) return;
        undo.Pop()(); Select(null);
    }
    #endregion

    #region 저장 / 복사 / 그림판 / 폴더 열기
    /// <summary>도형을 합성한 원본 해상도 이미지 (선택 테두리는 제외)</summary>
    BitmapSource Render()
    {
        Sel.Visibility = Visibility.Hidden;
        try
        {
            var dv = new DrawingVisual();
            var rect = new Rect(0, 0, W, H);
            var vb = new VisualBrush(Doc)
            {   // 영역을 명시해야 캔버스 밖으로 삐져나간 요소가 있어도 크기가 변하지 않음
                Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = rect,
                ViewportUnits = BrushMappingMode.Absolute, Viewport = rect
            };
            using (var dc = dv.RenderOpen()) dc.DrawRectangle(vb, null, rect);
            var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv); rtb.Freeze();
            return rtb;
        }
        finally { Sel.Visibility = Visibility.Visible; }
    }

    void Save()
    {
        var dlg = new NameDialog(DateTime.Now.ToString("yyyyMMdd_HHmmss")) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        Directory.CreateDirectory(cfg.Folder);
        var bad = System.IO.Path.GetInvalidFileNameChars();
        var name = string.Concat(dlg.FileName.Select(c => bad.Contains(c) ? '_' : c));
        var path = System.IO.Path.Combine(cfg.Folder, name + ".png");
        for (int i = 1; File.Exists(path); i++) path = System.IO.Path.Combine(cfg.Folder, $"{name}_{i}.png");  // 덮어쓰기 방지

        var final = Render();
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(final));
        using (var fs = File.Create(path)) enc.Save(fs);
        try { Clipboard.SetImage(final); } catch { }   // 클립보드에도 편집본 반영

        savedPath = path;
        ShowToast("✓ 저장됨 — " + System.IO.Path.GetFileName(path) + "   (Ctrl+O 로 폴더 열기)");
    }

    /// <summary>그린 도형까지 합성한 이미지를 클립보드에 복사</summary>
    void Copy()
    {
        try { Clipboard.SetImage(Render()); ShowToast("✓ 클립보드에 복사됨"); }
        catch { ShowToast("복사 실패 — 다른 프로그램이 클립보드를 사용 중입니다"); }
    }

    /// <summary>도형까지 합성한 이미지를 임시 PNG 로 저장해 그림판에서 연다 (그림판은 파일로 받는 게 가장 확실)</summary>
    void OpenInPaint()
    {
        try
        {
            var tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"QuickCapture_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(Render()));
            using (var fs = File.Create(tmp)) enc.Save(fs);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("mspaint.exe", $"\"{tmp}\"") { UseShellExecute = true });
        }
        catch { ShowToast("그림판을 열지 못했습니다"); }
    }

    void ShowToast(string text)
    {
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible; toastTimer.Stop(); toastTimer.Start();
    }

    void OpenSaved()
    {
        // 저장 전이면 저장 폴더만, 저장 후엔 그 파일이 선택된 상태로 탐색기 열기
        if (savedPath != null) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{savedPath}\"");
        else { Directory.CreateDirectory(cfg.Folder); System.Diagnostics.Process.Start("explorer.exe", $"\"{cfg.Folder}\""); }
    }
    #endregion

    #region 이벤트 연결
    void Undo_Click(object s, RoutedEventArgs e) => Undo();
    void Save_Click(object s, RoutedEventArgs e) => Save();
    void Open_Click(object s, RoutedEventArgs e) => OpenSaved();
    void Copy_Click(object s, RoutedEventArgs e) => Copy();
    void Paint_Click(object s, RoutedEventArgs e) => OpenInPaint();
    void NewCapture_Click(object s, RoutedEventArgs e) => FloatWindow.Instance?.RequestCapture();   // 캡쳐 시작 시 이 창은 자동으로 닫힘

    void Window_PreviewKeyDown(object s, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        bool typing = Keyboard.FocusedElement is TextBox;      // 색 입력칸에서는 글자 편집 단축키를 그대로 둠
        if (ctrl && e.Key == Key.S) { Save(); e.Handled = true; }
        else if (ctrl && e.Key == Key.C && !typing) { Copy(); e.Handled = true; }
        else if (ctrl && e.Key == Key.O) { OpenSaved(); e.Handled = true; }
        else if (ctrl && e.Key == Key.Z && !typing) { Undo(); e.Handled = true; }
        else if (e.Key is Key.Delete or Key.Back && !typing && selected != null) { DeleteSelected(); e.Handled = true; }
        else if (e.Key == Key.Escape) Close();
    }
    #endregion
}
