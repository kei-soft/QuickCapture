using System.Windows;

namespace QuickCapture;

public partial class App : Application
{
    static Mutex? single;   // 프로그램이 종료될 때까지 유지해야 하므로 필드로 보관

    protected override void OnStartup(StartupEventArgs e)
    {
        // 이미 실행 중이면 조용히 종료 (단축키 중복 등록 방지)
        single = new Mutex(true, "QuickCapture.SingleInstance", out bool first);
        if (!first) { Shutdown(); return; }
        base.OnStartup(e);
    }
}
