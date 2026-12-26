using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Newtonsoft.Json.Linq;

namespace RevitMcp
{
    public class ScriptGlobals
    {
        public UIApplication uiapp;
        public UIDocument uidoc;
        public Document doc;
        public JObject args;
    }

    static class Commands
    {
        const double MM = 1.0 / 304.8;
        static ElementId Id(JToken t) => new ElementId((long)t);
        static List<ElementId> Ids(JToken t) => ((JArray)t).Select(Id).ToList();
        static XYZ Pt(JToken t, double z = 0) => new XYZ((double)t[0] * MM, (double)t[1] * MM, (t.Count() > 2 ? (double)t[2] : z) * MM);
        static string S(JObject p, string k) => (string)p[k];

        static JObject Describe(Document doc, Element e)
        {
            var o = new JObject { ["id"] = e.Id.Value, ["name"] = e.Name, ["category"] = e.Category?.Name };
            var t = doc.GetElement(e.GetTypeId());
            if (t != null) o["type"] = t.Name;
            if (e.LevelId != ElementId.InvalidElementId) o["level"] = doc.GetElement(e.LevelId)?.Name;
            return o;
        }
        static JArray DescribeAll(Document doc, IEnumerable<Element> els) => new JArray(els.Where(e => e != null).Select(e => Describe(doc, e)));

        static T InTx<T>(Document doc, string name, Func<T> f)
        {
            using (var t = new Transaction(doc, "MCP: " + name))
            {
                t.Start();
                try { var r = f(); t.Commit(); return r; }
                catch { t.RollBack(); throw; }
            }
        }

        static Level FindLevel(Document doc, string name)
        {
            var lv = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>();
            return (name != null ? lv.FirstOrDefault(l => l.Name == name) : lv.OrderBy(l => l.Elevation).FirstOrDefault())
                ?? throw new Exception("Level not found");
        }

        static BuiltInCategory? FindBic(Document doc, string name)
        {
            if (name == null) return null;
            if (name.StartsWith("OST_") && Enum.TryParse<BuiltInCategory>(name, out var b)) return b;
            var n = name.ToLower();
            var c = doc.Settings.Categories.Cast<Category>().FirstOrDefault(x => x.Name.ToLower() == n || x.Name.ToLower() == n.TrimEnd('s'))
                ?? throw new Exception("Category not found: " + name);
            return (BuiltInCategory)c.Id.Value;
        }

        public static JToken Run(UIApplication app, string m, JObject p)
        {
            var uidoc = app.ActiveUIDocument ?? throw new Exception("No active document");
            var doc = uidoc.Document;
            switch (m)
            {
                // ---------- Info ----------
                case "get_project_info":
                    {
                        var pi = doc.ProjectInformation;
                        return new JObject { ["title"] = doc.Title, ["path"] = doc.PathName, ["revit"] = app.Application.VersionNumber,
                            ["projectName"] = pi.Name, ["number"] = pi.Number, ["address"] = pi.Address, ["isWorkshared"] = doc.IsWorkshared,
                            ["units"] = doc.GetUnits().GetFormatOptions(SpecTypeId.Length).GetUnitTypeId().TypeId };
                    }
                case "get_active_view":
                    return Describe(doc, doc.ActiveView).Also(o => o["viewType"] = doc.ActiveView.ViewType.ToString());
                case "list_categories":
                    return new JArray(doc.Settings.Categories.Cast<Category>().Select(c => c.Name));
                case "list_levels":
                    return new JArray(new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation)
                        .Select(l => new JObject { ["id"] = l.Id.Value, ["name"] = l.Name, ["elevationMm"] = Math.Round(l.Elevation / MM, 1) }));
                case "list_views":
                    return new JArray(new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate)
                        .Select(v => new JObject { ["id"] = v.Id.Value, ["name"] = v.Name, ["type"] = v.ViewType.ToString() }));
                case "list_sheets":
                    return new JArray(new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                        .Select(v => new JObject { ["id"] = v.Id.Value, ["number"] = v.SheetNumber, ["name"] = v.Name }));
                case "list_types":
                    {
                        var bic = FindBic(doc, S(p, "category"));
                        var c = new FilteredElementCollector(doc).WhereElementIsElementType();
                        if (bic != null) c = c.OfCategory(bic.Value);
                        return new JArray(c.Take(p["limit"] != null ? (int)p["limit"] : 300).Select(e => new JObject
                        { ["id"] = e.Id.Value, ["family"] = (e as ElementType)?.FamilyName, ["name"] = e.Name }));
                    }
                case "list_warnings":
                    return new JArray(doc.GetWarnings().Take(200).Select(w => new JObject
                    { ["description"] = w.GetDescriptionText(), ["elements"] = new JArray(w.GetFailingElements().Select(i => i.Value)) }));
                case "list_links":
                    return new JArray(new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Select(e => new JObject { ["id"] = e.Id.Value, ["name"] = e.Name }));

