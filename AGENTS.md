# 打包

版本在 FufengNext.csproj 的 Version 与 InformationalVersion、browser-extension/manifest.json、installer.iss 的 AppVersion 与 [Files] Source 中同步。

打包入口（发布 2.0.7 绿色程序并生成简体中文安装器）：

$env:DOTNET_ROOT=(Resolve-Path ".tools\dotnet").Path; $env:DOTNET_CLI_HOME=$env:DOTNET_ROOT; $env:DOTNET_CLI_TELEMETRY_OPTOUT="1"; & "$env:DOTNET_ROOT\dotnet.exe" publish ".\FufengNext.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o ".\dist\2.0.7"; if ($LASTEXITCODE -eq 0) { & "D:\Tool-Inno Setup 6\Inno Setup 6\ISCC.exe" ".\installer.iss" }
