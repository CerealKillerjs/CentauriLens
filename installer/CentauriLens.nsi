; Instalador de CentauriLens. Se instala solo para el usuario actual, así que no pide permisos de administrador.
; Se compila con build.py, que define VERSION, SOURCE, OUTPUT, SIZE_KB y FILES.
Unicode true
Target amd64-unicode
!include MUI2.nsh
!include LogicLib.nsh
!include Sections.nsh
!include FileFunc.nsh

!define APP "CentauriLens"
!define UNINST "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP}"
!define RUN "Software\Microsoft\Windows\CurrentVersion\Run"

Name "${APP}"
OutFile "${OUTPUT}"
RequestExecutionLevel user
InstallDir "$LOCALAPPDATA\Programs\${APP}"
InstallDirRegKey HKCU "${UNINST}" "InstallLocation"
SetCompressor /SOLID lzma
SetCompressorDictSize 64
ManifestDPIAware true
BrandingText "${APP} ${VERSION}"

VIProductVersion "${VERSION}.0.0"
VIAddVersionKey ProductName "${APP}"
VIAddVersionKey FileDescription "${APP}"
VIAddVersionKey FileVersion "${VERSION}"
VIAddVersionKey ProductVersion "${VERSION}"
VIAddVersionKey LegalCopyright "MIT, CerealKillerjs"

!define MUI_ICON "..\App\icon.ico"
!define MUI_UNICON "..\App\icon.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "side.bmp"
!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_SMALLDESC
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP}.exe"
!define MUI_FINISHPAGE_RUN_TEXT "$(FinishRun)"
!define MUI_FINISHPAGE_TEXT "$(FinishText)"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

; El primero es el que se usa cuando Windows está en otro idioma.
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "Spanish"
!insertmacro MUI_LANGUAGE "SpanishInternational"

!macro Text name english spanish
  LangString ${name} ${LANG_ENGLISH} "${english}"
  LangString ${name} ${LANG_SPANISH} "${spanish}"
  LangString ${name} ${LANG_SPANISHINTERNATIONAL} "${spanish}"
!macroend
!insertmacro Text StartupName "Start with Windows" "Iniciar con Windows"
!insertmacro Text StartupDesc "CentauriLens opens by itself when you sign in, so the capture key is always ready." "CentauriLens se abre solo al iniciar sesión, para tener siempre lista la tecla de captura."
!insertmacro Text DesktopName "Desktop shortcut" "Acceso directo en el escritorio"
!insertmacro Text DesktopDesc "Adds an icon to the desktop." "Añade un icono al escritorio."
!insertmacro Text AppDesc "The program and its text recognition models." "El programa y sus modelos de lectura de texto."
!insertmacro Text FinishRun "Open CentauriLens now" "Abrir CentauriLens ahora"
!insertmacro Text FinishText "CentauriLens stays next to the clock. Press F7 to select part of the screen." "CentauriLens se queda junto al reloj. Pulsa F7 para elegir una zona de la pantalla."
!insertmacro Text Need64 "CentauriLens needs 64-bit Windows 10 or later." "CentauriLens necesita Windows 10 o posterior de 64 bits."

; Cierra el programa si está abierto, porque Windows no deja sustituir archivos en uso.
!macro CloseApp
  nsExec::Exec '"$SYSDIR\taskkill.exe" /F /IM ${APP}.exe'
  Pop $0
  ${If} $0 == 0
    Sleep 1000
  ${EndIf}
!macroend

Section "${APP}" SecApp
  SectionIn RO
  !insertmacro CloseApp
  SetOutPath "$INSTDIR"
  File /r "${SOURCE}/*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\${APP}.lnk" "$INSTDIR\${APP}.exe"
  WriteRegStr HKCU "${UNINST}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${UNINST}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINST}" "DisplayIcon" "$INSTDIR\${APP}.exe"
  WriteRegStr HKCU "${UNINST}" "Publisher" "CerealKillerjs"
  WriteRegStr HKCU "${UNINST}" "URLInfoAbout" "https://github.com/CerealKillerjs/CentauriLens"
  WriteRegStr HKCU "${UNINST}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINST}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST}" "EstimatedSize" ${SIZE_KB}
  WriteRegDWORD HKCU "${UNINST}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST}" "NoRepair" 1
SectionEnd

; Es el mismo valor que cambia la opción "Iniciar con Windows" del programa (Settings.RunAtLogin).
Section "$(StartupName)" SecStartup
  WriteRegStr HKCU "${RUN}" "${APP}" '"$INSTDIR\${APP}.exe"'
SectionEnd

Section /o "$(DesktopName)" SecDesktop
  CreateShortcut "$DESKTOP\${APP}.lnk" "$INSTDIR\${APP}.exe"
SectionEnd

Section "-Opciones sin marcar"
  ${IfNot} ${SectionIsSelected} ${SecStartup}
    DeleteRegValue HKCU "${RUN}" "${APP}"
  ${EndIf}
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecApp} "$(AppDesc)"
  !insertmacro MUI_DESCRIPTION_TEXT ${SecStartup} "$(StartupDesc)"
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "$(DesktopDesc)"
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Function .onInit
  ReadEnvStr $0 "PROCESSOR_ARCHITECTURE"
  ${If} $0 == "x86"
    MessageBox MB_ICONSTOP "$(Need64)" /SD IDOK
    Abort
  ${EndIf}
  ; Al actualizar se respeta lo que el usuario tuviera elegido.
  ReadRegStr $0 HKCU "${UNINST}" "InstallLocation"
  ${If} $0 != ""
    ReadRegStr $1 HKCU "${RUN}" "${APP}"
    ${If} $1 == ""
      !insertmacro UnselectSection ${SecStartup}
    ${EndIf}
  ${EndIf}
FunctionEnd

; El actualizador del programa llama al instalador con /S /RELAUNCH: sin ventanas y volviendo a abrirlo al final.
!macro Relaunch
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/RELAUNCH" $1
  ${IfNot} ${Errors}
    Exec '"$INSTDIR\${APP}.exe"'
  ${EndIf}
!macroend

Function .onInstSuccess
  !insertmacro Relaunch
FunctionEnd

Function .onInstFailed
  !insertmacro Relaunch
FunctionEnd

Section "Uninstall"
  !insertmacro CloseApp
  ; Se borra archivo por archivo para no tocar nada que el usuario haya guardado en la carpeta.
  !include "${FILES}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${APP}.lnk"
  Delete "$DESKTOP\${APP}.lnk"
  Delete "$APPDATA\${APP}\config.json"
  RMDir "$APPDATA\${APP}"
  ; Cookies y caché del panel de información.
  RMDir /r "$LOCALAPPDATA\${APP}\WebView"
  RMDir "$LOCALAPPDATA\${APP}"
  DeleteRegValue HKCU "${RUN}" "${APP}"
  DeleteRegKey HKCU "${UNINST}"
SectionEnd
