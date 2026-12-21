// Copyright 2026 Arden Arrison
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using Brutal.Numerics;
using HarmonyLib;
using KSA;
using KSA.Aero;

namespace ProceduralFairings;

/// <summary>
/// KSA builds a vessel's aerodynamic body from its part colliders. This adds one convex hull per
/// fairing section (a solid truncated cone), so an attached fairing shields its payload and adds its
/// own drag; after jettison the hulls disappear.
/// </summary>
internal static class FairingAero
{
    private static readonly object HullLock = new();
    private static readonly BufferPool HullPool = new();
    private static readonly Dictionary<(int, int, int, int), (ConvexHull Hull, Vector3 Center)?> HullCache = new();

    private static Func<AeroShapeSet, ulong>? _computeHash;

    private static ulong ComputeHash(AeroShapeSet shapes)
    {
        _computeHash ??= AccessTools.MethodDelegate<Func<AeroShapeSet, ulong>>(
            AccessTools.Method(typeof(AeroMeshSource), "ComputeHash", new[] { typeof(AeroShapeSet) }));
        return _computeHash(shapes);
    }

    /// <summary>Replacement for AeroMeshSource.Gather (stock logic plus fairing hulls).</summary>
    public static AeroMeshSource Gather(PartTree tree)
    {
        var builder = new AeroShapeSetBuilder();
        var names = new List<string>();
        ReadOnlySpan<Part> parts = tree.Parts;
        for (int i = 0; i < parts.Length; i++)
        {
            Part part = parts[i];
            if (part.IsSubPart) continue;
            int index = names.Count;
            names.Add(part.Template.Id);
            Span<ColliderModule> colliders = part.SubtreeModules.Get<ColliderModule>();
            for (int j = 0; j < colliders.Length; j++)
            {
                ColliderModule collider = colliders[j];
                AeroMeshSource.AddCollider(builder, collider, collider.Parent.ComputeMatrixAsmb2VehicleAsmb(), index);
            }

            Span<FairingModule> fairings = part.Modules.Get<FairingModule>();
            if (!fairings.IsEmpty && !fairings[0].Deployed && fairings[0].HasShell)
            {
                try
                {
                    AddFairing(builder, fairings[0], part, index);
                }
                catch (Exception ex)
                {
                    FairingLog.Error("could not add fairing to aerodynamics", ex);
                }
            }
        }
        AeroShapeSet shapes = builder.Build();
        return new AeroMeshSource(shapes, names.ToArray(), ComputeHash(shapes));
    }

    private static void AddFairing(AeroShapeSetBuilder builder, FairingModule module, Part part, int partIndex)
    {
        double4x4 m = part.ComputeMatrixAsmb2VehicleAsmb();
        var ax = new Vector3((float)m.M11, (float)m.M12, (float)m.M13);
        var ay = new Vector3((float)m.M21, (float)m.M22, (float)m.M23);
        var az = new Vector3((float)m.M31, (float)m.M32, (float)m.M33);
        float scale = ax.Length();
        if (!(scale > 1e-6f)) return;
        var rot = new Matrix4x4(
            ax.X / scale, ax.Y / scale, ax.Z / scale, 0,
            ay.X / ay.Length(), ay.Y / ay.Length(), ay.Z / ay.Length(), 0,
            az.X / az.Length(), az.Y / az.Length(), az.Z / az.Length(), 0,
            0, 0, 0, 1);
        Quaternion orientation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rot));
        var position = new Vector3((float)m.M41, (float)m.M42, (float)m.M43);

        FairingShape shape = module.Shape;
        Span<Vector3> points = stackalloc Vector3[32];
        for (int s = 0; s < shape.SectionCount; s++)
        {
            ProfilePoint p0 = shape.Points[s], p1 = shape.Points[s + 1];
            if (p1.Height - p0.Height < 1e-3f || (p0.Radius < 1e-3f && p1.Radius < 1e-3f)) continue;

            var key = (Q(module.Base.BaseTopX + p0.Height, scale), Q(module.Base.BaseTopX + p1.Height, scale), Q(p0.Radius, scale), Q(p1.Radius, scale));
            (ConvexHull Hull, Vector3 Center)? entry;
            lock (HullLock)
            {
                if (!HullCache.TryGetValue(key, out entry))
                {
                    int n = FairingGeometry.SectionHullPoints(shape, module.Base.BaseTopX, s, scale, points);
                    entry = ConvexHullHelper.CreateShape(points[..n], HullPool, out Vector3 center, out ConvexHull hull)
                        ? (hull, center)
                        : null;
                    HullCache[key] = entry;
                }
            }
            if (entry == null) continue;

            int hullIndex = builder.AddHull(entry.Value.Hull);
            Vector3 shapePos = position + Vector3.Transform(entry.Value.Center, orientation);
            builder.Add(new AeroShape(AeroShapeKind.Hull, orientation, shapePos, Vector3.Zero, hullIndex), partIndex);
        }

        static int Q(float v, float scale) => (int)MathF.Round(v * scale * 1000f);
    }
}
