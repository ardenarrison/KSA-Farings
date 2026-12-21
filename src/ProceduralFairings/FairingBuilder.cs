// Copyright 2026 Arden Arrison
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace ProceduralFairings;

/// <summary>
/// KSP-style mouse building of a fairing shell in the vehicle editor.
///
/// When an empty fairing base is placed on the vehicle (or "Build with mouse" is pressed), the
/// next ring of the shell follows the mouse: up/down sets its height, distance from the vehicle
/// axis sets its width. Each left click adds that ring. Bringing the cursor close to the axis
/// snaps the ring to a point, and that click closes the nose and ends building.
/// Backspace removes the last ring; Enter or Esc stops building and keeps what is there.
/// </summary>
internal static class FairingBuilder
{
    /// <summary>Within this fraction of the base radius from the axis the next ring closes the nose.</summary>
    private const float CloseFraction = 0.2f;

    /// <summary>Widths this close (fraction of base radius) to the previous ring or the base snap to it.</summary>
    private const float SnapFraction = 0.04f;

    private static Part? _part;
    private static FairingModule? _module;
    private static readonly List<ProfilePoint> Points = new();
    private static ProfilePoint? _candidate;
    private static bool _closing;
    private static Part? _watch;
    private static int _watchFrames;

    public static bool Active => _part != null;
    public static Part? Part => _part;
    public static int RingCount => Math.Max(0, Points.Count - 1);

    /// <summary>Starts building a new shell on <paramref name="part"/> (an existing shell stays until the first click is committed at the end).</summary>
    public static void Begin(Part part)
    {
        FairingModule? module = FairingModule.Find(part);
        if (module == null) return;
        if (Active) Cancel();
        _part = part;
        _module = module;
        Points.Clear();
        Points.Add(new ProfilePoint(0f, module.Base.BaseRadius));
        _candidate = null;
        _closing = false;
        FairingLog.Info("building fairing with the mouse");
    }

    /// <summary>Stops building and throws away the rings added so far.</summary>
    public static void Cancel()
    {
        _module?.SetPreview(null);
        _part = null;
        _module = null;
        Points.Clear();
        _candidate = null;
        _closing = false;
    }

    /// <summary>Stops building and keeps the rings added so far (if any) as the fairing shell.</summary>
    public static void Finish()
    {
        Part? part = _part;
        FairingModule? module = _module;
        var points = new List<ProfilePoint>(Points);
        Cancel();
        if (part == null || module == null || points.Count < 2) return;

        PartTree? tree = part.Tree;
        // The history snapshot is taken from the saved state, which the preview never touched.
        VehicleEditor.SyncHistoryBeforeEditFor(tree);
        module.SetShape(module.Shape.WithPoints(points));
        VehicleEditor.MarkHistoryStepFor(tree, EditorHistoryAction.PartSettings);
        FairingLog.Info($"fairing built: {points.Count - 1} sections, {(module.Shape.IsClosed ? "closed" : "open")}");
    }

    /// <summary>Left click in the 3D view while building: add the ring under the mouse.</summary>
    public static void Click()
    {
        if (!Active || _candidate is not ProfilePoint c) return;
        Points.Add(c);
        _candidate = null;
        if (_closing || c.Radius <= 1e-3f)
        {
            Finish();
        }
    }

    /// <summary>Removes the last ring added (keeps the base).</summary>
    public static void RemoveLast()
    {
        if (Points.Count > 1)
        {
            Points.RemoveAt(Points.Count - 1);
            _candidate = null;
        }
    }

