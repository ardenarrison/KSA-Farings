// Copyright 2026 Arden Arrison
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace ProceduralFairings;

/// <summary>
/// ImGui windows: the "Procedural Fairing" editor (vehicle editor, for the selected fairing base)
/// and a small "Fairings" panel in flight with jettison buttons.
/// </summary>
internal static class FairingUi
{
    private static Part? _pinned;
    private static Part? _lastSelected;
    private static bool _editorOpen;
    private static ProfileRecipe _recipe;
    private static Part? _recipeFor;
    private static int _dragIndex = -1;
    private static bool _dragChanged;

    private static readonly string[] NoseNames = { "Tangent ogive", "Elliptical", "Cone", "Power 1/2", "Open (no nose)" };

    /// <summary>Right-click on a fairing base in the editor: open its window (or close it if already showing).</summary>
    public static void ToggleFor(Part part)
    {
        if (_pinned == part && _editorOpen)
        {
            _editorOpen = false;
            return;
        }
        _pinned = part;
        _editorOpen = true;
    }

    public static void Draw()
    {
        try
        {
            if (Program.IsEditorOpen && Program.Editor != null)
            {
                DrawEditor(Program.Editor);
            }
            else
            {
                if (FairingBuilder.Active) FairingBuilder.Cancel();
                _pinned = null;
                _lastSelected = null;
                DrawFlight();
            }
        }
        catch (Exception ex)
        {
            FairingLog.Error("UI failed", ex);
        }
    }

    // ================================================================== editor

