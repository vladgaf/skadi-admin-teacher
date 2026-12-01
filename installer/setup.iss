; Установщик учительского клиента Skadi Teacher.
; Сборка: iscc installer\setup.iss (из корня репозитория SkadiAdminTeacher).
; Требует запуска от администратора (установка в Program Files + правило
; брандмауэра на порт 5123), в конце предлагает запустить приложение.

#define AppVersion "1.1.0"

[Setup]
AppId={{4D2B8F10-6E7A-4B9C-9D0E-1F2A3B4C5D61}
AppName=Skadi Teacher
AppVersion={#AppVersion}
AppPublisher=Skadi
DefaultDirName={autopf}\SkadiAdminTeacher
PrivilegesRequired=admin
OutputDir=..\release
OutputBaseFilename=SkadiAdminTeacher-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\SkadiAdminTeacher.exe
CloseApplications=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "..\release\SkadiAdminTeacher\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Skadi Teacher"; Filename: "{app}\SkadiAdminTeacher.exe"
Name: "{autodesktop}\Skadi Teacher"; Filename: "{app}\SkadiAdminTeacher.exe"

[Run]
; Входящие подключения агентов на порт 5123.
Filename: "netsh.exe"; Parameters: "advfirewall firewall add rule name=""Skadi Teacher (5123)"" dir=in action=allow protocol=TCP localport=5123"; Flags: runhidden waituntilterminated
; Первый запуск.
Filename: "{app}\SkadiAdminTeacher.exe"; Description: "Запустить Skadi Teacher"; Flags: nowait postinstall skipifsilent unchecked

[UninstallRun]
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""Skadi Teacher (5123)"""; Flags: runhidden waituntilterminated; RunOnceId: "SkadiTeacherFirewall"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
