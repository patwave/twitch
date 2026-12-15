; Installeur Windows de Gentle Stream (Inno Setup 6) : installe Flash Guard et Sound Guard, au choix, dans le
; dossier des plugins d'OBS commun à tous les utilisateurs. Compilé par .github/workflows/gentle-stream-release.yaml :
;   ISCC /DAppVersion=1.0.0 /DFlashVersion=0.2.0 /DSoundVersion=0.1.0 /DStaging=<dossier> /DOutputDir=<dossier> gentle-stream.iss
; <dossier>\obs-flash-guard et <dossier>\obs-sound-guard sont les dossiers des zips Windows des plugins, tels quels.
; Les noms de modules (obs-flash-guard, obs-sound-guard) ne changent pas : l'installeur remplace une installation
; manuelle faite depuis un zip, et les scènes existantes se rechargent.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef FlashVersion
  #define FlashVersion "0.0.0"
#endif
#ifndef SoundVersion
  #define SoundVersion "0.0.0"
#endif
#ifndef Staging
  #define Staging "staging"
#endif
#ifndef OutputDir
  #define OutputDir "output"
#endif
; Redistribuable Visual C++ 2015–2022 x64 (facultatif) : chemin du vc_redist.x64.exe et sa version, lus par le
; workflow. Installé seulement s'il manque ou si celui de la machine est plus ancien.
#ifndef RedistMajor
  #define RedistMajor "0"
  #define RedistMinor "0"
  #define RedistBuild "0"
#endif

[Setup]
AppId={{7C3F9A52-6E1B-4D8A-9F27-3B5E0C4D81A6}
AppName=Gentle Stream
AppVersion={#AppVersion}
AppVerName=Gentle Stream {#AppVersion}
AppPublisher=patwave
AppPublisherURL=https://github.com/patwave/twitch
AppSupportURL=https://github.com/patwave/twitch/blob/main/obs/GUIDE.md
DefaultDirName={commonappdata}\obs-studio\plugins
DisableDirPage=yes
DisableProgramGroupPage=yes
UsePreviousAppDir=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=gentle-stream-{#AppVersion}-windows-x64-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName=Gentle Stream (OBS filters)
; le dossier des plugins appartient à OBS : ne jamais le supprimer, seulement nos deux sous-dossiers
Uninstallable=yes
CreateUninstallRegKey=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
en.TypeFull=Both filters
fr.TypeFull=Les deux filtres
en.TypeCustom=Choose the filters
fr.TypeCustom=Choisir les filtres
en.FlashGuard=Flash Guard {#FlashVersion}: slows down fast flashing (video, photosensitivity)
fr.FlashGuard=Flash Guard {#FlashVersion} : ralentit les clignotements rapides (vidéo, photosensibilité)
en.SoundGuard=Sound Guard {#SoundVersion}: softens sudden attacks, loud passages and harsh highs (audio, hyperacusis)
fr.SoundGuard=Sound Guard {#SoundVersion} : adoucit attaques soudaines, passages forts et aigus agressifs (audio, hyperacousie)
en.CloseObs=OBS Studio is running. Close it, then click OK to continue.%n%nClick Cancel to stop the installation.
fr.CloseObs=OBS Studio est ouvert. Fermez-le, puis cliquez sur OK pour continuer.%n%nCliquez sur Annuler pour arrêter l'installation.
en.OpenGuide=Open the streamer guide
fr.OpenGuide=Ouvrir le guide du streamer
en.InstallingRedist=Installing the Microsoft Visual C++ runtime…
fr.InstallingRedist=Installation du runtime Microsoft Visual C++…

[Types]
Name: "full"; Description: "{cm:TypeFull}"
Name: "custom"; Description: "{cm:TypeCustom}"; Flags: iscustom

[Components]
Name: "flash"; Description: "{cm:FlashGuard}"; Types: full custom
Name: "sound"; Description: "{cm:SoundGuard}"; Types: full custom

[InstallDelete]
; une version précédente peut avoir laissé des fichiers qui n'existent plus
Type: filesandordirs; Name: "{app}\obs-flash-guard"; Components: flash
Type: filesandordirs; Name: "{app}\obs-sound-guard"; Components: sound

[Files]
Source: "{#Staging}\obs-flash-guard\*"; DestDir: "{app}\obs-flash-guard"; Components: flash; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Staging}\obs-sound-guard\*"; DestDir: "{app}\obs-sound-guard"; Components: sound; Flags: ignoreversion recursesubdirs createallsubdirs
#ifdef Redist
Source: "{#Redist}"; DestDir: "{tmp}"; DestName: "vc_redist.x64.exe"; Flags: deleteafterinstall; Check: RedistNeeded
#endif

[UninstallDelete]
Type: filesandordirs; Name: "{app}\obs-flash-guard"
Type: filesandordirs; Name: "{app}\obs-sound-guard"

[Run]
#ifdef Redist
Filename: "{tmp}\vc_redist.x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "{cm:InstallingRedist}"; Flags: waituntilterminated; Check: RedistNeeded
#endif
Filename: "{code:GuideUrl}"; Description: "{cm:OpenGuide}"; Flags: postinstall shellexec skipifsilent nowait unchecked

[Code]
// Runtime Visual C++ 2015–2022 déjà présent et au moins aussi récent que celui fourni ?
function RedistOk(Root: Integer): Boolean;
var
  Key: String;
  Installed, Major, Minor, Bld: Cardinal;
begin
  Key := 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64';
  Result := RegQueryDWordValue(Root, Key, 'Installed', Installed) and (Installed = 1) and
    RegQueryDWordValue(Root, Key, 'Major', Major) and RegQueryDWordValue(Root, Key, 'Minor', Minor) and
    RegQueryDWordValue(Root, Key, 'Bld', Bld);
  if Result then
    Result := (Major > {#RedistMajor}) or ((Major = {#RedistMajor}) and ((Minor > {#RedistMinor}) or
      ((Minor = {#RedistMinor}) and (Bld >= {#RedistBuild}))));
end;

function RedistNeeded(): Boolean;
begin
  Result := not (RedistOk(HKLM64) or RedistOk(HKLM32));
end;

function ObsRunning(): Boolean;
var
  Locator, Service, Found: Variant;
begin
  Result := False;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    Found := Service.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''obs64.exe'' OR Name = ''obs32.exe''');
    Result := Found.Count > 0;
  except
    Result := False; { sans WMI, on ne bloque pas l'installation }
  end;
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  while ObsRunning() do
  begin
    if WizardSilent() then
    begin
      Result := False;
      Exit;
    end;
    if MsgBox(CustomMessage('CloseObs'), mbInformation, MB_OKCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  while ObsRunning() do
  begin
    if UninstallSilent() then
    begin
      Result := False;
      Exit;
    end;
    if MsgBox(CustomMessage('CloseObs'), mbInformation, MB_OKCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

function GuideUrl(Param: String): String;
begin
  if ActiveLanguage() = 'fr' then
    Result := 'https://github.com/patwave/twitch/blob/main/obs/GUIDE.fr.md'
  else
    Result := 'https://github.com/patwave/twitch/blob/main/obs/GUIDE.md';
end;