                // ---------- Query / selection ----------
                case "get_selected_elements":
                    return DescribeAll(doc, uidoc.Selection.GetElementIds().Select(doc.GetElement));
                case "select_elements":
                    uidoc.Selection.SetElementIds(Ids(p["elementIds"]));
                    return new JObject { ["success"] = true };
                case "show_elements":
                    uidoc.ShowElements(Ids(p["elementIds"]));
                    return new JObject { ["success"] = true };
                case "isolate_elements":
                    return InTx(doc, m, () => { doc.ActiveView.IsolateElementsTemporary(Ids(p["elementIds"])); return new JObject { ["success"] = true }; });
                case "get_elements_by_category":
                    {
                        var bic = FindBic(doc, S(p, "category"));
                        var c = new FilteredElementCollector(doc).WhereElementIsNotElementType();
                        if (bic != null) c = c.OfCategory(bic.Value);
                        IEnumerable<Element> r = c;
                        if (p["level"] != null) { var lv = FindLevel(doc, S(p, "level")); r = r.Where(e => e.LevelId == lv.Id); }
                        return DescribeAll(doc, r.Take(p["limit"] != null ? (int)p["limit"] : 200));
                    }
                case "get_elements_in_view":
                    return DescribeAll(doc, new FilteredElementCollector(doc, p["viewId"] != null ? Id(p["viewId"]) : doc.ActiveView.Id)
                        .WhereElementIsNotElementType().Take(p["limit"] != null ? (int)p["limit"] : 200));
                case "get_element_parameters":
                    {
                        var e = doc.GetElement(Id(p["elementId"])) ?? throw new Exception("Element not found");
                        var o = new JObject();
                        foreach (Parameter pr in e.Parameters) o[pr.Definition.Name] = pr.AsValueString() ?? pr.AsString();
                        return o;
                    }
                case "get_element_geometry_info":
                    {
                        var e = doc.GetElement(Id(p["elementId"])) ?? throw new Exception("Element not found");
                        var bb = e.get_BoundingBox(null);
                        var o = new JObject();
                        if (bb != null) { o["minMm"] = new JArray(bb.Min.X / MM, bb.Min.Y / MM, bb.Min.Z / MM); o["maxMm"] = new JArray(bb.Max.X / MM, bb.Max.Y / MM, bb.Max.Z / MM); }
                        if (e.Location is LocationPoint lp) o["pointMm"] = new JArray(lp.Point.X / MM, lp.Point.Y / MM, lp.Point.Z / MM);
                        if (e.Location is LocationCurve lc) { o["startMm"] = new JArray(lc.Curve.GetEndPoint(0).X / MM, lc.Curve.GetEndPoint(0).Y / MM); o["endMm"] = new JArray(lc.Curve.GetEndPoint(1).X / MM, lc.Curve.GetEndPoint(1).Y / MM); o["lengthMm"] = lc.Curve.Length / MM; }
                        return o;
                    }

