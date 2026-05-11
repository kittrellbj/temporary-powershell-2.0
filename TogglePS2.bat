@echo off
setlocal EnableExtensions EnableDelayedExpansion

REM    @author: Brian Kittrell
REM    @description: Batch for toggling PowerShell 2.0 on and off by installing/uninstalling assemblies into the GAC and writing/deleting 
REM    registry keys. This is intended to be used in conjunction with the ps2DLC PowerShell module for managing PowerShell 2.0 on modern 
REM    Windows systems. Since Microsoft removed PowerShell 2.0 from Windows 10 and later, this helper provides a way to re-enable it if 
REM    needed for compatibility reasons. I needed it for SQL Server 2014 Express, which requires PowerShell 2.0 for its installation, but 
REM    I didn't want to leave PowerShell 2.0 enabled permanently on the systems.
REM    
REM    @basedOn: Original PowerShell code by Microsoft Corporation. All rights reserved.

title TogglePS2 - Temporary PowerShell 2.0 Enablement

set "baseDir=%~dp0"
set "dlcDir=%baseDir%ps2DLC"
set "helperCs=%baseDir%TogglePS2.cs"
set "workDir=%ProgramData%\TogglePS2"
set "helperExe=%workDir%\TogglePS2.exe"
set "masterLog=%workDir%\TogglePS2.log"
set "compileLog=%workDir%\CompileHelper.log"
set "enableLog=%workDir%\EnablePs2.log"
set "disableLog=%workDir%\DisablePs2.log"
set "verifyLog=%workDir%\Verify.log"
set "cscPath="
set "regPath=%SystemRoot%\System32\reg.exe"

if exist "%SystemRoot%\Sysnative\reg.exe" set "regPath=%SystemRoot%\Sysnative\reg.exe"
if not exist "%workDir%" mkdir "%workDir%" >nul 2>&1
break > "%masterLog%"

call :requireAdmin || goto closeWithFailure
call :findCompiler || goto closeWithFailure
call :validateDlc || goto closeWithFailure
call :checkNet35 || goto closeWithFailure
call :compileHelper || goto closeWithFailure

echo.
choice /C YN /N /M "Press Y to enable PowerShell 2.0 . [Y/n] "
if errorlevel 2 goto offerDisableRemediation

call :runHelper "Enable PowerShell 2.0" "%enableLog%" enable
if errorlevel 1 goto enableFailed

echo.
echo Results: Success
echo PowerShell 2.0 has been enabled.
echo.
choice /C YN /N /M "When you are finished installing, press Y to disable PowerShell 2.0 for system security. [Y/n] "
if errorlevel 2 goto closeStillEnabled

call :runHelper "Disable PowerShell 2.0" "%disableLog%" disable
if errorlevel 1 goto disableFailed

echo.
echo Results: Success
echo PowerShell 2.0 has been disabled.
echo Press any key to close this terminal.
pause >nul
exit /b 0

:requireAdmin
fltmc >nul 2>&1
if errorlevel 1 (
    echo Results: Fail
    echo Errors:
    echo This batch file must be run as Administrator.
    exit /b 1
)
exit /b 0

:findCompiler
if exist "%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" set "cscPath=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not defined cscPath if exist "%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe" set "cscPath=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

if not defined cscPath (
    echo Results: Fail
    echo Errors:
    echo .NET Framework 4.x C# compiler was not found.
    echo Expected csc.exe under %SystemRoot%\Microsoft.NET\Framework64\v4.0.30319 or Framework\v4.0.30319.
    exit /b 1
)

exit /b 0

:validateDlc
if not exist "%dlcDir%\Binaries\x86\System.Management.Automation.dll" (
    echo Results: Fail
    echo Errors:
    echo Missing required file: %dlcDir%\Binaries\x86\System.Management.Automation.dll
    exit /b 1
)

if /I "%PROCESSOR_ARCHITECTURE%"=="AMD64" if not exist "%dlcDir%\Binaries\amd64\System.Management.Automation.dll" (
    echo Results: Fail
    echo Errors:
    echo Missing required file: %dlcDir%\Binaries\amd64\System.Management.Automation.dll
    exit /b 1
)

