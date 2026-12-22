// Copyright 2026 Arden Arrison
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Xml.Serialization;
using KSA;

namespace ProceduralFairings;

/// <summary>Static facts about each fairing base part this mod defines.</summary>
public sealed record FairingBaseInfo(string PartId, float BaseTopX, float BaseRadius);

/// <summary>
/// Added by the plugin to every ProceduralFairings base part. Holds the fairing shape, saves it with
/// the vehicle, contributes the skin mass, and jettisons the petals when its sequence (stage) fires.
/// </summary>
public sealed class FairingModule : Module<FairingModule>, IDisposable, ISequenced, IInertMass
{
    public const string ModuleTemplateId = "ProceduralFairing";

    public static readonly Dictionary<string, FairingBaseInfo> Bases = new()
    {
        ["ProceduralFairings_Base1W"] = new("ProceduralFairings_Base1W", 0.0365f, 0.5f),
        ["ProceduralFairings_Base2W"] = new("ProceduralFairings_Base2W", 0.073f, 1.0f),
        ["ProceduralFairings_Base3W"] = new("ProceduralFairings_Base3W", 0.1095f, 1.5f),
    };

    /// <summary>Saved inside each part's &lt;Components&gt; in vehicle and game save files.</summary>
    [XmlType(TypeName = "ProceduralFairing")]
    public class SaveData : SaveDataBase
    {
        [XmlAttribute] public string Profile = "";
        [XmlAttribute] public int Petals = 2;
        [XmlAttribute] public float Density = 6f;
        [XmlAttribute] public int Sequence;
        [XmlAttribute] public bool Deployed;
        [XmlAttribute] public float AutoJettisonKm;

        public bool ShouldSerializeSequence() => Sequence != 0;
        public bool ShouldSerializeDeployed() => Deployed;
        public bool ShouldSerializeAutoJettisonKm() => AutoJettisonKm > 0f;

        public override void OnDataLoad(Mod mod)
        {
        }
    }

    public readonly FairingBaseInfo Base;

    private FairingShape _shape;
    private FairingShape? _preview;
    private readonly List<WedgeInstance> _wedges = new();
    private FairingShape? _wedgesFor;

    /// <summary>False for a freshly placed base that has no fairing shell built yet.</summary>
    public bool HasShell { get; private set; }

    /// <summary>Seconds of game time since jettison, or null while the fairing is attached.</summary>
    public double? JettisonedAt { get; private set; }
    public bool Deployed { get; private set; }

    /// <summary>Altitude (km, barometric) above which the fairing jettisons itself in flight. 0 = off.</summary>
    public float AutoJettisonKm { get; set; }

    /// <summary>Editor-only: draw half the shell so the payload is visible.</summary>
    public bool Cutaway { get; set; }

    public int Sequence { get; set; }

    public bool IsActive => Deployed;

    public FairingModule(FairingBaseInfo baseInfo)
        : base(ModuleTemplateId)
    {
        Base = baseInfo;
        // New bases start empty: the shell is built with the mouse after the part is placed.
        _shape = EmptyShape(baseInfo.BaseRadius, 2, 6f);
        HasShell = false;
    }

    private static FairingShape EmptyShape(float baseRadius, int petals, float density) =>
        new(new[] { new ProfilePoint(0f, baseRadius) }, petals, density);

    /// <summary>The saved shape (also used for mass and aerodynamics). Only meaningful when <see cref="HasShell"/>.</summary>
    public FairingShape Shape => _shape;

    /// <summary>What to draw: the build preview if one is active, else the shell, else nothing.</summary>
    public FairingShape? DisplayShape => _preview ?? (HasShell ? _shape : null);

    /// <summary>Draw-only shape used while building with the mouse; null clears it. Never saved.</summary>
    public void SetPreview(FairingShape? preview) => _preview = preview;

    public static FairingModule? Find(Part? part)
    {
        if (part == null) return null;
        Span<FairingModule> span = part.FullPart.Modules.Get<FairingModule>();
        return span.IsEmpty ? null : span[0];
    }

