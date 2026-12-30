@echo off
setlocal
cd /d "%~dp0"
set "FX=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
set "MD=%SystemRoot%\System32\WinMetadata"
"%FX%\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /win32icon:YanYun.ico /out:YanYun.exe ^
 /resource:Moon.png,Moon.png /r:System.Net.Http.dll,System.Runtime.Serialization.dll ^
 /r:System.Windows.Forms.dll,System.Drawing.dll,System.Runtime.dll,System.Runtime.WindowsRuntime.dll,System.Threading.Tasks.dll,System.Collections.dll ^
 /r:"%MD%\Windows.Foundation.winmd" /r:"%MD%\Windows.Media.winmd" /r:"%MD%\Windows.Graphics.winmd" ^
 /r:"%MD%\Windows.Storage.winmd" /r:"%MD%\Windows.Globalization.winmd" GameWindow.cs MarketNavigation.cs MonitorLoop.cs Launcher.cs RunLog.cs StatusOverlay.cs MarketSession.cs UpdateCheck.cs LocalData.cs
if errorlevel 1 exit /b 1
if /i not "%~1"=="test" exit /b 0
powershell.exe -NoProfile -NonInteractive -Command ^
 "$ErrorActionPreference='Stop'; $app=(Resolve-Path -LiteralPath '.\YanYun.exe').Path;" ^
 "[void][Reflection.Assembly]::LoadFrom($app); $options=New-Object System.CodeDom.Compiler.CompilerParameters;" ^
 "$options.GenerateInMemory=$true; $options.ReferencedAssemblies.AddRange([string[]]@($app,'System.dll','System.Core.dll','System.Drawing.dll'));" ^
 "$result=(New-Object Microsoft.CSharp.CSharpCodeProvider).CompileAssemblyFromSource($options,(Get-Content -LiteralPath '.\Tests.cs' -Raw -Encoding UTF8));" ^
 "if($result.Errors.HasErrors){throw ($result.Errors -join [Environment]::NewLine)}; [Tests]::Run()"
exit /b %errorlevel%
