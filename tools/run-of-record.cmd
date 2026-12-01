@echo off
rem The test-all of record on a clean checkout of a named commit.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0run-of-record.ps1" %*
exit /b %ERRORLEVEL%
