@echo off
rem Draws a prompt with a dim Korean suggestion and leaves the cursor on its first glyph,
rem the way claude shows a suggested next message. vm-test.ps1 opens the composition
rem preview over it (--compose) and measures the width of the underline.
rem (ASCII only: cmd reads this file in the OEM code page before chcp runs.)
chcp 65001 >nul
cls
type "%~dp0ghost-suggestion.txt"
pause >nul