    private static void DrawEditor(VehicleEditor editor)
    {
        try
        {
            FairingBuilder.Update(editor);
        }
        catch (Exception ex)
        {
            FairingLog.Error("fairing build mode failed", ex);
            FairingBuilder.Cancel();
        }
        if (FairingBuilder.Active && FairingBuilder.Part != _pinned)
        {
            _pinned = FairingBuilder.Part;
            _editorOpen = true;
        }

        Part? selected = editor.Selected?.FullPart;
        if (selected != _lastSelected)
        {
            _lastSelected = selected;
            if (FairingModule.Find(selected) != null)
            {
                _pinned = selected;
                _editorOpen = true;
            }
        }

        if (_pinned != null && (_pinned.Tree == null || FairingModule.Find(_pinned) == null))
        {
            _pinned = null;
        }
        if (_pinned == null || !_editorOpen) return;

        FairingModule module = FairingModule.Find(_pinned)!;
        PartTree? tree = _pinned.Tree;
        double scale = new ScaleFactors(_pinned.ScaleTotal).Scale;
        float s = (float)scale;

        if (_recipeFor != _pinned)
        {
            _recipeFor = _pinned;
            _recipe = ProfileRecipe.Default(module.Shape.Points[0].Radius);
            _dragIndex = -1;
        }

        ImGui.SetNextWindowSize(new float2(430f, 720f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Procedural Fairing###ProceduralFairingsEditor", ref _editorOpen))
        {
            ImGui.End();
            return;
        }

        FairingShape shape = module.Shape;
        FairingShape? edited = null;
        bool building = FairingBuilder.Active && FairingBuilder.Part == _pinned;

        // ---------------------------------------------------------- build with the mouse
        if (building)
        {
            ImGui.TextColored(new float4(0.45f, 0.9f, 0.55f, 1f), "Building with the mouse");
            ImGui.TextWrapped("Move the mouse up/down and away from the center, then click in the 3D view to add a section. " +
                              "Bring the mouse close to the center line to close the nose; that click finishes the fairing.");
            ImGui.TextDisabled($"Sections so far: {FairingBuilder.RingCount}   Backspace: undo   Enter/Esc: stop");
            if (ImGui.Button("Finish here")) FairingBuilder.Finish();
            ImGui.SameLine();
            if (ImGui.Button("Cancel")) FairingBuilder.Cancel();
        }
        else if (!module.HasShell)
        {
            ImGui.TextWrapped("No fairing shell yet. Click below, then shape it with the mouse in the 3D view " +
                              "(or use \"Generate shape\").");
            if (ImGui.Button("Build with mouse")) FairingBuilder.Begin(_pinned!);
        }
        else
        {
            if (ImGui.Button("Rebuild with mouse")) FairingBuilder.Begin(_pinned!);
            ImGui.SameLine();
            if (ImGui.Button("Remove shell"))
            {
                VehicleEditor.SyncHistoryBeforeEditFor(tree);
                module.ClearShell();
                VehicleEditor.MarkHistoryStepFor(tree, EditorHistoryAction.PartSettings);
            }
        }
        building = FairingBuilder.Active && FairingBuilder.Part == _pinned;

        if (module.HasShell && !building)
        {
        // ---------------------------------------------------------- summary
        float mass = FairingGeometry.ComputeMass(shape, module.Base.BaseTopX, scale).Props.Mass;
        ImGui.Text($"Height {shape.TotalHeight * s:0.00} m   Max diameter {2f * shape.MaxProfileRadius * s:0.00} m");
        ImGui.Text($"Skin area {shape.SurfaceArea * s * s:0.0} mÂ²   Mass {mass:0} kg   Petals {shape.Petals}");
        if (!shape.IsClosed)
        {
            ImGui.TextColored(new float4(1f, 0.75f, 0.3f, 1f), "Open top: the last point has a radius above 0.");
        }

        // ---------------------------------------------------------- preview / drag editor
        ImGui.SeparatorText("Profile (drag the points)");
        DrawProfileCanvas(module, shape, s, tree);
        shape = module.Shape;

        // ---------------------------------------------------------- point table
        if (ImGui.CollapsingHeader("Points"))
        {
            ImGui.TextDisabled("     height (m)         radius (m)");
            var pts = new List<ProfilePoint>(shape.Points);
            int remove = -1, insertAfter = -1;
            bool changed = false;
            for (int i = 0; i < pts.Count; i++)
            {
                ImGui.PushID(i);
                float h = pts[i].Height * s, r = pts[i].Radius * s;
                ImGui.SetNextItemWidth(120f);
                ImGui.BeginDisabled(i == 0);
                if (ImGui.DragFloat("##h", ref h, 0.01f, 0f, FairingShape.MaxHeight * s, "%.3f"))
                {
                    pts[i] = pts[i] with { Height = h / s };
                    changed = true;
                }
                ImGui.EndDisabled();
                ImGui.SameLine();
                ImGui.SetNextItemWidth(120f);
                if (ImGui.DragFloat("##r", ref r, 0.005f, 0f, FairingShape.MaxRadius * s, "%.3f"))
                {
                    pts[i] = pts[i] with { Radius = r / s };
                    changed = true;
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("+")) insertAfter = i;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Insert a point above this one");
                if (i > 0 && pts.Count > 2)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("x")) remove = i;
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove this point");
                }
                ImGui.PopID();
            }
            if (insertAfter >= 0 && pts.Count < FairingShape.MaxPoints)
            {
                ProfilePoint a = pts[insertAfter];
                ProfilePoint b = insertAfter + 1 < pts.Count ? pts[insertAfter + 1] : new ProfilePoint(a.Height + 0.5f, 0f);
                pts.Insert(insertAfter + 1, new ProfilePoint(0.5f * (a.Height + b.Height), 0.5f * (a.Radius + b.Radius)));
                if (insertAfter + 1 == pts.Count - 1) pts.Add(b);
                changed = true;
            }
            if (remove > 0)
            {
                pts.RemoveAt(remove);
                changed = true;
            }
            if (changed) edited = shape.WithPoints(pts);
        }
        }

        // ---------------------------------------------------------- generator
        if (!building && ImGui.CollapsingHeader("Generate shape"))
        {
            DragMetres("Base radius", ref _recipe.BaseRadius, s, 0.005f);
            DragMetres("Body radius", ref _recipe.BodyRadius, s, 0.005f);
            DragMetres("Flare length", ref _recipe.FlareLength, s, 0.01f);
            DragMetres("Body length", ref _recipe.BodyLength, s, 0.01f);
            DragMetres("Nose length", ref _recipe.NoseLength, s, 0.01f);
            int nose = (int)_recipe.Nose;
            ImGui.SetNextItemWidth(200f);
            if (ImGui.BeginCombo("Nose shape", NoseNames[nose]))
            {
                for (int i = 0; i < NoseNames.Length; i++)
                {
                    if (ImGui.Selectable(NoseNames[i], i == nose)) _recipe.Nose = (NoseShape)i;
                }
                ImGui.EndCombo();
            }
            ImGui.SetNextItemWidth(200f);
            ImGui.SliderInt("Nose points", ref _recipe.NoseSegments, 2, 24);
            if (ImGui.Button("Apply generated shape"))
            {
                edited = shape.WithPoints(_recipe.Build());
            }
            ImGui.SameLine();
            if (ImGui.Button("Match base radius"))
            {
                _recipe.BaseRadius = module.Base.BaseRadius;
                _recipe.BodyRadius = Math.Max(_recipe.BodyRadius, module.Base.BaseRadius);
            }
            ImGui.TextDisabled("Bulbous payload fairing: body radius > base radius, flare > 0.");
        }

        // ---------------------------------------------------------- options
        if (ImGui.CollapsingHeader("Fairing options", ImGuiTreeNodeFlags.DefaultOpen))
        {
            int petalIdx = Array.IndexOf(FairingShape.AllowedPetals, shape.Petals);
            ImGui.SetNextItemWidth(120f);
            if (ImGui.BeginCombo("Petals", shape.Petals.ToString()))
            {
                for (int i = 0; i < FairingShape.AllowedPetals.Length; i++)
                {
                    int p = FairingShape.AllowedPetals[i];
                    if (ImGui.Selectable(p.ToString(), i == petalIdx)) edited = (edited ?? shape).WithPetals(p);
                }
                ImGui.EndCombo();
            }

            float density = shape.ArealDensity;
            ImGui.SetNextItemWidth(120f);
            if (ImGui.DragFloat("Skin density (kg/mÂ²)", ref density, 0.1f, 0.1f, 200f, "%.1f"))
            {
                edited = (edited ?? shape).WithDensity(density);
            }

            int seq = module.Sequence;
            ImGui.SetNextItemWidth(120f);
            if (ImGui.InputInt("Jettison in sequence", ref seq))
            {
                VehicleEditor.SyncHistoryBeforeEditFor(tree);
                module.Sequence = Math.Max(0, seq);
                tree?.SequenceList.ResetCaches();
                VehicleEditor.MarkHistoryStepFor(tree, EditorHistoryAction.Sequence);
            }
            ImGui.TextDisabled("0 = not staged. Same numbers as the sequence (staging) list.");

            float alt = module.AutoJettisonKm;
            ImGui.SetNextItemWidth(120f);
            if (ImGui.DragFloat("Auto-jettison above (km)", ref alt, 0.5f, 0f, 500f, alt <= 0f ? "off" : "%.1f"))
            {
                module.AutoJettisonKm = Math.Max(0f, alt);
            }

            bool cut = module.Cutaway;
            if (ImGui.Checkbox("Cutaway view (editor only)", ref cut)) module.Cutaway = cut;
        }

        if (edited != null)
        {
            VehicleEditor.SyncHistoryBeforeEditFor(tree);
            module.SetShape(edited);
            VehicleEditor.MarkHistoryStepFor(tree, EditorHistoryAction.PartSettings);
        }

        ImGui.End();
    }

