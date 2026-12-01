#Requires AutoHotkey v2.0
#SingleInstance Force
QuadExe := A_ScriptDir "\_out\QuadExplorer.exe"
#e:: {
    if WinExist("ahk_exe QuadExplorer.exe")
        WinActivate
    else
        Run QuadExe
}
#+e::Run "explorer.exe"
