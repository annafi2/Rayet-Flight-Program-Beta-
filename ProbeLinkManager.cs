using System;
using System.Collections.Generic;
using System.IO;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.UI;
using UnityEngine;

namespace SFSFlightProgram
{
    public enum ProbeStartTrigger
    {
        OnLaunch = 0,
        OnSeparation = 1,
        OnPrimaryComplete = 2
    }

    public class ProbeProgramLink
    {
        public string LinkId = Guid.NewGuid().ToString("N");
        public string PartName = "";
        public float RelX;
        public float RelY;
        public string ProgramName = "";
        public List<CommandGroup> ProgramGroups = new List<CommandGroup>();
        public ProbeStartTrigger StartTrigger = ProbeStartTrigger.OnLaunch;
        public Part BuildPartRef;
    }

    public static class ProbeLinkManager
    {
        public const string BlueprintLinksFileName = ProgramSaveManager.BlueprintLinksFileName;
        public static string PersistentLinksFilePath => ProgramSaveManager.PersistentLinksFilePath;

        public static readonly List<ProbeProgramLink> Links = new List<ProbeProgramLink>();
        public static event Action OnLinksChanged;

        static bool suppressAutoSave = false;
        static bool isSavingPersistent = false;
        static bool lastBlueprintLoadHadEmptyGrid = false;

        public static void NotifyLinksChanged()
        {
            try
            {
                OnLinksChanged?.Invoke();
            }
            catch { }

            if (!suppressAutoSave)
                SavePersistentLinks();
        }

        public static string NormalizePartName(string raw)
        {
            return string.IsNullOrEmpty(raw) ? "" : raw.Replace("(Clone)", "").Trim();
        }

        public static string GetStartTriggerLabel(ProbeStartTrigger trigger)
        {
            switch (trigger)
            {
                case ProbeStartTrigger.OnSeparation:
                    return Localization.T("Mulai: Saat Pisah", "Start: On Sep");
                case ProbeStartTrigger.OnPrimaryComplete:
                    return Localization.T("Mulai: Stlh Utama", "Start: After Main");
                case ProbeStartTrigger.OnLaunch:
                default:
                    return Localization.T("Mulai: Launch", "Start: Launch");
            }
        }

        public static string GetStartTriggerShortTag(ProbeStartTrigger trigger)
        {
            switch (trigger)
            {
                case ProbeStartTrigger.OnSeparation:
                    return Localization.T("[Saat Pisah]", "[On Sep]");
                case ProbeStartTrigger.OnPrimaryComplete:
                    return Localization.T("[Stlh Utama]", "[After Main]");
                case ProbeStartTrigger.OnLaunch:
                default:
                    return "[Launch]";
            }
        }

        public static int CountCommands(List<CommandGroup> groups)
        {
            if (groups == null) return 0;
            int count = 0;
            for (int g = 0; g < groups.Count; g++)
            {
                CommandGroup grp = groups[g];
                if (grp == null || grp.Commands == null) continue;
                count += CountCommandList(grp.Commands);
            }
            return count;
        }

        static int CountCommandList(List<FlightCommand> commands)
        {
            if (commands == null) return 0;
            int count = 0;
            for (int i = 0; i < commands.Count; i++)
            {
                FlightCommand cmd = commands[i];
                if (cmd == null) continue;
                count++;
                if (cmd.SubCommands != null && cmd.SubCommands.Count > 0)
                    count += CountCommandList(cmd.SubCommands);
            }
            return count;
        }

        public static bool HasAnyValidLinks()
        {
            for (int i = 0; i < Links.Count; i++)
            {
                ProbeProgramLink link = Links[i];
                if (link != null && CountCommands(link.ProgramGroups) > 0)
                    return true;
            }
            return false;
        }

        public static List<CommandGroup> DeepCloneGroups(List<CommandGroup> src)
        {
            List<CommandGroup> cloned = new List<CommandGroup>();
            if (src == null) return cloned;

            for (int g = 0; g < src.Count; g++)
            {
                CommandGroup gSrc = src[g];
                if (gSrc == null) continue;

                CommandGroup gCopy = new CommandGroup(gSrc.Name)
                {
                    IsExpanded = gSrc.IsExpanded,
                    Commands = new List<FlightCommand>()
                };

                if (gSrc.Commands != null)
                {
                    for (int c = 0; c < gSrc.Commands.Count; c++)
                    {
                        FlightCommand cCopy = DeepCloneCommand(gSrc.Commands[c]);
                        if (cCopy != null)
                            gCopy.Commands.Add(cCopy);
                    }
                }

                cloned.Add(gCopy);
            }

            return cloned;
        }

