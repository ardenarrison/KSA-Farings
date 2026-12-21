// Copyright 2026 Arden Arrison
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KSA;

namespace ProceduralFairings;

/// <summary>
/// Draws fairing shells by adding instances of the baked ring-wedge part models to the game's
/// part renderer, right after a part tree has submitted its own parts for the frame.
/// </summary>
internal static class FairingRenderer
{
    /// <summary>Jettisoned petals are drawn flying away for this many seconds, then hidden.</summary>
    public const double JettisonAnimSeconds = 6.0;

    private static PartModel?[]? _models;
    private static bool _modelsFailed;
    private static readonly float4x4[] PetalMatrices = new float4x4[12];
    private static readonly bool[] PetalVisible = new bool[12];

    private static bool EnsureModels()
    {
        if (_models != null) return true;
        if (_modelsFailed) return false;
        try
        {
            var models = new PartModel?[FairingGeometry.RatioSteps + 1];
            int found = 0;
            for (int i = 0; i <= FairingGeometry.RatioSteps; i++)
            {
                SubPartTemplate sub = ModLibrary.Get<SubPartTemplate>($"ProceduralFairings_Ring{i:000}");
                foreach (ModuleBase.TemplateDataBase component in sub.Components)
                {
                    if (component is PartModelModule.Template t)
                    {
                        models[i] = PartModel.Get(t);
                        found++;
                        break;
                    }
                }
            }
            _models = models;
            FairingLog.Info($"loaded {found} ring wedge models");
            return true;
        }
        catch (Exception ex)
        {
            _modelsFailed = true;
            FairingLog.Error("could not load ring wedge models; fairing shells will not be drawn", ex);
            return false;
        }
    }

    public static void DrawTree(PartTree tree, in double4x4 matrixAsmb2Ego, bool isEditedVehicle, IViewport viewport, int frameIndex)
    {
        if (!viewport.HasAny(ViewportOptionFlags.RenderPartModels)) return;

        ReadOnlySpan<Part> parts = tree.Parts;
        bool any = false;
        for (int i = 0; i < parts.Length && !any; i++)
        {
            any = !parts[i].IsSubPart && !parts[i].Modules.Get<FairingModule>().IsEmpty;
        }
        if (!any || !EnsureModels()) return;

        int sharedFlags = 0;
        if (isEditedVehicle) sharedFlags |= 0x10;
        if (viewport.RendersInterior()) sharedFlags |= 0x20;
        if (Program.ReceivesVesselReflectionProbe(viewport, tree.OwningVehicle)) sharedFlags |= 0x2000;

        double now = Universe.GetElapsedSeconds();
        for (int i = 0; i < parts.Length; i++)
        {
            Part part = parts[i];
            if (part.IsSubPart) continue;
            Span<FairingModule> modules = part.Modules.Get<FairingModule>();
            if (modules.IsEmpty) continue;
            try
            {
                DrawFairing(modules[0], part, in matrixAsmb2Ego, sharedFlags, now, viewport, frameIndex);
            }
            catch (Exception ex)
            {
                FairingLog.Error("draw failed", ex);
            }
        }
    }

    private static void DrawFairing(FairingModule module, Part part, in double4x4 matrixAsmb2Ego, int sharedFlags, double now, IViewport viewport, int frameIndex)
    {
        FairingShape? display = module.DisplayShape;
        if (display == null) return;
        FairingShape shape = display;
        int petals = shape.Petals;
        double sinceJettison = 0;
        if (module.Deployed)
        {
            double? at = module.JettisonedAt;
            sinceJettison = at.HasValue ? now - at.Value : double.PositiveInfinity;
            if (!(sinceJettison < JettisonAnimSeconds)) return;
            for (int p = 0; p < petals; p++)
            {
                PetalMatrices[p] = FairingGeometry.PetalJettisonMatrix(shape, module.Base.BaseTopX, p, (float)Math.Max(0, sinceJettison));
            }
        }

        bool cutaway = module.Cutaway && Program.IsEditorOpen;
        for (int p = 0; p < petals; p++)
        {
            // Cutaway hides the petals on the -Z half so the payload shows through.
            float a = FairingGeometry.PetalCenterAngle(p, petals);
            PetalVisible[p] = !cutaway || MathF.Sin(a) >= -1e-3f;
        }

        double4x4 partToEgo = part.ComputeMatrixAsmb2VehicleAsmb() * matrixAsmb2Ego;
        float4x4 partToEgoF = float4x4.Pack(in partToEgo);

        int flags = sharedFlags;
        if (part.Grabbed) flags |= 2;
        if (part.FakeTranslucent) flags |= 4;

        List<WedgeInstance> wedges = module.Wedges;
        PartModel?[] models = _models!;
        for (int i = 0; i < wedges.Count; i++)
        {
            WedgeInstance w = wedges[i];
            if (!PetalVisible[w.Petal]) continue;
            PartModel? model = models[w.MeshIndex];
            if (model == null) continue;

            float4x4 local = module.Deployed ? w.Local * PetalMatrices[w.Petal] : w.Local;
            model.AddInstance(new PartModel.PerInstanceData
            {
                ModelMatrix = local * partToEgoF,
                StateBitFlag = flags,
            }, viewport, frameIndex);
        }
    }
}
