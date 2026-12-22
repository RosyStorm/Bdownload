; Build via build-installer.ps1 with UTF-8 input and a verified portable NSIS.
Unicode true
RequestExecutionLevel user
ManifestDPIAware true
ManifestSupportedOS Win10
!ifdef SMOKE_ID
  ; Test the same payload and uninstall logic without an extra LZMA build.
  SetCompress off
!else
  SetCompressor /SOLID lzma
!endif
SetDateSave off
Name "Bdownload"
Caption "安装 Bdownload"
UninstallCaption "卸载 Bdownload"
BrandingText "Bdownload  ${VERSION}   ·   Windows x64"
OutFile "${WORK}\Bdownload-Setup-${VERSION}-x64.exe"
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductName" "Bdownload"
VIAddVersionKey /LANG=2052 "CompanyName" "Bdownload"
VIAddVersionKey /LANG=2052 "LegalCopyright" "Bdownload"
VIAddVersionKey /LANG=2052 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "FileVersion" "${VERSION}.0"
VIAddVersionKey /LANG=2052 "FileDescription" "Bdownload 安装程序"

!include MUI2.nsh
!include x64.nsh
!include WinVer.nsh
!include Win\COM.nsh
!ifdef SMOKE_ID
  !define KEY "Software\Bdownload.SetupTest.${SMOKE_ID}"
!else
  !define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\RosyStorm.Bdownload"
  !define DEST "$LOCALAPPDATA\Programs\Bdownload"
!endif

!define MUI_ICON "..\src\Logo.ico"
!define MUI_UNICON "..\src\Logo.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "${WORK}\wizard.bmp"
!define MUI_WELCOMEFINISHPAGE_BITMAP_STRETCH "FitControl"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "${WORK}\wizard.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP_STRETCH "FitControl"
!define MUI_TEXTCOLOR "172C4C"
!define MUI_WELCOMEPAGE_TITLE "安装 Bdownload"
!define MUI_WELCOMEPAGE_TEXT "将你有权保存的视频下载到电脑，随时离线播放。$\r$\n$\r$\n版本  ${VERSION}  ·  Windows x64$\r$\n$\r$\n仅为当前用户安装，所需组件已包含在内。更新前请先退出 Bdownload。$\r$\n$\r$\n安装位置$\r$\n$INSTDIR"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "Bdownload 已安装"
!define MUI_FINISHPAGE_TEXT "你可以从开始菜单打开 Bdownload，粘贴视频链接，然后选择保存位置。"
!define MUI_FINISHPAGE_RUN "$INSTDIR\Bdownload.exe"
!define MUI_FINISHPAGE_RUN_TEXT "打开 Bdownload"
!define MUI_FINISHPAGE_SHOWREADME
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION CreateDesktopLink
!define MUI_FINISHPAGE_SHOWREADME_TEXT "创建桌面快捷方式"
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "请先退出 Bdownload。卸载将移除程序、随附组件和快捷方式。已下载的视频、任务记录和偏好设置都会保留。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "Bdownload 已卸载"
!define MUI_FINISHPAGE_TEXT "已保留你的视频、任务记录和偏好设置。"
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "SimpChinese"