                // ---------- Modify ----------
                case "set_element_parameter":
                    return InTx(doc, m, () =>
                    {
                        var e = doc.GetElement(Id(p["elementId"])) ?? throw new Exception("Element not found");
                        var pr = e.LookupParameter(S(p, "name")) ?? throw new Exception("Parameter not found");
                        var v = S(p, "value");
                        bool ok = pr.StorageType == StorageType.String ? pr.Set(v) : pr.SetValueString(v);
                        return new JObject { ["success"] = ok };
                    });
                case "delete_elements":
                    return InTx(doc, m, () => new JObject { ["deletedCount"] = doc.Delete(Ids(p["elementIds"])).Count });
                case "move_elements":
                    return InTx(doc, m, () => { ElementTransformUtils.MoveElements(doc, Ids(p["elementIds"]), Pt(p["vectorMm"])); return new JObject { ["success"] = true }; });
                case "copy_elements":
                    return InTx(doc, m, () => new JObject { ["newIds"] = new JArray(ElementTransformUtils.CopyElements(doc, Ids(p["elementIds"]), Pt(p["vectorMm"])).Select(i => i.Value)) });
                case "rotate_elements":
                    return InTx(doc, m, () =>
                    {
                        var c = Pt(p["centerMm"]);
                        var axis = Line.CreateBound(c, c + XYZ.BasisZ);
                        ElementTransformUtils.RotateElements(doc, Ids(p["elementIds"]), axis, (double)p["angleDeg"] * Math.PI / 180);
                        return new JObject { ["success"] = true };
                    });
                case "set_element_color":
                    return InTx(doc, m, () =>
                    {
                        var ogs = new OverrideGraphicSettings();
                        var col = new Color((byte)(int)p["r"], (byte)(int)p["g"], (byte)(int)p["b"]);
                        ogs.SetProjectionLineColor(col);
                        foreach (var id in Ids(p["elementIds"])) doc.ActiveView.SetElementOverrides(id, ogs);
                        return new JObject { ["success"] = true };
                    });

                // ---------- Create ----------
                case "create_level":
                    return InTx(doc, m, () => { var l = Level.Create(doc, (double)p["elevationMm"] * MM); if (p["name"] != null) l.Name = S(p, "name"); return new JObject { ["id"] = l.Id.Value, ["name"] = l.Name }; });
                case "create_grid":
                    return InTx(doc, m, () =>
                    {
                        var g = Grid.Create(doc, Line.CreateBound(Pt(p["startMm"]), Pt(p["endMm"])));
                        if (p["name"] != null) g.Name = S(p, "name");
                        return new JObject { ["id"] = g.Id.Value, ["name"] = g.Name };
                    });
                case "create_wall":
                    return InTx(doc, m, () =>
                    {
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        var line = Line.CreateBound(new XYZ((double)p["startX"] * MM, (double)p["startY"] * MM, lvl.Elevation), new XYZ((double)p["endX"] * MM, (double)p["endY"] * MM, lvl.Elevation));
                        var typeId = p["wallTypeId"] != null ? Id(p["wallTypeId"]) : doc.GetDefaultElementTypeId(ElementTypeGroup.WallType);
                        var w = Wall.Create(doc, line, typeId, lvl.Id, (p["height"] != null ? (double)p["height"] : 3000) * MM, 0, false, false);
                        return new JObject { ["elementId"] = w.Id.Value };
                    });
                case "create_floor":
                    return InTx(doc, m, () =>
                    {
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        var pts = ((JArray)p["pointsMm"]).Select(x => new XYZ((double)x[0] * MM, (double)x[1] * MM, lvl.Elevation)).ToList();
                        var loop = new CurveLoop();
                        for (int i = 0; i < pts.Count; i++) loop.Append(Line.CreateBound(pts[i], pts[(i + 1) % pts.Count]));
                        var typeId = p["floorTypeId"] != null ? Id(p["floorTypeId"]) : doc.GetDefaultElementTypeId(ElementTypeGroup.FloorType);
                        var f = Floor.Create(doc, new List<CurveLoop> { loop }, typeId, lvl.Id);
                        return new JObject { ["elementId"] = f.Id.Value };
                    });
                case "place_family_instance":
                    return InTx(doc, m, () =>
                    {
                        FamilySymbol sym = p["typeId"] != null ? doc.GetElement(Id(p["typeId"])) as FamilySymbol
                            : new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                                .FirstOrDefault(s => s.FamilyName == S(p, "familyName") && (p["typeName"] == null || s.Name == S(p, "typeName")));
                        if (sym == null) throw new Exception("Family type not found");
                        if (!sym.IsActive) sym.Activate();
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        FamilyInstance fi;
                        if (p["hostId"] != null) fi = doc.Create.NewFamilyInstance(Pt(p["pointMm"], lvl.Elevation / MM), sym, doc.GetElement(Id(p["hostId"])), lvl, StructuralType.NonStructural);
                        else fi = doc.Create.NewFamilyInstance(Pt(p["pointMm"], lvl.Elevation / MM), sym, lvl, StructuralType.NonStructural);
                        return new JObject { ["elementId"] = fi.Id.Value };
                    });
                case "create_sheet":
                    return InTx(doc, m, () =>
                    {
                        var tb = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsElementType().FirstOrDefault();
                        var s = ViewSheet.Create(doc, tb?.Id ?? ElementId.InvalidElementId);
                        if (p["number"] != null) s.SheetNumber = S(p, "number");
                        if (p["name"] != null) s.Name = S(p, "name");
                        return new JObject { ["id"] = s.Id.Value };
                    });
                case "place_view_on_sheet":
                    return InTx(doc, m, () =>
                    {
                        var vp = Viewport.Create(doc, Id(p["sheetId"]), Id(p["viewId"]), p["pointMm"] != null ? Pt(p["pointMm"]) : new XYZ(1, 1, 0));
                        return new JObject { ["viewportId"] = vp.Id.Value };
                    });
                case "create_3d_view":
                    return InTx(doc, m, () =>
                    {
                        var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().First(v => v.ViewFamily == ViewFamily.ThreeDimensional);
                        var v3 = View3D.CreateIsometric(doc, vft.Id);
                        if (p["name"] != null) v3.Name = S(p, "name");
                        return new JObject { ["id"] = v3.Id.Value };
                    });
                case "create_floor_plan":
                    return InTx(doc, m, () =>
                    {
                        var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().First(v => v.ViewFamily == ViewFamily.FloorPlan);
                        var v = ViewPlan.Create(doc, vft.Id, FindLevel(doc, S(p, "levelName")).Id);
                        if (p["name"] != null) v.Name = S(p, "name");
                        return new JObject { ["id"] = v.Id.Value };
                    });
                case "set_active_view":
                    uidoc.ActiveView = (View)doc.GetElement(Id(p["viewId"]));
                    return new JObject { ["success"] = true };

