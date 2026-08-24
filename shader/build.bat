@echo off
rem Recompile le shader. A relancer apres CHAQUE modification de upscale.fx :
rem le mod embarque le bytecode, pas la source.
rem
rem fx_2_0 est le profil que MojoShader (FNA) sait lire ; l'avertissement
rem "Effects deprecated for D3DCompiler_47" est normal et sans consequence.

set FXC="C:\Program Files (x86)\Windows Kits\10\bin\10.0.22621.0\x64\fxc.exe"
set HERE=%~dp0

%FXC% /T fx_2_0 /Fo "%HERE%..\ModFile\Content\Shaders\upscale.fxb" "%HERE%upscale.fx"

pause
