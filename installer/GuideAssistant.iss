#ifndef BuildVersion
  #error BuildVersion must be supplied by build.ps1.
#endif
#ifndef PublishDir
  #error PublishDir must be supplied by build.ps1.
#endif
#ifndef ArtifactDir
  #error ArtifactDir must be supplied by build.ps1.
#endif

#define AppName "ChatGPT 注册登录引导助手"
#define AppExe "ChatGPTGuideAssistant.exe"

[Setup]
AppId={{72CEFE5C-9C9C-4802-AC27-74AD76E4E517}
AppName={#AppName}
AppVersion={#BuildVersion}
DefaultDirName={localappdata}\Programs\ChatGPTGuideAssistant
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExe}
OutputDir={#ArtifactDir}
OutputBaseFilename=ChatGPTGuideAssistant-{#BuildVersion}-win-x64-setup
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
WizardStyle=modern
SolidCompression=yes
RestartApplications=no
ShowLanguageDialog=no

[Languages]
Name: "zhcn"; MessagesFile: "languages\ChineseSimplified.isl"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"

[Run]
Filename: "{app}\{#AppExe}"; Description: "启动引导助手"; Flags: nowait postinstall skipifsilent