    private static void DragMetres(string label, ref float localValue, float scale, float speed)
    {
        float v = localValue * scale;
        ImGui.SetNextItemWidth(200f);
        if (ImGui.DragFloat(label, ref v, speed, 0f, 80f, "%.3f m"))
        {
            localValue = Math.Max(0f, v / scale);
        }
    }

    /// <summary>Draws the profile and lets points be dragged (applied to the module live).</summary>
    private static void DrawProfileCanvas(FairingModule module, FairingShape shape, float s, PartTree? tree)
    {
        float2 avail = ImGui.GetContentRegionAvail();
        float w = Math.Max(avail.X, 200f);
        float h = 280f;
        float2 origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##fairingCanvas", new float2(w, h));
        bool active = ImGui.IsItemActive();
        ImDrawListPtr dl = ImGui.GetWindowDrawList();

        dl.AddRectFilled(origin, origin + new float2(w, h), new ImColor8(22, 24, 30, 255), 4f);

        ProfilePoint[] pts = shape.Points;
        float maxR = Math.Max(shape.MaxProfileRadius, 0.1f);
        float maxH = Math.Max(shape.TotalHeight, 0.1f);
        float pad = 18f;
        float px = (w - 2 * pad) / (2.4f * maxR);
        float py = (h - 2 * pad) / (1.15f * maxH);
        float k = Math.Min(px, py);
        float cx = origin.X + w * 0.5f;
        float by = origin.Y + h - pad;

        float2 ToScreen(float height, float radius, int side) => new(cx + side * radius * k, by - height * k);

        // base plate
        float baseR = module.Base.BaseRadius;
        dl.AddRectFilled(ToScreen(0, baseR, -1) + new float2(0, 0), ToScreen(0, baseR, 1) + new float2(0, 6f), new ImColor8(90, 90, 100, 255));
        // axis
        dl.AddLine(new float2(cx, by + 6f), new float2(cx, origin.Y + pad * 0.5f), new ImColor8(60, 64, 76, 255), 1f);

        var line = new ImColor8(235, 235, 240, 255);
        for (int i = 0; i < pts.Length - 1; i++)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                dl.AddLine(ToScreen(pts[i].Height, pts[i].Radius, side), ToScreen(pts[i + 1].Height, pts[i + 1].Radius, side), line, 2f);
            }
        }
        // petal seam hint at the top
        if (shape.IsClosed)
        {
            dl.AddLine(ToScreen(0, 0, 1), ToScreen(pts[^1].Height, 0, 1), new ImColor8(120, 120, 140, 255), 1f);
        }

        float2 mouse = ImGui.GetMousePos();
        int hover = -1;
        float best = 10f * 10f;
        for (int i = 0; i < pts.Length; i++)
        {
            float2 p = ToScreen(pts[i].Height, pts[i].Radius, 1);
            float dx = p.X - mouse.X, dy = p.Y - mouse.Y;
            float d2 = dx * dx + dy * dy;
            if (d2 < best)
            {
                best = d2;
                hover = i;
            }
        }

        if (active && _dragIndex < 0 && hover >= 0)
        {
            _dragIndex = hover;
            _dragChanged = false;
            VehicleEditor.SyncHistoryBeforeEditFor(tree);
        }
        if (active && _dragIndex >= 0 && _dragIndex < pts.Length)
        {
            var list = new List<ProfilePoint>(pts);
            float newR = Math.Clamp(Math.Abs(mouse.X - cx) / k, 0f, FairingShape.MaxRadius);
            float newH = _dragIndex == 0 ? 0f : Math.Clamp((by - mouse.Y) / k, 0.01f, FairingShape.MaxHeight);
            // keep points ordered: a point cannot pass its neighbours
            if (_dragIndex > 0) newH = Math.Max(newH, list[_dragIndex - 1].Height + 0.01f);
            if (_dragIndex < list.Count - 1) newH = Math.Min(newH, list[_dragIndex + 1].Height - 0.01f);
            if (Math.Abs(newR - list[_dragIndex].Radius) > 1e-4f || Math.Abs(newH - list[_dragIndex].Height) > 1e-4f)
            {
                list[_dragIndex] = new ProfilePoint(newH, newR);
                // Update visuals live; mass and aero are refreshed once on release.
                module.SetShapeVisualOnly(shape.WithPoints(list));
                _dragChanged = true;
            }
            ImGui.SetTooltip($"h {newH * s:0.000} m   r {newR * s:0.000} m");
        }
        else if (!active && _dragIndex >= 0)
        {
            _dragIndex = -1;
            if (_dragChanged)
            {
                module.RefreshPhysics();
                VehicleEditor.MarkHistoryStepFor(tree, EditorHistoryAction.PartSettings);
            }
        }

        for (int i = 0; i < pts.Length; i++)
        {
            var col = i == _dragIndex ? new ImColor8(255, 190, 60, 255) : i == hover ? new ImColor8(140, 220, 255, 255) : new ImColor8(90, 170, 255, 255);
            dl.AddCircleFilled(ToScreen(pts[i].Height, pts[i].Radius, 1), i == hover || i == _dragIndex ? 6f : 4f, col);
        }
    }

    // ================================================================== flight

    private static void DrawFlight()
    {
        Vehicle? vehicle = Program.ControlledVehicle;
        if (vehicle == null) return;

        List<FairingModule>? attached = null;
        ReadOnlySpan<Part> parts = vehicle.Parts.Parts;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].IsSubPart) continue;
            Span<FairingModule> m = parts[i].Modules.Get<FairingModule>();
            if (!m.IsEmpty && !m[0].Deployed && m[0].HasShell) (attached ??= new List<FairingModule>()).Add(m[0]);
        }
        if (attached == null) return;

        ImGui.SetNextWindowSize(new float2(260f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Fairings###ProceduralFairingsFlight", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.End();
            return;
        }
        for (int i = 0; i < attached.Count; i++)
        {
            FairingModule f = attached[i];
            ImGui.PushID(i);
            ImGui.Text($"Fairing {i + 1}: {f.Shape.TotalHeight:0.0} m, {f.Shape.Petals} petals");
            if (f.Sequence > 0) ImGui.TextDisabled($"  staged in sequence {f.Sequence}");
            if (f.AutoJettisonKm > 0f) ImGui.TextDisabled($"  auto-jettison above {f.AutoJettisonKm:0.#} km");
            if (ImGui.Button("Jettison")) f.Jettison();
            ImGui.PopID();
        }
        ImGui.End();
    }
}