    /// <summary>Called every editor frame from the GUI pass.</summary>
    public static void Update(VehicleEditor editor)
    {
        WatchForPlacement(editor);
        if (!Active) return;

        Part part = _part!;
        FairingModule module = _module!;
        PartTree? editTree = editor.EditingSpace.Parts;
        if (part.Tree == null || part.Tree != editTree || part.Grabbed || FairingModule.Find(part) != module)
        {
            // Picked up, deleted, or replaced by undo: drop the unfinished build.
            Cancel();
            return;
        }

        Camera? camera = editor.EditorCamera;
        if (camera == null) return;

        double4x4 partToEgo = part.ComputeMatrixAsmb2VehicleAsmb() * editor.EditingSpace.GetMatrixAsmb2Ego(camera);
        double4x4.Invert(partToEgo, out double4x4 egoToPart);

        // Plane through the fairing axis (+X), turned to face the camera.
        Ray ray = camera.ScreenToEgoRay(editor.CursorPositionScreen);
        double3 o = ray.Origin.Transform(egoToPart);
        double3 d = (ray.Origin + ray.Direction).Transform(egoToPart) - o;
        double len = Math.Sqrt(d.Y * d.Y + d.Z * d.Z);
        double ny = 0, nz = 1;
        bool hit = false;
        float height = 0f, radius = 0f;
        if (len > 1e-9)
        {
            ny = d.Y / len;
            nz = d.Z / len;
            double t = -(o.Y * ny + o.Z * nz) / len;
            if (t > 0)
            {
                double px = o.X + d.X * t, py = o.Y + d.Y * t, pz = o.Z + d.Z * t;
                height = (float)(px - module.Base.BaseTopX);
                radius = (float)Math.Sqrt(py * py + pz * pz);
                hit = float.IsFinite(height) && float.IsFinite(radius);
            }
        }

        bool overUi = ImGui.GetIO().WantCaptureMouse;
        if (hit && !overUi)
        {
            ProfilePoint last = Points[^1];
            float baseR = module.Base.BaseRadius;
            float minStep = Math.Max(0.02f, 0.05f * baseR);
            height = Math.Clamp(height, last.Height + minStep, FairingShape.MaxHeight);
            radius = Math.Clamp(radius, 0f, FairingShape.MaxRadius);

            float snap = SnapFraction * baseR;
            bool closing = radius < CloseFraction * baseR || Points.Count >= FairingShape.MaxPoints - 1;
            if (closing) radius = 0f;
            else if (Math.Abs(radius - last.Radius) < snap) radius = last.Radius;
            else if (Math.Abs(radius - baseR) < snap) radius = baseR;

            var candidate = new ProfilePoint(height, radius);
            if (_candidate != candidate)
            {
                _candidate = candidate;
                _closing = closing;
                var preview = new List<ProfilePoint>(Points) { candidate };
                module.SetPreview(module.Shape.WithPoints(preview));
            }
        }
        else if (_candidate == null && Points.Count > 1)
        {
            module.SetPreview(module.Shape.WithPoints(Points));
        }

        DrawOverlay(part, camera, in partToEgo, ny, nz, overUi);
    }

    /// <summary>Starts building when an empty fairing base that was being dragged is dropped onto the vehicle.</summary>
    private static void WatchForPlacement(VehicleEditor editor)
    {
        Part? grabbed = FindGrabbedEmptyFairing(editor);
        if (grabbed != null)
        {
            _watch = grabbed;
            return;
        }
        if (_watch == null) return;

        Part watched = _watch;
        if (watched.Tree == null)
        {
            _watch = null;
            return;
        }
        if (watched.Grabbed)
        {
            _watchFrames = 0;
            return;
        }

        // Dropped. Give the editor a few frames to merge it into the vehicle before giving up.
        if (watched.Tree == editor.EditingSpace.Parts)
        {
            _watch = null;
            if (FairingModule.Find(watched) is { HasShell: false }) Begin(watched);
        }
        else if (++_watchFrames > 10)
        {
            _watch = null;
        }
    }

