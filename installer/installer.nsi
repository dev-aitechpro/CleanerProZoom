; Cleaner Neurocode — NSIS installer (per-user, self-contained)
; Версия передаётся скриптом сборки: makensis -DPRODUCT_VERSION=x.y.z

!include "MUI2.nsh"

!define PRODUCT_NAME "Cleaner Neurocode"
!ifndef PRODUCT_VERSION
  !error "PRODUCT_VERSION не задан — запускайте через build-installer.ps1 (версия из csproj)"
!endif
!define PRODUCT_PUBLISHER "Нейрокод | Neuralis (Dev_Ai Tech)"
!define EXE_NAME "CleanerNeurocode.exe"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\CleanerNeurocode"

Name "${PRODUCT_NAME} ${PRODUCT_VERSION}"
OutFile "CleanerNeurocode_${PRODUCT_VERSION}_Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\Cleaner Neurocode"
InstallDirRegKey HKCU "${UNINST_KEY}" InstallLocation
RequestExecutionLevel user

SetCompressor /SOLID lzma

!define MUI_ABORTWARNING
!define MUI_ICON "..\CleanerProWPF\Resources\icon.ico"
!define MUI_UNICON "..\CleanerProWPF\Resources\icon.ico"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "${EXE_NAME}"
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "Russian"

Section "Install"
  ; Закрыть запущенный экземпляр, иначе залоченные файлы не перезапишутся
  DetailPrint "Закрываю запущенный Cleaner Neurocode, если он работает..."
  ExecWait 'taskkill /IM "${EXE_NAME}" /F'
  Sleep 300

  SetOutPath "$INSTDIR"
  File /r "publish\*.*"

  CreateDirectory "$SMPROGRAMS\${PRODUCT_NAME}"
  CreateShortCut "$SMPROGRAMS\${PRODUCT_NAME}\${PRODUCT_NAME}.lnk" "$INSTDIR\${EXE_NAME}"
  CreateShortCut "$DESKTOP\${PRODUCT_NAME}.lnk" "$INSTDIR\${EXE_NAME}"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${PRODUCT_NAME} ${PRODUCT_VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "${PRODUCT_PUBLISHER}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${EXE_NAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" "$INSTDIR\Uninstall.exe"
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  ExecWait 'taskkill /IM "${EXE_NAME}" /F'
  Sleep 300

  Delete "$SMPROGRAMS\${PRODUCT_NAME}\${PRODUCT_NAME}.lnk"
  RMDir "$SMPROGRAMS\${PRODUCT_NAME}"
  Delete "$DESKTOP\${PRODUCT_NAME}.lnk"

  ; Тихий режим (/S): настройки сохраняются (спека). Интерактивный: вопрос с дефолтом «Нет».
  IfSilent keep_settings 0
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "Удалить также настройки и список ваших папок?" IDNO keep_settings
  RMDir /r "$APPDATA\Cleaner Neurocode"
  keep_settings:

  Delete "$INSTDIR\Uninstall.exe"
  RMDir /r "$INSTDIR"
  DeleteRegKey HKCU "${UNINST_KEY}"
SectionEnd
