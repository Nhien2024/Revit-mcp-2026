import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import net from "node:net";
import { z } from "zod";

const HOST = process.env.REVIT_HOST || "127.0.0.1";
const PORT = Number(process.env.REVIT_PORT || 8080);

function callRevit(method, params = {}) {
  return new Promise((resolve, reject) => {
    const sock = net.createConnection({ host: HOST, port: PORT });
    let buf = "";
    const timer = setTimeout(() => { sock.destroy(); reject(new Error("Revit timeout")); }, 120000);
    sock.on("connect", () => sock.write(JSON.stringify({ id: Date.now(), method, params }) + "\n"));
    sock.on("data", (d) => {
      buf += d.toString("utf8");
      const i = buf.indexOf("\n");
      if (i >= 0) {
        clearTimeout(timer); sock.end();
        try { const r = JSON.parse(buf.slice(0, i)); r.error ? reject(new Error(r.error)) : resolve(r.result); }
        catch (e) { reject(e); }
      }
    });
    sock.on("error", (e) => { clearTimeout(timer); reject(new Error(`Cannot connect to Revit plugin at ${HOST}:${PORT}: ${e.message}`)); });
  });
}

const server = new McpServer({ name: "revit-mcp", version: "0.2.0" });
const tool = (name, description, shape = {}) =>
  server.tool(name, description, shape, async (args) => {
    try { return { content: [{ type: "text", text: JSON.stringify(await callRevit(name, args), null, 2) }] }; }
    catch (e) { return { content: [{ type: "text", text: `Error: ${e.message}` }], isError: true }; }
  });

const id = z.number().int();
const ids = z.array(id);
const pt = z.array(z.number()).describe("[x, y] or [x, y, z] in mm");
const lvl = z.string().optional().describe("Level name (default: lowest)");

