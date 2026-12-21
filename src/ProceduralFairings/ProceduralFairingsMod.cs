// Copyright 2026 Arden Arrison
// SPDX-License-Identifier: Apache-2.0

using System;
using KSA;
using StarMap.API;

namespace ProceduralFairings;

/// <summary>StarMap entry point.</summary>
[StarMapMod]
public class ProceduralFairingsMod
{
    [StarMapBeforeMain]
    public void OnBeforeMain()
    {
        // Saves are read with XmlSerializers built from XmlHelper.AttributeOverrides; our save-data
        // type has to be registered before the game creates them.
        Patches.ApplySerializerPatch();
    }

    [StarMapImmediateLoad]
    public void OnImmediateLoad(Mod mod)
    {
        Patches.ApplyGamePatches();
        FairingLog.Info("loaded");
    }

    [StarMapAfterOnFrame]
    public void OnAfterFrame(double a, double b)
    {
        FairingFlight.Update();
    }

    [StarMapAfterGui]
    public void OnAfterGui(double dt)
    {
        FairingUi.Draw();
    }

    [StarMapUnload]
    public void OnUnload()
    {
        Patches.Unpatch();
    }
}

/// <summary>In-flight logic: automatic jettison above a set altitude.</summary>
internal static class FairingFlight
{
    public static void Update()
    {
        if (Program.IsEditorOpen) return;
        try
        {
            Vehicle? vehicle = Program.ControlledVehicle;
            if (vehicle == null) return;
            ReadOnlySpan<Part> parts = vehicle.Parts.Parts;
            double? altitudeKm = null;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].IsSubPart) continue;
                Span<FairingModule> m = parts[i].Modules.Get<FairingModule>();
                if (m.IsEmpty || m[0].Deployed || !m[0].HasShell || m[0].AutoJettisonKm <= 0f) continue;
                altitudeKm ??= vehicle.GetBarometricAltitude() / 1000.0;
                if (altitudeKm.Value >= m[0].AutoJettisonKm)
                {
                    m[0].Jettison();
                }
            }
        }
        catch (Exception ex)
        {
            FairingLog.Error("flight update failed", ex);
        }
    }
}
