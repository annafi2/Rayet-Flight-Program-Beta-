using System;
using HarmonyLib;
using SFS.Builds;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.UI;

namespace SFSFlightProgram
{
    [HarmonyPatch(typeof(Part), "DrawPartStats", new[] { typeof(Part[]), typeof(StatsMenu), typeof(PartDrawSettings) })]
    public static class PartMenuLinkPatch
    {
        static Part lastPart;
        static Part[] lastAllParts;
        static PartDrawSettings lastSettings;
        static StatsMenu lastDrawer;

        static void Postfix(Part __instance, Part[] allParts, StatsMenu drawer, PartDrawSettings settings)
        {
            try
            {
                if (settings == null || !settings.build || __instance == null || drawer == null)
                    return;

                if (!ProbeLinkManager.IsControllableProbePart(__instance))
                    return;

                lastPart = __instance;
                lastAllParts = allParts;
                lastSettings = settings;
                lastDrawer = drawer;

                Part targetPart = __instance;
                Action<Action> register = a => ProbeLinkManager.OnLinksChanged += a;
                Action<Action> unregister = a => ProbeLinkManager.OnLinksChanged -= a;

                drawer.DrawStat_Separate(
                    -50,
                    () => "Flight Program",
                    () => GetProgramDisplayValue(targetPart),
                    null,
                    register,
                    unregister);

                drawer.DrawFullButton(
                    -51,
                    () => Localization.T("Link / Pilih Program", "Link / Select Program"),
                    () => BuildEditorUI.OpenPartProgramPicker(targetPart),
                    () => true,
                    register,
                    unregister);

                if (ProbeLinkManager.GetLinkForBuildPart(targetPart) != null)
                {
                    drawer.DrawFullButton(
                        -52,
                        () => GetTriggerDisplayValue(targetPart),
                        () => OnCycleTriggerClicked(targetPart),
                        () => ProbeLinkManager.GetLinkForBuildPart(targetPart) != null,
                        register,
                        unregister);
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("PartMenuLinkPatch", "Part.DrawPartStats Postfix error", ex);
            }
        }

        static string GetProgramDisplayValue(Part part)
        {
            ProbeProgramLink link = ProbeLinkManager.GetLinkForBuildPart(part);
            if (link == null)
                return Localization.T("Belum di-link", "None");
            return string.IsNullOrWhiteSpace(link.ProgramName) ? "Program" : link.ProgramName;
        }

        static string GetTriggerDisplayValue(Part part)
        {
            ProbeProgramLink link = ProbeLinkManager.GetLinkForBuildPart(part);
            if (link == null)
                return Localization.T("Mulai: Launch", "Start: Launch");
            return ProbeLinkManager.GetStartTriggerLabel(link.StartTrigger);
        }

        static void OnCycleTriggerClicked(Part part)
        {
            try
            {
                ProbeStartTrigger? next = ProbeLinkManager.CycleStartTrigger(part);
                if (!next.HasValue) return;

                BuildEditorUI.RefreshProbeLinksUiIfOpen();
                string msg = ProbeLinkManager.GetStartTriggerLabel(next.Value);
                MsgDrawer.main?.Log($"{ProbeLinkManager.NormalizePartName(part.name)}: {msg}");
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("PartMenuCycleTrigger", "OnCycleTriggerClicked error", ex);
            }
        }

        public static void RefreshOpenPartMenu(Part targetPart, bool structuralChange)
        {
            ProbeLinkManager.NotifyLinksChanged();

            if (!structuralChange || targetPart == null)
                return;

            try
            {
                if (BuildManager.main == null ||
                    BuildManager.main.buildMenus == null ||
                    BuildManager.main.buildMenus.partMenu == null)
                {
                    return;
                }

                if (lastPart != targetPart || lastDrawer == null || lastDrawer.gameObject == null || !lastDrawer.gameObject.activeInHierarchy)
                    return;

                Part[] partsToDraw = (lastAllParts != null && lastAllParts.Length > 0)
                    ? lastAllParts
                    : new[] { targetPart };
                PartDrawSettings drawSettings = lastSettings ?? PartDrawSettings.BuildSettings;

                BuildManager.main.buildMenus.partMenu.Open_DrawPart(
                    () => true,
                    partsToDraw,
                    drawSettings,
                    AttachWithArrow.FollowPart(targetPart),
                    false,
                    true);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("RefreshOpenPartMenu", "PartMenuLinkPatch.RefreshOpenPartMenu error", ex);
            }
        }
    }

    [HarmonyPatch(typeof(BuildManager), "Launch")]
    public static class BuildManagerLaunchSyncPatch
    {
        static void Prefix()
        {
            try
            {
                ProbeLinkManager.SyncAllBuildPartPositions();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("BuildManagerLaunchSync", "BuildManagerLaunchSyncPatch error", ex);
            }
        }
    }
}