        static FlightCommand DeepCloneCommand(FlightCommand src)
        {
            if (src == null) return null;

            List<PartTargetSignature> clonedTargets = null;
            if (src.TargetParts != null)
            {
                clonedTargets = new List<PartTargetSignature>(src.TargetParts.Count);
                for (int i = 0; i < src.TargetParts.Count; i++)
                {
                    PartTargetSignature sig = src.TargetParts[i];
                    if (sig == null) continue;
                    clonedTargets.Add(new PartTargetSignature
                    {
                        PartName = sig.PartName,
                        RelX = sig.RelX,
                        RelY = sig.RelY,
                        BuildPartRef = sig.BuildPartRef
                    });
                }
            }

            FlightCommand copy = new FlightCommand(
                src.Type,
                src.Value,
                clonedTargets,
                src.Value2,
                src.Value3,
                src.Value4,
                src.TextParam)
            {
                IsExpanded = src.IsExpanded,
                SubCommands = new List<FlightCommand>()
            };

            if (src.SubCommands != null)
            {
                for (int i = 0; i < src.SubCommands.Count; i++)
                {
                    FlightCommand subCopy = DeepCloneCommand(src.SubCommands[i]);
                    if (subCopy != null)
                        copy.SubCommands.Add(subCopy);
                }
            }

            return copy;
        }

        public static bool IsControllableProbePart(Part part)
        {
            if (part == null) return false;
            try
            {
                ControlModule[] mods = part.GetModules<ControlModule>();
                if (mods != null && mods.Length > 0)
                    return true;
                return part.GetComponentInChildren<ControlModule>(true) != null;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsControllableProbePart(Component comp)
        {
            if (comp == null) return false;
            if (comp is Part part)
                return IsControllableProbePart(part);
            try
            {
                return comp.GetComponentInChildren<ControlModule>(true) != null;
            }
            catch
            {
                return false;
            }
        }

        public static List<Part> GetCurrentBuildParts()
        {
            List<Part> result = new List<Part>();
            try
            {
                List<Component> rawParts = SfsReflectionHelper.GetAllBuildParts();
                for (int i = 0; i < rawParts.Count; i++)
                {
                    if (rawParts[i] is Part part && part != null)
                        result.Add(part);
                }
            }
            catch { }
            return result;
        }

        static bool TryComputeGridMin(List<Part> parts, out float minX, out float minY)
        {
            minX = float.MaxValue;
            minY = float.MaxValue;
            if (parts == null || parts.Count == 0) return false;

            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.transform == null) continue;
                Vector3 pos = p.transform.localPosition;
                if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsInfinity(pos.x) || float.IsInfinity(pos.y))
                    continue;
                if (pos.x < minX) minX = pos.x;
                if (pos.y < minY) minY = pos.y;
            }

            if (minX == float.MaxValue || minY == float.MaxValue)
            {
                minX = 0f;
                minY = 0f;
                return false;
            }
            return true;
        }

        static bool TryGetRelativePosition(Part part, out float relX, out float relY)
        {
            relX = 0f;
            relY = 0f;
            if (part == null || part.transform == null) return false;

            List<Part> buildParts = GetCurrentBuildParts();
            float minX = 0f;
            float minY = 0f;
            if (buildParts.Count > 0)
                TryComputeGridMin(buildParts, out minX, out minY);

            Vector3 pos = part.transform.localPosition;
            if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsInfinity(pos.x) || float.IsInfinity(pos.y))
                return false;