if /I "%PROCESSOR_ARCHITEW6432%"=="AMD64" if not exist "%dlcDir%\Binaries\amd64\System.Management.Automation.dll" (
    echo Results: Fail
    echo Errors:
    echo Missing required file: %dlcDir%\Binaries\amd64\System.Management.Automation.dll
    exit /b 1
)

if not exist "%helperCs%" (
    echo Results: Fail
    echo Errors:
    echo Missing required file: %helperCs%
    exit /b 1
)

exit /b 0

:checkNet35
echo Checking .NET Framework 3.5...
"%regPath%" query "HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v3.5" /v Install > "%verifyLog%" 2>&1
if errorlevel 1 (
    echo Results: Fail
    echo Errors:
    echo .NET Framework 3.5 was not detected. PowerShell 2.0 requires the .NET 2.0 runtime supplied by .NET Framework 3.5.
    echo.
    type "%verifyLog%"
    exit /b 1
)

findstr /I /C:"0x1" "%verifyLog%" >nul 2>&1
if errorlevel 1 (
    echo Results: Fail
    echo Errors:
    echo .NET Framework 3.5 registry key exists, but Install is not 1.
    echo.
    type "%verifyLog%"
    exit /b 1
)
exit /b 0

:compileHelper
echo.
echo Building local setup helper...
echo Building local setup helper...>>"%masterLog%"

"%cscPath%" /nologo /optimize+ /target:exe /platform:anycpu /out:"%helperExe%" /reference:System.EnterpriseServices.dll "%helperCs%" > "%compileLog%" 2>&1
if errorlevel 1 (
    echo Results: Fail
    echo Errors:
    type "%compileLog%"
    exit /b 1
)

exit /b 0

:runHelper
set "stepName=%~1"
set "stepLog=%~2"
set "helperMode=%~3"

echo.
echo ------------------------------------------------------------
echo %stepName%
echo ------------------------------------------------------------
echo Command: "%helperExe%" %helperMode% "%dlcDir%"
echo.

echo ------------------------------------------------------------>>"%masterLog%"
echo %date% %time% - %stepName%>>"%masterLog%"
echo Command: "%helperExe%" %helperMode% "%dlcDir%">>"%masterLog%"

"%helperExe%" %helperMode% "%dlcDir%" > "%stepLog%" 2>&1
set "exitCode=!errorlevel!"

type "%stepLog%"
type "%stepLog%" >> "%masterLog%"

if "!exitCode!"=="0" (
    echo Results: Success
    echo Results: Success>>"%masterLog%"
    exit /b 0
)

echo Results: Fail
echo Exit code: !exitCode!
echo Results: Fail - Exit code !exitCode!>>"%masterLog%"
exit /b !exitCode!

:enableFailed
echo.
echo Results: Fail
echo Errors:
if exist "%enableLog%" type "%enableLog%"
echo.
echo Logs: %workDir%
goto closeWithFailure

:disableFailed
echo.
echo Results: Fail
echo Errors:
if exist "%disableLog%" type "%disableLog%"
echo.
echo Logs: %workDir%
goto closeWithFailure

:closeStillEnabled
echo.
echo PowerShell 2.0 is still enabled.
echo Re-run this batch later and choose Y at the disable prompt.
echo.
echo Logs: %workDir%
pause
exit /b 0

:offerDisableRemediation
echo.
echo Enable step was skipped.
choice /C YN /N /M "Would you like to run disable now as a remediation step? [Y/n] "
if errorlevel 2 goto closeNoChange

call :runHelper "Disable PowerShell 2.0 remediation" "%disableLog%" disable
if errorlevel 1 goto disableFailed

echo.
echo Results: Success
echo Remediation complete. PowerShell 2.0 has been disabled.
echo Press any key to close this terminal.
pause >nul
exit /b 0

:closeNoChange
echo.
echo No changes were made.
pause
exit /b 0

:closeWithFailure
echo.
echo Press any key to close this terminal.
pause >nul
exit /b 1
