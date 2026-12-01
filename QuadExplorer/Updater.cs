using System.Diagnostics;
using System.Text;
using Windows.ApplicationModel.DataTransfer;

namespace QuadExplorer;

/// <summary>업데이트 페이지에서 복사한 코드(클립보드)로 스스로 업데이트: 압축 풀기 → 빌드 → 다시 실행</summary>
public static class Updater
{
    const string Script = """
param($Root, $Zip, $AppPid)
$Host.UI.RawUI.WindowTitle = "쿼드 탐색기 업데이트"
"앱이 닫히길 기다리는 중..."
try { Wait-Process -Id $AppPid -Timeout 15 -ErrorAction SilentlyContinue } catch {}
Set-Location $Root
Expand-Archive $Zip -DestinationPath . -Force
$env:DOTNET_ROOT = "$env:LOCALAPPDATA\Microsoft\dotnet"
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
"빌드 중... (보통 10~30초)"
dotnet build QuadExplorer\QuadExplorer.csproj -c Debug -o _out -v:minimal -clp:ErrorsOnly *> _build\build.log
if ($LASTEXITCODE) {
  Get-Content _build\build.log
  Get-Content _build\build.log | Set-Clipboard
  ""
  "=== 빌드 실패: 오류가 클립보드에 복사됐어요. Claude 채팅에 Ctrl+V로 붙여넣어 주세요 ==="
  "(이전 버전 앱을 다시 켭니다)"
  Start-Process "$Root\_out\QuadExplorer.exe"
  Read-Host "Enter를 누르면 이 창이 닫혀요"
  exit 1
}
$w = New-Object -ComObject WScript.Shell
foreach ($l in @("$env:APPDATA\Microsoft\Windows\Start Menu\Programs\쿼드 탐색기.lnk", "$([Environment]::GetFolderPath('Desktop'))\쿼드 탐색기.lnk")) {
  $s = $w.CreateShortcut($l); $s.TargetPath = "$Root\_out\QuadExplorer.exe"; $s.WorkingDirectory = "$Root\_out"; $s.IconLocation = "$Root\_out\QuadExplorer.exe,0"; $s.Save()
}
Start-Process "$Root\_out\QuadExplorer.exe"
"=== 업데이트 완료 ==="
Start-Sleep 2
""";

    /// <summary>성공하면 null (앱을 닫아야 함), 실패하면 사용자에게 보여줄 메시지</summary>
    public static async Task<string?> StartFromClipboard()
    {
        var content = Clipboard.GetContent();
        if (!content.Contains(StandardDataFormats.Text)) return "클립보드에 업데이트 코드가 없어요. 업데이트 페이지에서 [코드 데이터 복사]를 먼저 누르세요.";
        var text = (await content.GetTextAsync()).Trim();
        byte[] data;
        try { data = Convert.FromBase64String(text); }
        catch { return "클립보드 내용이 업데이트 코드가 아니에요. 업데이트 페이지에서 [코드 데이터 복사]를 다시 누르세요."; }
        if (data.Length < 4 || data[0] != (byte)'P' || data[1] != (byte)'K') return "클립보드 내용이 업데이트 코드가 아니에요.";

        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        if (!File.Exists(Path.Combine(root, "QuadExplorer", "QuadExplorer.csproj"))) return "프로젝트 폴더를 찾을 수 없어요: " + root;

        var zip = Path.Combine(Path.GetTempPath(), "qe_update.zip");
        var ps = Path.Combine(Path.GetTempPath(), "qe_update.ps1");
        File.WriteAllBytes(zip, data);
        File.WriteAllText(ps, Script, new UTF8Encoding(true));
        Log.Trace($"update start: {data.Length} bytes → {root}");
        Process.Start(new ProcessStartInfo("powershell.exe",
            $"-NoProfile -ExecutionPolicy Bypass -File \"{ps}\" -Root \"{root}\" -Zip \"{zip}\" -AppPid {Environment.ProcessId}")
        { UseShellExecute = true });
        return null;
    }
}