            relX = pos.x - minX;
            relY = pos.y - minY;
            return true;
        }

        public static ProbeProgramLink GetLinkForBuildPart(Part part)
        {
            if (part == null) return null;

            for (int i = 0; i < Links.Count; i++)
            {
                ProbeProgramLink link = Links[i];
                if (link != null && link.BuildPartRef != null && link.BuildPartRef == part)
                    return link;
            }

            if (!TryGetRelativePosition(part, out float relX, out float relY))
                return null;

            string targetName = NormalizePartName(part.name);
            ProbeProgramLink best = null;
            float bestDist = 0.6f;

            for (int i = 0; i < Links.Count; i++)
            {
                ProbeProgramLink link = Links[i];
                if (link == null) continue;
                if (link.BuildPartRef != null && link.BuildPartRef != part) continue;
                if (!string.IsNullOrEmpty(targetName) &&
                    !string.Equals(NormalizePartName(link.PartName), targetName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                float dx = link.RelX - relX;
                float dy = link.RelY - relY;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                if (!float.IsNaN(dist) && !float.IsInfinity(dist) && dist < bestDist)
                {
                    bestDist = dist;
                    best = link;
                }
            }

            if (best != null)
                best.BuildPartRef = part;

            return best;
        }

        public static ProbeProgramLink FindExistingLink(Part buildPart, float relX, float relY)
        {
            string targetName = buildPart != null ? NormalizePartName(buildPart.name) : "";
            for (int i = 0; i < Links.Count; i++)
            {
                ProbeProgramLink link = Links[i];
                if (link == null) continue;
                if (buildPart != null && link.BuildPartRef != null && link.BuildPartRef == buildPart)
                    return link;
            }

            for (int i = 0; i < Links.Count; i++)
            {
                ProbeProgramLink link = Links[i];
                if (link == null) continue;
                if (!string.IsNullOrEmpty(targetName) &&
                    !string.Equals(NormalizePartName(link.PartName), targetName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                float dx = link.RelX - relX;
                float dy = link.RelY - relY;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                if (!float.IsNaN(dist) && !float.IsInfinity(dist) && dist < 0.6f)
                    return link;
            }

            return null;
        }

        static bool HasAnyOnLaunchLink()
        {
            for (int i = 0; i < Links.Count; i++)
            {
                ProbeProgramLink link = Links[i];
                if (link != null && link.StartTrigger == ProbeStartTrigger.OnLaunch)
                    return true;
            }
            return false;
        }

        public static ProbeProgramLink SetLinkForBuildPart(
            Part buildPart,
            string programName,
            List<CommandGroup> groups,
            ProbeStartTrigger? triggerOverride = null)
        {
            if (buildPart == null) return null;

            TryGetRelativePosition(buildPart, out float relX, out float relY);
            string normName = NormalizePartName(buildPart.name);
            string resolvedProgName = string.IsNullOrWhiteSpace(programName)
                ? $"Program #{Links.Count + 1}"
                : programName.Trim();

            ProbeProgramLink existing = GetLinkForBuildPart(buildPart);
            if (existing != null)
            {
                existing.PartName = normName;
                existing.RelX = relX;
                existing.RelY = relY;
                existing.ProgramName = resolvedProgName;
                existing.ProgramGroups = DeepCloneGroups(groups);
                existing.BuildPartRef = buildPart;
                if (triggerOverride.HasValue)
                    existing.StartTrigger = triggerOverride.Value;
                NotifyLinksChanged();
                return existing;
            }

            ProbeStartTrigger chosenTrigger = triggerOverride.HasValue
                ? triggerOverride.Value
                : (HasAnyOnLaunchLink() ? ProbeStartTrigger.OnSeparation : ProbeStartTrigger.OnLaunch);

            ProbeProgramLink created = new ProbeProgramLink
            {
                LinkId = Guid.NewGuid().ToString("N"),
                PartName = normName,
                RelX = relX,
                RelY = relY,
                ProgramName = resolvedProgName,
                ProgramGroups = DeepCloneGroups(groups),
                StartTrigger = chosenTrigger,
                BuildPartRef = buildPart
            };
            Links.Add(created);
            NotifyLinksChanged();
            return created;
        }

        public static ProbeProgramLink AddOrUpdateLink(
            Part buildPart,
            float relX,
            float relY,
            string programName,
            List<CommandGroup> groups,
            ProbeStartTrigger? triggerOverride = null)
        {
            if (buildPart != null)
                return SetLinkForBuildPart(buildPart, programName, groups, triggerOverride);

            string resolvedProgName = string.IsNullOrWhiteSpace(programName)
                ? $"Program #{Links.Count + 1}"
                : programName.Trim();

            ProbeStartTrigger chosenTrigger = triggerOverride.HasValue
                ? triggerOverride.Value
                : (HasAnyOnLaunchLink() ? ProbeStartTrigger.OnSeparation : ProbeStartTrigger.OnLaunch);

            ProbeProgramLink created = new ProbeProgramLink
            {
                LinkId = Guid.NewGuid().ToString("N"),
                PartName = "Probe",
                RelX = relX,
                RelY = relY,
                ProgramName = resolvedProgName,
                ProgramGroups = DeepCloneGroups(groups),
                StartTrigger = chosenTrigger,
                BuildPartRef = null
            };
            Links.Add(created);
            NotifyLinksChanged();
            return created;
        }

        static ProbeStartTrigger NextTrigger(ProbeStartTrigger current)
        {
            switch (current)
            {
                case ProbeStartTrigger.OnLaunch:
                    return ProbeStartTrigger.OnSeparation;
                case ProbeStartTrigger.OnSeparation:
                    return ProbeStartTrigger.OnPrimaryComplete;
                case ProbeStartTrigger.OnPrimaryComplete:
                default:
                    return ProbeStartTrigger.OnLaunch;
            }
        }

        public static ProbeStartTrigger? CycleStartTrigger(Part buildPart)
        {
            ProbeProgramLink link = GetLinkForBuildPart(buildPart);
            if (link == null) return null;
            link.StartTrigger = NextTrigger(link.StartTrigger);
            NotifyLinksChanged();
            return link.StartTrigger;
        }

        public static ProbeStartTrigger? CycleStartTriggerById(string linkId)
        {
            if (string.IsNullOrEmpty(linkId)) return null;
            for (int i = 0; i < Links.Count; i++)
            {
                ProbeProgramLink link = Links[i];
                if (link != null && string.Equals(link.LinkId, linkId, StringComparison.Ordinal))
                {
                    link.StartTrigger = NextTrigger(link.StartTrigger);
                    NotifyLinksChanged();
                    return link.StartTrigger;
                }
            }
            return null;
        }

        public static bool RemoveLinkForBuildPart(Part buildPart)
        {
            ProbeProgramLink link = GetLinkForBuildPart(buildPart);
            if (link == null) return false;
            bool removed = Links.Remove(link);
            if (removed) NotifyLinksChanged();
            return removed;
        }

        public static bool RemoveLink(string linkId)
        {
            if (string.IsNullOrEmpty(linkId)) return false;
            for (int i = Links.Count - 1; i >= 0; i--)
            {
                if (Links[i] != null && string.Equals(Links[i].LinkId, linkId, StringComparison.Ordinal))
                {
                    Links.RemoveAt(i);
                    NotifyLinksChanged();
                    return true;
                }
            }
            return false;
        }

        public static void ClearAllLinks()
        {
            lastBlueprintLoadHadEmptyGrid = false;
            Links.Clear();
            NotifyLinksChanged();
        }

        struct ProbeCandidate
        {
            public Part Part;
            public string NormName;
            public float RelX;
            public float RelY;
        }

        static List<ProbeCandidate> CollectProbeCandidates(List<Part> buildParts, float minX, float minY)
        {
            List<ProbeCandidate> probes = new List<ProbeCandidate>();
            if (buildParts == null) return probes;

            for (int i = 0; i < buildParts.Count; i++)
            {
                Part bp = buildParts[i];
                if (bp == null || bp.transform == null) continue;
                if (!IsControllableProbePart(bp)) continue;

                Vector3 pos = bp.transform.localPosition;
                if (float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsInfinity(pos.x) || float.IsInfinity(pos.y))
                    continue;

                probes.Add(new ProbeCandidate
                {
                    Part = bp,
                    NormName = NormalizePartName(bp.name),
                    RelX = pos.x - minX,
                    RelY = pos.y - minY
                });
            }

            return probes;
        }

        static void MatchUnmatchedLinksGreedy(
            List<ProbeProgramLink> candidates,
            List<ProbeCandidate> probes,
            HashSet<Part> usedParts,
            HashSet<int> matchedLinkIndices)
        {
            if (candidates == null || candidates.Count == 0 || probes == null || probes.Count == 0)
                return;

            float[] passRadii = new float[] { 1.5f, 4.0f };
            for (int pass = 0; pass < passRadii.Length; pass++)
            {
                float maxDist = passRadii[pass];
                while (true)
                {
                    int bestLinkIdx = -1;
                    int bestProbeIdx = -1;
                    float bestDist = maxDist;

                    for (int lIdx = 0; lIdx < candidates.Count; lIdx++)
                    {
                        if (matchedLinkIndices.Contains(lIdx)) continue;
                        ProbeProgramLink link = candidates[lIdx];
                        if (link == null) continue;
                        string linkNorm = NormalizePartName(link.PartName);

                        for (int pIdx = 0; pIdx < probes.Count; pIdx++)
                        {
                            ProbeCandidate probe = probes[pIdx];
                            if (usedParts.Contains(probe.Part)) continue;
                            if (!string.IsNullOrEmpty(linkNorm) &&
                                !string.Equals(probe.NormName, linkNorm, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            float dx = probe.RelX - link.RelX;
                            float dy = probe.RelY - link.RelY;
                            float dist = Mathf.Sqrt(dx * dx + dy * dy);
                            if (!float.IsNaN(dist) && !float.IsInfinity(dist) && dist <= bestDist)
                            {
                                bestDist = dist;
                                bestLinkIdx = lIdx;
                                bestProbeIdx = pIdx;
                            }
                        }
                    }

                    if (bestLinkIdx < 0 || bestProbeIdx < 0)
                        break;

                    ProbeProgramLink matchedLink = candidates[bestLinkIdx];
                    ProbeCandidate matchedProbe = probes[bestProbeIdx];
                    usedParts.Add(matchedProbe.Part);
                    matchedLinkIndices.Add(bestLinkIdx);
                    matchedLink.BuildPartRef = matchedProbe.Part;
                    matchedLink.RelX = matchedProbe.RelX;
                    matchedLink.RelY = matchedProbe.RelY;
                    matchedLink.PartName = matchedProbe.NormName;
                }
            }
        }

        static List<ProbeProgramLink> BindLinksToBuildParts(
            List<ProbeProgramLink> candidates,
            List<Part> buildParts,
            HashSet<Part> alreadyUsedParts = null)
        {
            List<ProbeProgramLink> bound = new List<ProbeProgramLink>();
            if (candidates == null || candidates.Count == 0 || buildParts == null || buildParts.Count == 0)
                return bound;

            if (!TryComputeGridMin(buildParts, out float minX, out float minY))
                return bound;

            List<ProbeCandidate> probes = CollectProbeCandidates(buildParts, minX, minY);
            if (probes.Count == 0)
                return bound;

            HashSet<Part> usedParts = alreadyUsedParts != null
                ? new HashSet<Part>(alreadyUsedParts)
                : new HashSet<Part>();
            HashSet<int> matchedIndices = new HashSet<int>();

            MatchUnmatchedLinksGreedy(candidates, probes, usedParts, matchedIndices);

            for (int i = 0; i < candidates.Count; i++)
            {
                if (matchedIndices.Contains(i) && candidates[i] != null)
                    bound.Add(candidates[i]);
            }

            return bound;
        }

        public static void RefreshBuildUiAndHighlighter()
        {
            try
            {
                BuildEditorUI.RefreshProbeLinksUiIfOpen();
            }
            catch { }

            try
            {
                if (BuildPartHighlighter.Instance != null &&
                    !BuildPartHighlighter.Instance.IsPickingMode &&
                    Links.Count == 0)
                {
                    BuildPartHighlighter.Instance.SetPreviewParts(null);
                }
            }
            catch { }
        }

        public static void SavePersistentLinks()
        {
            if (suppressAutoSave || isSavingPersistent)
                return;

            isSavingPersistent = true;
            try
            {
                if (SFS.Builds.BuildManager.main != null)
                    SyncAllBuildPartPositionsInternal(allowNotify: false);

                string persistentPath = PersistentLinksFilePath;
                if (Links.Count == 0)
                {
                    if (File.Exists(persistentPath))
                        File.Delete(persistentPath);
                }
                else
                {
                    ProgramSaveManager.SaveLinksToFile(persistentPath, Links);
                }
            }
            catch { }
            finally
            {
                isSavingPersistent = false;
            }
        }

        public static int LoadAndBindLinksFromFile(string filePath, bool replaceExisting, bool saveToPersistent)
        {
            int addedOrBound = 0;
            suppressAutoSave = true;
            try
            {
                lastBlueprintLoadHadEmptyGrid = false;
                if (replaceExisting)
                    Links.Clear();

                if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
                {
                    List<ProbeProgramLink> loadedLinks = ProgramSaveManager.LoadLinksFromFile(filePath);
                    if (loadedLinks != null && loadedLinks.Count > 0)
                    {
                        List<Part> buildParts = GetCurrentBuildParts();
                        if (buildParts.Count > 0)
                        {
                            HashSet<Part> existingUsed = new HashSet<Part>();
                            for (int i = 0; i < Links.Count; i++)
                            {
                                if (Links[i] != null && Links[i].BuildPartRef != null)
                                    existingUsed.Add(Links[i].BuildPartRef);
                            }

                            List<ProbeProgramLink> bound = BindLinksToBuildParts(loadedLinks, buildParts, existingUsed);
                            Links.AddRange(bound);
                            addedOrBound = bound.Count;
                        }
                        else
                        {
                            // Keep links unbound temporarily if BuildGrid is not populated yet; 2-frame follow-up will rebind.
                            lastBlueprintLoadHadEmptyGrid = true;
                            Links.AddRange(loadedLinks);
                            addedOrBound = loadedLinks.Count;
                        }
                    }
                }
            }
            catch { }
            finally
            {
                suppressAutoSave = false;
            }

            if (saveToPersistent)
                SavePersistentLinks();

            try
            {
                OnLinksChanged?.Invoke();
            }
            catch { }

            RefreshBuildUiAndHighlighter();
            return addedOrBound;
        }

        public static void RestoreOrRebindOnBuildSceneReady()
        {
            try
            {
                if (Links.Count > 0)
                {
                    List<Part> buildParts = GetCurrentBuildParts();
                    if (buildParts.Count > 0)
                    {
                        RebindBuildPartReferences();
                        int beforeCount = Links.Count;
                        Links.RemoveAll(l => l == null || l.BuildPartRef == null);
                        if (Links.Count != beforeCount)
                            SavePersistentLinks();
                    }
                }
                else if (File.Exists(PersistentLinksFilePath))
                {
                    int restored = LoadAndBindLinksFromFile(PersistentLinksFilePath, replaceExisting: true, saveToPersistent: false);
                    if (restored > 0)
                        Debug.Log($"[SFSFlightProgram] Auto-restored {restored} probe link(s) from {ProgramSaveManager.PersistentLinksFileName}.");
                }
            }
            catch { }

            RefreshBuildUiAndHighlighter();
        }

        public static void FinalizePostLoadBlueprintRebind(string blueprintFolderPath)
        {
            try
            {
                List<Part> buildParts = GetCurrentBuildParts();
                if (buildParts.Count > 0)
                {
                    if (Links.Count > 0)
                    {
                        bool hadPendingGrid = lastBlueprintLoadHadEmptyGrid;
                        lastBlueprintLoadHadEmptyGrid = false;
                        RebindBuildPartReferences();
                        int beforeCount = Links.Count;
                        Links.RemoveAll(l => l == null || l.BuildPartRef == null);
                        if (hadPendingGrid || Links.Count != beforeCount)
                            SavePersistentLinks();
                        if (hadPendingGrid && Links.Count > 0 && !string.IsNullOrEmpty(blueprintFolderPath))
                        {
                            try
                            {
                                MsgDrawer.main?.Log(Localization.T(
                                    $"{Links.Count} program probe ikut dimuat bersama blueprint!",
                                    $"{Links.Count} linked probe program(s) loaded with blueprint!"));
                            }
                            catch { }
                        }
                    }
                    else if (lastBlueprintLoadHadEmptyGrid && !string.IsNullOrEmpty(blueprintFolderPath))
                    {
                        string targetPath = Path.Combine(blueprintFolderPath, BlueprintLinksFileName);
                        if (File.Exists(targetPath))
                            LoadLinksForBlueprintFolder(blueprintFolderPath, isImportAdd: false);
                        lastBlueprintLoadHadEmptyGrid = false;
                    }
                }
            }
            catch { }

            RefreshBuildUiAndHighlighter();
        }

        public static bool SaveLinksForBlueprintFolder(string blueprintFolderPath)
        {
            if (string.IsNullOrEmpty(blueprintFolderPath) || !Directory.Exists(blueprintFolderPath))
                return false;

            try
            {
                SyncAllBuildPartPositionsInternal(allowNotify: false);
                string targetPath = Path.Combine(blueprintFolderPath, BlueprintLinksFileName);
                string bpName = Path.GetFileName(blueprintFolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

                if (Links.Count > 0)
                {
                    bool ok = ProgramSaveManager.SaveLinksToFile(targetPath, Links);
                    if (ok)
                        Debug.Log($"[SFSFlightProgram] Saved {Links.Count} probe link(s) with blueprint '{bpName}'.");
                    return ok;
                }

                if (File.Exists(targetPath))
                    File.Delete(targetPath);

                return true;
            }
            catch
            {
                return false;
            }
        }

        public static int LoadLinksForBlueprintFolder(string blueprintFolderPath, bool isImportAdd = false)
        {
            if (isImportAdd)
            {
                SyncAllBuildPartPositions();
                RefreshBuildUiAndHighlighter();
                return 0;
            }

            string targetPath = !string.IsNullOrEmpty(blueprintFolderPath)
                ? Path.Combine(blueprintFolderPath, BlueprintLinksFileName)
                : null;

            int count = LoadAndBindLinksFromFile(targetPath, replaceExisting: true, saveToPersistent: true);
            if (count > 0 && !lastBlueprintLoadHadEmptyGrid)
            {
                string bpName = Path.GetFileName((blueprintFolderPath ?? "")
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                Debug.Log($"[SFSFlightProgram] Loaded {count} probe link(s) with blueprint '{bpName}'.");
                try
                {
                    MsgDrawer.main?.Log(Localization.T(
                        $"{count} program probe ikut dimuat bersama blueprint!",
                        $"{count} linked probe program(s) loaded with blueprint!"));
                }
                catch { }
            }

            return count;
        }

        public static void SyncAllBuildPartPositions()
        {
            SyncAllBuildPartPositionsInternal(allowNotify: true);
        }

        static void SyncAllBuildPartPositionsInternal(bool allowNotify)
        {
            try
            {
                if (Links.Count == 0) return;
                List<Part> buildParts = GetCurrentBuildParts();
                if (buildParts.Count == 0) return;

                if (!TryComputeGridMin(buildParts, out float minX, out float minY))
                    return;

                HashSet<Part> partSet = new HashSet<Part>(buildParts);
                HashSet<Part> usedParts = new HashSet<Part>();
                List<ProbeProgramLink> kept = new List<ProbeProgramLink>();
                List<ProbeProgramLink> unmatched = new List<ProbeProgramLink>();
                bool changed = false;

                for (int i = 0; i < Links.Count; i++)
                {
                    ProbeProgramLink link = Links[i];
                    if (link == null)
                    {
                        changed = true;
                        continue;
                    }

                    if (link.BuildPartRef != null && partSet.Contains(link.BuildPartRef) && usedParts.Add(link.BuildPartRef))
                    {
                        Vector3 pos = link.BuildPartRef.transform.localPosition;
                        link.RelX = pos.x - minX;
                        link.RelY = pos.y - minY;
                        link.PartName = NormalizePartName(link.BuildPartRef.name);
                        kept.Add(link);
                    }
                    else
                    {
                        link.BuildPartRef = null;
                        unmatched.Add(link);
                    }
                }

                for (int i = 0; i < unmatched.Count; i++)
                {
                    ProbeProgramLink link = unmatched[i];
                    string norm = NormalizePartName(link.PartName);
                    Part best = null;
                    float bestDist = 0.6f;

                    for (int pIdx = 0; pIdx < buildParts.Count; pIdx++)
                    {
                        Part bp = buildParts[pIdx];
                        if (bp == null || bp.transform == null || usedParts.Contains(bp)) continue;
                        if (!IsControllableProbePart(bp)) continue;
                        if (!string.IsNullOrEmpty(norm) &&
                            !string.Equals(NormalizePartName(bp.name), norm, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        Vector3 pos = bp.transform.localPosition;
                        float dx = (pos.x - minX) - link.RelX;
                        float dy = (pos.y - minY) - link.RelY;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        if (!float.IsNaN(dist) && !float.IsInfinity(dist) && dist < bestDist)
                        {
                            bestDist = dist;
                            best = bp;
                        }
                    }

                    if (best != null)
                    {
                        usedParts.Add(best);
                        link.BuildPartRef = best;
                        Vector3 pos = best.transform.localPosition;
                        link.RelX = pos.x - minX;
                        link.RelY = pos.y - minY;
                        link.PartName = NormalizePartName(best.name);
                        kept.Add(link);
                    }
                    else
                    {
                        changed = true;
                    }
                }

                if (kept.Count != Links.Count)
                {
                    Links.Clear();
                    Links.AddRange(kept);
                    changed = true;
                }

                if (changed && allowNotify)
                    NotifyLinksChanged();
            }
            catch { }
        }

        public static void RebindBuildPartReferences()
        {
            try
            {
                if (Links.Count == 0) return;
                List<Part> buildParts = GetCurrentBuildParts();
                if (buildParts.Count == 0) return;

                if (!TryComputeGridMin(buildParts, out float minX, out float minY))
                    return;

                HashSet<Part> partSet = new HashSet<Part>(buildParts);
                HashSet<Part> usedParts = new HashSet<Part>();
                List<ProbeProgramLink> unmatched = new List<ProbeProgramLink>();

                for (int i = 0; i < Links.Count; i++)
                {
                    ProbeProgramLink link = Links[i];
                    if (link == null) continue;
                    if (link.BuildPartRef != null && partSet.Contains(link.BuildPartRef) && usedParts.Add(link.BuildPartRef))
                    {
                        Vector3 pos = link.BuildPartRef.transform.localPosition;
                        link.RelX = pos.x - minX;
                        link.RelY = pos.y - minY;
                        link.PartName = NormalizePartName(link.BuildPartRef.name);
                    }
                    else
                    {
                        link.BuildPartRef = null;
                        unmatched.Add(link);
                    }
                }

                if (unmatched.Count > 0)
                {
                    List<ProbeCandidate> probes = CollectProbeCandidates(buildParts, minX, minY);
                    HashSet<int> matchedIndices = new HashSet<int>();
                    MatchUnmatchedLinksGreedy(unmatched, probes, usedParts, matchedIndices);
                }
            }
            catch { }
        }

        public static void PruneMissingBuildParts(IEnumerable<Part> currentBuildParts)
        {
            if (currentBuildParts == null) return;
            try
            {
                List<Part> parts = new List<Part>();
                HashSet<Part> partSet = new HashSet<Part>();
                foreach (Part p in currentBuildParts)
                {
                    if (p != null && partSet.Add(p))
                        parts.Add(p);
                }

                if (parts.Count == 0)
                {
                    Links.Clear();
                    NotifyLinksChanged();
                    return;
                }

                if (!TryComputeGridMin(parts, out float minX, out float minY))
                    return;

                HashSet<Part> usedParts = new HashSet<Part>();
                List<ProbeProgramLink> kept = new List<ProbeProgramLink>();
                List<ProbeProgramLink> needsRebind = new List<ProbeProgramLink>();

                for (int i = 0; i < Links.Count; i++)
                {
                    ProbeProgramLink link = Links[i];
                    if (link == null) continue;
                    if (link.BuildPartRef != null && partSet.Contains(link.BuildPartRef) && usedParts.Add(link.BuildPartRef))
                    {
                        Vector3 pos = link.BuildPartRef.transform.localPosition;
                        link.RelX = pos.x - minX;
                        link.RelY = pos.y - minY;
                        link.PartName = NormalizePartName(link.BuildPartRef.name);
                        kept.Add(link);
                    }
                    else
                    {
                        needsRebind.Add(link);
                    }
                }

                for (int i = 0; i < needsRebind.Count; i++)
                {
                    ProbeProgramLink link = needsRebind[i];
                    string norm = NormalizePartName(link.PartName);
                    Part best = null;
                    float bestDist = 0.6f;

                    for (int pIdx = 0; pIdx < parts.Count; pIdx++)
                    {
                        Part bp = parts[pIdx];
                        if (bp == null || bp.transform == null || usedParts.Contains(bp)) continue;
                        if (!IsControllableProbePart(bp)) continue;
                        if (!string.IsNullOrEmpty(norm) &&
                            !string.Equals(NormalizePartName(bp.name), norm, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        Vector3 pos = bp.transform.localPosition;
                        float dx = (pos.x - minX) - link.RelX;
                        float dy = (pos.y - minY) - link.RelY;
                        float dist = Mathf.Sqrt(dx * dx + dy * dy);
                        if (!float.IsNaN(dist) && !float.IsInfinity(dist) && dist < bestDist)
                        {
                            bestDist = dist;
                            best = bp;
                        }
                    }

                    if (best != null)
                    {
                        usedParts.Add(best);
                        link.BuildPartRef = best;
                        Vector3 pos = best.transform.localPosition;
                        link.RelX = pos.x - minX;
                        link.RelY = pos.y - minY;
                        kept.Add(link);
                    }
                }

                Links.Clear();
                Links.AddRange(kept);
                NotifyLinksChanged();
            }
            catch { }
        }
    }
}
