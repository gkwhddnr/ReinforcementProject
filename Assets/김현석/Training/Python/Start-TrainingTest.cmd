@echo off
setlocal
pushd "%~dp0..\..\..\.."
set "PYTHONUTF8=1"
set "RUN_ID=training-test-%RANDOM%-%RANDOM%"
echo Training test: 4096 steps on CUDA.
echo Open OutdoorArenaLearning in Unity and enable Python Policy before starting.
echo Set Training Run Id on the Unity session to %RUN_ID% before pressing Play.
echo When "Listening on port 5004" appears, press Play in Unity.
set "RESULTS=%~dp0..\..\PresentationArchives\Trainer"
".venv\Scripts\mlagents-learn.exe" "%~dp0..\Data\duel-ppo-smoke.yaml" --run-id=%RUN_ID% --seed=42 --torch-device=cuda --results-dir="%RESULTS%" --timeout-wait=300
set "TRAINING_EXIT=%ERRORLEVEL%"
echo Results: "%RESULTS%\%RUN_ID%"
popd
pause
exit /b %TRAINING_EXIT%