    /// <summary>Draw instances for <see cref="DisplayShape"/> (rebuilt lazily when it changes).</summary>
    public List<WedgeInstance> Wedges
    {
        get
        {
            FairingShape? display = DisplayShape;
            if (display == null)
            {
                _wedges.Clear();
                _wedgesFor = null;
            }
            else if (!ReferenceEquals(display, _wedgesFor))
            {
                FairingGeometry.BuildWedges(display, Base.BaseTopX, _wedges);
                _wedgesFor = display;
            }
            return _wedges;
        }
    }

    /// <summary>Replaces the shape and refreshes mass and aerodynamics.</summary>
    public void SetShape(FairingShape shape)
    {
        _shape = shape;
        HasShell = true;
        RefreshPhysics();
    }

    /// <summary>Replaces the shape for drawing only (used while dragging); call <see cref="RefreshPhysics"/> after.</summary>
    public void SetShapeVisualOnly(FairingShape shape)
    {
        _shape = shape;
        HasShell = true;
    }

    /// <summary>Removes the shell, leaving an empty base (keeps petals and density).</summary>
    public void ClearShell()
    {
        _shape = EmptyShape(_shape.Points[0].Radius, _shape.Petals, _shape.ArealDensity);
        HasShell = false;
        RefreshPhysics();
    }

    public void RefreshPhysics()
    {
        Part part = Parent.FullPart;
        part.RecomputeInertMass();
        part.Tree?.MarkDerivedDirty(DerivedData.StaticMass | DerivedData.AeroMesh);
    }

    // ------------------------------------------------------------------ staging

    public void SetIsActive(Vehicle? vehicle, bool activationState)
    {
        if (activationState && !Deployed && vehicle != null)
        {
            Jettison();
        }
    }

    public void Jettison()
    {
        if (Deployed) return;
        Deployed = true;
        JettisonedAt = Universe.GetElapsedSeconds();
        RefreshPhysics();
        FairingLog.Info($"fairing on '{Parent.FullPart.Template.Id}' jettisoned");
    }

    /// <summary>Editor helper: put the shell back on (e.g. after testing).</summary>
    public void Restore()
    {
        Deployed = false;
        JettisonedAt = null;
        RefreshPhysics();
    }

    // ------------------------------------------------------------------ mass

    public OffsetMassProperties ComputeInertMassPropertiesAsmb(in ScaleFactors scale)
    {
        if (Deployed || !HasShell) return OffsetMassProperties.Zero;
        return FairingGeometry.ComputeMass(_shape, Base.BaseTopX, scale.Scale);
    }

    // ------------------------------------------------------------------ save / load

    public override SaveDataBase? GetSaveData(ref uint localRunningId, ModuleStateList states)
    {
        return new SaveData
        {
            LocalInstanceId = localRunningId++,
            InstanceOf = TemplateId,
            Profile = HasShell ? _shape.SerializePoints() : "",
            Petals = _shape.Petals,
            Density = _shape.ArealDensity,
            Sequence = Sequence,
            Deployed = Deployed,
            AutoJettisonKm = AutoJettisonKm,
        };
    }

    public override void ApplySaveData(SaveDataBase saveDataBase, ModuleStateList states)
    {
        if (saveDataBase is not SaveData data) return;
        if (FairingShape.TryParsePoints(data.Profile, out List<ProfilePoint> points) && points.Count >= 2)
        {
            _shape = new FairingShape(points, data.Petals, data.Density);
            HasShell = true;
        }
        else
        {
            _shape = EmptyShape(Base.BaseRadius, data.Petals, data.Density);
            HasShell = false;
        }
        _preview = null;
        Sequence = data.Sequence;
        Deployed = data.Deployed;
        // A fairing loaded already jettisoned stays hidden: pretend it separated long ago.
        JettisonedAt = data.Deployed ? double.NegativeInfinity : null;
        AutoJettisonKm = data.AutoJettisonKm;
        Parent.FullPart.RecomputeInertMass();
    }

    public override void Dispose()
    {
        base.Dispose();
    }
}
