using System;
using System.Globalization;
using System.IO;
using System.Text;
using Bindito.Core;
using Timberborn.Goods;
using Timberborn.SingletonSystem;
using Timberborn.TimeSystem;
using UnityEngine;

namespace TimberbornRecoveredGoodsSupply
{
    [Context("Game")]
    public sealed class RecoveredGoodsSupplyConfigurator : Configurator
    {
        protected override void Configure() => Bind<TestObserver>().AsSingleton();
    }

    /// <summary>
    /// A/B test helper. Does nothing unless rg-test.txt exists in %USERPROFILE%\AppData\LocalLow\Mechanistry\Timberborn\
    /// TimberbornRecoveredGoodsSupply when a settlement loads. Lines (key=value): mode=on|off speed=3 minutes=10 quit=1 spawn=X,Y,Z (optional test pile).
    /// The file is renamed to rg-test.running.txt (a crash never repeats a run), the game keeps running unfocused, and every
    /// 30 real seconds one row goes to rg-&lt;mode&gt;-&lt;timestamp&gt;.csv: frames per second, live piles and their goods,
    /// pile picks, builder haul trips and the time spent in the pile search. Owner (main) thread only.
    /// </summary>
    internal sealed class TestObserver : ILoadableSingleton, IUpdatableSingleton, IUnloadableSingleton
    {
        private readonly SpeedManager _speedManager;
        private Vector3Int? _spawnAt;
        private string _csv;
        private int _speed = 3, _minutes = 10, _frames;
        private bool _quit, _active;
        private float _startReal, _lastRow;

        public TestObserver(SpeedManager speedManager) => _speedManager = speedManager;

        internal static string Folder => Path.Combine(Application.persistentDataPath, "TimberbornRecoveredGoodsSupply");

