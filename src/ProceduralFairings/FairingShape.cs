// Copyright 2026 Arden Arrison
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ProceduralFairings;

/// <summary>One point of the fairing profile, in part-local metres. Height is measured up from the top of the base.</summary>
public readonly record struct ProfilePoint(float Height, float Radius);

/// <summary>
/// Immutable description of one fairing: its profile (a list of height/radius points joined by
/// truncated cones), how many petals it splits into, and how heavy its skin is.
/// Modules swap whole instances, so the render, aero and mass code can read one without locks.
/// </summary>
public sealed class FairingShape
{
    public const int MaxPoints = 48;
    public const float MinRadius = 0f;
    public const float MaxRadius = 25f;
    public const float MaxHeight = 80f;
    public static readonly int[] AllowedPetals = { 2, 3, 4, 6, 8, 12 };

    public ProfilePoint[] Points { get; }
    public int Petals { get; }

    /// <summary>Skin areal density in kg/m^2 (composite fairings are roughly 4-10).</summary>
    public float ArealDensity { get; }

    public int SectionCount => Points.Length - 1;
    public float TotalHeight => Points[^1].Height;

    public FairingShape(IReadOnlyList<ProfilePoint> points, int petals, float arealDensity)
    {
        Points = Sanitize(points);
        Petals = SnapPetals(petals);
        ArealDensity = Math.Clamp(float.IsFinite(arealDensity) ? arealDensity : 6f, 0.1f, 200f);
    }

    public FairingShape WithPoints(IReadOnlyList<ProfilePoint> points) => new(points, Petals, ArealDensity);
    public FairingShape WithPetals(int petals) => new(Points, petals, ArealDensity);
    public FairingShape WithDensity(float density) => new(Points, Petals, density);

    public float MaxProfileRadius
    {
        get
        {
            float m = 0f;
            foreach (ProfilePoint p in Points) m = Math.Max(m, p.Radius);
            return m;
        }
    }

    /// <summary>Lateral skin area at scale 1, in m^2.</summary>
    public float SurfaceArea
    {
        get
        {
            double a = 0;
            for (int i = 0; i < SectionCount; i++)
            {
                ProfilePoint p0 = Points[i], p1 = Points[i + 1];
                double h = p1.Height - p0.Height;
                double dr = p1.Radius - p0.Radius;
                a += Math.PI * (p0.Radius + p1.Radius) * Math.Sqrt(h * h + dr * dr);
            }
            return (float)a;
        }
    }

    /// <summary>True when the profile ends at radius 0, i.e. the nose is closed.</summary>
    public bool IsClosed => Points[^1].Radius <= 1e-3f;

    public static int SnapPetals(int petals)
    {
        int best = AllowedPetals[0];
        foreach (int p in AllowedPetals)
        {
            if (Math.Abs(p - petals) < Math.Abs(best - petals)) best = p;
        }
        return best;
    }

    /// <summary>Clamps values, sorts by height, forces the first point to height 0 and drops duplicates.</summary>
    public static ProfilePoint[] Sanitize(IReadOnlyList<ProfilePoint> input)
    {
        var list = new List<ProfilePoint>(input.Count);
        foreach (ProfilePoint p in input)
        {
            float h = float.IsFinite(p.Height) ? Math.Clamp(p.Height, 0f, MaxHeight) : 0f;
            float r = float.IsFinite(p.Radius) ? Math.Clamp(p.Radius, MinRadius, MaxRadius) : 0f;
            list.Add(new ProfilePoint(h, r));
        }
        if (list.Count == 0) list.Add(new ProfilePoint(0f, 0.5f));
        list.Sort((a, b) => a.Height.CompareTo(b.Height));
        list[0] = list[0] with { Height = 0f };

        var result = new List<ProfilePoint>(list.Count) { list[0] };
        for (int i = 1; i < list.Count && result.Count < MaxPoints; i++)
        {
            if (list[i].Height - result[^1].Height < 0.005f) continue;
            result.Add(list[i]);
        }
        if (result.Count < 2)
        {
            result.Add(new ProfilePoint(result[0].Height + 0.5f, 0f));
        }
        return result.ToArray();
    }

