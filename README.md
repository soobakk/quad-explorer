# 쿼드 탐색기 (QuadExplorer)

윈도 11 파일 탐색기와 같은 모양·동작으로, 한 창을 **1 / 2 / 4칸**으로 나눠 쓰는 파일 관리자입니다.

## 주요 기능

- 1 / 2 / 4칸 레이아웃, 칸 사이 막대로 크기 조절
- 칸마다 폴더 트리 · 탭 · 주소줄 · 검색 · 상태 표시줄
- 윈도 탐색기의 빠른 액세스(즐겨찾기) 목록을 그대로 공유
- 실제 셸 아이콘·썸네일, 보기 11단계(자세히 ~ 최대 800px), Ctrl+휠
- 복사·이동(F5/F6, 대상 칸), Ctrl+C/X/V, 칸끼리·다른 앱과 드래그 앤 드롭 — 윈도 진행 창·이름 충돌 대화상자·Ctrl+Z 그대로
- 윈도 셸 우클릭 메뉴(7-Zip, 보내기, 속성 등)
- 삭제(휴지통 / Shift+Delete 영구 삭제), 이름 바꾸기(F2), 새 폴더(Ctrl+Shift+N, 트리 우클릭)
- 옆 칸 미리보기(그림·텍스트), 용량 그래프(선버스트)
- 휴대폰(와이파이 연결·USB MTP)·클라우드 폴더 표시
- 색 구성 3종(하양 / 회색 / 검정)

## 설치

1. [Releases](../../releases)에서 `QuadExplorer_v버전_Claude.zip`을 받습니다.
2. 원하는 폴더에 압축을 풀고 `QuadExplorer.exe`를 실행합니다. 설치 과정은 없습니다.

요구 사항: Windows 10 1809 이상 / Windows 11, x64. .NET과 Windows App SDK는 zip에 들어 있습니다.

### Win+E로 열기 (선택)

[AutoHotkey v2](https://www.autohotkey.com/)가 있으면 `QuadWinE.ahk`를 `QuadExplorer.exe`가 든 폴더의 상위 폴더(`_out` 옆)에 두고 실행하세요. 스크립트 안의 경로를 실제 위치에 맞게 고쳐도 됩니다. Win+Shift+E는 원래 탐색기를 엽니다.

## 직접 빌드

.NET 8 SDK가 필요합니다.

```powershell
dotnet build QuadExplorer\QuadExplorer.csproj -c Debug -o _out
_out\QuadExplorer.exe
```

배포용:

```powershell
dotnet publish QuadExplorer\QuadExplorer.csproj -c Release -r win-x64 --self-contained true -o _dist\QuadExplorer
```

설정은 `%LOCALAPPDATA%\QuadExplorer\state.json`에 저장됩니다.

## 만든 이

이 앱은 사용자와 AI(Claude)가 함께 만들었습니다. 버전별 변경 내용은 [CHANGELOG.md](CHANGELOG.md), 빌드 정보는 [APP-INFO.json](APP-INFO.json)을 보세요.

## 라이선스

[MIT](LICENSE)
