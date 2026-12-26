# Revit MCP (Revit 2026)

AI client ⇄ (stdio MCP) `server/` (Node.js) ⇄ (TCP 127.0.0.1:8080, JSON lines) ⇄ `plugin/` (Revit add-in, ExternalEvent) ⇄ Revit

## Cài đặt
1. Plugin (đã build thành công, net10.0-windows): `cd plugin; dotnet build -c Release`
   - Copy toàn bộ `plugin\bin\Release\net10.0-windows\*` vào `C:\RevitMcp\`
   - Copy `RevitMcp.addin` vào `%AppData%\Autodesk\Revit\Addins\2026\`
2. Server (cần cài Node.js 18+): `cd server; npm install`
3. Claude Desktop / Cursor:
```json
{ "mcpServers": { "revit": { "command": "node", "args": ["C:/Users/PC/.gemini/antigravity/scratch/revit-mcp/server/index.js"] } } }
```
Mở Revit + project, rồi dùng từ AI. Đổi cổng: biến môi trường `REVIT_PORT` (cả hai phía).

## Tool
~40 tool có sẵn (info, query, select, modify, create wall/floor/level/grid/family/sheet/view, export) và **`execute_csharp`**:
chạy C# tuỳ ý với Revit API (globals `uiapp, uidoc, doc, args`) nên can thiệp được mọi nhóm (MEP, kết cấu, family, schedule, workset, phase...).

> Cảnh báo: `execute_csharp` chạy code tuỳ ý trong Revit; chỉ llắng nghe localhost. Hãy lưu/backup model trước.