Function .onInit
  SetShellVarContext current
  SetRegView 64
  ${IfNot} ${IsNativeAMD64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP|MB_OK "此版本适用于 Windows 10 或 11 的 x64 电脑。" /SD IDOK
    Abort
  ${EndIf}
  ; Never use an arbitrary /D= destination as the uninstall root.
  !ifdef SMOKE_ID
    StrCpy $INSTDIR "$EXEDIR\试装 Bdownload"
  !else
    StrCpy $INSTDIR "${DEST}"
  !endif
FunctionEnd

Function un.onInit
  SetShellVarContext current
  SetRegView 64
  ReadRegStr $0 HKCU "${KEY}" "InstallLocation"
  ${If} $INSTDIR != $0
  !ifndef SMOKE_ID
  ${OrIf} $INSTDIR != "${DEST}"
  !endif
    MessageBox MB_ICONSTOP|MB_OK "安装位置与当前用户的安装记录不一致，已停止卸载。" /SD IDOK
    Abort
  ${EndIf}
FunctionEnd

!macro Payload action
  !include "${WORK}\manifest.nsh"
!macroend
!macro Conflict path
  IfFileExists "$INSTDIR\${path}" collision
!macroend
!macro Install path
  File "/oname=${path}" "..\${path}"
!macroend
!macro Remove path
  Delete "$INSTDIR\${path}"
!macroend

; Reject directory links that could redirect writes or deletions outside the app.
!macro CheckDirectory path
  System::Call 'kernel32::GetFileAttributesW(w "${path}") i.r0'
  ${If} $0 != -1
    IntOp $0 $0 & 0x400
    ${If} $0 != 0
      MessageBox MB_ICONSTOP|MB_OK "安装目录中存在目录链接，操作已停止。$\r$\n${path}" /SD IDOK
      Abort
    ${EndIf}
  ${EndIf}
!macroend

!macro CheckFiles
  !insertmacro CheckDirectory "$INSTDIR"
  !insertmacro CheckDirectory "$INSTDIR\tools"
  !insertmacro CheckDirectory "$INSTDIR\tools\licenses"
  retry:
  !insertmacro CheckLock "Bdownload.exe"
  !insertmacro CheckLock "tools\yt-dlp.exe"
  !insertmacro CheckLock "tools\ffmpeg.exe"
  !insertmacro CheckLock "tools\ffprobe.exe"
  Goto ready
  locked:
  MessageBox MB_ICONEXCLAMATION|MB_RETRYCANCEL "程序文件正在使用或无法修改。请退出 Bdownload，等待下载和合并结束后重试。" /SD IDCANCEL IDRETRY retry
  Abort
  ready:
!macroend

!macro CheckLock file
  ${If} ${FileExists} "$INSTDIR\${file}"
    System::Call 'kernel32::CreateFileW(w "$INSTDIR\${file}", i 0x40000000, i 0, p 0, i 3, i 0, p 0) p.r0'
    IntPtrCmp $0 -1 locked
    System::Call 'kernel32::CloseHandle(p r0)'
  ${EndIf}
!macroend

!macro Link folder flag
  !ifndef SMOKE_ID
    ${IfNot} ${FileExists} "${folder}\Bdownload.lnk"
      ClearErrors
      CreateShortcut "${folder}\Bdownload.lnk" "$INSTDIR\Bdownload.exe"
      ${IfNot} ${Errors}
        WriteRegDWORD HKCU "${KEY}" "${flag}" 1
      ${EndIf}
    ${EndIf}
  !endif
!macroend
Function CreateDesktopLink
  !insertmacro Link "$DESKTOP" DesktopLink
FunctionEnd

Section "Bdownload"
  ReadRegStr $0 HKCU "${KEY}" "InstallLocation"
  ${If} $0 != $INSTDIR
    !insertmacro Payload Conflict
    !insertmacro Conflict "Uninstall.exe"
    Goto clean
    collision:
    MessageBox MB_ICONSTOP|MB_OK "安装位置已有同名文件。为避免覆盖，请先将原文件移到其他位置。$\r$\n$INSTDIR" /SD IDOK
    Abort
    clean:
  ${EndIf}
  !insertmacro CheckFiles
  SetOutPath "$INSTDIR"
  CreateDirectory "$INSTDIR\tools\licenses"
  !insertmacro Payload Install
  ClearErrors
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "${KEY}" "DisplayName" "Bdownload"
  WriteRegStr HKCU "${KEY}" "Publisher" "Bdownload"
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\Bdownload.exe,0"
  WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${KEY}" "EstimatedSize" ${KBYTES}
  IfErrors 0 +2
    Abort "写入卸载信息失败，请确认当前用户具有写入权限。"
  !insertmacro Link "$SMPROGRAMS" StartLink
SectionEnd

; Keep a renamed or repointed shortcut, even if setup originally created it.
!macro RemoveLink folder flag
  ReadRegDWORD $0 HKCU "${KEY}" "${flag}"
  ${If} $0 == 1
  ${AndIf} ${FileExists} "${folder}\Bdownload.lnk"
    !insertmacro ComHlpr_CreateInProcInstance ${CLSID_ShellLink} ${IID_IShellLink} r0 ""
    ${If} $0 P<> 0
      ${IUnknown::QueryInterface} $0 '("${IID_IPersistFile}",.r1)'
      ${If} $1 P<> 0
        ${IPersistFile::Load} $1 '("${folder}\Bdownload.lnk",0).r2'
        ${If} $2 = 0
          ${IShellLink::GetPath} $0 '(.r3,${NSIS_MAX_STRLEN},0,4).r2'
          ${If} $2 = 0
          ${AndIf} $3 == "$INSTDIR\Bdownload.exe"
            Delete "${folder}\Bdownload.lnk"
          ${EndIf}
        ${EndIf}
        ${IUnknown::Release} $1 ""
      ${EndIf}
      ${IUnknown::Release} $0 ""
    ${EndIf}
  ${EndIf}
!macroend

Section "Uninstall"
  !insertmacro CheckFiles
  !insertmacro RemoveLink "$SMPROGRAMS" StartLink
  !insertmacro RemoveLink "$DESKTOP" DesktopLink
  ClearErrors
  !insertmacro Payload Remove
  IfErrors 0 +2
    Abort "部分文件仍在使用。请关闭程序后重新卸载。"
  Delete "$INSTDIR\Uninstall.exe"
  DeleteRegKey HKCU "${KEY}"
  ; Plain RMDir only removes empty folders. Keep videos, settings and extras.
  SetOutPath "$TEMP"
  RMDir "$INSTDIR\tools\licenses"
  RMDir "$INSTDIR\tools"
  RMDir "$INSTDIR"
SectionEnd
