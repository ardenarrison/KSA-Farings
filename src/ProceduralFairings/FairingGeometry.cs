// Copyright 2026 Arden Arrison
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Numerics;
using Brutal.Numerics;
using KSA;

namespace ProceduralFairings;

/// <summary>One drawn ring wedge: which baked mesh to use and where it goes, in part-local space.</summary>
public struct WedgeInstance
{
    public int MeshIndex;
    public float4x4 Local;
    public int Petal;
    public int Wedge;
}

/// <summary>
/// Turns a <see cref="FairingShape"/> into draw instances, mass properties and aero hull points.
/// All coordinates are part-local: +X is up, the base top sits at <c>baseTopX</c>.
/// Matrices use KSA's row-vector convention (p' = p * M, translation in row 4).
/// </summary>
public static class FairingGeometry
{
    // Must match tools/gen_assets.py
    public const int RatioSteps = 200;
    public const int WedgeCount = 24;
    public const float WedgeAngle = MathF.PI * 2f / WedgeCount;

    public static void BuildWedges(FairingShape shape, float baseTopX, List<WedgeInstance> into)
    {
        into.Clear();
        ProfilePoint[] pts = shape.Points;
        for (int s = 0; s < pts.Length - 1; s++)
        {
            float x0 = baseTopX + pts[s].Height;
            float x1 = baseTopX + pts[s + 1].Height;
            float r0 = pts[s].Radius;
            float r1 = pts[s + 1].Radius;
            float h = x1 - x0;
            if (h <= 1e-5f || (r0 <= 1e-5f && r1 <= 1e-5f)) continue;

            bool flipped = r1 > r0;
            float rBig = flipped ? r1 : r0;
            float k = (flipped ? r0 : r1) / rBig;
            int mesh = Math.Clamp((int)MathF.Round(k * RatioSteps), 0, RatioSteps);

            for (int w = 0; w < WedgeCount; w++)
            {
                float4x4 m;
                if (!flipped)
                {
                    float phi = w * WedgeAngle;
                    float c = MathF.Cos(phi), sn = MathF.Sin(phi);
                    m = new float4x4(
                        h, 0, 0, 0,
                        0, rBig * c, rBig * sn, 0,
                        0, -rBig * sn, rBig * c, 0,
                        x0, 0, 0, 1);
                }
                else
                {
                    // Drawn upside down from the wide end; the angle is mirrored and offset so the
                    // wedge still covers [w, w+1] * WedgeAngle. Determinant stays positive.
                    float phi = (w + 1) * WedgeAngle;
                    float c = MathF.Cos(phi), sn = MathF.Sin(phi);
                    m = new float4x4(
                        -h, 0, 0, 0,
                        0, rBig * c, rBig * sn, 0,
                        0, rBig * sn, -rBig * c, 0,
                        x1, 0, 0, 1);
                }
                into.Add(new WedgeInstance
                {
                    MeshIndex = mesh,
                    Local = m,
                    Petal = w * shape.Petals / WedgeCount,
                    Wedge = w,
                });
            }
        }
    }

    /// <summary>Centre angle of a petal around the X axis, measured from +Y towards +Z.</summary>
    public static float PetalCenterAngle(int petal, int petals) => (petal + 0.5f) * MathF.PI * 2f / petals;

    /// <summary>
    /// Part-local transform for a jettisoned petal <paramref name="t"/> seconds after separation:
    /// it swings outward about its hinge at the base, then drifts away and falls behind.
    /// </summary>
    public static float4x4 PetalJettisonMatrix(FairingShape shape, float baseTopX, int petal, float t)
    {
        float theta = PetalCenterAngle(petal, shape.Petals);
        float c = MathF.Cos(theta), s = MathF.Sin(theta);
        float r0 = shape.Points[0].Radius;
        float size = Math.Max(shape.TotalHeight, 0.5f);

        var hinge = new Vector3(baseTopX, r0 * c, r0 * s);
        var outward = new Vector3(0f, c, s);
        var axis = new Vector3(0f, -s, c);

        float angle = MathF.Min(1.9f, 1.4f * t + 0.6f * t * t);
        Vector3 drift = outward * (0.25f * size * t + 0.15f * size * t * t) - Vector3.UnitX * (0.2f * size * t * t);

        Matrix4x4 m = Matrix4x4.CreateTranslation(-hinge)
                      * Matrix4x4.CreateFromAxisAngle(axis, angle)
                      * Matrix4x4.CreateTranslation(hinge + drift);
        return ToFloat4x4(in m);
    }

    public static float4x4 ToFloat4x4(in Matrix4x4 m) => new(
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44);

    /// <summary>
    /// Mass properties of the skin as a thin shell of revolution, about its centroid, in part asmb space.
    /// Lengths are multiplied by <paramref name="scale"/> (the part's editor scale).
    /// </summary>
    public static OffsetMassProperties ComputeMass(FairingShape shape, float baseTopX, double scale)
    {
        float sc = (float)scale;
        double mass = 0, mx = 0;
        double iAxial = 0, iTransOrigin = 0;
        const int sub = 12;
        ProfilePoint[] pts = shape.Points;
        for (int s = 0; s < pts.Length - 1; s++)
        {
            double x0 = (baseTopX + pts[s].Height) * sc, x1 = (baseTopX + pts[s + 1].Height) * sc;
            double r0 = pts[s].Radius * sc, r1 = pts[s + 1].Radius * sc;
            double slant = Math.Sqrt((x1 - x0) * (x1 - x0) + (r1 - r0) * (r1 - r0)) / sub;
            for (int j = 0; j < sub; j++)
            {
                double f = (j + 0.5) / sub;
                double x = x0 + (x1 - x0) * f;
                double r = r0 + (r1 - r0) * f;
                double dm = 2 * Math.PI * r * slant * shape.ArealDensity;
                mass += dm;
                mx += dm * x;
                iAxial += dm * r * r;
                iTransOrigin += dm * (0.5 * r * r + x * x);
            }
        }
        if (mass <= 1e-6)
        {
            return OffsetMassProperties.Zero;
        }
        double xc = mx / mass;
        double iTrans = Math.Max(iTransOrigin - mass * xc * xc, 1e-6);
        return new OffsetMassProperties
        {
            Offset = new float3((float)xc, 0f, 0f),
            Props = new MassProperties
            {
                Mass = (float)mass,
                Inertia = Symmetric3x3Ex.CreateFromDiagonal(new float3((float)iAxial, (float)iTrans, (float)iTrans)),
            },
        };
    }

    /// <summary>Points of the solid truncated cone of one section, part-local and scaled, for an aero hull.</summary>
    public static int SectionHullPoints(FairingShape shape, float baseTopX, int section, float scale, Span<Vector3> into)
    {
        const int ring = 16;
        ProfilePoint p0 = shape.Points[section], p1 = shape.Points[section + 1];
        float x0 = (baseTopX + p0.Height) * scale, x1 = (baseTopX + p1.Height) * scale;
        float r0 = p0.Radius * scale, r1 = p1.Radius * scale;
        int n = 0;
        for (int end = 0; end < 2; end++)
        {
            float x = end == 0 ? x0 : x1;
            float r = end == 0 ? r0 : r1;
            if (r < 1e-4f)
            {
                into[n++] = new Vector3(x, 0f, 0f);
                continue;
            }
            for (int i = 0; i < ring; i++)
            {
                float a = i * MathF.PI * 2f / ring;
                into[n++] = new Vector3(x, r * MathF.Cos(a), r * MathF.Sin(a));
            }
        }
        return n;
    }
}