    /// <summary>A fairing base without a shell that is currently being dragged, if any.</summary>
    private static Part? FindGrabbedEmptyFairing(VehicleEditor editor)
    {
        Part? highlighted = editor.Highlighted?.FullPart;
        if (IsGrabbedEmptyFairing(highlighted)) return highlighted;
        for (int t = 0; t < editor.UnattachedPartTrees.Count; t++)
        {
            ReadOnlySpan<Part> parts = editor.UnattachedPartTrees[t].Parts;
            for (int i = 0; i < parts.Length; i++)
            {
                if (IsGrabbedEmptyFairing(parts[i])) return parts[i];
            }
        }
        if (editor.EditingSpace.Parts != null)
        {
            ReadOnlySpan<Part> parts = editor.EditingSpace.AllParts;
            for (int i = 0; i < parts.Length; i++)
            {
                if (IsGrabbedEmptyFairing(parts[i])) return parts[i];
            }
        }
        return null;
    }

    private static bool IsGrabbedEmptyFairing(Part? part) =>
        part != null && !part.IsSubPart && part.Grabbed && FairingModule.Find(part) is { HasShell: false };

    // ------------------------------------------------------------------ on-screen guide

    private static void DrawOverlay(Part part, Camera camera, in double4x4 partToEgo, double ny, double nz, bool overUi)
    {
        FairingModule module = _module!;
        float scale = (float)new ScaleFactors(part.ScaleTotal).Scale;
        double topX = module.Base.BaseTopX;
        double4x4 m = partToEgo;

        // Silhouette direction: in the camera-facing plane, perpendicular to the axis.
        double uy = -nz, uz = ny;

        float2 ToScreen(ProfilePoint p, int side)
        {
            var local = new double3(topX + p.Height, side * p.Radius * uy, side * p.Radius * uz);
            return camera.EgoToScreen(local.Transform(m));
        }

        static bool Valid(float2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

        ImDrawListPtr dl = ImGui.GetBackgroundDrawList();
        var built = new ImColor8(235, 235, 245, 230);
        var next = _closing ? new ImColor8(255, 170, 60, 255) : new ImColor8(110, 230, 140, 255);

        for (int side = -1; side <= 1; side += 2)
        {
            for (int i = 0; i + 1 < Points.Count; i++)
            {
                float2 a = ToScreen(Points[i], side), b = ToScreen(Points[i + 1], side);
                if (Valid(a) && Valid(b)) dl.AddLine(a, b, built, 2f);
            }
            if (_candidate is ProfilePoint c)
            {
                float2 a = ToScreen(Points[^1], side), b = ToScreen(c, side);
                if (Valid(a) && Valid(b)) dl.AddLine(a, b, next, 2.5f);
                if (Valid(b)) dl.AddCircleFilled(b, 5f, next);
            }
        }
        // the axis, so it is clear where "the center" is
        float2 axis0 = ToScreen(new ProfilePoint(0f, 0f), 1);
        float2 axis1 = ToScreen(new ProfilePoint((_candidate?.Height ?? Points[^1].Height) + 0.25f, 0f), 1);
        if (Valid(axis0) && Valid(axis1)) dl.AddLine(axis0, axis1, new ImColor8(120, 160, 255, 160), 1f);

        if (overUi) return;
        float2 mouse = ImGui.GetMousePos() + new float2(20f, 12f);
        string line1 = _candidate is ProfilePoint cc
            ? _closing
                ? $"Click to close the fairing  (height {cc.Height * scale:0.00} m)"
                : $"Click to add a section  (height {cc.Height * scale:0.00} m, diameter {2f * cc.Radius * scale:0.00} m)"
            : "Move the mouse to shape the fairing";
        const string line2 = "Move near the center to close  |  Backspace: undo  |  Enter/Esc: stop";
        var shadow = new ImColor8(0, 0, 0, 200);
        dl.AddText(mouse + new float2(1f, 1f), shadow, line1);
        dl.AddText(mouse, next, line1);
        dl.AddText(mouse + new float2(1f, 19f), shadow, line2);
        dl.AddText(mouse + new float2(0f, 18f), new ImColor8(210, 210, 220, 255), line2);
    }
}