        public void Load()
        {
            try
            {
                var trigger = Path.Combine(Folder, "rg-test.txt");
                if (!File.Exists(trigger)) return;
                var mode = "on";
                foreach (var line in File.ReadAllLines(trigger))
                {
                    var kv = line.Split('=');
                    if (kv.Length != 2) continue;
                    var key = kv[0].Trim(); var value = kv[1].Trim();
                    if (key == "mode") mode = value;
                    else if (key == "speed") _speed = int.Parse(value, CultureInfo.InvariantCulture);
                    else if (key == "minutes") _minutes = int.Parse(value, CultureInfo.InvariantCulture);
                    else if (key == "quit") _quit = value == "1";
                    else if (key == "spawn")
                    {
                        // spawn=X,Y,Z: one test pile handed to the game's own spawner, which picks the nearest free ground cell.
                        var c = value.Split(',');
                        _spawnAt = new Vector3Int(int.Parse(c[0], CultureInfo.InvariantCulture), int.Parse(c[1], CultureInfo.InvariantCulture), int.Parse(c[2], CultureInfo.InvariantCulture));
                    }
                }
                var running = Path.Combine(Folder, "rg-test.running.txt");
                if (File.Exists(running)) File.Delete(running);
                File.Move(trigger, running);
                PileFirstSupply.TestOff = mode == "off";
                _csv = Path.Combine(Folder, "rg-" + mode + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
                File.WriteAllText(_csv, "real_s,game_s,speed,fps,piles,pile_goods,pick_calls,pile_wins,no_pile,unreachable,haul_trips,pick_ms_total,failed,reach_memo_hits,haul_holds\n");
                Application.runInBackground = true;
                _active = true;
                Debug.Log(RecoveredGoodsSupplyModStarter.LogPrefix + "Test run " + mode + ", x" + _speed + ", " + _minutes + " min -> " + _csv);
            }
            catch (Exception exception)
            {
                Debug.LogError(RecoveredGoodsSupplyModStarter.LogPrefix + "Test trigger unreadable; no test. " + exception);
            }
        }

        // RG-002: the static pile and reachability caches pinned each unloaded world (+3.7 GB managed per reload, 2026-12-21).
        // Cleared here only, not in Load: piles of the new world may register before this singleton loads.
        public void Unload()
        {
            try
            {
                var piles = PileFirstSupply.LivePiles.Count;
                var reachabilityEntries = PileFirstSupply.ReachabilityEntries;
                PileFirstSupply.ClearWorld();
                if (!PileFirstSupply.SelfCheckCleared())
                    Debug.LogError(RecoveredGoodsSupplyModStarter.LogPrefix + "World cleanup self-check failed.");
                Debug.Log(RecoveredGoodsSupplyModStarter.LogPrefix + "World unloaded: cleared " + piles
                    + " piles, " + reachabilityEntries + " reachability entries.");
            }
            catch (Exception exception)
            {
                Debug.LogError(RecoveredGoodsSupplyModStarter.LogPrefix + "World cleanup on unload failed. " + exception);
            }
        }

        private float _nextCommandCheck;
        private readonly System.Collections.Generic.Queue<(Vector3Int at, GoodAmount[] goods)> _spawns = new System.Collections.Generic.Queue<(Vector3Int, GoodAmount[])>();

        // Scripted game checks: bgp-cmd.txt (key=value lines: id=, mode=on|off, spawn=X,Y,Z,Good:amount;Good:amount) is read
        // twice a real second, then deleted; bgp-state.json answers with the counters and the live piles. Costs one File.Exists per check.
        private void PollCommands()
        {
            var now = Time.realtimeSinceStartup;
            if (now < _nextCommandCheck) return;
            _nextCommandCheck = now + 0.5f;
            var file = Path.Combine(Folder, "bgp-cmd.txt");
            if (!File.Exists(file)) return;
            var id = "";
            try
            {
                var lines = File.ReadAllLines(file);
                File.Delete(file);
                foreach (var line in lines)
                {
                    var at = line.IndexOf('=');
                    if (at < 0) continue;
                    var key = line.Substring(0, at).Trim(); var value = line.Substring(at + 1).Trim();
                    if (key == "id") id = value;
                    else if (key == "mode") PileFirstSupply.TestOff = value == "off";
                    else if (key == "spawn")
                    {
                        var parts = value.Split(',');
                        var goods = new System.Collections.Generic.List<GoodAmount>();
                        foreach (var g in parts[3].Split(';'))
                        {
                            var ga = g.Split(':');
                            goods.Add(new GoodAmount(ga[0], int.Parse(ga[1], CultureInfo.InvariantCulture)));
                        }
                        _spawns.Enqueue((new Vector3Int(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture),
                            int.Parse(parts[2], CultureInfo.InvariantCulture)), goods.ToArray()));
                    }
                }
                WriteState(id, "");
            }
            catch (Exception exception)
            {
                WriteState(id, exception.GetType().Name + ": " + exception.Message);
            }
        }

        private void WriteState(string id, string error)
        {
            var json = new StringBuilder("{\"id\":\"").Append(id.Replace("\"", "")).Append("\",\"error\":\"").Append(error.Replace("\\", "/").Replace("\"", "'"))
                .Append("\",\"mode\":\"").Append(PileFirstSupply.TestOff ? "off" : "on").Append("\",\"failed\":").Append(PileFirstSupply.Failed ? "true" : "false")
                .Append(",\"calls\":").Append(PileFirstSupply.Calls).Append(",\"pile_wins\":").Append(PileFirstSupply.PileWins)
                .Append(",\"no_pile\":").Append(PileFirstSupply.Fallbacks).Append(",\"unreachable\":").Append(PileFirstSupply.Unreachable)
                .Append(",\"haul_trips\":").Append(PileFirstSupply.HaulTrips).Append(",\"haul_holds\":").Append(PileFirstSupply.HaulHolds)
                .Append(",\"pending_spawns\":").Append(_spawns.Count).Append(",\"piles\":[");
            var first = true;
            foreach (var pile in PileFirstSupply.LivePiles)
            {
                if (!pile || pile.Inventory == null) continue;
                var p = Vector3Int.FloorToInt(pile.Transform.position);
                if (!first) json.Append(',');
                first = false;
                // Unity world position: x, height, y. Tile order x, y, z as the tools use.
                json.Append("{\"x\":").Append(p.x).Append(",\"y\":").Append(p.z).Append(",\"z\":").Append(p.y)
                    .Append(",\"goods\":").Append(pile.Inventory.TotalAmountInStock)
                    .Append(",\"held\":").Append(PileFirstSupply.HoldFromHauling(pile) ? "true" : "false").Append('}');
            }
            json.Append("]}");
            var tmp = Path.Combine(Folder, "bgp-state.tmp");
            File.WriteAllText(tmp, json.ToString());
            var target = Path.Combine(Folder, "bgp-state.json");
            if (File.Exists(target)) File.Delete(target);
            File.Move(tmp, target);
        }

