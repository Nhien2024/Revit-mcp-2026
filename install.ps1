# Build plugin and install into Revit 2026
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
dotnet build "$root\plugin\RevitMcpPlugin.csproj" -c Release -nologo -v q
$dest = "C:\RevitMcp"
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item "$root\plugin\bin\Release\net10.0-windows\*" $dest -Recurse -Force
$addins = "$env:APPDATA\Autodesk\Revit\Addins\2026"
New-Item -ItemType Directory -Force $addins | Out-Null
Copy-Item "$root\plugin\RevitMcp.addin" $addins -Force
Write-Host "Installed. Restart Revit. Ribbon: Add-Ins > Revit MCP (server auto-starts)."
if (Get-Command npm -ErrorAction SilentlyContinue) { Push-Location "$root\server"; npm install; Pop-Location }
else { Write-Host "Install Node.js 18+ then run: cd server; npm install" }
Write-Host "MCP config:"
Write-Host ('{ "mcpServers": { "revit": { "command": "node", "args": ["' + ($root -replace '\\','/') + '/server/index.js"] } } }')
