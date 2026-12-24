// SPDX-License-Identifier: MIT
// Best-effort saved look-ahead: at most two future identities / 64 MiB, with
// independent cache lookup and no original GPU readback or neural inference.
using Godot;
using System;
using System.Collections.Generic;

public partial class EnhancedArtwork
{
    private const long SavedUpcomingBudget = 64L << 20;
    private readonly List<EnhancedArtworkForecast.Candidate> savedUpcomingCandidates = new();
    private readonly HashSet<string> savedUpcomingKeys = new();
    private long savedUpcomingBytes, savedUpcomingHits, savedUpcomingMisses, forecastPreparedFrame = -1;

    private void ResetSavedUpcoming()
    { savedUpcomingCandidates.Clear(); savedUpcomingKeys.Clear(); savedUpcomingBytes = 0; }

    private void RefreshSavedUpcoming(bool prepare)
    {
        savedUpcomingKeys.Clear(); savedUpcomingBytes = 0;
        if (!SavedPresentation || savedReader == null || savedReader.Error != null || ArtworkWeight is not string weights ||
            engine?.State != Wa2EngineMain.GameState.GAME || skipIntent || savedPending != 0 ||
            EnhancedVectorText.VisiblePreparationCount != 0) return;
        bool prepared = false;
        bool mayPrepare = prepare && artworkDecodeTask == null && !savedHeld &&
            forecastPreparedFrame != frame && uiInputPreparedFrame != frame;
        foreach (var candidate in savedUpcomingCandidates)
        {
            if (savedUpcomingKeys.Count >= 2) break;
            if (demandPaths.Contains(candidate.Path) || !Wa2Resource.FileDic.ContainsKey(candidate.Path)) continue;
            if (!forecastSources.TryGetValue(candidate.Path, out var source))
            {
                if (!mayPrepare || prepared) break;
                byte[] rgba = Wa2Resource.ReadStoryArtworkPixels(candidate.Path, candidate.Kind == "character", out int width, out int height);
                if (rgba == null)
                {
                    var preparation = EnhancedOriginalResources.RequestPreparationStatus(engine.Script, engine.TimeMode, candidate.Path);
                    // A terminal refusal is local to this publication/source;
                    // later admitted candidates can still use saved look-ahead.
                    // Busy/Pending/Ready preserve nearest-first handoff waits.
                    if (preparation == EnhancedOriginalResources.PreparationStatus.Unavailable) continue;
                    break;
                }
                prepared = true; forecastPreparedFrame = frame;
                bool tall = IsTallSource(candidate.Path, width, height);
                if (!SourceInputExtent(width, height, tall)) continue;
                source = new Source { Width = width, Height = height, Path = candidate.Path, Hash = Hash(rgba), TallTrusted = tall };
                forecastSources[candidate.Path] = source;
            }
            int scale = AssetOutputScale(new(source.Width, source.Height), outputScale);
            if (scale == 0) continue;
            long bytes = (long)source.Width * source.Height * scale * scale * 4;
            if (bytes > SavedUpcomingBudget - savedUpcomingBytes) continue;
            string key = Key(source, model, weights, scale, outputFormat);
            if (!savedUpcomingKeys.Add(key)) continue;
            savedUpcomingBytes += bytes;
            if (prepare) RequestSaved(source, upcoming: true);
        }
    }

    private bool UpcomingArtwork(string key, SavedReply saved = null) =>
        savedUpcomingKeys.Contains(key) || saved != null && savedUpcomingKeys.Contains(saved.Query.Key);
}
