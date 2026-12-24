!include "LogicLib.nsh"
!include "FileFunc.nsh"

!macro NSIS_HOOK_PREINSTALL
  ; Update Center of the previous WPF edition launches Setup with --wait-pid <PID>.
  ; Wait for that process to exit before files are replaced.
  ${GetParameters} $R8
  ClearErrors
  ${GetOptions} $R8 "--wait-pid" $R9
  ${IfNot} ${Errors}
    ${If} $R9 != ""
      DetailPrint "Waiting for the running Polar Uninstaller to close..."
      System::Call 'kernel32::OpenProcess(i 0x00100000, i 0, i $R9) i .r0'
      ${If} $r0 != 0
        System::Call 'kernel32::WaitForSingleObject(i r0, i 30000) i .r1'
        System::Call 'kernel32::CloseHandle(i r0)'
      ${EndIf}
      Sleep 1200
    ${EndIf}
  ${EndIf}
  ; Make sure neither the old WPF app nor this edition keeps files locked.
  nsExec::ExecToLog 'taskkill /IM PolarUninstaller.exe /F'
  Sleep 800
!macroend

!macro NSIS_HOOK_POSTINSTALL
  ; Replace the old WPF-era uninstall entry and shortcuts so only one entry remains.
  SetRegView 64
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PolarUninstallerWpfRust"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PolarUninstallerWpfRust"
  SetRegView 32
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PolarUninstallerWpfRust"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PolarUninstallerWpfRust"
  SetRegView default
  Delete "$SMPROGRAMS\Polar Uninstaller (WPF)\Polar Uninstaller.lnk"
  RMDir "$SMPROGRAMS\Polar Uninstaller (WPF)"
  ; Obsolete top-level shortcut left by earlier portable/WPF installs.
  Delete "$SMPROGRAMS\Polar Uninstaller.lnk"
  Delete "$DESKTOP\Polar Uninstaller (WPF).lnk"
  Delete "$INSTDIR\Polar Uninstaller.exe"
  Delete "$INSTDIR\PolarLogo-v144-crisp.ico"
  Delete "$INSTDIR\PolarLogo-v144-large.ico"
  Delete "$INSTDIR\PolarLogo-v144.ico"
  Delete "$INSTDIR\PolarLogo-v142.ico"
  ; Remove the per-user shortcut and folder created by the WPF installer.
  SetShellVarContext current
  Delete "$SMPROGRAMS\Polar Uninstaller\Polar Uninstaller.lnk"
  RMDir "$SMPROGRAMS\Polar Uninstaller"
  Delete "$SMPROGRAMS\Polar Uninstaller.lnk"
  Delete "$DESKTOP\Polar Uninstaller (WPF).lnk"
  ; Old WPF caches/settings lived in Roaming; the current app uses LocalAppData.
  RMDir /r "$APPDATA\PolarUninstaller"
  SetShellVarContext all
!macroend

!macro NSIS_HOOK_PREUNINSTALL
  nsExec::ExecToLog 'taskkill /IM PolarUninstaller.exe /F'
  Sleep 600
!macroend

!macro NSIS_HOOK_POSTUNINSTALL
  SetRegView 64
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PolarUninstallerWpfRust"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PolarUninstallerWpfRust"
  SetRegView 32
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PolarUninstallerWpfRust"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\PolarUninstallerWpfRust"
  SetRegView default
  Delete "$SMPROGRAMS\Polar Uninstaller (WPF)\Polar Uninstaller.lnk"
  RMDir "$SMPROGRAMS\Polar Uninstaller (WPF)"
  Delete "$DESKTOP\Polar Uninstaller (WPF).lnk"
!macroend
