// Copyright 2026 Arden Arrison
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Reflection;
using System.Xml.Serialization;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;
using KSA.Aero;
using RenderCore.Input;

namespace ProceduralFairings;

/// <summary>Harmony patches. Each is applied separately so one failing (after a game update) does not take down the rest.</summary>
internal static class Patches
{
    public const string HarmonyId = "ksa.mod.proceduralfairings";
    private static Harmony? _harmony;

    private static Harmony H => _harmony ??= new Harmony(HarmonyId);

    /// <summary>Must run before the game builds its save-file serializers (StarMap "before main").</summary>
    public static void ApplySerializerPatch()
    {
        Try("XmlHelper.BuildAttributeOverrides", () =>
        {
            H.Patch(AccessTools.Method(typeof(XmlHelper), nameof(XmlHelper.BuildAttributeOverrides)),
                postfix: new HarmonyMethod(typeof(Patches), nameof(BuildAttributeOverridesPostfix)));
            // In case the static field was already initialised, rebuild it with our type included.
            XmlHelper.AttributeOverrides = XmlHelper.BuildAttributeOverrides();
        });
    }

    public static void ApplyGamePatches()
    {
        Try("ModuleList.CreateModules", () => H.Patch(
            AccessTools.Method(typeof(ModuleList), nameof(ModuleList.CreateModules)),
            prefix: new HarmonyMethod(typeof(Patches), nameof(CreateModulesPrefix))));

        Try("PartTree.UpdateRenderData", () => H.Patch(
            AccessTools.Method(typeof(PartTree), nameof(PartTree.UpdateRenderData)),
            postfix: new HarmonyMethod(typeof(Patches), nameof(RenderPostfix))));

        Try("PartTree.ComposeRenderData", () => H.Patch(
            AccessTools.Method(typeof(PartTree), nameof(PartTree.ComposeRenderData)),
            postfix: new HarmonyMethod(typeof(Patches), nameof(RenderPostfix))));

        Try("AeroMeshSource.Gather", () => H.Patch(
            AccessTools.Method(typeof(AeroMeshSource), nameof(AeroMeshSource.Gather)),
            prefix: new HarmonyMethod(typeof(Patches), nameof(GatherPrefix))));

        Try("VehicleEditor.OnMouseButton", () => H.Patch(
            AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnMouseButton)),
            prefix: new HarmonyMethod(typeof(Patches), nameof(EditorMouseButtonPrefix)),
            postfix: new HarmonyMethod(typeof(Patches), nameof(EditorMouseButtonPostfix))));

        Try("VehicleEditor.OnKey", () => H.Patch(
            AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.OnKey)),
            prefix: new HarmonyMethod(typeof(Patches), nameof(EditorKeyPrefix))));
    }

    public static void Unpatch() => _harmony?.UnpatchAll(HarmonyId);

    private static void Try(string what, Action apply)
    {
        try
        {
            apply();
        }
        catch (Exception ex)
        {
            FairingLog.Error("patch '" + what + "' failed", ex);
        }
    }

    // ------------------------------------------------------------------ patch bodies

    private static void BuildAttributeOverridesPostfix(XmlAttributeOverrides __result)
    {
        XmlAttributes? attrs = __result[typeof(PartInstance), "Components"];
        if (attrs == null) return;
        foreach (XmlElementAttribute e in attrs.XmlElements)
        {
            if (e.Type == typeof(FairingModule.SaveData)) return;
        }
        attrs.XmlElements.Add(new XmlElementAttribute("ProceduralFairing", typeof(FairingModule.SaveData)));
    }

    private static void CreateModulesPrefix(Part part, PartTemplate template)
    {
        if (template != null && FairingModule.Bases.TryGetValue(template.Id, out FairingBaseInfo? info))
        {
            part.Modules.Add(new FairingModule(info) { Parent = part });
        }
    }

    private static void RenderPostfix(PartTree __instance, ref double4x4 matrixAsmb2Ego, bool isEditedVehicle, IViewport viewport, int frameIndex)
    {
        try
        {
            FairingRenderer.DrawTree(__instance, in matrixAsmb2Ego, isEditedVehicle, viewport, frameIndex);
        }
        catch (Exception ex)
        {
            FairingLog.Error("render hook failed", ex);
        }
    }

    private static bool GatherPrefix(PartTree tree, ref AeroMeshSource __result)
    {
        try
        {
            __result = FairingAero.Gather(tree);
            return false;
        }
        catch (Exception ex)
        {
            FairingLog.Error("aero gather failed, using stock gather", ex);
            return true;
        }
    }

    /// <summary>While building a fairing, left clicks in the 3D view add rings instead of picking parts.</summary>
    private static bool EditorMouseButtonPrefix(GlfwMouseButton button, GlfwButtonAction action, ref bool __result)
    {
        try
        {
            if (!FairingBuilder.Active || button != GlfwMouseButton.Number1) return true;
            if (action == GlfwButtonAction.Release) FairingBuilder.Click();
            __result = true;
            return false;
        }
        catch (Exception ex)
        {
            FairingLog.Error("build click failed", ex);
            FairingBuilder.Cancel();
            return true;
        }
    }

    /// <summary>Right-clicking a fairing base (the click that opens its part menu) also opens the fairing window.</summary>
    private static void EditorMouseButtonPostfix(VehicleEditor __instance, GlfwMouseButton button, GlfwButtonAction action, bool __result)
    {
        try
        {
            if (!__result || button != GlfwMouseButton.Number2 || action != GlfwButtonAction.Release) return;
            Part? part = __instance.Highlighted;
            if (part == null || part.Grabbed) return;
            part = part.FullPart;
            if (FairingModule.Find(part) != null) FairingUi.ToggleFor(part);
        }
        catch (Exception ex)
        {
            FairingLog.Error("fairing right-click failed", ex);
        }
    }

    /// <summary>While building: Backspace removes the last ring, Enter/Esc stop building.</summary>
    private static bool EditorKeyPrefix(GlfwKeyEvent keyEvent, ref bool __result)
    {
        try
        {
            if (!FairingBuilder.Active || ImGui.GetIO().WantTextInput) return true;
            var (_, action, key, _) = keyEvent;
            bool handled = key switch
            {
                GlfwKey.Backspace => true,
                GlfwKey.Escape or GlfwKey.Enter => true,
                _ => false,
            };
            if (!handled) return true;
            if (action == GlfwKeyAction.Press)
            {
                if (key == GlfwKey.Backspace) FairingBuilder.RemoveLast();
                else FairingBuilder.Finish();
            }
            else if (action == GlfwKeyAction.Repeat && key == GlfwKey.Backspace)
            {
                FairingBuilder.RemoveLast();
            }
            __result = true;
            return false;
        }
        catch (Exception ex)
        {
            FairingLog.Error("build key failed", ex);
            return true;
        }
    }

}
