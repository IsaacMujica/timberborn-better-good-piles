using System;
using System.Collections.Generic;
using HarmonyLib;
using Timberborn.BaseComponentSystem;
using Timberborn.EntitySystem;
using Timberborn.InventorySystem;
using Timberborn.Navigation;
using Timberborn.RecoveredGoodSystem;
using UnityEngine;

namespace TimberbornRecoveredGoodsSupply
{
    /// <summary>
    /// Pile-first material source: piles before storage.
    /// The game picks a source with DistrictInventoryPicker.ClosestInventoryWithStock, which only sees public district
    /// inventories; recovered goods piles are never public (IL, game 1.x). Both overloads get a prefix that first looks at the
    /// live piles: a pile with unreserved stock of the good, reachable from the caller's start by road then terrain, wins
    /// (closest in a straight line to the destination first). With no such pile the game's own search runs unchanged.
    /// Owner (main) thread only, like the game's callers. Any exception turns the feature off and the game answers again.
    /// </summary>
    internal static class PileFirstSupply
    {
        private static readonly List<RecoveredGoodStack> Piles = new List<RecoveredGoodStack>();
        private static readonly List<KeyValuePair<float, Inventory>> Candidates = new List<KeyValuePair<float, Inventory>>();
        private static bool disabled;
        /// <summary>Test switch (rg-test.txt mode=off): prefixes answer "no pile" so the game runs its own search (A side of A/B).</summary>
        internal static bool TestOff;
        internal static long Calls, PileWins, Fallbacks, Unreachable, PickTicks, HaulTrips;
        internal static readonly System.Diagnostics.Stopwatch Clock = new System.Diagnostics.Stopwatch();
        internal static IReadOnlyList<RecoveredGoodStack> LivePiles => Piles;
        internal static int ReachabilityEntries => ReachThisFrame.Count + UnreachableUntil.Count;

        internal static void ClearWorld()
        {
            Piles.Clear();
            Candidates.Clear();
            LastWanted.Clear();
            ReachThisFrame.Clear();
            UnreachableUntil.Clear();
            reachFrame = -1;
            SpawnerCapturePatch.Spawner = null;
        }

        internal static bool SelfCheckCleared() =>
            Piles.Count == 0 && Candidates.Count == 0 && LastWanted.Count == 0
            && ReachThisFrame.Count == 0 && UnreachableUntil.Count == 0
            && reachFrame == -1 && SpawnerCapturePatch.Spawner == null;

        internal static void Add(RecoveredGoodStack pile)
        {
            if (Piles.Contains(pile)) return;
            Piles.Add(pile);
            LastWanted[pile] = Time.time; // grace: demand gets a first look before the haul job empties it
            if (Piles.Count <= 20) Debug.Log(RecoveredGoodsSupplyModStarter.LogPrefix + "Pile at " + pile.Transform.position + " (" + Piles.Count + " live)");
        }