    // ---------------------------------------------------------------- persistence

    public string SerializePoints()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Points.Length; i++)
        {
            if (i > 0) sb.Append(';');
            sb.Append(Points[i].Height.ToString("0.####", CultureInfo.InvariantCulture));
            sb.Append(':');
            sb.Append(Points[i].Radius.ToString("0.####", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    public static bool TryParsePoints(string? text, out List<ProfilePoint> points)
    {
        points = new List<ProfilePoint>();
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (string pair in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = pair.Split(':');
            if (parts.Length != 2) return false;
            if (!float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float h)) return false;
            if (!float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float r)) return false;
            points.Add(new ProfilePoint(h, r));
        }
        return points.Count >= 2;
    }
}

public enum NoseShape
{
    Ogive,
    Elliptical,
    Cone,
    PowerHalf,
    Open,
}

/// <summary>Parameters for the "generate profile" helper in the editor window.</summary>
public struct ProfileRecipe
{
    public float BaseRadius;
    public float BodyRadius;
    public float FlareLength;
    public float BodyLength;
    public float NoseLength;
    public NoseShape Nose;
    public int NoseSegments;

    public static ProfileRecipe Default(float baseRadius) => new()
    {
        BaseRadius = baseRadius,
        BodyRadius = baseRadius,
        FlareLength = 0f,
        BodyLength = baseRadius * 3f,
        NoseLength = baseRadius * 2.2f,
        Nose = NoseShape.Ogive,
        NoseSegments = 10,
    };

    public readonly List<ProfilePoint> Build()
    {
        var pts = new List<ProfilePoint> { new(0f, BaseRadius) };
        float h = 0f;
        float R = Math.Max(BodyRadius, 0.01f);
        if (FlareLength > 0.01f && Math.Abs(BodyRadius - BaseRadius) > 1e-3f)
        {
            h += FlareLength;
            pts.Add(new ProfilePoint(h, R));
        }
        if (BodyLength > 0.01f)
        {
            h += BodyLength;
            pts.Add(new ProfilePoint(h, R));
        }
        else if (pts.Count == 1 || Math.Abs(pts[^1].Radius - R) > 1e-3f)
        {
            // No body: make sure the nose starts from the body radius.
            h += 0.01f;
            pts.Add(new ProfilePoint(h, R));
        }

        if (Nose == NoseShape.Open || NoseLength <= 0.01f)
        {
            return pts;
        }

        float L = NoseLength;
        int n = Math.Clamp(NoseSegments, 1, FairingShape.MaxPoints - pts.Count - 1);
        for (int i = 1; i <= n; i++)
        {
            // Cosine spacing puts more points near the tip, where curvature is highest.
            float s = (float)(1.0 - Math.Cos(0.5 * Math.PI * i / n));
            if (Nose == NoseShape.Cone) s = (float)i / n;
            float u = L * s;               // distance up from the start of the nose
            float x = L - u;               // distance down from the tip
            float r = Nose switch
            {
                NoseShape.Cone => R * x / L,
                NoseShape.Elliptical => R * MathF.Sqrt(Math.Max(0f, 1f - (u / L) * (u / L))),
                NoseShape.PowerHalf => R * MathF.Sqrt(Math.Max(0f, x / L)),
                _ => Ogive(R, L, u),
            };
            if (i == n) r = 0f;
            pts.Add(new ProfilePoint(h + u, Math.Max(0f, r)));
        }
        return pts;
    }

    private static float Ogive(float R, float L, float u)
    {
        if (L < R)
        {
            // A tangent ogive needs L >= R; fall back to an ellipse for stubby noses.
            return R * MathF.Sqrt(Math.Max(0f, 1f - (u / L) * (u / L)));
        }
        float rho = (R * R + L * L) / (2f * R);
        return MathF.Sqrt(Math.Max(0f, rho * rho - u * u)) + R - rho;
    }
}
