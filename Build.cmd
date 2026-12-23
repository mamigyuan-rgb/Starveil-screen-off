@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "fx=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%fx%\csc.exe" set "fx=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319"
"%fx%\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /platform:anycpu /out:Starveil.exe ^
  /win32manifest:Starveil.manifest /win32icon:Starveil.ico /resource:Starveil.ico,Starveil.ico ^
  /resource:Starveil.xaml,Starveil.xaml /reference:System.Xaml.dll /reference:System.Windows.Forms.dll ^
  /reference:System.Drawing.dll /reference:"%fx%\WPF\WindowsBase.dll" ^
  /reference:"%fx%\WPF\PresentationCore.dll" /reference:"%fx%\WPF\PresentationFramework.dll" Starveil.cs
set "buildResult=%errorlevel%"
popd
exit /b %buildResult%
