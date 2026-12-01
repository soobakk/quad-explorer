# 쿼드 탐색기 — Claude Code 안내

전체 시방서는 **SPEC.md**. 작업 전에 먼저 읽을 것. (소스 위치: `D:\AI\projects\quad-explorer`, GitHub 공개 저장소)

## 빌드·실행

- **가장 쉬운 방법**: `D:\AI\tools\quad-build-run.cmd` 실행 → 켜진 앱 종료 → `_out`으로 빌드 → 성공하면 새로 실행. 결과는 `D:\AI\tools\quad-build.log` (`exit=0`이면 성공)
- 셸이 있으면 직접 (PowerShell, 이 폴더에서):

```powershell
$env:DOTNET_ROOT = "$env:LOCALAPPDATA\Microsoft\dotnet"; $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
Stop-Process -Name QuadExplorer -ErrorAction SilentlyContinue
dotnet build QuadExplorer\QuadExplorer.csproj -c Debug -o _out -v:minimal -clp:ErrorsOnly
Start-Process _out\QuadExplorer.exe
```

- 출력은 반드시 `_out` (Win+E AutoHotkey가 `_out\QuadExplorer.exe`를 가리킴). `-o _out` 없이 빌드하면 `bin\`에만 생겨서 실제 앱엔 반영 안 됨 (11/29에 이 실수 있었음)
- 크래시 확인: `_out\trace.log`(마지막 동작), `_out\crash.log`, 네이티브 크래시는 윈도 이벤트 로그(Application Error)

## 테스트 방식 (사용자 결정, 2026-12-01)

- **AI는 수정 → 빌드 → 로그(quad-build.log, trace.log, crash.log) 확인까지만.** 화면 확인은 사용자가 직접 하고, 이상하면 캡처를 보냄
- 화면 제어·스크린샷은 토큰이 많이 들어서 쓰지 말 것. 예외: 사용자가 요청할 때, 로그로 안 잡히는 크래시 조사
- 끝나면 "무엇을 바꿨고, 화면에서 어디를 보면 되는지" 짧게 알려줄 것

## 규칙

- 한국어 UI, 윈도 11 탐색기와 똑같은 모양·동작이 기준
- 사용자 실제 파일·즐겨찾기로 테스트하지 말 것 (임시 폴더 사용)
- 셸 COM은 `Shell.cs`의 `Sta`/`StaWorker`에서만
- 소스 파일은 UTF-8 BOM + CRLF 유지
- 답은 짧고 실용적으로. 모호하면 A/B/C 선택지로 질문
- 작업 전후 `D:\AI\작업현황.md` 확인·기록, 파일 수정 전 `.ai-working` 잠금 (D:\AI\CLAUDE.md 참고)
