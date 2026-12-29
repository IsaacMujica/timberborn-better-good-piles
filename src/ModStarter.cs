using System;
using HarmonyLib;
using Timberborn.ModManagerScene;

namespace TimberbornRecoveredGoodsSupply
{
    public sealed class RecoveredGoodsSupplyModStarter : IModStarter
    {
        internal const string HarmonyId = "LocalAI.TimberbornRecoveredGoodsSupply";
        internal const string LogPrefix = "[BetterGoodPiles] ";

        public void StartMod(IModEnvironment environment)
        {
            try
            {
                new Harmony(HarmonyId).PatchAll(typeof(RecoveredGoodsSupplyModStarter).Assembly);
                UnityEngine.Debug.Log(LogPrefix + "Patches installed: piles are picked before storage.");
            }
            catch (Exception exception)
            {
                // Without the patches the game runs its own code: piles are only hauled to storage.
                UnityEngine.Debug.LogError(LogPrefix + "Patches failed; mod inactive. " + exception);
            }
        }
    }
}
