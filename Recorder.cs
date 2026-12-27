using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuickCapture;

/// <summary>
/// 화면 영역 녹화 → GIF + MP4.
/// - 녹화 중: 15fps 로 영역을 캡쳐해 임시 파일(frames.bin)에 원본 픽셀(BGRX)을 이어 붙여 저장 (메모리를 쓰지 않음)
/// - 정지 후: 같은 프레임으로 MP4(Windows 내장 H.264 인코더)와 GIF 를 만든다. 외부 프로그램(ffmpeg 등) 불필요
/// </summary>
sealed class ScreenRecorder : IDisposable
{
    #region 설정값
    public const int Fps = 15;                    // 캡쳐 프레임률
    public const int MaxSeconds = 60;             // 최대 녹화 시간 (넘으면 자동 정지)
    const long MaxBytes = 2L << 30;               // 임시 파일 최대 2GB (큰 영역 보호)
    const int GifFps = 10, GifMaxWidth = 720;     // GIF 는 용량 때문에 프레임률/가로폭을 줄임
    #endregion

    readonly int x, y, w, h;                      // 녹화 영역 (물리 픽셀, 가로·세로 짝수 — H.264 조건)
    readonly string dir, bin;
    readonly List<long> times = new();            // 프레임별 시각(ms)
    readonly Stopwatch sw = new();
    Thread? th; volatile bool stop;

    /// <summary>시간/용량 제한에 도달해 스스로 멈췄을 때 (UI 스레드가 아닐 수 있음)</summary>
    public event Action? LimitReached;
    public TimeSpan Elapsed => sw.Elapsed;
    public int FrameCount => times.Count;
    int FrameBytes => w * h * 4;

