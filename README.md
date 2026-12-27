# QuickCapture

항상 화면 위에 떠 있다가, 필요한 순간 바로 찍는 가벼운 **Windows 화면 캡쳐 도구**입니다.
프로그램이 메모리에 상주하므로 앱을 새로 띄우는 대기 시간 없이 누르는 즉시 캡쳐됩니다.

WPF (.NET 10) · 다크 테마 · Windows 10/11

![QuickCapture 편집 화면: 사각형·선·모자이크·블러 도구와 시작 화면](docs/screenshot.png)

## 다운로드

[**QuickCapture.msi 내려받기**](https://keisoft.kr/quickcapture/) · 소개 페이지: <https://keisoft.kr/quickcapture/>

- 관리자 권한 불필요 (현재 사용자 전용, `%LocalAppData%\Programs\QuickCapture`에 설치)
- .NET 런타임 포함 (self-contained)
- 설치가 끝나면 바로 실행되고, Windows 시작 시 자동 실행이 기본으로 켜집니다 (아이콘 우클릭 메뉴에서 끌 수 있음)
- 서명되지 않은 설치 파일이라 처음 실행할 때 SmartScreen 경고가 나올 수 있습니다

## 주요 기능

| 기능 | 설명 |
|---|---|
| 떠 있는 아이콘 | 항상 위에 표시. 클릭 = 캡쳐, 드래그 = 이동, 우클릭 = 메뉴 |
| 한 번에 선택 | 드래그하면 영역, 클릭하면 마우스 아래 창이 캡쳐됨 |
| 메뉴·툴팁 캡쳐 | 선택 화면을 띄우기 **전에** 먼저 화면을 찍어, 클릭하면 사라지는 메뉴/툴팁도 담김 |
| 전역 단축키 | `PrtSc`, `Ctrl+Shift+X` (Alt 는 열린 메뉴를 닫아버려 사용하지 않음) |
| GIF / MP4 녹화 | 아이콘(또는 트레이) 우클릭 → `GIF / MP4 녹화` → 영역 선택 → 녹화 시작. `■ 정지` 버튼이나 `PrtSc` 로 멈추면 `저장폴더\녹화\rec_날짜_시간.gif/.mp4` 두 파일이 만들어짐. 최대 60초, 마우스 커서 포함, 녹화 영역을 빨간 테두리로 계속 표시하고, 테두리와 조작 막대는 녹화에 찍히지 않음. 외부 프로그램 불필요 |
| 간단 편집 | 사각형, 선, 모자이크, 블러 / 색·굵기 지정 / 도형 선택·이동·삭제 / 되돌리기 |
| 자동 저장 | 캡쳐하자마자 `저장폴더\자동저장\auto_날짜_시간.png` 로 저장 (기본 켜짐). 오래된 자동 저장 파일은 1·3·7(기본)·30일 뒤 삭제하거나 계속 유지하도록 선택. 직접 이름 붙여 저장한 파일은 삭제되지 않음 |
| 저장·복사 | `Ctrl+S` 이름 입력 후 PNG 저장, `Ctrl+C` 클립보드 복사, `Ctrl+O` 저장 폴더 열기 |
| 그림판 연동 | 편집한 이미지를 그림판으로 바로 열기 |
| 트레이 아이콘 | 좌클릭 = 캡쳐, 우클릭 = 메뉴 |
| 자동 실행 | Windows 시작 시 자동 실행 토글 |
| 모니터별 DPI | PerMonitorV2 지원, 멀티 모니터 대응 |

## 사용법

1. 떠 있는 아이콘을 클릭하거나 `PrtSc` 를 누릅니다.
2. 영역을 드래그하거나 창을 클릭합니다. 취소는 `Esc`.
3. 필요하면 도형·모자이크·블러를 넣습니다.
4. `Ctrl+S` 로 이름을 정하고 `Enter`. 기본 저장 폴더는 `내 사진\QuickCapture` 입니다 (메뉴에서 변경 가능).

## 단축키

| 키 | 동작 |
|---|---|
| `PrtSc` / `Ctrl+Shift+X` | 캡쳐 시작 |
| `Esc` | 캡쳐 취소 / 편집창 닫기 |
| `Ctrl+S` | 이름 입력 후 PNG 저장 |
| `Ctrl+C` | 편집한 이미지를 클립보드에 복사 |
| `Ctrl+O` | 저장 폴더 열기 (저장한 파일 선택) |
| `Ctrl+Z` | 되돌리기 (그리기·이동·삭제) |
| `Delete` | 선택한 도형 삭제 |
| `Shift` + 선 드래그 | 가로/세로 직선으로 고정 |

## 빌드

필요한 것: Windows 10 2004 이상, [.NET 10 SDK](https://dotnet.microsoft.com/download)

```powershell
# 실행
dotnet run

# 단일 exe 로 게시 (런타임 포함)
dotnet publish QuickCapture.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
```

### MSI 설치 파일 만들기

[WiX Toolset 6](https://wixtoolset.org/) 이 필요합니다. 위에서 `dist\QuickCapture.exe` 를 먼저 만든 뒤:

```powershell
dotnet tool install --global wix
cd installer
wix build Product.wxs -o ..\QuickCapture.msi
```

## 구조

```
Recorder.cs             GIF/MP4 녹화·인코딩 (Windows 내장 H.264 인코더)
RecordBar.cs            녹화 중 조작 막대 (정지/취소)
Core.cs                 설정(settings.json), 자동 실행(레지스트리), Win32/DWM/화면 캡쳐
FloatWindow.xaml(.cs)   떠 있는 아이콘, 메뉴, 트레이, 전역 단축키
OverlayWindow.cs        영역/창 선택 오버레이
PreviewWindow.xaml(.cs) 편집창 (도형, 모자이크/블러, 저장/복사)
NameDialog.xaml(.cs)    파일 이름 입력창
installer/Product.wxs   WiX MSI 정의
index.html              소개 페이지
```

## 동작 메모

- 캡쳐는 `Graphics.CopyFromScreen` 으로 가상 화면 전체를 한 번에 복사한 뒤 오버레이를 띄웁니다.
- 창 선택은 `EnumWindows` + DWM 확장 프레임 경계(그림자 제외)로 판별하며, 숨겨진 가상 데스크톱 창은 제외합니다.
- 설정(`settings.json`)은 exe 옆에 저장됩니다. 제거 시 함께 삭제됩니다.

## 라이선스

[MIT](LICENSE)
