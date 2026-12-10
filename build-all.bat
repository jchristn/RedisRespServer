@ECHO OFF
REM Build and push both images: Redish.Server (jchristn77/redish) and the dashboard (jchristn77/redish-ui),
REM for linux/amd64 and linux/arm64/v8, tagged with the given version and latest. Usage: build-all.bat v1.0.0
IF "%1" == "" GOTO :Usage

ECHO.
ECHO === Redish.Server (%1) ===
PUSHD "%~dp0src"
CALL Dockerbuild.bat %1
POPD

ECHO.
ECHO === Dashboard (%1) ===
PUSHD "%~dp0dashboard"
CALL dockerbuild.bat %1
POPD
GOTO :Done

:Usage
ECHO Provide a tag argument for the build.
ECHO Example: build-all.bat v1.0.0

:Done
ECHO Done
@ECHO ON