    public ScreenRecorder(int x, int y, int w, int h)
    {
        this.x = x; this.y = y; this.w = Math.Max(16, w & ~1); this.h = Math.Max(16, h & ~1);
        dir = Path.Combine(Path.GetTempPath(), "QuickCapture_rec_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        bin = Path.Combine(dir, "frames.bin");
    }

    #region 녹화
    public void Start()
    {
        sw.Start();
        th = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        th.Start();
    }

    public void Stop()
    {
        stop = true; th?.Join(); sw.Stop();
    }

    void Loop()
    {
        using var fs = new FileStream(bin, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        var buf = new byte[FrameBytes];
        while (!stop)
        {
            long due = times.Count * 1000L / Fps, now = sw.ElapsedMilliseconds;
            if (now < due) { Thread.Sleep((int)Math.Max(1, due - now)); continue; }

            g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
            DrawCursor(g);
            var d = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, bmp.PixelFormat);
            try { Marshal.Copy(d.Scan0, buf, 0, buf.Length); } finally { bmp.UnlockBits(d); }
            fs.Write(buf, 0, buf.Length);
            times.Add(now);

            if (times.Count >= MaxSeconds * Fps || fs.Length > MaxBytes) { stop = true; LimitReached?.Invoke(); }
        }
    }
    #endregion

    #region 마우스 커서 그리기 (CopyFromScreen 은 커서를 찍지 않음)
    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public PT pt; }
    [StructLayout(LayoutKind.Sequential)] struct ICONINFO { public bool fIcon; public int xHot, yHot; public IntPtr hbmMask, hbmColor; }
    [DllImport("user32")] static extern bool GetCursorInfo(ref CURSORINFO ci);
    [DllImport("user32")] static extern bool GetIconInfo(IntPtr h, out ICONINFO ii);
    [DllImport("user32")] static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr h, int cx, int cy, int step, IntPtr br, int flags);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr o);

    void DrawCursor(System.Drawing.Graphics g)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & 1) == 0) return;      // 1 = 커서 표시 중
        int hx = 0, hy = 0;
        if (GetIconInfo(ci.hCursor, out var ii))
        {
            hx = ii.xHot; hy = ii.yHot;
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }
        var hdc = g.GetHdc();
        try { DrawIconEx(hdc, ci.pt.X - x - hx, ci.pt.Y - y - hy, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3 /*DI_NORMAL*/); }
        finally { g.ReleaseHdc(hdc); }
    }
    #endregion

    #region 인코딩: basePath + ".mp4" / ".gif"
    public async Task EncodeAsync(string basePath)
    {
        if (times.Count < 2) throw new InvalidOperationException("녹화된 프레임이 너무 적습니다 (1초 이상 녹화하세요)");
        Directory.CreateDirectory(Path.GetDirectoryName(basePath)!);
        await EncodeMp4(basePath + ".mp4");
        EncodeGif(basePath + ".gif");
    }

    /// <summary>MediaStreamSource 로 프레임을 공급하고 Windows 내장 MediaTranscoder 가 H.264/MP4 로 인코딩</summary>
    async Task EncodeMp4(string path)
    {
        try { await EncodeMp4(path, true); }
        catch (COMException) { await EncodeMp4(path, false); }    // 하드웨어 인코더가 안 되는 PC 는 소프트웨어 인코더로 재시도
    }

    async Task EncodeMp4(string path, bool hardware)
    {
        using var inp = new FileStream(bin, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        var props = Windows.Media.MediaProperties.VideoEncodingProperties.CreateUncompressed(
            Windows.Media.MediaProperties.MediaEncodingSubtypes.Bgra8, (uint)w, (uint)h);
        props.FrameRate.Numerator = Fps; props.FrameRate.Denominator = 1;
        var mss = new Windows.Media.Core.MediaStreamSource(new Windows.Media.Core.VideoStreamDescriptor(props)) { BufferTime = TimeSpan.Zero };

        int idx = 0;
        mss.Starting += (_, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
        mss.SampleRequested += (_, e) =>
        {
            if (idx >= times.Count) { e.Request.Sample = null; return; }      // null = 끝
            var src = new byte[FrameBytes];
            inp.ReadExactly(src);
            // Media Foundation 의 RGB 프레임은 "아래→위" 순서라서 줄 순서를 뒤집어 줘야 하고, 알파는 불투명으로 채운다
            // (인코더가 비동기로 쓰므로 프레임마다 새 버퍼)
            var data = new byte[FrameBytes]; int stride = w * 4;
            for (int row = 0; row < h; row++)
                Buffer.BlockCopy(src, (h - 1 - row) * stride, data, row * stride, stride);
            for (int i = 3; i < data.Length; i += 4) data[i] = 255;
            var s = Windows.Media.Core.MediaStreamSample.CreateFromBuffer(data.AsBuffer(), TimeSpan.FromMilliseconds(times[idx]));
            s.Duration = TimeSpan.FromMilliseconds(idx + 1 < times.Count ? times[idx + 1] - times[idx] : 1000 / Fps);
            idx++;
            e.Request.Sample = s;
        };

        var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(Windows.Media.MediaProperties.VideoEncodingQuality.HD1080p);
        profile.Audio = null;
        profile.Video.Width = (uint)w; profile.Video.Height = (uint)h;
        profile.Video.FrameRate.Numerator = Fps; profile.Video.FrameRate.Denominator = 1;
        profile.Video.Bitrate = (uint)Math.Clamp((long)w * h * Fps / 4, 1_000_000L, 20_000_000L);

        using var outFs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite);
        using var ras = outFs.AsRandomAccessStream();
        var tc = new Windows.Media.Transcoding.MediaTranscoder { HardwareAccelerationEnabled = hardware };
        var prep = await tc.PrepareMediaStreamSourceTranscodeAsync(mss, ras, profile).AsTask();
        if (!prep.CanTranscode) throw new InvalidOperationException("MP4 변환을 할 수 없습니다: " + prep.FailureReason);
        await prep.TranscodeAsync().AsTask();
    }

    /// <summary>GIF: 프레임을 줄이고(10fps, 가로 720 이하) WPF 인코더로 저장한 뒤, 프레임 지연 시간과 무한 반복 정보를 직접 끼워 넣음</summary>
    void EncodeGif(string path)
    {
        using var inp = new FileStream(bin, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        var picks = new List<int>(); long target = 0;
        for (int i = 0; i < times.Count; i++)
            if (times[i] >= target) { picks.Add(i); target += 1000 / GifFps; if (times[i] >= target) target = times[i] + 1000 / GifFps; }

        double sc = Math.Min(1.0, (double)GifMaxWidth / w);
        var enc = new GifBitmapEncoder();
        var buf = new byte[FrameBytes];
        foreach (var i in picks)
        {
            inp.Seek((long)i * FrameBytes, SeekOrigin.Begin);
            inp.ReadExactly(buf);
            BitmapSource src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, buf, w * 4);
            if (sc < 1) src = new TransformedBitmap(src, new ScaleTransform(sc, sc));
            src.Freeze();
            enc.Frames.Add(BitmapFrame.Create(src));
        }
        byte[] raw;
        using (var ms = new MemoryStream()) { enc.Save(ms); raw = ms.ToArray(); }

        // WPF 인코더는 지연 시간/반복 정보를 쓰지 않아서(0 지연, 1회 재생) GIF 구조를 따라가며 프레임마다 GCE 를 삽입한다
        using var o = new MemoryStream();
        int at = 13 + ((raw[10] & 0x80) != 0 ? 3 * (1 << ((raw[10] & 7) + 1)) : 0);     // 헤더 + 전역 팔레트
        o.Write(raw, 0, at);
        o.Write(new byte[] { 0x21, 0xFF, 0x0B, (byte)'N', (byte)'E', (byte)'T', (byte)'S', (byte)'C', (byte)'A', (byte)'P', (byte)'E', (byte)'2', (byte)'.', (byte)'0', 0x03, 0x01, 0x00, 0x00, 0x00 });  // 무한 반복
        int k = 0;
        while (at < raw.Length && raw[at] != 0x3B)
        {
            int start = at;
            if (raw[at] == 0x21)                                   // 기존 확장 블록(있다면 그대로 건너뜀)
            {
                at += 2; while (raw[at] != 0) at += raw[at] + 1; at++;
                continue;
            }
            if (raw[at] != 0x2C) break;                            // 이미지 블록이 아니면 중단
            long cur = times[picks[Math.Min(k, picks.Count - 1)]];
            long next = k + 1 < picks.Count ? times[picks[k + 1]] : cur + 1000 / GifFps;
            ushort delay = (ushort)Math.Max(2, (next - cur) / 10);  // 1/100초 단위
            o.Write(new byte[] { 0x21, 0xF9, 0x04, 0x04 /*복원 안 함, 투명 없음*/, (byte)(delay & 0xFF), (byte)(delay >> 8), 0, 0 });
            byte packed = raw[at + 9]; at += 10;
            if ((packed & 0x80) != 0) at += 3 * (1 << ((packed & 7) + 1));   // 프레임 팔레트
            at++;                                                           // LZW 최소 코드 크기
            while (raw[at] != 0) at += raw[at] + 1; at++;                    // 데이터 블록들
            o.Write(raw, start, at - start); k++;
        }
        o.WriteByte(0x3B);
        File.WriteAllBytes(path, o.ToArray());
    }
    #endregion

    public void Dispose()
    {
        stop = true;
        try { Directory.Delete(dir, true); } catch { }
    }
}
