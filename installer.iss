[Setup]
AppName=TWChatOverlay (EtaFix)
AppVersion=1.0.0
DefaultDirName=C:\TWChatOverlay
DefaultGroupName=TWChatOverlay (EtaFix)
DisableProgramGroupPage=yes
UsePreviousAppDir=no
DirExistsWarning=no
OutputBaseFilename=TWChatOverlay-EtaFix-Setup
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=favicon.ico
UninstallDisplayIcon={app}\TWChatOverlay (EtaFix)\TWChatOverlay (EtaFix).exe

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Files]
Source: "bin\Release\TWChatOverlay (EtaFix)\*"; DestDir: "{app}\TWChatOverlay (EtaFix)"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{app}\TWChatOverlay (EtaFix)"; Filename: "{app}\TWChatOverlay (EtaFix)\TWChatOverlay (EtaFix).exe"; WorkingDir: "{app}\TWChatOverlay (EtaFix)"; IconFilename: "{app}\TWChatOverlay (EtaFix)\TWChatOverlay (EtaFix).exe"

[Run]
Filename: "{app}"; Description: "TWChatOverlay 폴더 열기"; Flags: postinstall shellexec skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\EtaRankingCrawler"

[Code]
procedure PickExactFolder(Sender: TObject);
var
  SelectedDir: string;
begin
  SelectedDir := WizardForm.DirEdit.Text;
  if BrowseForFolder('TWChatOverlay 폴더를 선택하세요', SelectedDir, False) then
  begin
    WizardForm.DirEdit.Text := SelectedDir;
  end;
end;

procedure InitializeWizard();
begin
  WizardForm.DirBrowseButton.OnClick := @PickExactFolder;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  TargetExe: string;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    TargetExe := ExpandConstant('{app}\TWChatOverlay.exe');
    if not FileExists(TargetExe) then
    begin
      if MsgBox(
        '선택한 폴더에 TWChatOverlay.exe가 없습니다.' + #13#10 +
        '그래도 이 폴더 내부에 TWChatOverlay (EtaFix) 폴더를 생성해 설치할까요?',
        mbConfirmation, MB_YESNO) = IDNO then
      begin
        Result := False;
      end;
    end;
  end;
end;