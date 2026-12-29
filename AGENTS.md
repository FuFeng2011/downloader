# 打包

版本在 FufengNext.csproj 的 Version / InformationalVersion 与 browser-extension/manifest.json 中同步。

打包入口（发布 2.0.0 绿色程序并生成简体中文安装器）：

$env:DOTNET_ROOT="D:\Tool-FufengNext\.tools\dotnet"; $env:DOTNET_CLI_HOME=$env:DOTNET_ROOT; $env:DOTNET_CLI_TELEMETRY_OPTOUT="1"; & "$env:DOTNET_ROOT\dotnet.exe" publish "D:\Tool-FufengNext\FufengNext.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o "D:\Tool-FufengNext\dist\2.0.0"; if ($LASTEXITCODE -eq 0) { & "D:\Tool-Inno Setup 6\Inno Setup 6\ISCC.exe" "D:\Tool-FufengNext\installer.iss" }
