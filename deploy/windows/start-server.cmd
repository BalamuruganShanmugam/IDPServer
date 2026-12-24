@echo off
rem Starts the Bold IDP server and writes its log to ..\logs\server.log. The log of the previous start is kept as server.previous.log.
cd /d "%~dp0..\server"
set ASPNETCORE_ENVIRONMENT=Production
if exist "..\logs\server.log" move /y "..\logs\server.log" "..\logs\server.previous.log" >nul
BoldIdp.Api.exe >> "..\logs\server.log" 2>&1
