; Inno Setup 6 – instalátor NotesOtuTom pro Windows.
; Sestavení: ISCC.exe /DAppVersion=<verze> windows\installer\NotesOtuTom.iss
; Zdrojem je výstup `dotnet publish windows/src/NotesOtuTom.App ... -o windows/out`.
; Výsledný instalátor se zapíše jako windows\out\NotesOtuTom-Setup-<verze>.exe.

#ifndef AppVersion
  #define AppVersion "0.9.57"
#endif

[Setup]
AppId={{C7D5F6A2-3B8E-4E91-9C4A-2F7D1E5B6A30}
AppName=Notes OtuTom
AppVersion={#AppVersion}
AppVerName=Notes OtuTom {#AppVersion}
AppPublisher=NotesOtuTom
DefaultDirName={localappdata}\Programs\NotesOtuTom
DefaultGroupName=NotesOtuTom
DisableProgramGroupPage=yes
; Instalace jen pro aktuálního uživatele, bez admin práv.
PrivilegesRequired=lowest
OutputDir=..\out
OutputBaseFilename=NotesOtuTom-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0.19041
VersionInfoVersion={#AppVersion}
VersionInfoProductName=NotesOtuTom
VersionInfoProductVersion={#AppVersion}
; Aplikace je sestavena pro win-x64.
ArchitecturesAllowed=x64compatible
; Bez admin práv nelze použít 64bitový režim instalace; cesty jsou
; stejně určené explicitně přes {localappdata}, takže to nevadí.
UsePreviousAppDir=yes
UninstallDisplayIcon={app}\NotesOtuTom.exe
ShowLanguageDialog=auto

[Languages]
Name: "czech"; MessagesFile: "compiler:Languages\Czech.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "{cm:Autostart}"; GroupDescription: "{cm:AdditionalOptions}"
Name: "firewall"; Description: "{cm:FirewallTask}"; GroupDescription: "{cm:AdditionalOptions}"; Flags: unchecked

[Files]
Source: "..\out\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "NotesOtuTom-Setup-*.exe"
Source: "..\..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\..\NOTICE"; DestDir: "{app}"; DestName: "NOTICE.txt"; Flags: ignoreversion
Source: "..\..\app\assets\licence\third-party.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Notes OtuTom"; Filename: "{app}\NotesOtuTom.exe"
Name: "{group}\{cm:UninstallProgram,Notes OtuTom}"; Filename: "{uninstallexe}"
Name: "{userdesktop}\Notes OtuTom"; Filename: "{app}\NotesOtuTom.exe"; Tasks: desktopicon

[InstallDelete]
; úklid po předchozím názvu aplikace (BriarTK)
Type: files; Name: "{app}\BriarTK.exe"
Type: files; Name: "{userprograms}\BriarTK.lnk"
Type: files; Name: "{userdesktop}\BriarTK.lnk"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "BriarTK"; Flags: deletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Notes OtuTom"; ValueData: """{app}\NotesOtuTom.exe"""; Flags: uninsdeletevalue; Tasks: autostart

; Poklepání na soubor doplňku nabídne instalaci.
Root: HKCU; Subkey: "Software\Classes\.notesplugin"; ValueType: string; ValueName: ""; ValueData: "NotesOtuTom.Plugin"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\NotesOtuTom.Plugin"; ValueType: string; ValueName: ""; ValueData: "Doplněk Notes OtuTom"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\NotesOtuTom.Plugin\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\NotesOtuTom.exe,0"
Root: HKCU; Subkey: "Software\Classes\NotesOtuTom.Plugin\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\NotesOtuTom.exe"" ""%1"""

[Run]
Filename: "{app}\NotesOtuTom.exe"; Description: "{cm:LaunchProgram,Notes OtuTom}"; Flags: nowait postinstall skipifsilent
; Firewall pravidla vyžadují oprávnění správce, ale instalátor běží bez
; admin práv (PrivilegesRequired=lowest). Proto je přidává až volitelná úloha
; "firewall" (viz [Tasks]) v [Code] přes ShellExec s verbem "runas", který
; zobrazí UAC výzvu a spustí netsh elevovaně. Bez zaškrtnuté úlohy se žádné
; pravidlo nepřidá a instalace zůstane zcela bez admin práv.

[CustomMessages]
czech.AdditionalOptions=Další možnosti:
english.AdditionalOptions=Additional options:
czech.Autostart=Spouštět NotesOtuTom po přihlášení
english.Autostart=Start NotesOtuTom at sign-in
czech.FirewallTask=Přidat pravidla firewallu pro TCP 47821 a UDP 47822 (vyžaduje správce)
english.FirewallTask=Add Windows Firewall rules for TCP 47821 and UDP 47822 (requires administrator)
czech.FirewallFailed=Přidání pravidla firewallu pro %1 port %2 se nezdařilo (UAC zrušeno nebo chyba netsh). Pravidlo lze přidat později ručně.%n%nPříkaz:%n%3
english.FirewallFailed=Adding the firewall rule for %1 port %2 failed (UAC cancelled or netsh error). You can add the rule manually later.%n%nCommand:%n%3
czech.DeleteData=Odinstalace neodstraní data v %LOCALAPPDATA%\NotesOtuTom (identita, kontakty, zprávy).%n%nChcete tato data smazat?
english.DeleteData=Uninstall will not remove data in %LOCALAPPDATA%\NotesOtuTom (identity, contacts, messages).%n%nDo you want to delete this data?

[Code]
procedure AddFirewallRule(const RuleName, Protocol, Port: String);
var
  Params: String;
  ResultCode: Integer;
begin
  Params := 'advfirewall firewall add rule name="' + RuleName + '" dir=in action=allow protocol=' +
    Protocol + ' localport=' + Port + ' profile=private';
  if (not ShellExec('runas', ExpandConstant('{sys}\netsh.exe'), Params, '', SW_HIDE,
      ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
    MsgBox(FmtMessage(CustomMessage('FirewallFailed'), [Protocol, Port, 'netsh ' + Params]),
      mbError, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('firewall') then
  begin
    AddFirewallRule('NotesOtuTom-TCP-47821', 'TCP', '47821');
    AddFirewallRule('NotesOtuTom-UDP-47822', 'UDP', '47822');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\NotesOtuTom');
    if DirExists(DataDir) and
       (MsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
      DelTree(DataDir, True, True, True);
  end;
end;
