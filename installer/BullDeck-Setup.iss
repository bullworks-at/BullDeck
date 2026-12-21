; BullDeck-Setup.exe – Web-Installer für BullDeck (Inno Setup 6.3 oder neuer).
;
; Das Setup enthält das Programm nicht selbst: Es lädt beim Ausführen die neueste Version von GitHub
; (Release-Datei BullDeck-win-x64.zip von bullworks-at/bulldeck), die ausgewählten BullDeck-Plugins, auf Wunsch ADB,
; und bei Bedarf eine eigene .NET-10-Laufzeit. Alles ohne Admin-Rechte:
;   Programm:  %LocalAppData%\Programs\BullDeck   (BullDeck.exe, BullDeckHost.exe, gui\, dotnet\, adb\)
;   Daten:     %LocalAppData%\BullDeck            (config.json, plugins\, icons\, bulldeck-data\)
; Ein erneuter Start des Setups aktualisiert BullDeck und die Plugins; Einstellungen bleiben erhalten.
;
; Bauen: ISCC.exe installer\BullDeck-Setup.iss  [/DAppVersion=0.2.0]   → installer\Output\BullDeck-Setup.exe
; (macht die GitHub Action bei jedem Release und hängt die Datei an den Release.)

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define Owner "bullworks-at"
#define Repo "bulldeck"
#define AppZipUrl "https://github.com/" + Owner + "/" + Repo + "/releases/latest/download/BullDeck-win-x64.zip"

