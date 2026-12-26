using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RevitMcp
{
    static class CommandsExtra
    {
        const double MM = 1.0 / 304.8;
        static ElementId Id(JToken t) => new ElementId((long)t);
        static List<ElementId> Ids(JToken t) => ((JArray)t).Select(Id).ToList();
        static XYZ Pt(JToken t, double z = 0) => new XYZ((double)t[0] * MM, (double)t[1] * MM, (t.Count() > 2 ? (double)t[2] : z) * MM);
        static string S(JObject p, string k) => (string)p[k];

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
                ?? throw new Exception("Level not found: " + name);
        }

        static BuiltInCategory FindBic(Document doc, string name)
        {
            if (name.StartsWith("OST_") && Enum.TryParse<BuiltInCategory>(name, out var b)) return b;
            var n = name.ToLower();
            var c = doc.Settings.Categories.Cast<Category>().FirstOrDefault(x => x.Name.ToLower() == n || x.Name.ToLower() == n.TrimEnd('s'))
                ?? throw new Exception("Category not found: " + name);
            return (BuiltInCategory)c.Id.Value;
        }

        static FamilySymbol FindSymbol(Document doc, BuiltInCategory bic, JObject p)
        {
            FamilySymbol sym = null;
            if (p["typeId"] != null) sym = doc.GetElement(Id(p["typeId"])) as FamilySymbol;
            else
            {
                var q = new FilteredElementCollector(doc).OfCategory(bic).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>();
                if (p["familyName"] != null) q = q.Where(s => s.FamilyName == S(p, "familyName"));
                if (p["typeName"] != null) q = q.Where(s => s.Name == S(p, "typeName"));
                sym = q.FirstOrDefault();
            }
            if (sym == null) throw new Exception("FamilySymbol not found for " + bic);
            if (!sym.IsActive) sym.Activate();
            return sym;
        }

        public static JToken TryRun(UIApplication app, UIDocument uidoc, Document doc, string m, JObject p)
        {
            switch (m)
            {
                // ========== STRUCTURE ==========
                case "create_column":
                    return InTx(doc, m, () =>
                    {
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        var sym = FindSymbol(doc, BuiltInCategory.OST_StructuralColumns, p);
                        var col = doc.Create.NewFamilyInstance(Pt(p["pointMm"], lvl.Elevation / MM), sym, lvl, StructuralType.Column);
                        if (p["topLevelName"] != null)
                        {
                            var top = FindLevel(doc, S(p, "topLevelName"));
                            col.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM)?.Set(top.Id);
                        }
                        return new JObject { ["elementId"] = col.Id.Value };
                    });

                case "create_beam":
                    return InTx(doc, m, () =>
                    {
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        var sym = FindSymbol(doc, BuiltInCategory.OST_StructuralFraming, p);
                        var line = Line.CreateBound(Pt(p["startMm"], lvl.Elevation / MM), Pt(p["endMm"], lvl.Elevation / MM));
                        var beam = doc.Create.NewFamilyInstance(line, sym, lvl, StructuralType.Beam);
                        return new JObject { ["elementId"] = beam.Id.Value };
                    });

                // ========== ARCHITECTURE ==========
                case "create_ceiling":
                    return InTx(doc, m, () =>
                    {
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        var pts = ((JArray)p["pointsMm"]).Select(x => new XYZ((double)x[0] * MM, (double)x[1] * MM, lvl.Elevation)).ToList();
                        var loop = new CurveLoop();
                        for (int i = 0; i < pts.Count; i++) loop.Append(Line.CreateBound(pts[i], pts[(i + 1) % pts.Count]));
                        var typeId = p["ceilingTypeId"] != null ? Id(p["ceilingTypeId"]) : doc.GetDefaultElementTypeId(ElementTypeGroup.CeilingType);
                        var c = Ceiling.Create(doc, new List<CurveLoop> { loop }, typeId, lvl.Id);
                        if (p["heightOffsetMm"] != null)
                            c.get_Parameter(BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM)?.Set((double)p["heightOffsetMm"] * MM);
                        return new JObject { ["elementId"] = c.Id.Value };
                    });

                case "create_roof":
                    return InTx(doc, m, () =>
                    {
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        var pts = ((JArray)p["pointsMm"]).Select(x => new XYZ((double)x[0] * MM, (double)x[1] * MM, lvl.Elevation)).ToList();
                        var arr = new CurveArray();
                        for (int i = 0; i < pts.Count; i++) arr.Append(Line.CreateBound(pts[i], pts[(i + 1) % pts.Count]));
                        var typeId = p["roofTypeId"] != null ? Id(p["roofTypeId"]) : doc.GetDefaultElementTypeId(ElementTypeGroup.RoofType);
                        var rt = doc.GetElement(typeId) as RoofType ?? throw new Exception("RoofType not found");
                        ModelCurveArray mapping = new ModelCurveArray();
                        var roof = doc.Create.NewFootPrintRoof(arr, lvl, rt, out mapping);
                        return new JObject { ["elementId"] = roof.Id.Value };
                    });

                case "create_room":
                    return InTx(doc, m, () =>
                    {
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        var pt = p["pointMm"];
                        var room = doc.Create.NewRoom(lvl, new UV((double)pt[0] * MM, (double)pt[1] * MM));
                        if (p["name"] != null) room.Name = S(p, "name");
                        if (p["number"] != null) room.Number = S(p, "number");
                        return new JObject { ["elementId"] = room.Id.Value, ["name"] = room.Name, ["number"] = room.Number };
                    });

                // ========== MEP ==========
                case "create_duct":
                    return InTx(doc, m, () =>
                    {
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        var sysId = p["systemTypeId"] != null ? Id(p["systemTypeId"])
                            : new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)).FirstElementId();
                        var typeId = p["ductTypeId"] != null ? Id(p["ductTypeId"])
                            : new FilteredElementCollector(doc).OfClass(typeof(DuctType)).FirstElementId();
                        var d = Duct.Create(doc, sysId, typeId, lvl.Id, Pt(p["startMm"]), Pt(p["endMm"]));
                        return new JObject { ["elementId"] = d.Id.Value };
                    });

                case "create_pipe":
                    return InTx(doc, m, () =>
                    {
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        var sysId = p["systemTypeId"] != null ? Id(p["systemTypeId"])
                            : new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).FirstElementId();
                        var typeId = p["pipeTypeId"] != null ? Id(p["pipeTypeId"])
                            : new FilteredElementCollector(doc).OfClass(typeof(PipeType)).FirstElementId();
                        var pipe = Pipe.Create(doc, sysId, typeId, lvl.Id, Pt(p["startMm"]), Pt(p["endMm"]));
                        return new JObject { ["elementId"] = pipe.Id.Value };
                    });

                case "create_cable_tray":
                    return InTx(doc, m, () =>
                    {
                        var lvl = FindLevel(doc, S(p, "levelName"));
                        var typeId = p["trayTypeId"] != null ? Id(p["trayTypeId"])
                            : new FilteredElementCollector(doc).OfClass(typeof(CableTrayType)).FirstElementId();
                        var ct = CableTray.Create(doc, typeId, Pt(p["startMm"]), Pt(p["endMm"]), lvl.Id);
                        return new JObject { ["elementId"] = ct.Id.Value };
                    });

                // ========== DOCUMENTATION ==========
                case "create_dimension":
                    return InTx(doc, m, () =>
                    {
                        var view = p["viewId"] != null ? (View)doc.GetElement(Id(p["viewId"])) : doc.ActiveView;
                        var refs = new ReferenceArray();
                        foreach (var id in Ids(p["elementIds"]))
                        {
                            var e = doc.GetElement(id) ?? throw new Exception("Element not found: " + id.Value);
                            refs.Append(new Reference(e));
                        }
                        var line = Line.CreateBound(Pt(p["startMm"]), Pt(p["endMm"]));
                        var dim = doc.Create.NewDimension(view, line, refs);
                        return new JObject { ["elementId"] = dim.Id.Value };
                    });

                case "create_tag":
                    return InTx(doc, m, () =>
                    {
                        var view = p["viewId"] != null ? (View)doc.GetElement(Id(p["viewId"])) : doc.ActiveView;
                        var el = doc.GetElement(Id(p["elementId"])) ?? throw new Exception("Element not found");
                        bool leader = p["addLeader"] != null && (bool)p["addLeader"];
                        var tag = IndependentTag.Create(doc, view.Id, new Reference(el), leader, TagMode.TM_ADDBY_CATEGORY, TagOrientation.Horizontal, Pt(p["pointMm"]));
                        return new JObject { ["elementId"] = tag.Id.Value };
                    });

                case "create_text_note":
                    return InTx(doc, m, () =>
                    {
                        var view = p["viewId"] != null ? (View)doc.GetElement(Id(p["viewId"])) : doc.ActiveView;
                        var typeId = p["textTypeId"] != null ? Id(p["textTypeId"]) : doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
                        var tn = TextNote.Create(doc, view.Id, Pt(p["pointMm"]), S(p, "text"), typeId);
                        return new JObject { ["elementId"] = tn.Id.Value };
                    });

                case "create_schedule":
                    return InTx(doc, m, () =>
                    {
                        var bic = FindBic(doc, S(p, "category"));
                        var vs = ViewSchedule.CreateSchedule(doc, new ElementId(bic));
                        if (p["name"] != null) vs.Name = S(p, "name");
                        if (p["fields"] is JArray fArr)
                        {
                            var avail = vs.Definition.GetSchedulableFields();
                            foreach (var fn in fArr.Select(x => (string)x))
                            {
                                var sf = avail.FirstOrDefault(a => a.GetName(doc).Equals(fn, StringComparison.OrdinalIgnoreCase));
                                if (sf != null) vs.Definition.AddField(sf);
                            }
                        }
                        return new JObject { ["id"] = vs.Id.Value, ["name"] = vs.Name };
                    });

                case "create_section":
                    return InTx(doc, m, () =>
                    {
                        var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                            .First(v => v.ViewFamily == ViewFamily.Section);
                        var p1 = Pt(p["startMm"]);
                        var p2 = Pt(p["endMm"]);
                        var dir = (p2 - p1).Normalize();
                        var up = XYZ.BasisZ;
                        var viewDir = dir.CrossProduct(up).Normalize();
                        var mid = (p1 + p2) * 0.5;
                        double halfLen = p1.DistanceTo(p2) * 0.5;
                        double height = (p["heightMm"] != null ? (double)p["heightMm"] : 4000) * MM;
                        double depth = (p["depthMm"] != null ? (double)p["depthMm"] : 5000) * MM;
                        var t = Transform.Identity;
                        t.Origin = mid; t.BasisX = dir; t.BasisY = up; t.BasisZ = viewDir;
                        var box = new BoundingBoxXYZ { Transform = t, Min = new XYZ(-halfLen, -1000 * MM, 0), Max = new XYZ(halfLen, height, depth) };
                        var sec = ViewSection.CreateSection(doc, vft.Id, box);
                        if (p["name"] != null) sec.Name = S(p, "name");
                        return new JObject { ["id"] = sec.Id.Value, ["name"] = sec.Name };
                    });

                case "set_view_template":
                    return InTx(doc, m, () =>
                    {
                        var view = p["viewId"] != null ? (View)doc.GetElement(Id(p["viewId"])) : doc.ActiveView;
                        if (p["templateId"] != null) view.ViewTemplateId = Id(p["templateId"]);
                        else if (p["templateName"] != null)
                        {
                            var tpl = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                                .FirstOrDefault(v => v.IsTemplate && v.Name == S(p, "templateName"))
                                ?? throw new Exception("View template not found");
                            view.ViewTemplateId = tpl.Id;
                        }
                        else view.ViewTemplateId = ElementId.InvalidElementId;
                        return new JObject { ["success"] = true, ["viewId"] = view.Id.Value, ["templateId"] = view.ViewTemplateId.Value };
                    });

                // ========== MODEL MANAGEMENT & QA ==========
                case "list_worksets":
                    if (!doc.IsWorkshared) return new JArray();
                    return new JArray(new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset)
                        .Select(w => new JObject { ["id"] = w.Id.IntegerValue, ["name"] = w.Name, ["isOpen"] = w.IsOpen }));

                case "list_phases":
                    return new JArray(doc.Phases.Cast<Phase>().Select(ph => new JObject { ["id"] = ph.Id.Value, ["name"] = ph.Name }));

                case "list_materials":
                    return new JArray(new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                        .Take(p["limit"] != null ? (int)p["limit"] : 200)
                        .Select(mat => new JObject { ["id"] = mat.Id.Value, ["name"] = mat.Name, ["class"] = mat.MaterialClass }));

                case "check_clashes":
                    {
                        var bicA = FindBic(doc, S(p, "categoryA"));
                        var bicB = FindBic(doc, S(p, "categoryB"));
                        int limit = p["limit"] != null ? (int)p["limit"] : 100;
                        var elsA = new FilteredElementCollector(doc).OfCategory(bicA).WhereElementIsNotElementType().ToList();
                        var clashes = new JArray();
                        foreach (var a in elsA)
                        {
                            var hits = new FilteredElementCollector(doc).OfCategory(bicB).WhereElementIsNotElementType()
                                .WherePasses(new ElementIntersectsElementFilter(a)).ToElementIds();
                            foreach (var bId in hits)
                            {
                                if (a.Id == bId) continue;
                                clashes.Add(new JObject { ["elementA"] = a.Id.Value, ["elementB"] = bId.Value });
                                if (clashes.Count >= limit) return clashes;
                            }
                        }
                        return clashes;
                    }

                case "export_schedule_csv":
                    {
                        var vs = doc.GetElement(Id(p["scheduleId"])) as ViewSchedule ?? throw new Exception("Schedule not found");
                        var folder = S(p, "folder"); Directory.CreateDirectory(folder);
                        var file = S(p, "fileName") ?? (vs.Name + ".csv");
                        vs.Export(folder, file, new ViewScheduleExportOptions { FieldDelimiter = ",", TextQualifier = ExportTextQualifier.DoubleQuote });
                        return new JObject { ["success"] = true, ["path"] = Path.Combine(folder, file) };
                    }

                default:
                    return null;
            }
        }
    }
}