// --- Info ---
tool("get_project_info", "Project info, Revit version, units.");
tool("get_active_view", "Active view info.");
tool("list_categories", "All category names in the model.");
tool("list_levels", "Levels with elevations (mm).");
tool("list_views", "All non-template views.");
tool("list_sheets", "All sheets.");
tool("list_types", "Element types (family types), optionally by category.", { category: z.string().optional(), limit: id.optional() });
tool("list_warnings", "Model warnings (first 200).");
tool("list_links", "Linked Revit models.");
// --- Query / selection ---
tool("get_selected_elements", "Elements currently selected in Revit.");
tool("select_elements", "Select elements in the UI.", { elementIds: ids });
tool("show_elements", "Zoom to elements.", { elementIds: ids });
tool("isolate_elements", "Temporarily isolate elements in active view.", { elementIds: ids });
tool("get_elements_by_category", "List elements by category name or OST_ name, optionally by level.", { category: z.string().optional(), level: z.string().optional(), limit: id.optional() });
tool("get_elements_in_view", "Elements visible in a view (default active).", { viewId: id.optional(), limit: id.optional() });
tool("get_element_parameters", "All parameters of an element.", { elementId: id });
tool("get_element_geometry_info", "Bounding box / location of an element (mm).", { elementId: id });
// --- Modify ---
tool("set_element_parameter", "Set a parameter (value in display units).", { elementId: id, name: z.string(), value: z.string() });
tool("delete_elements", "Delete elements.", { elementIds: ids });
tool("move_elements", "Move elements by vector (mm).", { elementIds: ids, vectorMm: pt });
tool("copy_elements", "Copy elements by vector (mm).", { elementIds: ids, vectorMm: pt });
tool("rotate_elements", "Rotate elements about vertical axis.", { elementIds: ids, centerMm: pt, angleDeg: z.number() });
tool("set_element_color", "Override projection line color in active view.", { elementIds: ids, r: id, g: id, b: id });
// --- Create ---
tool("create_level", "Create a level.", { elevationMm: z.number(), name: z.string().optional() });
tool("create_grid", "Create a grid line.", { startMm: pt, endMm: pt, name: z.string().optional() });
tool("create_wall", "Create a straight wall (mm).", { startX: z.number(), startY: z.number(), endX: z.number(), endY: z.number(), levelName: lvl, height: z.number().optional(), wallTypeId: id.optional() });
tool("create_floor", "Create a floor from polygon points (mm).", { pointsMm: z.array(pt), levelName: lvl, floorTypeId: id.optional() });
tool("place_family_instance", "Place a family instance (doors/windows need hostId).", { familyName: z.string().optional(), typeName: z.string().optional(), typeId: id.optional(), pointMm: pt, levelName: lvl, hostId: id.optional() });
tool("create_sheet", "Create a sheet.", { number: z.string().optional(), name: z.string().optional() });
tool("place_view_on_sheet", "Place a view on a sheet.", { sheetId: id, viewId: id, pointMm: pt.optional() });
tool("create_3d_view", "Create an isometric 3D view.", { name: z.string().optional() });
tool("create_floor_plan", "Create a floor plan for a level.", { levelName: lvl, name: z.string().optional() });
tool("set_active_view", "Switch active view.", { viewId: id });
// --- Document ---
tool("save_document", "Save the active document.");
tool("export", "Export pdf/ifc/image.", { format: z.enum(["pdf", "ifc", "image"]), folder: z.string(), fileName: z.string().optional(), viewIds: ids.optional() });
// --- Structure ---
tool("create_column", "Place a structural column (mm).", { pointMm: pt, levelName: lvl, topLevelName: lvl, familyName: z.string().optional(), typeName: z.string().optional(), typeId: id.optional() });
tool("create_beam", "Create a structural beam between two points (mm).", { startMm: pt, endMm: pt, levelName: lvl, familyName: z.string().optional(), typeName: z.string().optional(), typeId: id.optional() });
// --- Architecture ---
tool("create_ceiling", "Create a ceiling from polygon points (mm).", { pointsMm: z.array(pt), levelName: lvl, heightOffsetMm: z.number().optional(), ceilingTypeId: id.optional() });
tool("create_roof", "Create a footprint roof from polygon points (mm).", { pointsMm: z.array(pt), levelName: lvl, roofTypeId: id.optional() });
tool("create_room", "Place a room at a 2D point (mm).", { pointMm: pt, levelName: lvl, name: z.string().optional(), number: z.string().optional() });
// --- MEP ---
tool("create_duct", "Create a duct between two 3D points (mm).", { startMm: pt, endMm: pt, levelName: lvl, systemTypeId: id.optional(), ductTypeId: id.optional() });
tool("create_pipe", "Create a pipe between two 3D points (mm).", { startMm: pt, endMm: pt, levelName: lvl, systemTypeId: id.optional(), pipeTypeId: id.optional() });
tool("create_cable_tray", "Create a cable tray between two 3D points (mm).", { startMm: pt, endMm: pt, levelName: lvl, trayTypeId: id.optional() });
// --- Documentation ---
tool("create_dimension", "Create a linear dimension across elements (e.g. grids/walls).", { elementIds: ids, startMm: pt, endMm: pt, viewId: id.optional() });
tool("create_tag", "Place a category tag on an element.", { elementId: id, pointMm: pt, viewId: id.optional(), addLeader: z.boolean().optional() });
tool("create_text_note", "Place a text note in a view.", { text: z.string(), pointMm: pt, viewId: id.optional(), textTypeId: id.optional() });
tool("create_schedule", "Create a schedule for a category, optionally adding fields by name.", { category: z.string(), name: z.string().optional(), fields: z.array(z.string()).optional() });
tool("create_section", "Create a section view along a line (mm).", { startMm: pt, endMm: pt, heightMm: z.number().optional(), depthMm: z.number().optional(), name: z.string().optional() });
tool("set_view_template", "Assign (or clear if omitted) a view template on a view.", { viewId: id.optional(), templateId: id.optional(), templateName: z.string().optional() });
// --- Model Management & QA ---
tool("list_worksets", "List user worksets (if workshared).");
tool("list_phases", "List project phases.");
tool("list_materials", "List materials in the model.", { limit: id.optional() });
tool("check_clashes", "Find intersecting elements between two categories.", { categoryA: z.string(), categoryB: z.string(), limit: id.optional() });
tool("export_schedule_csv", "Export a schedule to CSV.", { scheduleId: id, folder: z.string(), fileName: z.string().optional() });
// --- Escape hatch ---
tool("execute_csharp",
  "Run arbitrary C# script against the Revit API (covers ANY tool group: MEP, structure, families, schedules, worksets, phases, etc). " +
  "Globals: uiapp, uidoc, doc, args. Script is an expression-script; last expression is returned (use ElementId.Value for ids). " +
  "Wrapped in a transaction unless transaction=false. Units: Revit internal feet.",
  { code: z.string(), args: z.record(z.any()).optional(), transaction: z.boolean().optional() });

await server.connect(new StdioServerTransport());