[Setup]
; AppId nie ändern – daran erkennt Windows eine vorhandene Installation (Update statt zweiter Eintrag)
AppId={{6C1F3B5E-8D2A-4E7B-9A41-0B5D7E2C9F13}
AppName=BullDeck
AppVersion={#AppVersion}
AppVerName=BullDeck
AppPublisher=bullworks-at
AppPublisherURL=https://github.com/{#Owner}/{#Repo}
AppSupportURL=https://github.com/{#Owner}/{#Repo}/issues
AppUpdatesURL=https://github.com/{#Owner}/{#Repo}/releases
; Ohne Admin-Rechte: {autopf} ist dann %LocalAppData%\Programs
PrivilegesRequired=lowest
DefaultDirName={autopf}\BullDeck
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
LicenseFile=..\LICENSE
OutputDir=Output
OutputBaseFilename=BullDeck-Setup
SetupIconFile=..\gui\bulldeck.ico
UninstallDisplayIcon={app}\BullDeck.exe
UninstallDisplayName=BullDeck
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Laufendes BullDeck beendet das Hilfsskript selbst
CloseApplications=no
RestartApplications=no

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"; LicenseFile: "LICENSE-de.txt"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
de.PluginsTitle=Plugins auswählen
en.PluginsTitle=Select plugins
de.PluginsDesc=Welche BullDeck-Plugins sollen installiert bzw. aktualisiert werden?
en.PluginsDesc=Which BullDeck plugins should be installed or updated?
de.PluginsSub=Diese Plugins gibt es derzeit auf GitHub (bullworks-at). Sie werden in der neuesten Version geladen. Weitere Plugins kannst du später jederzeit in BullDeck unter „Plugins verwalten“ importieren.
en.PluginsSub=These plugins are currently available on GitHub (bullworks-at). The latest version is downloaded. You can import more plugins later in BullDeck under “Manage plugins”.
de.PluginsLoading=Suche Plugins auf GitHub …
en.PluginsLoading=Looking for plugins on GitHub …
de.PluginsNone=Die Plugins konnten nicht von GitHub abgefragt werden:%n%1%n%nBullDeck wird trotzdem installiert; Plugins kannst du später nachinstallieren (Setup nochmal ausführen oder in BullDeck importieren).
en.PluginsNone=The plugin list could not be fetched from GitHub:%n%1%n%nBullDeck will be installed anyway; you can add plugins later (run the setup again or import them in BullDeck).
de.TaskAdb=Android-Tablets per USB-Kabel als Deck nutzen (lädt ADB von Google)
en.TaskAdb=Use Android tablets as a deck over USB (downloads ADB from Google)
de.TaskAutostart=BullDeck mit Windows starten (im Hintergrund)
en.TaskAutostart=Start BullDeck with Windows (in the background)
de.GroupExtras=Zusätzlich:
en.GroupExtras=Extras:
de.DownloadTitle=BullDeck wird heruntergeladen
en.DownloadTitle=Downloading BullDeck
de.DownloadDesc=Die neueste Version wird von GitHub geladen.
en.DownloadDesc=The latest version is being downloaded from GitHub.
de.SetupTitle=BullDeck wird eingerichtet
en.SetupTitle=Setting up BullDeck
de.SetupDesc=Das kann ein paar Minuten dauern.
en.SetupDesc=This may take a few minutes.
de.DownloadFailed=BullDeck konnte nicht von GitHub geladen werden:%n%n%1%n%nBitte die Internetverbindung prüfen und nochmal versuchen.
en.DownloadFailed=BullDeck could not be downloaded from GitHub:%n%n%1%n%nPlease check your internet connection and try again.
de.HelperFailed=Die Einrichtung ist nicht vollständig gelungen:%n%n%1%n%nProtokoll: %2
en.HelperFailed=Setup did not complete:%n%n%1%n%nLog: %2
de.RemoveData=Sollen auch deine Einstellungen gelöscht werden (Tasten, Seiten, importierte Plugins, Icons)?%n%n%1%n%nBei „Nein“ bleiben sie für eine spätere Installation erhalten.
en.RemoveData=Also delete your settings (keys, pages, imported plugins, icons)?%n%n%1%n%nChoose “No” to keep them for a later installation.
de.RunBullDeck=BullDeck starten
en.RunBullDeck=Start BullDeck

[Tasks]
Name: "autostart";   Description: "{cm:TaskAutostart}"; GroupDescription: "{cm:GroupExtras}"
Name: "adb";         Description: "{cm:TaskAdb}"; GroupDescription: "{cm:GroupExtras}"; Flags: unchecked
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; Nur das Hilfsskript – das Programm selbst lädt das Setup von GitHub
Source: "setup-helper.ps1"; Flags: dontcopy

[Icons]
Name: "{autoprograms}\BullDeck"; Filename: "{app}\BullDeck.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\BullDeck"; Filename: "{app}\BullDeck.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "BullDeck"; ValueData: """{app}\BullDeck.exe"" --background"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\BullDeck.exe"; WorkingDir: "{app}"; Description: "{cm:RunBullDeck}"; Flags: postinstall nowait skipifsilent

[UninstallRun]
; Vor dem Löschen alle BullDeck-Teile beenden (Oberfläche, Hintergrundprogramm, Plugins, unsichtbares Edge)
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""$a='{app}'; $d='{localappdata}\BullDeck'; Get-CimInstance Win32_Process | Where-Object {{ $_.ProcessId -ne $PID -and (($_.ExecutablePath -and ($_.ExecutablePath.StartsWith($a + '\', 'OrdinalIgnoreCase') -or $_.ExecutablePath.StartsWith($d + '\', 'OrdinalIgnoreCase'))) -or ($_.CommandLine -and $_.CommandLine.IndexOf($d + '\', [StringComparison]::OrdinalIgnoreCase) -ge 0)) } | ForEach-Object {{ Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }; Start-Sleep -Seconds 2"""; Flags: runhidden waituntilterminated; RunOnceId: "StopBullDeck"

[UninstallDelete]
; Die Programmdateien hat das Hilfsskript angelegt, nicht Inno Setup selbst – deshalb den ganzen Ordner entfernen.
; Der Datenordner (%LocalAppData%\BullDeck) bleibt, außer man bestätigt die Rückfrage.
Type: filesandordirs; Name: "{app}"

[Code]
var
  DownloadPage: TDownloadWizardPage;
  SetupPage: TOutputMarqueeProgressWizardPage;
  PluginPage: TInputOptionWizardPage;
  PluginLines: TArrayOfString;   { je Plugin: Repository <TAB> Name <TAB> Version <TAB> Download <TAB> Beschreibung }
  PluginsLoaded: Boolean;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(CustomMessage('DownloadTitle'), CustomMessage('DownloadDesc'), @OnDownloadProgress);
  SetupPage := CreateOutputMarqueeProgressPage(CustomMessage('SetupTitle'), CustomMessage('SetupDesc'));
  { Auswahl der Plugins nach der Seite „Zusätzliche Aufgaben“; die Liste kommt beim ersten Anzeigen von GitHub }
  PluginPage := CreateInputOptionPage(wpSelectTasks, CustomMessage('PluginsTitle'), CustomMessage('PluginsDesc'),
    CustomMessage('PluginsSub'), False, True);
end;

{ Text bis zum ersten Tabulator abschneiden: gibt den Teil davor zurück und kürzt S }
function NextField(var S: String): String;
var
  P: Integer;
begin
  P := Pos(#9, S);
  if P = 0 then
  begin
    Result := S;
    S := '';
  end
  else
  begin
    Result := Copy(S, 1, P - 1);
    Delete(S, 1, P);
  end;
end;

{ Plugins von GitHub abfragen (über das Hilfsskript) und als Liste mit Häkchen anzeigen }
procedure LoadPlugins;
var
  ListFile, Line, Repo, Name, Tag, Url, Desc, Caption: String;
  Lines: TArrayOfString;
  I, N, ResultCode: Integer;
begin
  PluginsLoaded := True;
  SetArrayLength(PluginLines, 0);
  PluginPage.SubCaptionLabel.Caption := CustomMessage('PluginsLoading');
  WizardForm.Repaint;

  if not FileExists(ExpandConstant('{tmp}\setup-helper.ps1')) then ExtractTemporaryFile('setup-helper.ps1');
  ListFile := ExpandConstant('{tmp}\plugins.txt');
  DeleteFile(ListFile);
  Exec('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\setup-helper.ps1') +
       '" -ListPlugins "' + ListFile + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  PluginPage.SubCaptionLabel.Caption := CustomMessage('PluginsSub');
  if not LoadStringsFromFile(ListFile, Lines) or (GetArrayLength(Lines) = 0) then
  begin
    SetArrayLength(Lines, 1);
    Lines[0] := 'FEHLER' + #9 + 'Keine Antwort';
  end;

  N := 0;
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    Line := Lines[I];
    Repo := NextField(Line);
    if Repo = 'FEHLER' then
    begin
      PluginPage.SubCaptionLabel.Caption := FmtMessage(CustomMessage('PluginsNone'), [Line]);
      Exit;
    end;
    if Repo = '' then Continue;
    Name := NextField(Line);
    Tag := NextField(Line);
    Url := NextField(Line);
    Desc := Line;
    Caption := Name;
    if Desc <> '' then Caption := Caption + ' – ' + Desc;
    PluginPage.Add(Caption);
    PluginPage.CheckListBox.ItemSubItem[N] := Tag;
    PluginPage.Values[N] := True;   { vorausgewählt; abwählen, was du nicht willst }
    SetArrayLength(PluginLines, N + 1);
    PluginLines[N] := Lines[I];
    N := N + 1;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = PluginPage.ID) and not PluginsLoaded then LoadPlugins;
end;

{ Die ausgewählten Plugins in eine Datei für das Hilfsskript schreiben. Gibt '' zurück, wenn keins ausgewählt ist. }
function SelectedPluginsFile: String;
var
  Sel: TArrayOfString;
  I, N: Integer;
begin
  Result := '';
  N := 0;
  for I := 0 to GetArrayLength(PluginLines) - 1 do
    if PluginPage.Values[I] then
    begin
      SetArrayLength(Sel, N + 1);
      Sel[N] := PluginLines[I];
      N := N + 1;
    end;
  if N = 0 then Exit;
  Result := ExpandConstant('{tmp}\plugins-selected.txt');
  SaveStringsToUTF8File(Result, Sel, False);
end;

{ Für die Seite „Bereit zur Installation“: ausgewählte Plugins mit aufführen }
function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  I: Integer;
  List: String;
begin
  Result := MemoDirInfo + NewLine + NewLine;
  if MemoTasksInfo <> '' then Result := Result + MemoTasksInfo + NewLine + NewLine;
  List := '';
  for I := 0 to GetArrayLength(PluginLines) - 1 do
    if PluginPage.Values[I] then List := List + Space + PluginPage.CheckListBox.ItemCaption[I] + NewLine;
  if List <> '' then Result := Result + CustomMessage('PluginsTitle') + ':' + NewLine + List;
end;

function Quote(const S: String): String;
begin
  Result := '"' + S + '"';
end;

{ Letzte nicht leere Zeile einer Textdatei (Fortschritt des Hilfsskripts) }
function LastLine(const FileName: String): String;
var
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := '';
  if LoadStringsFromFile(FileName, Lines) then
    for I := GetArrayLength(Lines) - 1 downto 0 do
      if Trim(Lines[I]) <> '' then
      begin
        Result := Trim(Lines[I]);
        Exit;
      end;
end;

{ Hilfsskript starten und warten; der Fortschritt erscheint auf der Seite. Gibt '' bei Erfolg zurück, sonst die Fehlermeldung. }
function RunHelper: String;
var
  Script, StatusFile, LogFile, DoneFile, Params, Code, PluginFile: String;
  ResultCode, Waited: Integer;
  Ansi: AnsiString;
begin
  Script := ExpandConstant('{tmp}\setup-helper.ps1');
  if not FileExists(Script) then ExtractTemporaryFile('setup-helper.ps1');
  StatusFile := ExpandConstant('{tmp}\status.txt');
  DoneFile := ExpandConstant('{tmp}\done.txt');
  LogFile := ExpandConstant('{localappdata}\BullDeck\setup.log');
  ForceDirectories(ExpandConstant('{localappdata}\BullDeck'));
  DeleteFile(StatusFile);
  DeleteFile(DoneFile);

  Params := '-NoProfile -ExecutionPolicy Bypass -File ' + Quote(Script) +
            ' -Zip ' + Quote(ExpandConstant('{tmp}\BullDeck-win-x64.zip')) +
            ' -AppDir ' + Quote(ExpandConstant('{app}')) +
            ' -DataDir ' + Quote(ExpandConstant('{localappdata}\BullDeck')) +
            ' -Status ' + Quote(StatusFile) + ' -Log ' + Quote(LogFile) + ' -Done ' + Quote(DoneFile);
  PluginFile := SelectedPluginsFile;
  if PluginFile <> '' then Params := Params + ' -PluginList ' + Quote(PluginFile);
  if WizardIsTaskSelected('adb') then Params := Params + ' -Adb';

  if not Exec('powershell.exe', Params, '', SW_HIDE, ewNoWait, ResultCode) then
  begin
    Result := SysErrorMessage(ResultCode);
    Exit;
  end;

  { Warten (höchstens 30 Minuten) und dabei die letzte Statuszeile anzeigen }
  Waited := 0;
  while not FileExists(DoneFile) and (Waited < 30 * 60 * 10) do
  begin
    SetupPage.SetText(CustomMessage('SetupDesc'), LastLine(StatusFile));
    SetupPage.Animate;
    Sleep(100);
    Waited := Waited + 1;
  end;

  Code := '';
  if LoadStringFromFile(DoneFile, Ansi) then Code := Trim(String(Ansi));
  if Code = '0' then
    Result := ''
  else
  begin
    Result := LastLine(StatusFile);
    if Result = '' then Result := 'Unbekannter Fehler';
    Result := FmtMessage(CustomMessage('HelperFailed'), [Result, LogFile]);
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Err: String;
begin
  Result := True;
  if CurPageID <> wpReady then Exit;

  { 1. Neueste Version von GitHub laden (mit Fortschrittsbalken) }
  DownloadPage.Clear;
  DownloadPage.Add('{#AppZipUrl}', 'BullDeck-win-x64.zip', '');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      if not DownloadPage.AbortedByUser then
        SuppressibleMsgBox(FmtMessage(CustomMessage('DownloadFailed'), [GetExceptionMessage]), mbCriticalError, MB_OK, IDOK);
      Result := False;
    end;
  finally
    DownloadPage.Hide;
  end;
  if not Result then Exit;

  { 2. Entpacken, .NET, Plugins, ADB }
  SetupPage.Show;
  try
    Err := RunHelper;
  finally
    SetupPage.Hide;
  end;
  if Err <> '' then
  begin
    SuppressibleMsgBox(Err, mbCriticalError, MB_OK, IDOK);
    Result := False;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  Data := ExpandConstant('{localappdata}\BullDeck');
  if DirExists(Data) and not UninstallSilent then
    if MsgBox(FmtMessage(CustomMessage('RemoveData'), [Data]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(Data, True, True, True);
end;
