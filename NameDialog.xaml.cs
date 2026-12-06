using System.Windows;

namespace QuickCapture;

/// <summary>저장할 파일 이름 입력창</summary>
public partial class NameDialog : Window
{
    public string FileName => Box.Text.Trim().Length > 0 ? Box.Text.Trim() : "capture";

    public NameDialog(string defaultName)
    {
        InitializeComponent();
        Box.Text = defaultName;
        SourceInitialized += (_, _) => Native.DarkTitle(this);
        Loaded += (_, _) => { Box.Focus(); Box.SelectAll(); };   // 열자마자 바로 타이핑 가능
    }

    void Ok_Click(object s, RoutedEventArgs e) => DialogResult = true;
}