                // ---------- Document / export ----------
                case "save_document":
                    doc.Save(); return new JObject { ["success"] = true };
                case "export":
                    {
                        var folder = S(p, "folder"); Directory.CreateDirectory(folder);
                        var name = S(p, "fileName") ?? "export";
                        switch (S(p, "format"))
                        {
                            case "pdf":
                                {
                                    var ids = p["viewIds"] != null ? Ids(p["viewIds"]) : new List<ElementId> { doc.ActiveView.Id };
                                    var ok = doc.Export(folder, ids, new PDFExportOptions { FileName = name, Combine = true });
                                    return new JObject { ["success"] = ok };
                                }
                            case "ifc":
                                {
                                    var ok = InTx(doc, "ifc", () => doc.Export(folder, name, new IFCExportOptions()));
                                    return new JObject { ["success"] = ok };
                                }
                            case "image":
                                doc.ExportImage(new ImageExportOptions { FilePath = Path.Combine(folder, name), ExportRange = ExportRange.CurrentView, HLRandWFViewsFileType = ImageFileType.PNG, PixelSize = 2000 });
                                return new JObject { ["success"] = true };
                            default: throw new Exception("format must be pdf|ifc|image");
                        }
                    }

                // ---------- Escape hatch: anything in the Revit API ----------
                case "execute_csharp":
                    {
                        var code = S(p, "code");
                        bool tx = p["transaction"] == null || (bool)p["transaction"];
                        var opts = ScriptOptions.Default
                            .WithReferences(AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location)))
                            .WithImports("System", "System.Linq", "System.Collections.Generic", "System.IO",
                                "Autodesk.Revit.DB", "Autodesk.Revit.UI", "Autodesk.Revit.DB.Structure", "Autodesk.Revit.DB.Architecture", "Autodesk.Revit.DB.Mechanical", "Autodesk.Revit.DB.Plumbing", "Autodesk.Revit.DB.Electrical");
                        var g = new ScriptGlobals { uiapp = app, uidoc = uidoc, doc = doc, args = (JObject)p["args"] ?? new JObject() };
                        Func<object> run = () => CSharpScript.EvaluateAsync<object>(code, opts, g).GetAwaiter().GetResult();
                        object res = tx ? InTx<object>(doc, "script", run) : run();
                        return res == null ? JValue.CreateNull() : JToken.FromObject(res is ElementId eid ? (object)eid.Value : res);
                    }
                default:
                    {
                        var extra = CommandsExtra.TryRun(app, uidoc, doc, m, p);
                        if (extra != null) return extra;
                        throw new Exception("Unknown method: " + m);
                    }
            }
        }

        static T Also<T>(this T o, Action<T> a) { a(o); return o; }
    }
}