        /// <summary>
        /// Returns the chosen pile inventory, or null to let the game run. <paramref name="from"/> is the point distances are
        /// measured from; <paramref name="start"/> is the accessible the game's own path checks start from.
        /// </summary>
        internal static Inventory Pick(Vector3 from, string goodId, Accessible start, Predicate<Inventory> filter, string caller)
        {
            if (disabled || TestOff || start == null || goodId == null) return null;
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                ++Calls;
                Candidates.Clear();
                for (var i = Piles.Count - 1; i >= 0; i--)
                {
                    var pile = Piles[i];
                    // Unity null: destroyed with the scene; Deleted: removed this frame (empty, merged, disintegrated).
                    if (!pile || pile.GetComponent<EntityComponent>().Deleted) { Piles.RemoveAt(i); LastWanted.Remove(pile); continue; }
                    var inventory = pile.Inventory;
                    if (inventory == null || !inventory.Enabled || !inventory.HasUnreservedStock(goodId)) continue;
                    if (filter != null && !filter(inventory)) continue;
                    Candidates.Add(new KeyValuePair<float, Inventory>((pile.Transform.position - from).sqrMagnitude, inventory));
                }
                if (Candidates.Count == 0) { ++Fallbacks; return null; }
                // shortcut: straight-line order, first reachable wins; a path-length ranking would cost one search per pile.
                Candidates.Sort((a, b) => a.Key.CompareTo(b.Key));
                foreach (var candidate in Candidates)
                {
                    var accessible = candidate.Value.GetEnabledComponent<Accessible>();
                    if (accessible != null && IsReachable(start, accessible))
                    {
                        var won = candidate.Value.GetComponent<RecoveredGoodStack>();
                        if (won) LastWanted[won] = Time.time;
                        if (++PileWins <= 20 || PileWins % 200 == 0)
                        {
                            Debug.Log(RecoveredGoodsSupplyModStarter.LogPrefix + caller + " took " + goodId + " from pile at "
                                + candidate.Value.Transform.position + " (pile wins " + PileWins + ", calls " + Calls
                                + ", no pile " + Fallbacks + ", unreachable " + Unreachable + ")");
                        }
                        return candidate.Value;
                    }
                }
                ++Unreachable; ++Fallbacks;
                return null;
            }
            catch (Exception exception)
            {
                disabled = true; Failed = true;
                Debug.LogError(RecoveredGoodsSupplyModStarter.LogPrefix + "Pile search failed; feature off, the game picks sources again. " + exception);
                return null;
            }
            finally { PickTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0; }
        }

        internal static bool Failed;
        internal static long ReachMemoHits, HaulHolds;

        /// <summary>Game seconds a pile stays off the haul-to-storage job after it last supplied a consumer (or spawned).</summary>
        private const float HoldSeconds = 60f;
        /// <summary>Never hold a pile this close to disintegrating: hauling it to storage then saves the goods.</summary>
        private const float MinDaysLeftToHold = 0.5f;
        private static readonly Dictionary<RecoveredGoodStack, float> LastWanted = new Dictionary<RecoveredGoodStack, float>();

        /// <summary>
        /// True while a pile is still supplying consumers directly: the builders' "recover goods" job then skips it, so the
        /// goods are not walked to storage and fetched back. The hold ends HoldSeconds after the last direct pick, and never
        /// applies near disintegration, with the feature off, or after a failure.
        /// </summary>
        internal static bool HoldFromHauling(RecoveredGoodStack pile)
        {
            if (disabled || TestOff || !pile || !LastWanted.TryGetValue(pile, out var last)) return false;
            if (Time.time - last > HoldSeconds) { LastWanted.Remove(pile); return false; }
            try
            {
                var disintegration = pile.GetComponent<RecoveredGoodStackDisintegration>();
                if (disintegration != null && disintegration.DaysToDisintegration < MinDaysLeftToHold) return false;
            }
            catch (Exception exception)
            {
                disabled = true; Failed = true;
                Debug.LogError(RecoveredGoodsSupplyModStarter.LogPrefix + "Haul hold failed; feature off. " + exception);
                return false;
            }
            ++HaulHolds;
            return true;
        }

        // Many builders scan the same piles in one frame; a "reachable" answer is reused only within that frame. shortcut: a
        // road change inside the same frame can leave one stale answer for that frame, upgrade to the navigation change events
        // if a test ever shows a wasted walk.
        private static readonly Dictionary<(Accessible, Accessible), bool> ReachThisFrame = new Dictionary<(Accessible, Accessible), bool>();
        private static int reachFrame = -1;
        // An "unreachable" answer is kept for a few real seconds across frames. Stale only means a newly connected pile is
        // ignored for that long and the game's own storage choice runs: the stock behaviour, never a wasted walk.
        private const float UnreachableForgetSeconds = 5f;
        private static readonly Dictionary<(Accessible, Accessible), float> UnreachableUntil = new Dictionary<(Accessible, Accessible), float>();

