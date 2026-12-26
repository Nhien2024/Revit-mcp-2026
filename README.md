# Revit MCP (Revit 2026)

AI client ⇄ (stdio MCP) `server/` (Node.js) ⇄ (TCP `127.0.0.1:8080`, JSON lines) ⇄ `plugin/` (Revit add-in, `ExternalEvent`) ⇄ Revit 2026

## Yêu cầu
- Autodesk Revit 2026
- Node.js 18+
- .NET 10 SDK (để build plugin)

## Cài đặt nhanh
1. Clone repo về máy:
   ```powershell
   git clone https://github.com/Nhien2024/Revit-mcp-2026.git C:\revit-mcp
   cd C:\revit-mcp
   ```
2. Đóng Revit (nếu đang mở) và chạy script cài đặt:
   ```powershell
   powershell -ExecutionPolicy Bypass -File install.ps1
   ```
   *(Script tự build plugin, copy vào `C:\RevitMcp\`, cài `RevitMcp.addin` vào `%AppData%\Autodesk\Revit\Addins\2026\` và cài dependencies cho `server/`.)*
3. Cấu hình MCP client (Antigravity: `~/.gemini/config/mcp_config.json`, hoặc Claude Desktop / Cursor):
   ```json
   {
     "mcpServers": {
       "revit": {
         "command": "node",
         "args": ["C:/revit-mcp/server/index.js"]
       }
     }
   }
   ```
4. Mở Revit 2026 + mở một project (ribbon **Add-Ins › Revit MCP**, server tự chạy khi khởi động Revit). Khởi động lại AI client và sử dụng. Đổi cổng: biến môi trường `REVIT_PORT`.

## Danh sách 55 Tool

- **Thông tin dự án (9):** `get_project_info`, `get_active_view`, `list_categories`, `list_levels`, `list_views`, `list_sheets`, `list_types`, `list_warnings`, `list_links`
- **Truy vấn & chọn đối tượng (8):** `get_selected_elements`, `select_elements`, `show_elements`, `isolate_elements`, `get_elements_by_category`, `get_elements_in_view`, `get_element_parameters`, `get_element_geometry_info`
- **Chỉnh sửa (6):** `set_element_parameter`, `delete_elements`, `move_elements`, `copy_elements`, `rotate_elements`, `set_element_color`
- **Tạo mới & View/Sheet (10):** `create_level`, `create_grid`, `create_wall`, `create_floor`, `place_family_instance`, `create_sheet`, `place_view_on_sheet`, `create_3d_view`, `create_floor_plan`, `set_active_view`
- **Kết cấu (2):** `create_column`, `create_beam`
- **Kiến trúc (3):** `create_ceiling`, `create_roof`, `create_room`
- **MEP (3):** `create_duct`, `create_pipe`, `create_cable_tray`
- **Triển khai bản vẽ (6):** `create_dimension`, `create_tag`, `create_text_note`, `create_schedule`, `create_section`, `set_view_template`
- **Quản lý model & QA (5):** `list_worksets`, `list_phases`, `list_materials`, `check_clashes`, `export_schedule_csv`
- **Tài liệu & Xuất file (2):** `save_document`, `export` (PDF / IFC / PNG)
- **Can thiệp toàn bộ Revit API (1):** `execute_csharp` — chạy C# tùy ý với globals `uiapp`, `uidoc`, `doc`, `args`

> Cảnh báo: `execute_csharp` chạy code tùy ý trong Revit (chỉ lắng nghe trên localhost). Hãy lưu/backup model trước khi dùng.
