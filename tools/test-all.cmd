@echo off
rem test-all: see the header of test-all.cs. Needs only the .NET 10 SDK.
dotnet "%~dp0test-all.cs" %*
exit /b %ERRORLEVEL%