        private static bool IsReachable(Accessible start, Accessible pile)
        {
            if (Time.frameCount != reachFrame) { ReachThisFrame.Clear(); reachFrame = Time.frameCount; }
            var key = (start, pile);
            if (ReachThisFrame.TryGetValue(key, out var known)) { ++ReachMemoHits; return known; }
            var now = Time.unscaledTime;
            if (UnreachableUntil.TryGetValue(key, out var until))
            {
                if (now < until) { ++ReachMemoHits; return false; }
                UnreachableUntil.Remove(key);
            }
            var reachable = start.IsReachableByRoadToTerrain(pile);
            ReachThisFrame[key] = reachable;
            if (!reachable)
            {
                if (UnreachableUntil.Count >= 8192) UnreachableUntil.Clear(); // bound: many starts x many piles
                UnreachableUntil[key] = now + UnreachableForgetSeconds;
            }
            return reachable;
        }
    }

    [HarmonyPatch(typeof(RecoveredGoodStack), nameof(RecoveredGoodStack.InitializeEntity))]
    internal static class PileSpawnPatch
    {
        private static void Postfix(RecoveredGoodStack __instance) => PileFirstSupply.Add(__instance);
    }

    /// <summary>Counts builder trips that haul a pile to storage (the game's RecoverGoodStack job), for the A/B test.</summary>
    [HarmonyPatch]
    internal static class PileHaulCountPatch
    {
        // Internal game type: found by name.
        private static System.Reflection.MethodBase TargetMethod() =>
            AccessTools.Method("Timberborn.RecoveredGoodSystem.RecoveredGoodStackCarryingBehavior:RetrieveGoodStack");

        private static void Postfix(bool __result) { if (__result) ++PileFirstSupply.HaulTrips; }
    }

    /// <summary>Builders' "recover goods" job: a pile still supplying consumers directly is skipped (stays where it is).</summary>
    [HarmonyPatch]
    internal static class HaulHoldPatch
    {
        // Internal game type: found by name. Static IsStackRecoverable(RecoveredGoodStack, Accessible builderStart).
        private static System.Reflection.MethodBase TargetMethod() =>
            AccessTools.Method("Timberborn.RecoveredGoodSystem.RecoverGoodStackJobProvider:IsStackRecoverable");

        private static void Postfix(RecoveredGoodStack __0, ref bool __result)
        {
            if (__result && PileFirstSupply.HoldFromHauling(__0)) __result = false;
        }
    }

    /// <summary>Construction sites: ConstructionJob.ClosestInventory → (site access position, good, builder's start accessible).</summary>
    [HarmonyPatch(typeof(DistrictInventoryPicker), nameof(DistrictInventoryPicker.ClosestInventoryWithStock),
        new[] { typeof(Vector3), typeof(string), typeof(Accessible) })]
    internal static class PickerByPositionPatch
    {
        private static bool Prefix(Vector3 __0, string __1, Accessible __2, ref Inventory __result)
        {
            var pile = PileFirstSupply.Pick(__0, __1, __2, null, "builder");
            if (pile == null) return true;
            __result = pile;
            return false;
        }
    }

    /// <summary>Workshops, stockpiles, district crossings, breeding: CarrierInventoryFinder → (target's accessible, good, filter).</summary>
    [HarmonyPatch(typeof(DistrictInventoryPicker), nameof(DistrictInventoryPicker.ClosestInventoryWithStock),
        new[] { typeof(Accessible), typeof(string), typeof(Predicate<Inventory>) })]
    internal static class PickerByAccessiblePatch
    {
        private static bool Prefix(Accessible __0, string __1, Predicate<Inventory> __2, ref Inventory __result)
        {
            if (__0 == null) return true;
            var pile = PileFirstSupply.Pick(__0.Transform.position, __1, __0, __2, "carrier");
            if (pile == null) return true;
            __result = pile;
            return false;
        }
    }
}

