@echo off
rem Starts smoke-test.sh with the bash that comes with Git for Windows.
cd /d "%~dp0"
set "BASH=%ProgramFiles%\Git\bin\bash.exe"
if not exist "%BASH%" set "BASH=%LocalAppData%\Programs\Git\bin\bash.exe"
if not exist "%BASH%" (echo Git for Windows was not found. Install it, or run smoke-test.sh in another bash.& pause & exit /b 2)
"%BASH%" ./smoke-test.sh %*
pause