        public void UpdateSingleton()
        {
            try
            {
                PollCommands();
                if (_spawns.Count > 0 && SpawnerCapturePatch.Spawner != null)
                {
                    var spawn = _spawns.Dequeue();
                    var spawner = SpawnerCapturePatch.Spawner;
                    HarmonyLib.AccessTools.Method(spawner.GetType(), "AddAwaitingGoods").Invoke(spawner, new object[] { spawn.at, spawn.goods });
                    Debug.Log(RecoveredGoodsSupplyModStarter.LogPrefix + "Check pile requested at " + spawn.at);
                }
            }
            catch (Exception exception)
            {
                Debug.LogError(RecoveredGoodsSupplyModStarter.LogPrefix + "Check command failed. " + exception);
                _spawns.Clear();
            }
            if (!_active) return;
            ++_frames;
            var now = Time.realtimeSinceStartup;
            if (_startReal == 0)
            {
                _startReal = _lastRow = now; PileFirstSupply.Clock.Restart();
            }
            if (_spawnAt.HasValue && SpawnerCapturePatch.Spawner != null)
            {
                // The spawner is internal: its instance is captured by SpawnerCapturePatch, the call goes through reflection.
                var spawner = SpawnerCapturePatch.Spawner;
                HarmonyLib.AccessTools.Method(spawner.GetType(), "AddAwaitingGoods").Invoke(spawner,
                    new object[] { _spawnAt.Value, new[] { new GoodAmount("Plank", 60), new GoodAmount("Log", 30) } });
                Debug.Log(RecoveredGoodsSupplyModStarter.LogPrefix + "Test pile requested at " + _spawnAt.Value + " (60 Plank, 30 Log)");
                _spawnAt = null;
            }
            if (_speedManager.CurrentSpeed != _speed) _speedManager.ChangeSpeed(_speed);
            if (now - _lastRow < 30f) return;
            var piles = 0; var goods = 0;
            foreach (var pile in PileFirstSupply.LivePiles)
            {
                if (!pile || pile.Inventory == null) continue;
                piles++; goods += pile.Inventory.TotalAmountInStock;
            }
            var row = new StringBuilder()
                .Append(((int)(now - _startReal)).ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(Time.time.ToString("0", CultureInfo.InvariantCulture)).Append(',')
                .Append(_speedManager.CurrentSpeed.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append((_frames / (now - _lastRow)).ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                .Append(piles).Append(',').Append(goods).Append(',')
                .Append(PileFirstSupply.Calls).Append(',').Append(PileFirstSupply.PileWins).Append(',')
                .Append(PileFirstSupply.Fallbacks).Append(',').Append(PileFirstSupply.Unreachable).Append(',')
                .Append(PileFirstSupply.HaulTrips).Append(',')
                .Append((PileFirstSupply.PickTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency).ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                .Append(PileFirstSupply.Failed ? 1 : 0).Append(',')
                .Append(PileFirstSupply.ReachMemoHits).Append(',').Append(PileFirstSupply.HaulHolds).Append('\n');
            File.AppendAllText(_csv, row.ToString());
            _frames = 0; _lastRow = now;
            if (now - _startReal >= _minutes * 60f)
            {
                _active = false;
                File.Delete(Path.Combine(Folder, "rg-test.running.txt"));
                Debug.Log(RecoveredGoodsSupplyModStarter.LogPrefix + "Test run finished: " + _csv);
                if (_quit) Application.Quit();
            }
        }
    }

    [HarmonyLib.HarmonyPatch]
    internal static class SpawnerCapturePatch
    {
        internal static object Spawner;
        private static System.Reflection.MethodBase TargetMethod() =>
            HarmonyLib.AccessTools.Method("Timberborn.RecoveredGoodSystem.RecoveredGoodStackSpawner:UpdateSingleton");
        private static void Postfix(object __instance) => Spawner = __instance;
    }
}
